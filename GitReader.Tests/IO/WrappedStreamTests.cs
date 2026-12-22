// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0

using NUnit.Framework;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.IO;

/// <summary>Verify independent positions and lifetime of cached stream readers.</summary>
public sealed class WrappedStreamTests
{
    private sealed class GatedStream : MemoryStream
    {
        internal readonly TaskCompletionSource<bool> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<bool> Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal GatedStream() : base(new byte[] { 11, 22, 33, 44 }) { }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            Entered.TrySetResult(true);
            await Resume.Task;
            return await base.ReadAsync(buffer, offset, count, ct);
        }
    }

    /// <summary>Evict a cached stream with queued, cancelled, and synchronous readers.</summary>
    [Test]
    public async Task EvictedDuringHandoff()
    {
        using var parent = new GatedStream();
        using var cached = new WrappedStream(parent);
        using var first = cached.Clone();
        using var skipped = cached.Clone();
        using var next = cached.Clone();
        using var sync = cached.Clone();
        using var cancel = new CancellationTokenSource();
        var bytes = new byte[4];
        skipped.Position = 1;
        next.Position = 2;
        sync.Position = 3;
        var owner = first.ReadAsync(bytes, 0, 1);
        await parent.Entered.Task;
        var cancelled = skipped.ReadAsync(bytes, 1, 1, cancel.Token);
        var survivor = next.ReadAsync(bytes, 2, 1);
        var read = 0;
        var waiter = new Thread(() =>
        {
            try
            {
                read = sync.Read(bytes, 3, 1);
            }
            catch (ThreadInterruptedException)
            {
                // Allow cleanup if the owner cannot complete the handoff.
            }
        }) { IsBackground = true };
        waiter.Start();
        var parked = SpinWait.SpinUntil(
            () => (waiter.ThreadState & ThreadState.WaitSleepJoin) != 0, 10000);
        cached.Dispose();
        cancel.Cancel();
        parent.Resume.SetResult(true);
        if (!waiter.Join(10000))
        {
            waiter.Interrupt();
            Assert.Fail("Synchronous reader remained blocked.");
        }
        Assert.That(parked, Is.True);
        Assert.That(read, Is.EqualTo(1));
        var done = Task.WhenAll(owner, survivor);
        Assert.That(await Task.WhenAny(done, Task.Delay(10000)), Is.SameAs(done));
        Assert.That(await done, Is.EqualTo(new[] { 1, 1 }));
        Assert.That(cancelled.IsCanceled, Is.True);
        Assert.That(skipped.Position, Is.EqualTo(1));
        Assert.That(await skipped.ReadAsync(bytes, 1, 1), Is.EqualTo(1));
        Assert.That(bytes, Is.EqualTo(new byte[] { 11, 22, 33, 44 }));
        Assert.That(first.Position, Is.EqualTo(1));
        Assert.That(next.Position, Is.EqualTo(3));
        Assert.That(sync.Position, Is.EqualTo(4));
        first.Dispose();
        skipped.Dispose();
        next.Dispose();
        Assert.That(parent.CanRead, Is.True);
        sync.Dispose();
        Assert.That(parent.CanRead, Is.False);
    }
}
