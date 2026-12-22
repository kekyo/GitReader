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
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace GitReader;

/// <summary>Checks Git-generated tags and shared and private worktree data.</summary>
public sealed class ReftableWorktreeTests
{
    // Git 2.54.0, two commits, worktree add (branch, detached and orphan),
    // worktree lock topic, one extra checkout removed without pruning.
    // Expected OIDs from git rev-parse <ref>^{} and git cat-file -t.
    private const string Main = "a880a9df99997735cd005baabe3551cd1b4c67da";
    private const string Topic = "943f2bc67bb3ede84924a5825a993ad7d82017f3";
    private const string Tree = "1be02dff79ee4274d58a678c6459d511db373ee9";
    private const string Blob = "5c4c47189d6e727308b88d1cf38d817e9490c314";
    private static string Root => Path.GetFullPath(RepositoryTestsSetUp.GetBasePath("reftable-multi"));

    /// <summary>Restores the absolute back-links after extracting the worktrees.</summary>
    [OneTimeSetUp]
    public void SetWorktreePaths()
    {
        foreach (var name in new[] { "topic", "detached", "unborn", "gone" })
        {
            File.WriteAllText(Path.Combine(Root, "main", ".git", "worktrees", name, "gitdir"),
                Path.Combine(Root, name, ".git") + "\n");
        }
    }

    /// <summary>Checks the outer annotation and the final target through every tag lookup.</summary>
    /// <param name="name">Tag reference name.</param>
    /// <param name="type">Expected final object type.</param>
    /// <param name="target">Expected final object ID.</param>
    /// <param name="tagId">Outer tag object ID, if annotated.</param>
    /// <param name="message">Outer annotation, if present.</param>
    /// <returns>The asynchronous test.</returns>
    [TestCase("light", ObjectTypes.Commit, Main, null, null)]
    [TestCase("light-tree", ObjectTypes.Tree, Tree, null, null)]
    [TestCase("light-blob", ObjectTypes.Blob, Blob, null, null)]
    [TestCase("release", ObjectTypes.Commit, Main, "b74eb0aab4cd355ac86de237ca1af5cc72632b98", "replaced")]
    [TestCase("nested", ObjectTypes.Commit, Main, "04c3a9c554ebca9c5fb41c5bd9e9875c4aa3d637", "outer")]
    [TestCase("tree", ObjectTypes.Tree, Tree, "48ac384003282d1d18dd40fc9efe07e01befa605", "tree")]
    [TestCase("blob", ObjectTypes.Blob, Blob, "35169261e5383e4bf990a9022b7089672dcfc95c", "blob")]
    public async Task ResolveTag(string name, ObjectTypes type, string target, string? tagId, string? message)
    {
        var path = Path.Combine(Root, "main");
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        var direct = await primitive.GetTagReferenceAsync(name);
        var listed = (await primitive.GetTagReferencesAsync()).Single(t => t.Name == name);
        foreach (var reference in new[] { direct, listed })
        {
            Assert.That(reference.ObjectOrCommitHash.ToString(), Is.EqualTo(tagId ?? target));
            var tag = await primitive.GetTagAsync(reference);
            Assert.That(tag.Name, Is.EqualTo(name));
            Assert.That(tag.Type, Is.EqualTo(type));
            Assert.That(tag.Hash.ToString(), Is.EqualTo(target));
            Assert.That(tag.Message?.TrimEnd(), Is.EqualTo(message));
            Assert.That(tag.Tagger?.Name, Is.EqualTo(tagId == null ? null : "Git Reader"));
        }

        using var structured = await Repository.Factory.OpenStructureAsync(path);
        var result = structured.Tags[name];
        Assert.That(result.TagHash?.ToString(), Is.EqualTo(tagId));
        Assert.That(result.Type, Is.EqualTo(type));
        Assert.That(result.ObjectHash.ToString(), Is.EqualTo(target));
        Assert.That(result.HasAnnotation, Is.EqualTo(tagId != null));
        if (tagId != null)
        {
            Assert.That((await result.GetAnnotationAsync()).Message?.TrimEnd(), Is.EqualTo(message));
        }
    }

    /// <summary>Checks that all and only tags resolving to the commit are included.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    public async Task RelatedTags()
    {
        var expected = new[] { "light", "nested", "release" };
        var path = Path.Combine(Root, "main");
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        var hash = new Hash(Main);
        Assert.That((await primitive.GetRelatedTagReferencesAsync(hash)).Select(t => t.Name), Is.EquivalentTo(expected));
        Assert.That((await primitive.GetRelatedTagsAsync(hash)).Select(t => t.Name), Is.EquivalentTo(expected));
        using var structured = await Repository.Factory.OpenStructureAsync(path);
        var commit = await structured.GetCommitAsync(hash);
        Assert.That(commit!.Tags.Select(t => t.Name), Is.EquivalentTo(expected));
    }

    /// <summary>Checks status, private refs, HEAD logs and shared data from each checkout.</summary>
    /// <param name="name">The checkout directory.</param>
    /// <param name="id">Expected HEAD, or null before the first commit.</param>
    /// <param name="logCount">Number of private HEAD entries.</param>
    /// <returns>The asynchronous test.</returns>
    [TestCase("main", Main, 3)]
    [TestCase("topic", Topic, 2)]
    [TestCase("detached", Topic, 1)]
    [TestCase("unborn", null, 0)]
    public async Task WorktreeViews(string name, string? id, int logCount)
    {
        var path = Path.Combine(Root, name);
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        var head = await primitive.GetCurrentHeadReferenceAsync();
        Assert.That(head?.Target.ToString(), Is.EqualTo(id));
        var status = await primitive.GetWorkingDirectoryStatusAsync();
        Assert.That(status.StagedFiles.Select(f => f.Path), Is.EqualTo(new[] { name + ".txt" }));
        Assert.That(status.UnstagedFiles, Is.Empty);
        foreach (var prefix in new[] { "refs/bisect/", "refs/worktree/", "refs/rewritten/" })
        {
            var local = await primitive.references.ReadAsync(primitive.WorktreeGitPath, prefix + "test", default);
            Assert.That(local?.Hash.ToString(), Is.EqualTo(name == "main" ? Main : name == "topic" ? Topic : null));
            var common = await primitive.references.ReadAsync(primitive.GitPath, prefix + "test", default);
            Assert.That(common?.Hash.ToString(), Is.EqualTo(Main));
        }

        using var structured = await Repository.Factory.OpenStructureAsync(path);
        Assert.That(structured.Head?.Head.ToString(), Is.EqualTo(id));
        var logs = await structured.GetHeadReflogsAsync();
        Assert.That(logs, Has.Length.EqualTo(logCount));
        if (head is { } current)
        {
            Assert.That(logs[0].Commit, Is.EqualTo(current.Target));
            var entries = await primitive.GetRelatedReflogsAsync(current);
            Assert.That(entries.Select(e => e.Message), Is.EqualTo(logs.Reverse().Select(e => e.Message)));
        }
        Assert.That(structured.Branches["main"].Head.ToString(), Is.EqualTo(Main));
        Assert.That(structured.Branches["topic"].Head.ToString(), Is.EqualTo(Topic));
        Assert.That(structured.Tags["release"].ObjectHash.ToString(), Is.EqualTo(Main));
        Assert.That(structured.Stashes.Single().Message, Is.EqualTo("On main: shared"));

        var trees = await structured.GetWorktreesAsync();
        Assert.That(trees.Select(t => $"{t.Name} {t.Status} {t.Branch} {t.Head}"), Is.EquivalentTo(new[]
        {
            $"(main) Normal main {Main}", $"topic Locked topic {Topic}",
            $"detached Detached  {Topic}", "unborn Normal future ", $"gone Prunable  {Main}"
        }));
        foreach (var tree in await primitive.GetWorktreesAsync())
        {
            var match = trees.Single(t => t.Name == tree.Name);
            Assert.That(tree.Status, Is.EqualTo(match.Status));
            Assert.That(await tree.GetHeadAsync(), Is.EqualTo(match.Head));
            Assert.That(await tree.GetBranchAsync(), Is.EqualTo(match.Branch));
        }
    }
}
