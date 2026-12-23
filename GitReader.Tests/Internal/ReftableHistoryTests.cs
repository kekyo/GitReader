////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Primitive;
using GitReader.Structures;
using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using static GitReader.Internal.ReftableFile;

namespace GitReader.Internal;

/// <summary>Verifies how successive tables affect public reference and history results.</summary>
[TestFixture(ObjectFormat.Sha1)]
[TestFixture(ObjectFormat.Sha256)]
public sealed class ReftableHistoryTests(ObjectFormat format)
{
    /// <summary>A deletion must survive log-only and empty tables in a long stack.</summary>
    [Test]
    public async Task ManyLogTables()
    {
        var first = new ReftableFile(format);
        first.AddBlock('r', Symbolic("HEAD", "refs/heads/main"),
            first.Reference("refs/heads/main", 2), first.Reference("refs/heads/old", 1));
        var removed = new ReftableFile(format) { Min = 2, Max = 2 };
        removed.AddBlock('r', [.. Key(System.Text.Encoding.ASCII.GetBytes("refs/heads/old"), 0), 0]);
        var tables = Enumerable.Range(0, 128).Select(i =>
        {
            var min = (ulong)(3 + i * 16);
            var file = new ReftableFile(format) { Min = min, Max = min + 15 };
            file.AddBlock('g', Enumerable.Range(0, 16).Reverse().Select(j =>
                file.Log("HEAD", min + (ulong)j, 1, 2, $"message {i * 16 + j}")).ToArray());
            return file;
        });
        var path = CreateRepository(new[] { first, removed }.Concat(tables).
            Concat(new[] { new ReftableFile(format) { Min = 2051, Max = 2051 } }).ToArray());
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        Assert.That(await primitive.GetBranchAllHeadReferenceAsync("old"), Is.Empty);
        var head = (await primitive.GetCurrentHeadReferenceAsync())!.Value;
        var messages = Enumerable.Range(0, 2048).Select(i => $"message {i}").ToArray();
        Assert.That((await primitive.GetRelatedReflogsAsync(head)).Select(l => l.Message), Is.EqualTo(messages));
        using var structured = await Repository.Factory.OpenStructureAsync(path);
        Assert.That(structured.Branches.Keys, Is.EquivalentTo(new[] { "main" }));
        Assert.That((await structured.GetHeadReflogsAsync()).Select(l => l.Message),
            Is.EqualTo(Enumerable.Reverse(messages)));
    }

    /// <summary>Checks deletion, log replacement and ordering across several snapshots.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    public async Task MergeRewrittenHistory()
    {
        var first = new ReftableFile(format) { Max = 4, BlockSize = 1024 };
        first.AddBlock('r', Symbolic("HEAD", "refs/heads/main"), first.Reference("refs/heads/main", 1),
            first.Reference("refs/heads/old", 2), first.Reference("refs/stash", 4));
        first.Sections[3] = first.AddBlock('g',
            first.Log("HEAD", 4, 3, 4, "obsolete"), first.Log("HEAD", 3, 2, 3, "deleted"),
            first.Log("HEAD", 2, 1, 2, "日本語 😀"), first.Log("HEAD", 1, 0, 1, ""),
            first.Log("refs/stash", 4, 3, 4, "latest"), first.Log("refs/stash", 3, 1, 3, "middle"),
            first.Log("refs/stash", 1, 0, 1, "oldest"));
        var next = new ReftableFile(format) { Min = 5, Max = 5 };
        next.AddBlock('r', next.Reference("refs/heads/main", 4),
            [.. Key(System.Text.Encoding.UTF8.GetBytes("refs/heads/old"), 0), 0]);
        var longMessage = new string('日', 5000) + "😀";
        next.Sections[3] = next.AddBlock('g',
            next.Log("HEAD", 4, 2, 4, longMessage, 1699999900, -210),
            Key(LogKey("HEAD", 3), 0), next.Log("refs/stash", 4, 1, 4, "rewritten"),
            Key(LogKey("refs/stash", 3), 0));
        var path = CreateRepository(first, next, new ReftableFile(format) { Min = 6, Max = 6 });
        var ignored = new ReftableFile(format) { Min = 7, Max = 7 };
        ignored.AddBlock('r', ignored.Reference("refs/heads/main", 9), ignored.Reference("refs/heads/old", 9));
        File.WriteAllBytes(Path.Combine(path, ".git", "reftable", "unlisted.ref"), ignored.Build());

        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        var head = (await primitive.GetCurrentHeadReferenceAsync())!.Value;
        Assert.That(head.Target, Is.EqualTo(new Hash(first.Oid(4))));
        Assert.That(await primitive.GetBranchAllHeadReferenceAsync("old"), Is.Empty);
        var logs = await primitive.GetRelatedReflogsAsync(head);
        Assert.That(logs.Select(l => l.Message), Is.EqualTo(new[] { "", "日本語 😀", longMessage }));
        Assert.That(logs.Select(l => l.Old), Is.EqualTo(new[] { Hash.Zero(format), new Hash(first.Oid(1)), new Hash(first.Oid(2)) }));
        Assert.That(logs.Select(l => l.Current), Is.EqualTo(new[] { new Hash(first.Oid(1)), new Hash(first.Oid(2)), head.Target }));
        Assert.That(logs[2].Committer.RawFormat, Is.EqualTo("Git Reader <reader@example.com> 1699999900 -0330"));
        var stashes = await primitive.GetStashesAsync();
        Assert.That(stashes.Select(s => s.Message), Is.EqualTo(new[] { "oldest", "rewritten" }));
        Assert.That(stashes[1].Old, Is.EqualTo(new Hash(first.Oid(1))));
        Assert.That(stashes[1].Current, Is.EqualTo(new Hash(first.Oid(4))));
        using var structured = await Repository.Factory.OpenStructureAsync(path);
        Assert.That((await structured.GetHeadReflogsAsync()).Select(l => l.Message),
            Is.EqualTo(new[] { longMessage, "日本語 😀", "" }));
        Assert.That(structured.Stashes.Select(s => s.Message), Is.EqualTo(new[] { "rewritten", "oldest" }));
    }

    /// <summary>Checks both offset encodings, preferring minutes for ambiguous values.</summary>
    /// <param name="encoded">The signed field stored in the log.</param>
    /// <param name="expected">The expected number of minutes east of UTC.</param>
    /// <returns>The asynchronous test.</returns>
    [TestCase(900, 540)]
    [TestCase(-930, -570)]
    [TestCase(1245, 765)]
    [TestCase(530, 530)]
    [TestCase(-330, -330)]
    [TestCase(345, 345)]
    [TestCase(-45, -45)]
    [TestCase(840, 840)]
    public async Task ReadTimeZone(int encoded, int expected)
    {
        var file = new ReftableFile(format);
        file.AddBlock('g', file.Log("HEAD", 1, 0, 1, "message", offset: encoded));
        using var repository = await Repository.Factory.OpenStructureAsync(CreateRepository(file));
        var entry = (await repository.GetHeadReflogsAsync()).Single();
        Assert.That(entry.Committer.Date.Offset, Is.EqualTo(TimeSpan.FromMinutes(expected)));
        Assert.That(entry.Committer.Date.ToUnixTimeSeconds(), Is.EqualTo(1700000000L));
    }

    /// <summary>Distinguishes a missing target from a self-reference or a longer cycle.</summary>
    /// <param name="target">The last symbolic target.</param>
    /// <returns>The asynchronous test.</returns>
    [TestCase("refs/heads/missing")]
    [TestCase("refs/heads/end")]
    [TestCase("refs/heads/start")]
    public async Task ResolveSymbolicChain(string target)
    {
        var file = new ReftableFile(format);
        file.AddBlock('r', Symbolic("HEAD", "refs/heads/start"), Symbolic("refs/heads/end", target),
            Symbolic("refs/heads/middle", "refs/heads/end"), Symbolic("refs/heads/start", "refs/heads/middle"));
        var path = CreateRepository(file);
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        if (target == "refs/heads/missing")
        {
            Assert.That(await primitive.GetCurrentHeadReferenceAsync(), Is.Null);
            Assert.That(await primitive.GetBranchAllHeadReferenceAsync("start"), Is.Empty);
            using var structured = await Repository.Factory.OpenStructureAsync(path);
            Assert.That(structured.Branches.Count, Is.Zero);
        }
        else
        {
            Assert.ThrowsAsync<InvalidDataException>(async () => await primitive.GetCurrentHeadReferenceAsync());
            Assert.ThrowsAsync<InvalidDataException>(async () =>
            {
                using var structured = await Repository.Factory.OpenStructureAsync(path);
            });
        }
    }
}
