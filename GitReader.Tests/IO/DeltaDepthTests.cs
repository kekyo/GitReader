////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Internal;
using GitReader.Primitive;
using NUnit.Framework;
using System;
using System.IO;
using System.Threading.Tasks;

namespace GitReader.IO;

public sealed class DeltaDepthTests
{
    /// <summary>Concurrent tag walks evict earlier entries while another reader holds a clone.</summary>
    [Test]
    public async Task ReaderSurvivesEviction()
    {
        for (var pass = 0; pass < 2; pass++)
        {
            using var repository = await Repository.Factory.OpenPrimitiveAsync(
                RepositoryTestsSetUp.GetBasePath("nested-tags"));
            var reference = await repository.GetTagReferenceAsync("commit-100");
            var objects = RepositoryAccessor.GetObjectAccessor(repository);
            using var held = (await objects.OpenAsync(reference.ObjectOrCommitHash, false, default))!.Value;
            Assert.That(held.Stream.ReadByte(), Is.EqualTo((int)'o'));
            using (var other = (await objects.OpenAsync(reference.ObjectOrCommitHash, false, default))!.Value)
            {
                Assert.That(other.Stream.ReadByte(), Is.EqualTo((int)'o'));
            }
            var tree = await repository.GetTagReferenceAsync("tree-100");
            var blob = await repository.GetTagReferenceAsync("blob-100");
            var results = await Task.WhenAll(repository.GetTagAsync(tree), repository.GetTagAsync(blob));
            Assert.That(results[0].Type, Is.EqualTo(ObjectTypes.Tree));
            Assert.That(results[1].Type, Is.EqualTo(ObjectTypes.Blob));
            using var reader = new StreamReader(held.Stream);
            var rest = await reader.ReadToEndAsync();
            Assert.That(rest, Does.StartWith("bject ").And.EndWith("\n\ncommit-100\n"));
        }
    }

    /// <summary>Concurrent queries must retain the format of each open repository.</summary>
    [Test]
    public async Task ConcurrentFormats()
    {
        using var sha1 = await Repository.Factory.OpenStructureAsync(
            TestUtilities.GetDeltaRepositoryPath(ObjectFormat.Sha1, "files"));
        using var sha256 = await Repository.Factory.OpenStructureAsync(
            TestUtilities.GetDeltaRepositoryPath(ObjectFormat.Sha256, "reftable"));
        var a = sha1.Tags["ref10"].ObjectHash;
        var b = sha256.Tags["ref10"].ObjectHash;
        Assert.That(a.Format, Is.EqualTo(ObjectFormat.Sha1));
        Assert.That(b.Format, Is.EqualTo(ObjectFormat.Sha256));
        Assert.ThrowsAsync<ArgumentException>(async () => await sha1.OpenRawObjectStreamAsync(b));
        Assert.ThrowsAsync<ArgumentException>(async () => await sha256.OpenRawObjectStreamAsync(a));
        var results = await Task.WhenAll(sha1.OpenRawObjectStreamAsync(a), sha256.OpenRawObjectStreamAsync(b));
        foreach (var result in results)
        {
            using var reader = new StreamReader(result.Stream);
            Assert.That(await reader.ReadToEndAsync(), Is.EqualTo("ref:10"));
        }
    }

    // Two packs verified with git verify-pack -v. Each delta copies the four
    // prefix bytes from its immediate predecessor and replaces both digits.
    /// <summary>Read a tagged blob by offset or by object ID through a chain of deltas.</summary>
    [Test]
    public async Task ReadBlob(
        [Values(ObjectFormat.Sha1, ObjectFormat.Sha256)] ObjectFormat format,
        [Values("files", "reftable")] string storage,
        [Values("ofs", "ref")] string prefix, [Values("00", "01", "10", "50")] string depth)
    {
        using var repository = await Repository.Factory.OpenPrimitiveAsync(
            TestUtilities.GetDeltaRepositoryPath(format, storage));
        Assert.That(repository.ObjectFormat, Is.EqualTo(format));
        var reference = await repository.GetTagReferenceAsync(prefix + depth);
        var tag = await repository.GetTagAsync(reference);
        Assert.That(tag.Type, Is.EqualTo(ObjectTypes.Blob));
        Assert.That(tag.Hash.Format, Is.EqualTo(format));
        Assert.That(tag.Hash, Is.EqualTo(reference.ObjectOrCommitHash));
        using var stream = await repository.OpenBlobAsync(tag.Hash);
        using var reader = new StreamReader(stream);
        Assert.That(await reader.ReadToEndAsync(), Is.EqualTo($"{prefix}:{depth}"));
    }
}
