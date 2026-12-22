////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Primitive;
using NUnit.Framework;
using System.IO;
using System.Threading.Tasks;

namespace GitReader.IO;

public sealed class DeltaDepthTests
{
    // Two packs verified with git verify-pack -v. Each delta copies the four
    // prefix bytes from its immediate predecessor and replaces both digits.
    /// <summary>Read a tagged blob by offset or by object ID through a chain of deltas.</summary>
    [Test]
    public async Task ReadBlob(
        [Values("ofs", "ref")] string prefix, [Values("00", "01", "10", "50")] string depth)
    {
        using var repository = await Repository.Factory.OpenPrimitiveAsync(
            RepositoryTestsSetUp.GetBasePath("delta-depth"));
        var reference = await repository.GetTagReferenceAsync(prefix + depth);
        var tag = await repository.GetTagAsync(reference);
        Assert.That(tag.Type, Is.EqualTo(ObjectTypes.Blob));
        Assert.That(tag.Hash, Is.EqualTo(reference.ObjectOrCommitHash));
        using var stream = await repository.OpenBlobAsync(tag.Hash);
        using var reader = new StreamReader(stream);
        Assert.That(await reader.ReadToEndAsync(), Is.EqualTo($"{prefix}:{depth}"));
    }
}
