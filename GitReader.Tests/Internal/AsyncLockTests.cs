////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using NUnit.Framework;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Internal;

/// <summary>Checks lock handoff with synchronous, asynchronous and canceled waiters.</summary>
public sealed class AsyncLockTests
{
    /// <summary>A synchronous waiter must let the current owner release the lock.</summary>
    [Test]
    public void SynchronousWaiter()
    {
        var gate = new AsyncLock();
        var owner = gate.Lock();
        var waiter = new Thread(() => gate.Lock().Dispose()) { IsBackground = true };
        waiter.Start();
        // Observe a parked waiter before releasing. Timeouts only guard against deadlock.
        Assert.That(SpinWait.SpinUntil(
            () => (waiter.ThreadState & ThreadState.WaitSleepJoin) != 0, 10000), Is.True);
        var release = new Thread(owner.Dispose) { IsBackground = true };
        release.Start();
        Assert.That(release.Join(5000), Is.True, "The waiter blocked the owner");
        Assert.That(waiter.Join(5000), Is.True);
    }

    /// <summary>Releasing a second lock inline must wake its next live waiter exactly once.</summary>
    [Test]
    public async Task NestedHandoff()
    {
        var outer = new AsyncLock();
        var inner = new AsyncLock();
        var first = outer.Lock();
        var second = inner.Lock();
        using var cts = new CancellationTokenSource();
        var canceled = inner.LockAsync(cts.Token).AsTask();
        var next = inner.LockAsync(default).AsTask();
        var last = inner.LockAsync(default).AsTask();
        async Task ReleaseInnerAsync()
        {
            using var _ = await outer.LockAsync(default);
            second.Dispose();
        }
        var release = ReleaseInnerAsync();
        cts.Cancel();
        Assert.That(canceled.IsCanceled, Is.True);
        Assert.That(next.IsCompleted, Is.False);
        first.Dispose();
        await release;
        using (await next)
            Assert.That(last.IsCompleted, Is.False);
        using var acquired = await last;
    }

    /// <summary>A chain of synchronous continuations cannot skip requests or recurse indefinitely.</summary>
    [Test]
    public async Task QueueProgress()
    {
        var gate = new AsyncLock();
        var owner = gate.Lock();
        var completed = 0;
        var requests = Enumerable.Range(0, 1024).Select(async index =>
        {
            using var _ = await gate.LockAsync(default);
            Assert.That(Interlocked.Increment(ref completed), Is.EqualTo(index + 1));
        }).ToArray();
        owner.Dispose();
        await Task.WhenAll(requests);
        Assert.That(completed, Is.EqualTo(requests.Length));
    }
}
