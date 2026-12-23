////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Internal;

internal sealed class AsyncLock
{
    private sealed class QueueEntry
    {
        private readonly TaskCompletionSource<Disposer> tcs = new();
        private readonly CancellationTokenRegistration ctr;

        public QueueEntry(CancellationToken ct) =>
            this.ctr = ct.Register(() => this.tcs.TrySetCanceled());

        public bool SetResult(Disposer disposer)
        {
            var result = this.tcs.TrySetResult(disposer);
            this.ctr.Dispose();
            return result;
        }

        public Disposer Wait() =>
            this.tcs.Task.GetAwaiter().GetResult();

        public Task<Disposer> WaitAsync() =>
            this.tcs.Task;
    }

    private static readonly ThreadLocal<int> counter = new();

    private readonly Disposer disposer;
    private readonly Queue<QueueEntry> queue = new();
    private bool held;

    public AsyncLock() =>
        this.disposer = new(this);

    public Disposer Lock()
    {
        QueueEntry waiter;
        lock (this.queue)
        {
            if (!this.held)
            {
                this.held = true;
                return this.disposer;
            }
            waiter = new QueueEntry(default);
            this.queue.Enqueue(waiter);
        }
        // The owner needs the queue monitor to hand the lock to this waiter.
        return waiter.Wait();
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public ValueTask<Disposer> LockAsync(CancellationToken ct)
#else
    public Task<Disposer> LockAsync(CancellationToken ct)
#endif
    {
        lock (this.queue)
        {
            if (!this.held)
            {
                this.held = true;
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
                return new(this.disposer);
#else
                return Utilities.FromResult(this.disposer);
#endif
            }
            else
            {
                var queueEntry = new QueueEntry(ct);
                this.queue.Enqueue(queueEntry);
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
                return new(queueEntry.WaitAsync());
#else
                return queueEntry.WaitAsync();
#endif
            }
        }
    }

    private void InternalUnlock()
    {
        while (true)
        {
            QueueEntry queueEntry;
            lock (this.queue)
            {
                if (this.queue.Count == 0)
                {
                    this.held = false;
                    return;
                }
                queueEntry = this.queue.Dequeue();
            }

            // Keep ownership during handoff. A continuation may synchronously
            // release this lock or another one, so never run it under the monitor.
            if (queueEntry.SetResult(this.disposer))
            {
                return;
            }
        }
    }

    private void Unlock()
    {
        try
        {
            // Will cause stack overflow when a lot of continuation queued and ran it series.
            // So it is splitted reentrancy continuation execution each 30 times.
            var count = counter.Value++;
            if (count >= 30)
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    this.Unlock();
                });
            }
            else
            {
                this.InternalUnlock();
            }
        }
        finally
        {
            counter.Value--;
        }
    }

    public sealed class Disposer : IDisposable
    {
        private readonly AsyncLock parent;

        internal Disposer(AsyncLock parent) =>
            this.parent = parent;

        public void Dispose() =>
            this.parent.Unlock();
    }
}
