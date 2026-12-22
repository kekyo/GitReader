// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0

using GitReader.Primitive;
using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace GitReader.Structures;

/// <summary>Read objects that cannot be produced by a normal checkout on every platform.</summary>
public sealed class HistoricalCommitTests
{
    private readonly string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private string tree = null!;

    private async Task<string> GitAsync(string args) =>
        (await TestUtilities.RunGitCommandWithOutputAsync(path, args)).Trim();

    /// <summary>Build a tree with a symbolic link directly in the index.</summary>
    [SetUp]
    public async Task CreateTree()
    {
        Directory.CreateDirectory(path);
        await GitAsync("init");
        File.WriteAllBytes(Path.Combine(path, "target"), Encoding.ASCII.GetBytes("../README"));
        var blob = await GitAsync("hash-object -w target");
        await GitAsync($"update-index --add --cacheinfo 120000,{blob},link");
        tree = await GitAsync("write-tree");
    }

    /// <summary>Remove the private repository after each case.</summary>
    [TearDown]
    public void RemoveRepository() => Directory.Delete(path, true);

    private async Task<Hash> WriteCommitAsync(bool legacy)
    {
        var bytes = Encoding.UTF8.GetBytes(
            $"tree {tree}\nauthor A~ <a@example.org> 1700000000 +0000\n" +
            "committer B <b@example.org> 1700000001 +0000\n\nmessage~");
        // As in the git/git history, there is no encoding declaration.
        if (legacy)
            for (var i = 0; i < bytes.Length; ++i)
                if (bytes[i] == '~')
                    bytes[i] = 0xe5;
        File.WriteAllBytes(Path.Combine(path, "raw"), bytes);
        var id = await GitAsync("hash-object -t commit -w raw");
        await GitAsync($"update-ref HEAD {id}");
        return Hash.Parse(id);
    }

    /// <summary>Undeclared invalid UTF-8 in historical commits must not interrupt traversal.</summary>
    [Test]
    public async Task LegacyText()
    {
        var id = await WriteCommitAsync(true);
        using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
        var commit = (await repository.GetCommitAsync(id))!.Value;
        Assert.That(commit.Author.Name, Is.EqualTo("A\ufffd"));
        Assert.That(commit.Message, Is.EqualTo("message\ufffd"));
        Assert.That(commit.TreeRoot.ToString(), Is.EqualTo(tree));
    }

    /// <summary>Two commits can share a tree while each root retains its originating commit.</summary>
    [Test]
    public async Task SharedTreeRoot()
    {
        var first = await WriteCommitAsync(false);
        var second = Hash.Parse(await GitAsync(
            $"-c user.name=Test -c user.email=test@example.org commit-tree {tree} -p {first} -m second"));
        using var repository = await Repository.Factory.OpenStructureAsync(path);
        var firstCommit = await repository.GetCommitAsync(first);
        var secondCommit = await repository.GetCommitAsync(second);
        var firstRoot = await firstCommit!.GetTreeRootAsync();
        var secondRoot = await secondCommit!.GetTreeRootAsync();

        Assert.That(firstRoot.Hash, Is.EqualTo(Hash.Parse(tree)));
        Assert.That(secondRoot.Hash, Is.EqualTo(firstRoot.Hash));
        Assert.That(firstRoot.CommitHash, Is.EqualTo(first));
        Assert.That(secondRoot.CommitHash, Is.EqualTo(second));
        Assert.That(secondRoot, Is.Not.EqualTo(firstRoot));
    }

    /// <summary>A link is a blob containing the target path, even if the target is absent.</summary>
    [Test]
    public async Task SymbolicLink()
    {
        var id = await WriteCommitAsync(false);
        using var repository = await Repository.Factory.OpenStructureAsync(path);
        var commit = await repository.GetCommitAsync(id);
        var root = await commit!.GetTreeRootAsync();
        Assert.That(root.Children.Count, Is.EqualTo(1));
        var entry = root.Children.Single();
        Assert.That(entry.Name, Is.EqualTo("link"));
        using var reader = new StreamReader(await ((TreeBlobEntry)entry).OpenBlobAsync());
        Assert.That(await reader.ReadToEndAsync(), Is.EqualTo("../README"));
    }
}
