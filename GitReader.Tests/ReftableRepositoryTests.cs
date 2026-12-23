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

namespace GitReader;

public sealed class ReftableRepositoryTests
{
    [Test]
    public async Task ReadReferencesAndLogs()
    {
        using var repository = await Repository.Factory.OpenPrimitiveAsync(
            RepositoryTestsSetUp.GetBasePath("reftable"));
        var head = (await repository.GetCurrentHeadReferenceAsync())!.Value;
        Assert.That(head.Name, Is.EqualTo("main"));
        Assert.That(head.RelativePath, Is.EqualTo("HEAD"));
        Assert.That((await repository.GetBranchHeadReferencesAsync()).Length, Is.EqualTo(40));
        Assert.That(await repository.GetBranchAllHeadReferenceAsync("main"), Has.Length.EqualTo(2));
        Assert.That((await repository.GetBranchHeadReferenceAsync("origin/HEAD")).Target, Is.EqualTo(head.Target));
        Assert.That(await repository.GetBranchAllHeadReferenceAsync("obsolete"), Is.Empty);
        var tags = await repository.GetTagReferencesAsync();
        Assert.That(tags.Single(t => t.Name == "v2").CommitHash, Is.EqualTo(head.Target));
        var tag = await repository.GetTagAsync(await repository.GetTagReferenceAsync("v2"));
        Assert.That(tag.Tagger!.Value.Name, Is.EqualTo("Git Reader"));

        var logs = await repository.GetRelatedReflogsAsync(head);
        Assert.That(logs.Length, Is.EqualTo(8));
        Assert.That(logs[0].Message, Is.EqualTo("commit (initial): initial"));
        Assert.That(logs[0].Old, Is.EqualTo(Hash.Zero(ObjectFormat.Sha1)));
        Assert.That(logs[0].Committer.MailAddress, Is.EqualTo("reader@example.com"));
        Assert.That(logs[0].Committer.Date.Offset, Is.EqualTo(TimeSpan.FromHours(9)));
        Assert.That(logs[7].Current, Is.EqualTo(head.Target));
        var stashes = await repository.GetStashesAsync();
        Assert.That(stashes.Select(s => s.Message), Is.EqualTo(new[] { "On main: stash-1", "On main: stash-3" }));
    }

    [Test]
    public async Task ReadCommitAndContents()
    {
        using var repository = await Repository.Factory.OpenStructureAsync(
            RepositoryTestsSetUp.GetBasePath("reftable"));
        Assert.That(repository.Head!.Name, Is.EqualTo("main"));
        Assert.That(repository.BranchesAll["main"], Has.Length.EqualTo(2));
        Assert.That(repository.Tags["v2"].ObjectHash, Is.EqualTo(repository.Head.Head));
        Assert.That(repository.Stashes[0].Message, Is.EqualTo("On main: stash-3"));
        var logs = await repository.GetHeadReflogsAsync();
        Assert.That(logs[0].Message, Is.EqualTo("reset: moving to HEAD"));
        Assert.That(logs[7].Message, Is.EqualTo("commit (initial): initial"));
        var commit = await repository.Head.GetHeadCommitAsync();
        var root = await commit.GetTreeRootAsync();
        var file = root.Children.OfType<TreeBlobEntry>().Single(blob => blob.Name == "topic.txt");
        using var stream = await file.OpenBlobAsync();
        using var reader = new StreamReader(stream);
        Assert.That(await reader.ReadToEndAsync(), Is.EqualTo("topic\n"));
    }

    [Test]
    public async Task ExcludeReflogExistenceMarkers()
    {
        // Git 2.98.0, reflog expire --expire=all --all, followed by branch current.
        var path = Path.Combine(RepositoryTestsSetUp.GetBasePath("reftable-worktrees"), "expired");
        using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
        var head = (await repository.GetCurrentHeadReferenceAsync())!.Value;
        Assert.That(await repository.GetRelatedReflogsAsync(head), Is.Empty);
        var branch = await repository.GetBranchHeadReferenceAsync("current");
        var entry = (await repository.GetRelatedReflogsAsync(branch)).Single();
        Assert.That(entry.Committer.Date.Offset, Is.EqualTo(TimeSpan.FromMinutes(330)));
    }

    [Test]
    public async Task UnbornHead()
    {
        var path = Path.Combine(RepositoryTestsSetUp.GetBasePath("reftable-worktrees"), "empty");
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        Assert.That(await primitive.GetCurrentHeadReferenceAsync(), Is.Null);
        using var repository = await Repository.Factory.OpenStructureAsync(path);
        Assert.That(repository.Head, Is.Null);
        Assert.That(repository.Branches.Count, Is.Zero);
    }

    [Test]
    public void DetectSymbolicReferenceCycle()
    {
        var path = Path.Combine(RepositoryTestsSetUp.GetBasePath("reftable-worktrees"), "cycle");
        Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var repository = await Repository.Factory.OpenStructureAsync(path);
        });
    }

    [Test]
    public async Task DetachedWorktree()
    {
        var root = Path.GetFullPath(RepositoryTestsSetUp.GetBasePath("reftable-worktrees"));
        var path = Path.Combine(root, "linked");
        // Git normally writes the absolute path to the checkout in gitdir.
        File.WriteAllText(Path.Combine(root, "main/.git/worktrees/linked/gitdir"), Path.Combine(path, ".git"));
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        var head = (await primitive.GetCurrentHeadReferenceAsync())!.Value;
        Assert.That(head.Name, Is.EqualTo("HEAD"));
        Assert.That(head.Target.ToString(), Is.EqualTo("be3a439e853a6d341445f7248f1e8c682529e34f"));
        Assert.That((await primitive.GetRelatedReflogsAsync(head)).Length, Is.EqualTo(1));
        Assert.That((await primitive.GetWorkingDirectoryStatusAsync()).StagedFiles.Count, Is.EqualTo(1));
        using var repository = await Repository.Factory.OpenStructureAsync(path);
        var trees = await repository.GetWorktreesAsync();
        var main = trees.Single(t => t.IsMain);
        var linked = trees.Single(t => !t.IsMain);
        Assert.That(main.Branch, Is.EqualTo("topic"));
        Assert.That(main.Head, Is.EqualTo(repository.Branches["topic"].Head));
        Assert.That(linked.Head, Is.EqualTo(head.Target));
        Assert.That(linked.Branch, Is.Null);
        Assert.That(linked.Status, Is.EqualTo(WorktreeStatus.Detached));
        using var primary = await Repository.Factory.OpenStructureAsync(Path.Combine(root, "main"));
        Assert.That((await primary.GetHeadReflogsAsync()).Length, Is.EqualTo(2));
    }
}
