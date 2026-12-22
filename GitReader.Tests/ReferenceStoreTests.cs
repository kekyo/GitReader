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

public sealed class ReferenceStoreTests
{
    [Test]
    public void ReadInitialWorktreeReflogWithoutMessage()
    {
        // When adding a worktree, Git may omit both the tab and the message.
        var hash = "1f2b9e5643abce514a6252bb93592f845d27e234";
        var line = $"{new string('0', 40)} {hash} Test <test@example.com> 1749052923 +0900";
        Assert.That(PrimitiveReflogEntry.TryParse(line, out var entry), Is.True);
        Assert.That(entry.Message, Is.Empty);
        Assert.That(entry.Current.ToString(), Is.EqualTo(hash));
        Assert.That(PrimitiveReflogEntry.TryParse("truncated", out _), Is.False);
    }

    [Test]
    public async Task ReadSharedAndPrivateReferencesFromLinkedWorktree()
    {
        var path = Path.GetFullPath(RepositoryTestsSetUp.GetBasePath(Guid.NewGuid().ToString("N")));
        var linked = path + "-linked";
        Directory.CreateDirectory(path);
        Task Git(string command) => TestUtilities.RunGitCommandAsync(path, command);
        await Git("init");
        await Git("config user.name Test");
        await Git("config user.email test@example.com");
        await Git("commit --allow-empty -m initial");
        await Git("tag -a release -m release");
        await Git("update-ref refs/remotes/main HEAD");
        await Git("pack-refs --all");
        await Git($"worktree add -b topic \"{linked}\"");
        File.WriteAllText(Path.Combine(linked, "linked.txt"), "content");
        await Git("commit --allow-empty -m main");
        await TestUtilities.RunGitCommandAsync(linked, "add linked.txt");

        using var repository = await Repository.Factory.OpenPrimitiveAsync(linked);
        var main = await repository.GetBranchHeadReferenceAsync("main");
        var topic = await repository.GetCurrentHeadReferenceAsync();
        Assert.That(topic!.Value.Name, Is.EqualTo("topic"));
        Assert.That(main.Target, Is.Not.EqualTo(topic.Value.Target));
        Assert.That(await repository.GetBranchAllHeadReferenceAsync("main"), Has.Length.EqualTo(2));
        var tags = await repository.GetTagReferencesAsync();
        Assert.That(tags.Single().CommitHash, Is.EqualTo(topic.Value.Target));
        var status = await repository.GetWorkingDirectoryStatusAsync();
        Assert.That(status.StagedFiles.Count, Is.EqualTo(1));
        Assert.That(status.UnstagedFiles.Count, Is.Zero);
        using var structured = await Repository.Factory.OpenStructureAsync(linked);
        var trees = await structured.GetWorktreesAsync();
        Assert.That(trees.Single(tree => tree.IsMain).Head, Is.EqualTo(main.Target));
        Assert.That(trees.Single(tree => !tree.IsMain).Head, Is.EqualTo(topic.Value.Target));
    }
}
