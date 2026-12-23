////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.IO;
using GitReader.Primitive;
using GitReader.Structures;
using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Internal;

/// <summary>Checks pack discovery across snapshots without changing files used by other tests.</summary>
[TestFixture(ObjectFormat.Sha1, 20, "delta-depth")]
[TestFixture(ObjectFormat.Sha256, 32, "delta-formats/sha256-files")]
public sealed class PackLookupTests(ObjectFormat format, int width, string artifact)
{
    private string Root => RepositoryTestsSetUp.GetBasePath(artifact);

    private sealed class PackFiles : IFileSystem
    {
        private readonly StandardFileSystem inner = new(4096);
        public int Listings;
        public bool HideAll;
        public bool MissingPack;
        public bool LoseNextIndex;
        public bool CancelNext;
        public bool HeadersOnly;
        public byte[]? InvalidHeader;
        public Stream? Index;

        public async Task<string[]> GetFilesAsync(string path, string match, CancellationToken ct)
        {
            if (match == "*.idx")
            {
                Interlocked.Increment(ref Listings);
                if (CancelNext)
                {
                    CancelNext = false;
                    throw new OperationCanceledException(ct);
                }
                if (HideAll)
                    return [];
                await Task.Yield();
            }
            return await inner.GetFilesAsync(path, match, ct);
        }

        public Task<bool> IsFileExistsAsync(string path, CancellationToken ct) =>
            MissingPack && path.EndsWith(".pack", StringComparison.Ordinal) ?
                Task.FromResult(false) : inner.IsFileExistsAsync(path, ct);

        public Task<Stream> OpenAsync(string path, bool seekable, CancellationToken ct)
        {
            if (Index != null && path.EndsWith(".idx", StringComparison.Ordinal))
                return Task.FromResult(Index);
            if (LoseNextIndex && path.EndsWith(".idx", StringComparison.Ordinal))
            {
                LoseNextIndex = false;
                throw new FileNotFoundException(path);
            }
            return HeadersOnly && path.EndsWith(".pack", StringComparison.Ordinal) ?
                Task.FromResult<Stream>(new HeaderStream(File.ReadAllBytes(path), InvalidHeader)) :
                inner.OpenAsync(path, seekable, ct);
        }

        public string Combine(params string[] paths) => inner.Combine(paths);
        public string GetDirectoryPath(string path) => inner.GetDirectoryPath(path);
        public string GetFullPath(string path) => inner.GetFullPath(path);
        public string GetFileName(string path) => inner.GetFileName(path);
        public bool IsPathRooted(string path) => inner.IsPathRooted(path);
        public string ResolveRelativePath(string basePath, string path) => inner.ResolveRelativePath(basePath, path);
        public string GetRelativePath(string basePath, string path) => inner.GetRelativePath(basePath, path);
        public string ToPosixPath(string path) => inner.ToPosixPath(path);
        public Task<bool> IsDirectoryExistsAsync(string path, CancellationToken ct) =>
            inner.IsDirectoryExistsAsync(path, ct);
        public Task<string[]> GetDirectoryEntriesAsync(string path, CancellationToken ct) =>
            inner.GetDirectoryEntriesAsync(path, ct);
        public Task<TemporaryFileDescriptor> CreateTemporaryAsync(CancellationToken ct) =>
            inner.CreateTemporaryAsync(ct);
    }

    private sealed class HeaderStream(byte[] data, byte[]? invalid) : MemoryStream(data)
    {
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            if (count > 42)
                throw new InvalidOperationException("Unexpected full pack read.");
            if (invalid != null)
            {
                if (offset != 0) return Task.FromResult(0);
                invalid.CopyTo(buffer, offset);
                return Task.FromResult(invalid.Length);
            }
            return base.ReadAsync(buffer, offset, Math.Min(count, 3), ct);
        }
    }

    private Hash Id(byte first, byte last)
    {
        var bytes = new byte[width];
        bytes[0] = first;
        bytes[width - 1] = last;
        return new Hash(bytes);
    }

    // Five sorted IDs, including two that differ only in the last byte.
    // Large offsets are deliberately referenced in reverse order.
    private byte[] IndexBytes()
    {
        var data = new byte[8 + 256 * 4 + 5 * (width + 8) + 2 * 8 + 2 * width];
        byte[] header = [0xff, 0x74, 0x4f, 0x63, 0, 0, 0, 2];
        header.CopyTo(data, 0);
        for (var i = 0; i < 256; ++i)
            data[8 + i * 4 + 3] = (byte)(i < 0x80 ? 1 : i < 0xff ? 4 : 5);
        Hash[] ids = [Id(0, 1), Id(0x80, 0), Id(0x80, 2), Id(0x80, 255), Id(255, 255)];
        for (var i = 0; i < ids.Length; ++i)
            ids[i].HashCode.CopyTo(data, 1032 + i * width);
        byte[] offsets = [
            0, 0, 0, 12, 0x80, 0, 0, 1, 0x7f, 255, 255, 255,
            0x80, 0, 0, 0, 0, 1, 2, 3,
            0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0, 4
        ];
        offsets.CopyTo(data, 1032 + 5 * (width + 4));
        return data;
    }

    private sealed class ShortIndex(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            base.ReadAsync(buffer, offset, Math.Min(count, 7), ct);
    }

    private sealed class IndexWithoutCrcReads(byte[] data, int width) : MemoryStream(data)
    {
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            if (Position < 1032 + 5 * (width + 4) && Position + count > 1032 + 5 * width)
                throw new InvalidOperationException("Reading the CRC table for an offset lookup.");
            return base.ReadAsync(buffer, offset, count, ct);
        }
    }

    /// <summary>Seekable indexes can locate objects without fetching pack CRCs.</summary>
    [Test]
    public async Task SkipUnusedCrcTable()
    {
        var fs = new PackFiles { Index = new IndexWithoutCrcReads(IndexBytes(), width) };
        var index = await IndexReader.ReadIndexAsync("test.idx", fs, new BufferPool(), format, default);
        Assert.That(index.TryGetValue(Id(255, 255), out _), Is.True);
    }

    /// <summary>Resolve boundary and shared-prefix IDs, including indirect 64-bit offsets.</summary>
    /// <param name="shortReads">Use a sequential stream returning partial reads.</param>
    [TestCase(false)]
    [TestCase(true)]
    public async Task PackOffsets(bool shortReads)
    {
        var data = IndexBytes();
        var fs = new PackFiles { Index = shortReads ? new ShortIndex(data) : new MemoryStream(data) };
        var index = await IndexReader.ReadIndexAsync("test.idx", fs, new BufferPool(), format, default);
        void Check(Hash id, ulong expected)
        {
            Assert.That(index.TryGetValue(id, out var offset), Is.True);
            Assert.That(offset, Is.EqualTo(expected));
        }
        Check(Id(0, 1), 12);
        Check(Id(0x80, 0), 0x300000004);
        Check(Id(0x80, 2), 0x7fffffff);
        Check(Id(0x80, 255), 0x100000002);
        Check(Id(255, 255), 0x10203);
        foreach (var missing in new[] { Id(0, 0), Id(1, 1), Id(0x80, 1), Id(254, 255), Id(255, 254) })
            Assert.That(index.TryGetValue(missing, out _), Is.False);
    }

    /// <summary>One fanout range can span multiple ID buffers.</summary>
    /// <param name="invalid">A descending two-byte prefix must not yield a searchable index.</param>
    /// <param name="count">Number of IDs sharing the first byte.</param>
    [TestCase(false, 1)]
    [TestCase(false, 65535)]
    [TestCase(false, 65536)]
    [TestCase(false, 65537)]
    [TestCase(true, 65537)]
    public async Task LargeBucket(bool invalid, int count)
    {
        var data = new byte[1032 + count * (width + 8) + 2 * width];
        Array.Copy(IndexBytes(), data, 8);
        for (var i = 0; i < 256; i++)
        {
            data[8 + i * 4 + 1] = (byte)(count >> 16);
            data[8 + i * 4 + 2] = (byte)(count >> 8);
            data[8 + i * 4 + 3] = (byte)count;
        }
        for (var i = 0; i < count; i++)
        {
            var pos = 1032 + (i + 1) * width - 3;
            data[pos] = (byte)(i >> 16);
            data[pos + 1] = (byte)(i >> 8);
            data[pos + 2] = (byte)i;
            data[1032 + count * (width + 4) + i * 4 + 3] = (byte)(12 + i % 200);
        }
        if (invalid)
            data[1032 + 32768 * width + 1] = 1;
        var fs = new PackFiles { Index = new MemoryStream(data) };
        if (invalid)
        {
            Assert.ThrowsAsync<InvalidDataException>(async () =>
                await IndexReader.ReadIndexAsync("test.idx", fs, new BufferPool(), format, default));
            return;
        }
        var index = await IndexReader.ReadIndexAsync("test.idx", fs, new BufferPool(), format, default);
        foreach (var i in new[] { 0, 1, 32768, 65534, 65535, 65536 }.Where(n => n < count))
        {
            Assert.That(index.TryGetValue(new Hash(data, 1032 + i * width, format), out var offset), Is.True);
            Assert.That(offset, Is.EqualTo(12 + i % 200));
        }
        Assert.That(index.TryGetValue(Id(1, 0), out _), Is.False);
        Assert.That(index.TryGetValue(Id(255, 255), out _), Is.False);
    }

    /// <summary>Resolve the full range of two-byte prefixes at the expansion threshold.</summary>
    [Test]
    public async Task TwoBytePrefixes()
    {
        const int count = 65536;
        var data = new byte[1032 + count * (width + 8) + 2 * width];
        Array.Copy(IndexBytes(), data, 8);
        for (var i = 0; i < 256; i++)
        {
            data[8 + i * 4 + 1] = (byte)((i + 1) >> 8);
            data[8 + i * 4 + 2] = (byte)(i + 1);
        }
        for (var i = 0; i < count; i++)
        {
            data[1032 + i * width] = (byte)(i >> 8);
            data[1032 + i * width + 1] = (byte)i;
            data[1032 + count * (width + 4) + i * 4 + 3] = (byte)(12 + i % 200);
        }
        var fs = new PackFiles { Index = new MemoryStream(data) };
        var index = await IndexReader.ReadIndexAsync("test.idx", fs, new BufferPool(), format, default);
        foreach (var i in new[] { 0, 1, 255, 256, 32767, 32768, 65535 })
        {
            Assert.That(index.TryGetValue(new Hash(data, 1032 + i * width, format), out var offset), Is.True);
            Assert.That(offset, Is.EqualTo(12 + i % 200));
        }
        Assert.That(index.TryGetValue(Id(255, 1), out _), Is.False);
    }

    /// <summary>An empty pack has no offsets in any bucket.</summary>
    [Test]
    public async Task EmptyPack()
    {
        var data = new byte[1032 + 2 * width];
        Array.Copy(IndexBytes(), data, 8);
        var fs = new PackFiles { Index = new MemoryStream(data) };
        var index = await IndexReader.ReadIndexAsync("test.idx", fs, new BufferPool(), format, default);
        Assert.That(index.TryGetValue(Id(255, 255), out _), Is.False);
    }

    /// <summary>Invalid search ranges or large-offset references cannot be published.</summary>
    /// <param name="position">Position of the corrupted byte.</param>
    /// <param name="value">Replacement byte.</param>
    [TestCase(8 + 3, 2)] // Decreasing fanout
    [TestCase(8 + 128 * 4 + 3, 3)] // Wrong boundary for 0x80
    [TestCase(8 + 255 * 4, 255)] // Count would overflow a byte array of offsets
    [TestCase(-1, 2)] // Beyond the two large offsets
    public void InvalidPackIndex(int position, byte value)
    {
        var data = IndexBytes();
        data[position < 0 ? 1032 + 5 * (width + 4) + 7 : position] = value;
        var fs = new PackFiles { Index = new MemoryStream(data) };
        Assert.ThrowsAsync<InvalidDataException>(async () =>
            await IndexReader.ReadIndexAsync("test.idx", fs, new BufferPool(), format, default));
    }

    /// <summary>A partial ID, offset or large-offset table is an invalid index.</summary>
    /// <param name="extra">Bytes after the ID table up to the end of the selected table.</param>
    [TestCase(0)]
    [TestCase(5 * 4)]
    [TestCase(5 * 8)]
    [TestCase(5 * 8 + 16)]
    public void TruncatedPackIndex(int extra)
    {
        var length = 1032 + 5 * width + extra - 1;
        var fs = new PackFiles { Index = new ShortIndex(IndexBytes().Take(length).ToArray()) };
        Assert.ThrowsAsync<InvalidDataException>(async () =>
            await IndexReader.ReadIndexAsync("test.idx", fs, new BufferPool(), format, default));
    }

    /// <summary>The trailing pair of checksums must fit in a seekable index.</summary>
    [Test]
    public void TruncatedChecksums()
    {
        var data = IndexBytes();
        var fs = new PackFiles { Index = new MemoryStream(data, 0, data.Length - 1) };
        Assert.ThrowsAsync<InvalidDataException>(async () =>
            await IndexReader.ReadIndexAsync("test.idx", fs, new BufferPool(), format, default));
    }

    /// <summary>Type lookup follows both kinds of delta through short header reads.</summary>
    [Test]
    public async Task ResolveWithoutBodies()
    {
        var fs = new PackFiles { HeadersOnly = true };
        using var repository = await Repository.Factory.OpenStructureAsync(Root, fs);
        Assert.That(repository.Tags.Count, Is.EqualTo(8));
        Assert.That(repository.Tags.Values.All(tag => tag.Type == ObjectTypes.Blob), Is.True);
    }

    /// <summary>Reject truncated sizes, missing base IDs and non-decreasing delta offsets.</summary>
    [Test]
    public async Task InvalidPackHeaders()
    {
        foreach (var header in new byte[][] { [0x80], [0x70, .. new byte[width - 1]], [0x60, 0], [0x50] })
        {
            var fs = new PackFiles { HeadersOnly = true, InvalidHeader = header };
            using var repository = await Repository.Factory.OpenPrimitiveAsync(Root, fs);
            var reference = await repository.GetTagReferenceAsync("ofs01");
            Assert.ThrowsAsync<InvalidDataException>(async () => await repository.GetTagAsync(reference));
        }
    }

    /// <summary>Concurrent first reads share a single list of indexes.</summary>
    [Test]
    public async Task ConcurrentLookups()
    {
        var fs = new PackFiles();
        using var repository = await Repository.Factory.OpenPrimitiveAsync(Root, fs);
        var refs = await repository.GetTagReferencesAsync();
        var tags = await Task.WhenAll(refs.Select(t => repository.GetTagAsync(t)));
        Assert.That(tags.Select(t => t.Hash), Is.EquivalentTo(refs.Select(t => t.ObjectOrCommitHash)));
        Assert.That(fs.Listings, Is.EqualTo(1));
    }

    /// <summary>A missing index during discovery triggers one fresh listing.</summary>
    [Test]
    public async Task IndexDisappears()
    {
        var fs = new PackFiles { LoseNextIndex = true };
        using var repository = await Repository.Factory.OpenPrimitiveAsync(Root, fs);
        var reference = await repository.GetTagReferenceAsync("ofs01");
        var tag = await repository.GetTagAsync(reference);
        Assert.That(tag.Type, Is.EqualTo(ObjectTypes.Blob));
        Assert.That(fs.Listings, Is.EqualTo(2));
    }

    /// <summary>Cancellation and a miss must not poison a later successful lookup.</summary>
    [Test]
    public async Task RetryAfterCancellationAndNewPack()
    {
        var fs = new PackFiles { CancelNext = true };
        using var repository = await Repository.Factory.OpenPrimitiveAsync(Root, fs);
        var reference = await repository.GetTagReferenceAsync("ofs01");
        Assert.CatchAsync<OperationCanceledException>(async () => await repository.GetTagAsync(reference));
        fs.HideAll = true;
        Assert.ThrowsAsync<InvalidDataException>(async () => await repository.GetTagAsync(reference));
        fs.HideAll = false;
        Assert.That((await repository.GetTagAsync(reference)).Type, Is.EqualTo(ObjectTypes.Blob));
    }

    /// <summary>A stale pack should trigger a bounded refresh even if it remains missing.</summary>
    [Test]
    public async Task PersistentLoss()
    {
        var fs = new PackFiles();
        using var repository = await Repository.Factory.OpenPrimitiveAsync(Root, fs);
        var reference = await repository.GetTagReferenceAsync("ofs01");
        await repository.GetTagAsync(reference);
        fs.MissingPack = true;
        Assert.ThrowsAsync<InvalidDataException>(async () => await repository.GetTagAsync(reference));
        Assert.That(fs.Listings, Is.EqualTo(2));
        fs.MissingPack = false;
        Assert.That((await repository.GetTagAsync(reference)).Type, Is.EqualTo(ObjectTypes.Blob));
    }
}
