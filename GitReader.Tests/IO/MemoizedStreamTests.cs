////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Internal;
using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Assert = NUnit.Framework.Legacy.ClassicAssert;

namespace GitReader.IO;

public sealed class MemoizedStreamTests
{
    private readonly BufferPool pool = new();

    private sealed class BrokenCopy(CancellationTokenSource? cancellation) : MemoryStream
    {
        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken ct)
        {
            destination.WriteByte(1);
            cancellation?.Cancel();
            ct.ThrowIfCancellationRequested();
            throw new IOException("Incomplete delta");
        }
    }

    /// <summary>Completing a copy releases the source without invalidating other readers.</summary>
    [Test]
    public async Task DetachedCopyReleasesLastReader()
    {
        using var parent = new MemoryStream(new byte[] { 1, 2 });
        using var shared = new WrappedStream(parent);
        using var copy = await MemoizedStream.CreateAsync(
            shared.Clone(), -1, pool, new StandardFileSystem(65536), default);

        Assert.AreEqual(1, shared.ReadByte());
        shared.Dispose();
        Assert.IsFalse(parent.CanRead);
        Assert.AreEqual(1, copy.ReadByte());
        Assert.AreEqual(2, copy.ReadByte());
    }

    /// <summary>Interrupted copies must also release their source.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void FailedCopyReleasesSource(bool cancel)
    {
        using var cts = new CancellationTokenSource();
        using var parent = new BrokenCopy(cancel ? cts : null);
        NUnit.Framework.Assert.CatchAsync(cancel ? typeof(OperationCanceledException) : typeof(IOException),
            async () => { using var _ = await MemoizedStream.CreateAsync(
                parent, -1, pool, new StandardFileSystem(65536), cts.Token); });
        Assert.IsFalse(parent.CanRead);
    }

    [Test]
    public void MemoizedStream1()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[3];
        var read = s.Read(b, 0, b.Length);

        Assert.AreEqual(3, read);
        Assert.AreEqual(expected, b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(3, memoized.Length);
        Assert.AreEqual(3, memoized.Position);

        Assert.AreEqual(expected, memoized.ToArray());
    }

    [Test]
    public void MemoizedStream2()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[2];
        var read = s.Read(b, 0, b.Length);

        Assert.AreEqual(2, read);
        Assert.AreEqual(expected.Take(2).ToArray(), b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(2, memoized.Length);
        Assert.AreEqual(2, memoized.Position);

        Assert.AreEqual(expected.Take(2).ToArray(), memoized.ToArray());
    }

    [Test]
    public void MemoizedStream3()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[4];
        var read = s.Read(b, 0, b.Length);

        Assert.AreEqual(3, read);
        Assert.AreEqual(expected, b.Take(3).ToArray());

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(3, memoized.Length);
        Assert.AreEqual(3, memoized.Position);

        Assert.AreEqual(expected, memoized.ToArray());
    }

    [Test]
    public void MemoizedStream4()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[2];
        var read1 = s.Read(b, 0, b.Length);

        Assert.AreEqual(2, read1);
        Assert.AreEqual(expected.Take(2).ToArray(), b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(2, memoized.Length);
        Assert.AreEqual(2, memoized.Position);

        Assert.AreEqual(expected.Take(2).ToArray(), memoized.ToArray());

        var read2 = s.Read(b, 0, b.Length);

        Assert.AreEqual(1, read2);
        Assert.AreEqual(expected.Skip(2).ToArray(), b.Take(1).ToArray());

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(3, memoized.Length);
        Assert.AreEqual(3, memoized.Position);

        Assert.AreEqual(expected, memoized.ToArray());
    }

    [Test]
    public void MemoizedStream5()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[2];
        var read1 = s.Read(b, 0, b.Length);

        Assert.AreEqual(2, read1);
        Assert.AreEqual(expected.Take(2).ToArray(), b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(2, memoized.Length);
        Assert.AreEqual(2, memoized.Position);

        Assert.AreEqual(expected.Take(2).ToArray(), memoized.ToArray());

        s.Seek(1, SeekOrigin.Begin);

        Assert.AreEqual(parent.Length, s.Length);

        Assert.AreEqual(2, parent.Position);
        Assert.AreEqual(1, s.Position);

        Assert.AreEqual(2, memoized.Length);
        Assert.AreEqual(1, memoized.Position);

        var read2 = s.Read(b, 0, b.Length);

        Assert.AreEqual(2, read2);
        Assert.AreEqual(expected.Skip(1).ToArray(), b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(3, memoized.Length);
        Assert.AreEqual(3, memoized.Position);

        Assert.AreEqual(expected.Take(3).ToArray(), memoized.ToArray());
    }

    //////////////////////////////////////////////////////////////

    [Test]
    public async Task MemoizedStream1Async()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[3];
        var read = await s.ReadAsync(b, 0, b.Length, default);

        Assert.AreEqual(3, read);
        Assert.AreEqual(expected, b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(3, memoized.Length);
        Assert.AreEqual(3, memoized.Position);

        Assert.AreEqual(expected, memoized.ToArray());
    }

    [Test]
    public async Task MemoizedStream2Async()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[2];
        var read = await s.ReadAsync(b, 0, b.Length, default);

        Assert.AreEqual(2, read);
        Assert.AreEqual(expected.Take(2).ToArray(), b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(2, memoized.Length);
        Assert.AreEqual(2, memoized.Position);

        Assert.AreEqual(expected.Take(2).ToArray(), memoized.ToArray());
    }

    [Test]
    public async Task MemoizedStream3Async()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[4];
        var read = await s.ReadAsync(b, 0, b.Length, default);

        Assert.AreEqual(3, read);
        Assert.AreEqual(expected, b.Take(3).ToArray());

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(3, memoized.Length);
        Assert.AreEqual(3, memoized.Position);

        Assert.AreEqual(expected, memoized.ToArray());
    }

    [Test]
    public async Task MemoizedStream4Async()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[2];
        var read1 = await s.ReadAsync(b, 0, b.Length, default);

        Assert.AreEqual(2, read1);
        Assert.AreEqual(expected.Take(2).ToArray(), b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(2, memoized.Length);
        Assert.AreEqual(2, memoized.Position);

        Assert.AreEqual(expected.Take(2).ToArray(), memoized.ToArray());

        var read2 = await s.ReadAsync(b, 0, b.Length, default);

        Assert.AreEqual(1, read2);
        Assert.AreEqual(expected.Skip(2).ToArray(), b.Take(1).ToArray());

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(3, memoized.Length);
        Assert.AreEqual(3, memoized.Position);

        Assert.AreEqual(expected, memoized.ToArray());
    }

    [Test]
    public async Task MemoizedStream5Async()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[2];
        var read1 = await s.ReadAsync(b, 0, b.Length, default);

        Assert.AreEqual(2, read1);
        Assert.AreEqual(expected.Take(2).ToArray(), b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(2, memoized.Length);
        Assert.AreEqual(2, memoized.Position);

        Assert.AreEqual(expected.Take(2).ToArray(), memoized.ToArray());

        s.Seek(1, SeekOrigin.Begin);

        Assert.AreEqual(parent.Length, s.Length);

        Assert.AreEqual(2, parent.Position);
        Assert.AreEqual(1, s.Position);

        Assert.AreEqual(2, memoized.Length);
        Assert.AreEqual(1, memoized.Position);

        var read2 = await s.ReadAsync(b, 0, b.Length, default);

        Assert.AreEqual(2, read2);
        Assert.AreEqual(expected.Skip(1).ToArray(), b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(3, memoized.Length);
        Assert.AreEqual(3, memoized.Position);

        Assert.AreEqual(expected.Take(3).ToArray(), memoized.ToArray());
    }

    //////////////////////////////////////////////////////////////

    [Test]
    public async Task MemoizedValueTaskStream1Async()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[3];
        var read = await s.ReadValueTaskAsync(b, 0, b.Length, default);

        Assert.AreEqual(3, read);
        Assert.AreEqual(expected, b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(3, memoized.Length);
        Assert.AreEqual(3, memoized.Position);

        Assert.AreEqual(expected, memoized.ToArray());
    }

    [Test]
    public async Task MemoizedValueTaskStream2Async()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[2];
        var read = await s.ReadValueTaskAsync(b, 0, b.Length, default);

        Assert.AreEqual(2, read);
        Assert.AreEqual(expected.Take(2).ToArray(), b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(2, memoized.Length);
        Assert.AreEqual(2, memoized.Position);

        Assert.AreEqual(expected.Take(2).ToArray(), memoized.ToArray());
    }

    [Test]
    public async Task MemoizedValueTaskStream3Async()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[4];
        var read = await s.ReadValueTaskAsync(b, 0, b.Length, default);

        Assert.AreEqual(3, read);
        Assert.AreEqual(expected, b.Take(3).ToArray());

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(3, memoized.Length);
        Assert.AreEqual(3, memoized.Position);

        Assert.AreEqual(expected, memoized.ToArray());
    }

    [Test]
    public async Task MemoizedValueTaskStream4Async()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[2];
        var read1 = await s.ReadValueTaskAsync(b, 0, b.Length, default);

        Assert.AreEqual(2, read1);
        Assert.AreEqual(expected.Take(2).ToArray(), b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(2, memoized.Length);
        Assert.AreEqual(2, memoized.Position);

        Assert.AreEqual(expected.Take(2).ToArray(), memoized.ToArray());

        var read2 = await s.ReadValueTaskAsync(b, 0, b.Length, default);

        Assert.AreEqual(1, read2);
        Assert.AreEqual(expected.Skip(2).ToArray(), b.Take(1).ToArray());

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(3, memoized.Length);
        Assert.AreEqual(3, memoized.Position);

        Assert.AreEqual(expected, memoized.ToArray());
    }

    [Test]
    public async Task MemoizedValueTaskStream5Async()
    {
        var expected = new byte[] { 0, 1, 2 };

        var parent = new MemoryStream(expected);
        var memoized = new MemoryStream();
        var s = new MemoizedStream(parent, parent.Length, null, memoized, this.pool);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(0, memoized.Length);
        Assert.AreEqual(0, memoized.Position);

        var b = new byte[2];
        var read1 = await s.ReadValueTaskAsync(b, 0, b.Length, default);

        Assert.AreEqual(2, read1);
        Assert.AreEqual(expected.Take(2).ToArray(), b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(2, memoized.Length);
        Assert.AreEqual(2, memoized.Position);

        Assert.AreEqual(expected.Take(2).ToArray(), memoized.ToArray());

        s.Seek(1, SeekOrigin.Begin);

        Assert.AreEqual(parent.Length, s.Length);

        Assert.AreEqual(2, parent.Position);
        Assert.AreEqual(1, s.Position);

        Assert.AreEqual(2, memoized.Length);
        Assert.AreEqual(1, memoized.Position);

        var read2 = await s.ReadValueTaskAsync(b, 0, b.Length, default);

        Assert.AreEqual(2, read2);
        Assert.AreEqual(expected.Skip(1).ToArray(), b);

        Assert.AreEqual(parent.Length, s.Length);
        Assert.AreEqual(parent.Position, s.Position);

        Assert.AreEqual(3, memoized.Length);
        Assert.AreEqual(3, memoized.Position);

        Assert.AreEqual(expected.Take(3).ToArray(), memoized.ToArray());
    }
}
