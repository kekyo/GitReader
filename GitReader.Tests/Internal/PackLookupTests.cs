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
public sealed class PackLookupTests
{
    private static string Root => RepositoryTestsSetUp.GetBasePath("delta-depth");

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
            if (count > 32)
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
        foreach (var header in new byte[][] { [0x80], [0x70, 1], [0x60, 0], [0x50] })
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
