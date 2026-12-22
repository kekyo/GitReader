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

/// <summary>Checks handoff between competing callers without any repository I/O.</summary>
public sealed class AsyncLockContentionTests
{
    /// <summary>A parked synchronous caller must let the owner release the lock.</summary>
    [Test]
    public void SynchronousHandoff()
    {
        var gate = new AsyncLock();
        var owner = gate.Lock();
        var waiter = new Thread(() =>
        {
            try
            {
                gate.Lock().Dispose();
            }
            catch (ThreadInterruptedException)
            {
                // Break the deadlock after a failed handoff so both threads can exit.
            }
        }) { IsBackground = true };
        waiter.Start();
        var parked = SpinWait.SpinUntil(
            () => (waiter.ThreadState & ThreadState.WaitSleepJoin) != 0, 10000);
        var release = new Thread(owner.Dispose) { IsBackground = true };
        release.Start();
        var released = release.Join(5000);
        if (!released)
        {
            waiter.Interrupt();
        }
        Assert.That(waiter.Join(5000), Is.True);
        Assert.That(release.Join(5000), Is.True);
        Assert.That(parked, Is.True, "The caller did not reach the wait.");
        Assert.That(released, Is.True, "The owner could only release after interrupting the waiter.");
    }

    /// <summary>Races an asynchronous request against release of the only owner.</summary>
    /// <param name="nested">Release from a second lock's continuation instead of directly.</param>
    /// <returns>The asynchronous test.</returns>
    [TestCase(false)]
    [TestCase(true)]
    public async Task ConcurrentHandoff(bool nested)
    {
        // Each trial has its own lock so a lost handoff cannot stall the next trial.
        const int trials = 10000;
        var targets = Enumerable.Range(0, trials).Select(_ => new AsyncLock()).ToArray();
        var owners = targets.Select(target => target.LockAsync(default).Result).ToArray();
        var waiters = new Task<AsyncLock.Disposer>[trials];
        var outer = new AsyncLock();
        using var start = new Barrier(2);

        void Rendezvous()
        {
            if (!start.SignalAndWait(10000))
            {
                throw new TimeoutException("The other participant did not reach the barrier.");
            }
        }

        var acquire = Task.Run(() =>
        {
            for (var i = 0; i < trials; i++)
            {
                Rendezvous();
                waiters[i] = targets[i].LockAsync(default).AsTask();
            }
        });

        async Task ReleaseAsync(int index)
        {
            using var held = nested ? await outer.LockAsync(default).ConfigureAwait(false) : null;
            Rendezvous();
            owners[index].Dispose();
        }

        for (var i = 0; i < trials; i++)
        {
            var first = nested ? outer.LockAsync(default).Result : null;
            var release = ReleaseAsync(i);
            first?.Dispose();
            await release;
        }
        await acquire;

        // Both participants have finished. No other owner can wake a pending waiter.
        foreach (var waiter in waiters.Where(task => task.IsCompleted))
        {
            (await waiter).Dispose();
        }
        Assert.That(waiters.Count(task => !task.IsCompleted), Is.Zero,
            $"Waiters still pending after {trials} releases (nested={nested}).");
    }
}
