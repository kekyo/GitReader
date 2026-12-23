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
using static GitReader.Internal.ReftableFile;

namespace GitReader.Internal;

/// <summary>Exercises snapshot boundaries at deterministic file operations.</summary>
[TestFixture(ObjectFormat.Sha1)]
[TestFixture(ObjectFormat.Sha256)]
public sealed class ReftableConcurrencyTests(ObjectFormat format)
{
    // Delegate the real repository I/O except for the exact point at which
    // the test replaces a table, cancels a read or pauses a reader.
    private sealed class InterceptFileSystem(Func<string, Task<Stream?>> intercept) : IFileSystem
    {
        private readonly StandardFileSystem inner = new(4096);

        public async Task<Stream> OpenAsync(string path, bool isSeekable, CancellationToken ct) =>
            await intercept(path) ?? await inner.OpenAsync(path, isSeekable, ct);

        public string Combine(params string[] paths) => inner.Combine(paths);
        public string GetDirectoryPath(string path) => inner.GetDirectoryPath(path);
        public string GetFullPath(string path) => inner.GetFullPath(path);
        public string GetFileName(string path) => inner.GetFileName(path);
        public bool IsPathRooted(string path) => inner.IsPathRooted(path);
        public string ResolveRelativePath(string basePath, string path) => inner.ResolveRelativePath(basePath, path);
        public string GetRelativePath(string basePath, string path) => inner.GetRelativePath(basePath, path);
        public string ToPosixPath(string path) => inner.ToPosixPath(path);
        public Task<bool> IsFileExistsAsync(string path, CancellationToken ct) => inner.IsFileExistsAsync(path, ct);
        public Task<bool> IsDirectoryExistsAsync(string path, CancellationToken ct) =>
            inner.IsDirectoryExistsAsync(path, ct);
        public Task<string[]> GetFilesAsync(string basePath, string match, CancellationToken ct) =>
            inner.GetFilesAsync(basePath, match, ct);
        public Task<string[]> GetDirectoryEntriesAsync(string path, CancellationToken ct) =>
            inner.GetDirectoryEntriesAsync(path, ct);
        public Task<TemporaryFileDescriptor> CreateTemporaryAsync(CancellationToken ct) =>
            inner.CreateTemporaryAsync(ct);
    }

    private ReftableFile Snapshot(byte id, string message)
    {
        var file = new ReftableFile(format) { Min = id, Max = id };
        file.AddBlock('r', Symbolic("HEAD", "refs/heads/main"), file.Reference("refs/heads/main", id));
        file.Sections[3] = file.AddBlock('g', file.Log("HEAD", id, 0, id, message));
        return file;
    }

    /// <summary>Checks that retrying after compaction discards all data from the first attempt.</summary>
    /// <param name="removed">The table removed just as the reader opens it.</param>
    /// <returns>The asynchronous test.</returns>
    [TestCase("table-1.ref")]
    [TestCase("table-0.ref")]
    public async Task CompactionDuringOpen(string removed)
    {
        var delta = new ReftableFile(format) { Min = 2, Max = 2 };
        delta.AddBlock('r', delta.Reference("refs/heads/main", 2), delta.Reference("refs/heads/obsolete", 2));
        delta.Sections[3] = delta.AddBlock('g', delta.Log("HEAD", 2, 1, 2, "obsolete"));
        var path = CreateRepository(Snapshot(1, "first"), delta);
        var directory = Path.Combine(path, ".git", "reftable");
        var replacement = Snapshot(3, "compacted");
        var fileSystem = new InterceptFileSystem(file =>
        {
            if (Path.GetFileName(file) == removed)
            {
                File.WriteAllBytes(Path.Combine(directory, "new.ref"), replacement.Build());
                File.WriteAllText(Path.Combine(directory, "tables.list"), "new.ref\n");
                File.Delete(file);
            }
            return Task.FromResult<Stream?>(null);
        });

        using var repository = await Repository.Factory.OpenStructureAsync(path, fileSystem);
        Assert.That(repository.Branches.Keys, Is.EqualTo(new[] { "main" }));
        Assert.That(repository.Head!.Head, Is.EqualTo(new Hash(replacement.Oid(3))));
        var entry = (await repository.GetHeadReflogsAsync()).Single();
        Assert.That(entry.Message, Is.EqualTo("compacted"));
        Assert.That(entry.Commit, Is.EqualTo(repository.Head.Head));
    }

    /// <summary>Checks that a permanent loss after a partial read fails even after a retry.</summary>
    [Test]
    public void PersistentLoss()
    {
        var path = CreateRepository(Snapshot(1, "first"), Snapshot(2, "second"));
        var lists = 0;
        var fileSystem = new InterceptFileSystem(file =>
        {
            if (Path.GetFileName(file) == "tables.list") lists++;
            if (Path.GetFileName(file) == "table-0.ref") File.Delete(file);
            return Task.FromResult<Stream?>(null);
        });
        Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var repository = await Repository.Factory.OpenPrimitiveAsync(path, fileSystem);
        });
        Assert.That(lists, Is.GreaterThan(1));
    }

    private sealed class CancellingStream(byte[] bytes, long logOffset, CancellationTokenSource cancellation) : MemoryStream(bytes)
    {
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            var start = Position;
            var read = await base.ReadAsync(buffer, offset, count, ct);
            // Finish reading the references and cancel as the log block starts.
            if (start == logOffset)
            {
                cancellation.Cancel();
            }
            return read;
        }
    }

    /// <summary>Checks that cancellation after decoding references leaves a subsequent open unaffected.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    public async Task CancelAndReopen()
    {
        var snapshot = Snapshot(1, "complete");
        var path = CreateRepository(snapshot);
        using var cancellation = new CancellationTokenSource();
        var fileSystem = new InterceptFileSystem(file => Task.FromResult<Stream?>(
            Path.GetFileName(file) == "table-0.ref" && !cancellation.IsCancellationRequested ?
                new CancellingStream(File.ReadAllBytes(file), (long)snapshot.Sections[3], cancellation) : null));
        Assert.CatchAsync<OperationCanceledException>(async () =>
        {
            using var interrupted = await Repository.Factory.OpenPrimitiveAsync(path, fileSystem, cancellation.Token);
        });
        using var reopened = await Repository.Factory.OpenPrimitiveAsync(path, fileSystem);
        var head = (await reopened.GetCurrentHeadReferenceAsync())!.Value;
        Assert.That(head.Target, Is.EqualTo(new Hash(snapshot.Oid(1))));
        Assert.That((await reopened.GetRelatedReflogsAsync(head)).Single().Message, Is.EqualTo("complete"));
    }

    /// <summary>Checks parallel readers on both sides of a table-list replacement.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    public async Task ParallelSnapshots()
    {
        var snapshot = Snapshot(1, "before");
        var path = CreateRepository(snapshot);
        var directory = Path.Combine(path, ".git", "reftable");
        var waiting = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fileSystem = new InterceptFileSystem(async file =>
        {
            if (Path.GetFileName(file) == "table-0.ref")
            {
                waiting.TrySetResult(true);
                await resume.Task;
            }
            return null;
        });
        using var before = await Repository.Factory.OpenStructureAsync(path);
        var pending = Repository.Factory.OpenPrimitiveAsync(path, fileSystem);
        try
        {
            // Wait for either a table read or a failure to open the repository.
            if (await Task.WhenAny(waiting.Task, pending) == pending)
            {
                using var unexpected = await pending;
                Assert.Fail("The reader did not open the listed table.");
            }
            File.WriteAllBytes(Path.Combine(directory, "new.ref"), Snapshot(2, "after").Build());
            File.WriteAllText(Path.Combine(directory, "tables.list"), "new.ref\n");
            await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
            {
                using var after = await Repository.Factory.OpenStructureAsync(path);
                Assert.That(after.Head!.Head, Is.EqualTo(new Hash(snapshot.Oid(2))));
                var entry = (await after.GetHeadReflogsAsync()).Single();
                Assert.That(entry.Message, Is.EqualTo("after"));
                Assert.That(entry.Commit, Is.EqualTo(after.Head.Head));
            }));
        }
        finally
        {
            resume.TrySetResult(true);
        }

        using var overlapping = await pending;
        var head = (await overlapping.GetCurrentHeadReferenceAsync())!.Value;
        Assert.That(head.Target, Is.EqualTo(new Hash(snapshot.Oid(1))));
        Assert.That((await overlapping.GetRelatedReflogsAsync(head)).Single().Message, Is.EqualTo("before"));
        Assert.That(before.Head!.Head, Is.EqualTo(head.Target));
        Assert.That((await before.GetHeadReflogsAsync()).Single().Message, Is.EqualTo("before"));
    }
}
