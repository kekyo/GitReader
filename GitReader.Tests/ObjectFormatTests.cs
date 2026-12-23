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

/// <summary>Compare the same Git operations in repositories using both hash formats.</summary>
[TestFixture(ObjectFormat.Sha1)]
[TestFixture(ObjectFormat.Sha256)]
public sealed class ObjectFormatTests(ObjectFormat format)
{
    private string path = null!;

    private Task<string> Git(string command) => TestUtilities.RunGitCommandWithOutputAsync(path,
        "-c user.name=Reader -c user.email=test@example.org -c core.autocrlf=false " + command);

    private async Task<Hash> Id(string name) => Hash.Parse((await Git("rev-parse " + name)).Trim());

    /// <summary>Build a history with multiple index and tree entries.</summary>
    [SetUp]
    public async Task Create()
    {
        path = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        await TestUtilities.InitializeAsync(path, format);
        File.WriteAllText(Path.Combine(path, "a"), "first");
        File.WriteAllText(Path.Combine(path, "another-name"), "second");
        await Git("add .");
        await Git("commit -qm first");
        File.WriteAllText(Path.Combine(path, "a"), "third");
        await Git("commit -qam second");
        await Git("tag -a release -m version");
    }

    /// <summary>Remove the private Git directory including read-only object files.</summary>
    [TearDown]
    public void Remove()
    {
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(path, true);
    }

    /// <summary>Follow references through a commit and tree to the original blob bytes.</summary>
    [Test]
    public async Task ReadHistory([Values] bool packed)
    {
        if (packed)
        {
            await Git("pack-refs --all");
            await Git("repack -adq --window=0");
            await Git("prune-packed");
        }
        var head = await Id("HEAD");
        var blob = await Id("HEAD:a");
        using var low = await Repository.Factory.OpenPrimitiveAsync(path);
        Assert.That(low.ObjectFormat, Is.EqualTo(format));
        var reference = (await low.GetCurrentHeadReferenceAsync())!.Value;
        Assert.That(reference.Target, Is.EqualTo(head));
        var logs = await low.GetRelatedReflogsAsync(reference);
        Assert.That(logs.First().Old, Is.EqualTo(Hash.Zero(format)));
        Assert.That(logs.Last().Current, Is.EqualTo(head));
        var commit = (await low.GetCommitAsync(head))!.Value;
        Assert.That(commit.TreeRoot, Is.EqualTo(await Id("HEAD^{tree}")));
        Assert.That(commit.Parents.Single(), Is.EqualTo(await Id("HEAD^")));
        var tree = await low.GetTreeAsync(commit.TreeRoot);
        Assert.That(tree.Children.Single(entry => entry.Name == "a").Hash, Is.EqualTo(blob));
        using var stream = await low.OpenBlobAsync(blob);
        using var reader = new StreamReader(stream);
        Assert.That(await reader.ReadToEndAsync(), Is.EqualTo("third"));
        using var high = await Repository.Factory.OpenStructureAsync(path);
        var tag = high.Tags["release"];
        Assert.That(tag.TagHash, Is.EqualTo(await Id("release")));
        Assert.That(tag.ObjectHash, Is.EqualTo(head));
        Assert.That((await tag.GetCommitAsync()).Hash, Is.EqualTo(head));
        var other = format == ObjectFormat.Sha1 ? ObjectFormat.Sha256 : ObjectFormat.Sha1;
        Assert.ThrowsAsync<ArgumentException>(async () => await high.GetCommitAsync(Hash.Zero(other)));
        Assert.That(await high.GetCommitAsync(Hash.Zero(format)), Is.Null);
    }

    /// <summary>Git also writes peeled IDs for tag objects outside refs/tags.</summary>
    [Test]
    public async Task PackedTagOutsideTagNamespace()
    {
        await Git("update-ref refs/review/release refs/tags/release");
        await Git("pack-refs --all");
        using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
        var tag = (await repository.GetTagReferencesAsync()).Single();
        Assert.That(tag.Name, Is.EqualTo("release"));
        Assert.That(tag.ObjectOrCommitHash, Is.EqualTo(await Id("release")));
        Assert.That(tag.CommitHash, Is.EqualTo(await Id("HEAD")));
    }

    /// <summary>Reject a commit whose tree name belongs to the other object format.</summary>
    [Test]
    public async Task InvalidTreeId()
    {
        var other = new string('a', format == ObjectFormat.Sha1 ? 64 : 40);
        File.WriteAllText(Path.Combine(path, "broken"), $"tree {other}\n\ninvalid\n");
        var id = Hash.Parse((await Git("hash-object -t commit --literally -w broken")).Trim());
        using var low = await Repository.Factory.OpenPrimitiveAsync(path);
        Assert.ThrowsAsync<InvalidDataException>(async () => await low.GetCommitAsync(id));
    }

    /// <summary>Read padded index entries and hash the actual working file contents.</summary>
    [Test]
    public async Task WorkingTree()
    {
        using var low = await Repository.Factory.OpenPrimitiveAsync(path);
        var clean = await low.GetWorkingDirectoryStatusAsync();
        Assert.That(clean.StagedFiles.Count + clean.UnstagedFiles.Count, Is.Zero);
        File.WriteAllText(Path.Combine(path, "a"), "stage");
        await Git("add a");
        File.WriteAllText(Path.Combine(path, "another-name"), "edited");
        File.WriteAllText(Path.Combine(path, "new"), "untracked");
        var status = await low.GetWorkingDirectoryStatusAsync();
        Assert.That(status.StagedFiles.Single().Path, Is.EqualTo("a"));
        Assert.That(status.StagedFiles.Single().IndexHash, Is.EqualTo(await Id("HEAD:a")));
        Assert.That(status.StagedFiles.Single().WorkingTreeHash, Is.EqualTo(await Id(":a")));
        var modified = status.UnstagedFiles.Single();
        Assert.That(modified.Path, Is.EqualTo("another-name"));
        Assert.That(modified.WorkingTreeHash, Is.EqualTo(Hash.Parse((await Git("hash-object another-name")).Trim())));
        Assert.That((await low.GetUntrackedFilesAsync(status)).Single().Path, Is.EqualTo("new"));
    }
}
