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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader;

/// <summary>Checks tag identity and resolution independently of the reference backend.</summary>
[TestFixture(ObjectFormat.Sha1)]
[TestFixture(ObjectFormat.Sha256)]
public sealed class TagResolutionTests(ObjectFormat format)
{
    private string path = null!;
    private Task Git(string args) => TestUtilities.RunGitCommandAsync(path,
        "-c user.name=Reader -c user.email=test@example.org -c tag.gpgSign=false " + args);

    /// <summary>Creates private, loose objects so a test can remove exactly one.</summary>
    [SetUp]
    public async Task Create()
    {
        path = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        await TestUtilities.InitializeAsync(path, format);
        await Git("commit --allow-empty -m initial");
    }

    /// <summary>Removes the test repository.</summary>
    [TearDown]
    public void Remove()
    {
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(path, true);
    }

    private async Task<string> RemoveObjectAsync(string reference)
    {
        var oid = (await TestUtilities.RunGitCommandWithOutputAsync(path, "rev-parse " + reference)).Trim();
        var file = Path.Combine(path, ".git", "objects", oid.Substring(0, 2), oid.Substring(2));
        File.SetAttributes(file, FileAttributes.Normal);
        File.Delete(file);
        return oid;
    }

    /// <summary>Loading an annotation must not change a tag's collection membership.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task StableIdentity(bool annotated)
    {
        await Git(annotated ? "tag -a -m message v1" : "tag v1");
        await Git("update-ref refs/tags/alias refs/tags/v1");
        using var first = await Repository.Factory.OpenStructureAsync(path);
        using var second = await Repository.Factory.OpenStructureAsync(path);
        using var third = await Repository.Factory.OpenStructureAsync(path);
        var a = first.Tags["v1"];
        var b = second.Tags["v1"];
        var c = third.Tags["v1"];
        var set = new HashSet<Tag> { a };
        var map = new Dictionary<Tag, string> { [a] = "v1" };
        var original = a.GetHashCode();
        Assert.That(a.Equals(a), Is.True);
        Assert.That(set.Contains(a), Is.True);
        if (annotated)
            await a.GetAnnotationAsync();
        Assert.That(a.GetHashCode(), Is.EqualTo(original));
        Assert.That(a.Equals(b) && b.Equals(a), Is.True);
        Assert.That(b.Equals(c) && a.Equals(c), Is.True);
        Assert.That(set.Contains(c), Is.True);
        Assert.That(map[b], Is.EqualTo("v1"));
        Assert.That(set.Contains(first.Tags["alias"]), Is.False);
    }

    /// <summary>Symbolic tags keep their own names. Skip aliases with no target.</summary>
    [Test]
    public async Task SymbolicTagNames()
    {
        await Git("tag direct");
        await Git("symbolic-ref refs/tags/alias refs/tags/direct");
        await Git("symbolic-ref refs/tags/broken refs/tags/absent");
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        var references = await primitive.GetTagReferencesAsync();
        Assert.That(references.Select(r => r.Name), Is.EquivalentTo(new[] { "direct", "alias" }));
        Assert.That(references[0].ObjectOrCommitHash, Is.EqualTo(references[1].ObjectOrCommitHash));
        using var structured = await Repository.Factory.OpenStructureAsync(path);
        Assert.That(structured.Tags.Keys, Is.EquivalentTo(new[] { "direct", "alias" }));
    }

    /// <summary>A ref still exists when its object is missing, but its type cannot be guessed.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task MissingOuter(bool packed)
    {
        await Git("tag -a -m tree v1 HEAD^{tree}");
        if (packed)
            await Git("pack-refs --all");
        var missing = await RemoveObjectAsync("refs/tags/v1");
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        foreach (var reference in new[] { await primitive.GetTagReferenceAsync("v1"),
            (await primitive.GetTagReferencesAsync()).Single() })
        {
            Assert.That(reference.ObjectOrCommitHash.ToString(), Is.EqualTo(missing));
            var error = Assert.ThrowsAsync<InvalidDataException>(async () => await primitive.GetTagAsync(reference));
            Assert.That(error!.Message, Does.Contain(missing));
        }
    }

    /// <summary>Follow each nested tag instead of treating a missing tag as a commit.</summary>
    [Test]
    public async Task MissingIntermediate()
    {
        await Git("tag -a -m inner inner");
        await Git("tag -a -m outer outer inner");
        var missing = await RemoveObjectAsync("refs/tags/inner");
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        var reference = await primitive.GetTagReferenceAsync("outer");
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await primitive.GetTagAsync(reference));
        Assert.That(error!.Message, Does.Contain(missing));
    }

    /// <summary>The tag header is usable even if its target is no longer local.</summary>
    [Test]
    public async Task MissingCommit()
    {
        await Git("tag -a -m message v1");
        var missing = await RemoveObjectAsync("HEAD");
        using var repository = await Repository.Factory.OpenStructureAsync(path);
        var tag = repository.Tags["v1"];
        Assert.That(tag.ObjectHash.ToString(), Is.EqualTo(missing));
        Assert.That((await tag.GetAnnotationAsync()).Message, Is.EqualTo("message\n"));
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await tag.GetCommitAsync());
        Assert.That(error!.Message, Does.Contain(missing));
    }

    /// <summary>An unavailable tag object should produce an error identifying the missing ID.</summary>
    [Test]
    public async Task MissingAnnotation()
    {
        using var repository = await Repository.Factory.OpenStructureAsync(path);
        var missing = Hash.Parse(new string('1', format == ObjectFormat.Sha1 ? 40 : 64));
        var tag = new Tag(new WeakReference(repository), missing, ObjectTypes.Commit,
            repository.Head!.Head, "gone");
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await tag.GetAnnotationAsync());
        Assert.That(error!.Message, Does.Contain(missing.ToString()));
    }

    /// <summary>Reading a target must not fetch an annotation or cache a canceled request.</summary>
    [Test]
    public async Task LazyAnnotation()
    {
        var body = "日本語 👋\n\n" + new string('x', 32768) +
            "\n-----BEGIN PGP SIGNATURE-----\nfixture\n-----END PGP SIGNATURE-----\n";
        File.WriteAllText(Path.Combine(path, "message"), body, new UTF8Encoding(false));
        await Git("tag -a --cleanup=verbatim -F message v1");
        using var repository = await Repository.Factory.OpenStructureAsync(path);
        var tag = repository.Tags["v1"];
        Assert.That(tag.HasAnnotation, Is.True);
        Assert.That(tag.Type, Is.EqualTo(ObjectTypes.Commit));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.CatchAsync<OperationCanceledException>(async () => await tag.GetAnnotationAsync(cts.Token));
        var results = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => tag.GetAnnotationAsync()));
        Assert.That(results.All(a => ReferenceEquals(results[0], a)), Is.True);
        Assert.That(results[0].Message, Is.EqualTo(body));
        Assert.That(results[0].Tagger!.Value.Name, Is.EqualTo("Reader"));
        repository.Dispose();
        Assert.That(await tag.GetAnnotationAsync(), Is.SameAs(results[0]));
    }

    /// <summary>A failed first read must not prevent retrieving the restored object.</summary>
    [Test]
    public async Task RetryAnnotation()
    {
        await Git("tag -a -m message v1");
        using var repository = await Repository.Factory.OpenStructureAsync(path);
        var tag = repository.Tags["v1"];
        var id = tag.TagHash!.Value.ToString();
        var file = Path.Combine(path, ".git", "objects", id.Substring(0, 2), id.Substring(2));
        var saved = File.ReadAllBytes(file);
        await RemoveObjectAsync("refs/tags/v1");
        Assert.ThrowsAsync<InvalidDataException>(async () => await tag.GetAnnotationAsync());
        File.WriteAllBytes(file, saved);
        Assert.That((await tag.GetAnnotationAsync()).Message, Is.EqualTo("message\n"));
    }

    /// <summary>Unloaded annotations require an open repository.</summary>
    [Test]
    public async Task DisposedBeforeAnnotation()
    {
        await Git("tag -a -m message v1");
        using var repository = await Repository.Factory.OpenStructureAsync(path);
        var tag = repository.Tags["v1"];
        repository.Dispose();
        Assert.ThrowsAsync<InvalidOperationException>(async () => await tag.GetAnnotationAsync());
    }

    /// <summary>The peeled ID and target type remain readable without the outer object.</summary>
    [Test]
    public async Task PeeledTreeWithoutAnnotation()
    {
        await Git("tag -a -m tree v1 HEAD^{tree}");
        await Git("pack-refs --all");
        var missing = await RemoveObjectAsync("refs/tags/v1");
        using var repository = await Repository.Factory.OpenStructureAsync(path);
        var tag = repository.Tags["v1"];
        Assert.That(tag.Type, Is.EqualTo(ObjectTypes.Tree));
        Assert.That(tag.TagHash!.Value.ToString(), Is.EqualTo(missing));
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await tag.GetAnnotationAsync());
        Assert.That(error!.Message, Does.Contain(missing));
    }

    /// <summary>Aliases share the annotation of the outer object, never that of a different tag.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task AliasAnnotations(bool packed)
    {
        await Git("tag -a -m first one");
        await Git("update-ref refs/tags/alias refs/tags/one");
        await Git("-c user.name=Another tag -a -m second two");
        await Git("tag direct");
        if (packed)
            await Git("pack-refs --all");

        using var repository = await Repository.Factory.OpenStructureAsync(path);
        var first = repository.Tags["one"];
        var alias = repository.Tags["alias"];
        var second = repository.Tags["two"];
        Assert.That(repository.Tags.Count, Is.EqualTo(4));
        Assert.That(alias.Name, Is.EqualTo("alias"));
        Assert.That(first.TagHash, Is.EqualTo(alias.TagHash));
        Assert.That(second.TagHash, Is.Not.EqualTo(alias.TagHash));
        Assert.That(repository.Tags["direct"].HasAnnotation, Is.False);
        Assert.That(repository.Tags.Values.All(t => t.ObjectHash.Equals(first.ObjectHash)), Is.True);

        var values = await Task.WhenAll(first.GetAnnotationAsync(), alias.GetAnnotationAsync(), second.GetAnnotationAsync());
        Assert.That(values[0].Message, Is.EqualTo("first\n"));
        Assert.That(values[1], Is.SameAs(values[0]));
        Assert.That(values[2].Message, Is.EqualTo("second\n"));
        Assert.That(values[2].Tagger!.Value.Name, Is.EqualTo("Another"));

        await Git("tag -d alias");
        await Git("tag -a -m replacement alias");
        using var reopened = await Repository.Factory.OpenStructureAsync(path);
        Assert.That((await reopened.Tags["alias"].GetAnnotationAsync()).Message, Is.EqualTo("replacement\n"));
        Assert.That((await alias.GetAnnotationAsync()).Message, Is.EqualTo("first\n"));
    }

    /// <summary>Lookup order and membership match a full scan, including concurrent first queries.</summary>
    [Test]
    public async Task TagsForHistory()
    {
        await Git("tag lone");
        await Git("commit --allow-empty -m middle");
        await Git("commit --allow-empty -m latest");
        await Git("tag beta");
        await Git("tag -a -m alpha alpha");
        await Git("tag -a -m second gamma alpha");
        await Git("tag tree HEAD^{tree}");
        File.WriteAllText(Path.Combine(path, "file"), "data");
        await Git("add file");
        await Git("tag blob :file");
        await Git("pack-refs --all");
        using var repository = await Repository.Factory.OpenStructureAsync(path);
        var head = await repository.Head!.GetHeadCommitAsync();
        var parent = await head.GetPrimaryParentCommitAsync();
        var first = await parent!.GetPrimaryParentCommitAsync();
        var commits = new[] { head, parent!, first! };
        var expected = commits.Select(c => repository.Tags.Values.
            Where(t => t.Type == ObjectTypes.Commit && t.ObjectHash.Equals(c.Hash)).ToArray()).ToArray();
        Assert.That(expected.Select(a => a.Length), Is.EqualTo(new[] { 3, 0, 1 }));
        var results = await Task.WhenAll(Enumerable.Range(0, 30).Select(i =>
            Task.Run(() => commits[i % commits.Length].Tags.ToArray())));
        for (var i = 0; i < results.Length; i++)
            Assert.That(results[i], Is.EqualTo(expected[i % expected.Length]));
    }

    /// <summary>A malformed object pointing back to itself cannot loop indefinitely.</summary>
    [Test]
    public async Task CircularTag()
    {
        await Git("tag -a -m inner inner");
        await Git("tag -a -m outer outer inner");
        var outer = (await TestUtilities.RunGitCommandWithOutputAsync(path, "rev-parse outer")).Trim();
        var inner = await RemoveObjectAsync("inner");
        string FileName(string id) => Path.Combine(path, ".git", "objects", id.Substring(0, 2), id.Substring(2));
        File.Copy(FileName(outer), FileName(inner));
        using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
        var reference = await repository.GetTagReferenceAsync("outer");
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await repository.GetTagAsync(reference));
        Assert.That(error!.Message, Does.Contain("Circular"));
    }

    /// <summary>Readers using an old pack list can still reach new packs and old annotations.</summary>
    [Test]
    public async Task ReplacePacksWhileOpen()
    {
        await Git("tag -a -m old original");
        await Git("repack -ad");
        await Git("pack-refs --all");
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        using var structured = await Repository.Factory.OpenStructureAsync(path);
        var first = await primitive.GetTagReferenceAsync("original");
        Assert.That((await primitive.GetTagAsync(first)).Message, Is.EqualTo("old\n"));
        await Git("commit --allow-empty -m newer");
        await Git("tag -a -m new created");
        using var fresh = await Repository.Factory.OpenPrimitiveAsync(path);
        var created = await fresh.GetTagReferenceAsync("created");
        Assert.That((await primitive.GetTagAsync(created)).Message, Is.EqualTo("new\n"));
        await Git("repack -d");
        Assert.That((await primitive.GetTagAsync(created)).Message, Is.EqualTo("new\n"));
        await Git("repack -adf");
        await Git("gc");
        Assert.That((await primitive.GetTagAsync(first)).Message, Is.EqualTo("old\n"));
        Assert.That((await structured.Tags["original"].GetAnnotationAsync()).Message, Is.EqualTo("old\n"));
        Assert.That((await primitive.GetTagAsync(created)).Message, Is.EqualTo("new\n"));
    }
}

/// <summary>Unpeeled tag chains generated with Git 2.54.0 and verified with rev-parse and cat-file.</summary>
public sealed class NestedTagTests
{
    /// <summary>Preserve the outer annotation and the final target across both APIs.</summary>
    [TestCase(ObjectTypes.Commit, "73773aa8d06532f68a618d3837b888f8b1f7e54b")]
    [TestCase(ObjectTypes.Tree, "98bb0de54b9c32efa77a6e931d21e8567cd5215a")]
    [TestCase(ObjectTypes.Blob, "63499e4ea8e096b831515ceb1d5a7593e4d87ae5")]
    public async Task ResolveNested(ObjectTypes type, string expected)
    {
        var root = RepositoryTestsSetUp.GetBasePath("nested-tags");
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(root);
        using var repository = await Repository.Factory.OpenStructureAsync(root);
        var refs = await primitive.GetTagReferencesAsync();
        foreach (var depth in new[] { 10, 100 })
        {
            var name = $"{type.ToString().ToLowerInvariant()}-{depth}";
            var reference = refs.Single(r => r.Name == name);
            Assert.That(reference.CommitHash, Is.Null);
            var resolved = await primitive.GetTagAsync(reference);
            Assert.That(await primitive.GetTagAsync(await primitive.GetTagReferenceAsync(name)), Is.EqualTo(resolved));
            Assert.That(resolved.Hash.ToString(), Is.EqualTo(expected));
            Assert.That(resolved.Type, Is.EqualTo(type));
            Assert.That(resolved.Name, Is.EqualTo(name));
            Assert.That(resolved.Message, Is.EqualTo(name + "\n"));
            Assert.That(resolved.Tagger!.Value.Name, Is.EqualTo("Reader" + depth));
            var tag = repository.Tags[name];
            Assert.That(tag.Type, Is.EqualTo(type));
            Assert.That(tag.TagHash, Is.EqualTo(reference.ObjectOrCommitHash));
            Assert.That(tag.ObjectHash, Is.EqualTo(resolved.Hash));
            var annotation = await tag.GetAnnotationAsync();
            Assert.That(annotation.Message, Is.EqualTo(resolved.Message));
            Assert.That(annotation.Tagger, Is.EqualTo(resolved.Tagger));
        }
    }
}
