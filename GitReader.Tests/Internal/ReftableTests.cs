////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.IO;
using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Internal;

public sealed class ReftableTests
{
    private static string GitPath =>
        Path.Combine(RepositoryTestsSetUp.GetBasePath("reftable"), ".git");

    private static Task<ReftableStack> ReadAsync(string path, CancellationToken ct = default) =>
        ReftableStack.ReadAsync(path, new StandardFileSystem(4096), new BufferPool(), ObjectFormat.Sha1, ct);

    [Test]
    public async Task MergeGitTables()
    {
        // Git 2.50.1, reftable.blockSize=384, pack-refs --all followed by
        // an update and a deletion. Expected values from git for-each-ref.
        var refs = (await ReadAsync(GitPath)).References;
        Assert.That(refs["HEAD"].Target, Is.EqualTo("refs/heads/main"));
        Assert.That(refs.Keys.Count(name => name.StartsWith("refs/heads/", StringComparison.Ordinal)), Is.EqualTo(40));
        Assert.That(refs.ContainsKey("refs/heads/obsolete"), Is.False);
        Assert.That(refs["refs/heads/main"].Hash.ToString(), Is.EqualTo("1f2b9e5643abce514a6252bb93592f845d27e234"));
        Assert.That(refs["refs/heads/moved"].Hash, Is.EqualTo(refs["refs/heads/main"].Hash));
        Assert.That(refs["refs/heads/Topic"].Hash, Is.Not.EqualTo(refs["refs/heads/topic"].Hash));
        Assert.That(refs["refs/remotes/origin/HEAD"].Target, Is.EqualTo("refs/remotes/origin/main"));
        Assert.That(refs["refs/tags/v2"].Hash.ToString(), Is.EqualTo("c185dd8a17b9efb432034538333ad6bf3da71879"));
        Assert.That(refs["refs/tags/v2"].Peeled, Is.EqualTo(refs["refs/heads/main"].Hash));
        Assert.That(refs["refs/tags/v1"].Peeled, Is.Null);
    }

    [Test]
    public async Task ReadPaddedLogIndexes()
    {
        // Git 2.98.0, blockSize=384. The 134 compressed log blocks are
        // followed by seven padded index blocks and a final root index.
        var stack = await ReadAsync(RepositoryTestsSetUp.GetBasePath("reftable-index"));
        Assert.That(stack.References["refs/heads/group/item-380"].Hash,
            Is.EqualTo(stack.References["refs/heads/main"].Hash));
        Assert.That(stack.ReadReflog("HEAD"), Has.Length.EqualTo(8));
        Assert.That(stack.ReadReflog("refs/stash"), Has.Length.EqualTo(2));
    }

    [Test]
    public async Task CheckVersionTwoHashIdentifier()
    {
        // Git 2.98.0 writes v2 for SHA-256. This unborn HEAD contains no
        // object IDs, so only the hash identifiers and footer CRC differ
        // in the SHA-1 fixture, verified with git refs verify.
        var path = RepositoryTestsSetUp.GetBasePath("reftable-v2");
        var stack = await ReadAsync(Path.Combine(path, "sha1"));
        Assert.That(stack.References["HEAD"].Target, Is.EqualTo("refs/heads/custom"));
        var error = Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ReadAsync(Path.Combine(path, "sha256")));
        Assert.That(error!.Message, Does.Contain(nameof(ObjectFormat.Sha1)));
    }

    /// <summary>Check every header type against the format of its enclosing repository.</summary>
    [TestCase(ObjectFormat.Sha1, 1, "sha1", true)]
    [TestCase(ObjectFormat.Sha1, 2, "sha1", true)]
    [TestCase(ObjectFormat.Sha1, 2, "s256", false)]
    [TestCase(ObjectFormat.Sha256, 1, "sha1", false)]
    [TestCase(ObjectFormat.Sha256, 2, "sha1", false)]
    [TestCase(ObjectFormat.Sha256, 2, "s256", true)]
    [TestCase(ObjectFormat.Sha256, 2, "none", false)]
    public async Task CheckTableFormat(ObjectFormat format, int version, string id, bool valid)
    {
        var table = new ReftableFile(format) { Version = version, Identifier = id };
        table.AddBlock('r', ReftableFile.Symbolic("HEAD", "refs/heads/main"));
        var path = ReftableFile.CreateRepository(table);
        if (valid)
        {
            using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
            Assert.That(repository.ObjectFormat, Is.EqualTo(format));
            Assert.That(await repository.GetCurrentHeadReferenceAsync(), Is.Null);
        }
        else
        {
            Assert.ThrowsAsync<InvalidDataException>(async () =>
            {
                using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
            });
        }
    }

    /// <summary>Validate the older table even when the latest one overrides its reference.</summary>
    [TestCase(ObjectFormat.Sha1, ObjectFormat.Sha256)]
    [TestCase(ObjectFormat.Sha256, ObjectFormat.Sha1)]
    public void MixedStack(ObjectFormat format, ObjectFormat other)
    {
        var initial = new ReftableFile(format);
        var old = new ReftableFile(other);
        var current = new ReftableFile(format);
        old.AddBlock('r', old.Reference("refs/heads/main", 1));
        current.AddBlock('r', current.Reference("refs/heads/main", 2));
        var path = ReftableFile.CreateRepository(initial, old, current);
        Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
        });
    }

    [TestCase(0)]   // Magic
    [TestCase(4)]   // Version
    [TestCase(27)]  // Length
    [TestCase(28)]  // First record cannot reuse a previous key
    [TestCase(1981)] // First zlib header
    [TestCase(2091)] // First zlib checksum
    [TestCase(4662)] // Log index length
    [TestCase(-1)]  // Footer checksum
    public void RejectCorruptBlocks(int offset)
    {
        var path = RepositoryTestsSetUp.GetBasePath(Guid.NewGuid().ToString("N"));
        var table = Directory.CreateDirectory(Path.Combine(path, "reftable"));
        var source = Path.Combine(GitPath, "reftable");
        var name = File.ReadAllLines(Path.Combine(source, "tables.list"))[0];
        var data = File.ReadAllBytes(Path.Combine(source, name));
        data[offset < 0 ? data.Length + offset : offset] ^= 0xff;
        File.WriteAllBytes(Path.Combine(table.FullName, name), data);
        File.WriteAllText(Path.Combine(table.FullName, "tables.list"), name + "\n");
        Assert.ThrowsAsync<InvalidDataException>(async () => await ReadAsync(path));
    }

    [TestCase("../escape.ref")]
    [TestCase("missing.ref")]
    public void RejectInvalidTableList(string name)
    {
        var path = RepositoryTestsSetUp.GetBasePath(Guid.NewGuid().ToString("N"));
        var table = Directory.CreateDirectory(Path.Combine(path, "reftable"));
        File.WriteAllText(Path.Combine(table.FullName, "tables.list"), name + "\n");
        Assert.ThrowsAsync<InvalidDataException>(async () => await ReadAsync(path));
    }

    [Test]
    public void RejectTruncatedFile()
    {
        using var stream = new MemoryStream(new byte[17]);
        Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ReftableReader.ReadAsync(stream, new BufferPool(), new ReftableStack(ObjectFormat.Sha1), default));
    }

    [Test]
    public void CancelBeforeLoading() =>
        Assert.CatchAsync<OperationCanceledException>(async () =>
            await ReadAsync(GitPath, new CancellationToken(true)));
}
