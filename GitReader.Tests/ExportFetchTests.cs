////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Fetch;
using GitReader.Structures;
using NUnit.Framework;
using System;
using System.IO;
using System.Threading.Tasks;

namespace GitReader.Tests;

/// <summary>Exercise full-tree export without a working tree update.</summary>
[TestFixture]
public sealed class ExportFetchTests
{
    private readonly string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private string Repo => Path.Combine(root, "source");

    private async Task<string> Git(string args) =>
        (await TestUtilities.RunGitCommandWithOutputAsync(Repo, args)).Trim();

    /// <summary>Build a private repository with a binary blob.</summary>
    [SetUp]
    public async Task SetUp()
    {
        Directory.CreateDirectory(Repo);
        await TestUtilities.InitializeAsync(Repo, ObjectFormat.Sha1);
        File.WriteAllBytes(Path.Combine(Repo, "data"), new byte[] { 0, 1, 2, 255 });
        await Git("add data");
        await Git("-c user.name=Reader -c user.email=test@example.org commit -qm First");
    }

    /// <summary>Remove only this test's private repository and exports.</summary>
    [TearDown]
    public void TearDown() => Directory.Delete(root, true);

    /// <summary>Export two commits without modifying the source or reusing a destination.</summary>
    [Test]
    public async Task ExportHistory()
    {
        await Git("update-index --chmod=+x data");
        await Git("update-index --add --cacheinfo 160000," + await Git("rev-parse HEAD") + ",module");
        await Git("-c user.name=Reader -c user.email=test@example.org commit -qm Second");
        var before = await Git("status --porcelain");
        using var repo = await Repository.Factory.OpenStructureAsync(Repo);
        var last = await repo.Head!.GetHeadCommitAsync();
        var first = (await last.GetPrimaryParentCommitAsync())!;
        var dir = Path.Combine(root, "latest");
        await last.ExportAsync(dir);
        await first.ExportAsync(Path.Combine(root, "first"));
        Assert.That(File.ReadAllBytes(Path.Combine(dir, "data")), Is.EqualTo(new byte[] { 0, 1, 2, 255 }));
        Assert.That(Directory.Exists(Path.Combine(dir, "module")), Is.True);
        Assert.That(Directory.Exists(Path.Combine(dir, ".git")), Is.False);
        Assert.That(Directory.Exists(Path.Combine(root, "first", "module")), Is.False);
        Assert.ThrowsAsync<IOException>(() => first.ExportAsync(dir));
        Assert.ThrowsAsync<InvalidDataException>(() => first.ExportAsync(Path.Combine(root, "limit"), 3));
        Assert.That(Directory.Exists(Path.Combine(root, "limit")), Is.False);
        Assert.That(await Git("status --porcelain"), Is.EqualTo(before));
#if NET8_0_OR_GREATER
        if (!OperatingSystem.IsWindows())
            Assert.That(File.GetUnixFileMode(Path.Combine(dir, "data")).HasFlag(UnixFileMode.UserExecute), Is.True);
#endif
    }

    /// <summary>Unsupported entries abort the entire operation.</summary>
    [TestCase("120000", "link")]
    [TestCase("100644", "DATA")]
    public async Task RejectUnsafeTree(string mode, string path)
    {
        var blob = await Git("rev-parse HEAD:data");
        await Git($"update-index --add --cacheinfo {mode},{blob},{path}");
        await Git("-c user.name=Reader -c user.email=test@example.org commit -qm Second");
        using var repo = await Repository.Factory.OpenStructureAsync(Repo);
        var last = await repo.Head!.GetHeadCommitAsync();
        var dir = Path.Combine(root, "out");
        if (mode == "120000")
            Assert.ThrowsAsync<NotSupportedException>(() => last.ExportAsync(dir));
        else
            Assert.ThrowsAsync<InvalidDataException>(() => last.ExportAsync(dir));
        Assert.That(Directory.GetFileSystemEntries(root), Is.EquivalentTo(new[] { Repo }));
    }

    /// <summary>Only raw blobs can be checked out. Filters and text conversion must not run.</summary>
    [TestCase("*.dat filter=lfs diff=lfs merge=lfs -text")]
    [TestCase("* text=auto")]
    [TestCase("* eol=crlf")]
    [TestCase("file ident")]
    [TestCase("file working-tree-encoding=UTF-16")]
    public async Task RejectConversions(string attributes)
    {
        File.WriteAllText(Path.Combine(Repo, ".gitattributes"), attributes + "\n");
        await Git("add .gitattributes");
        await Git("-c user.name=Reader -c user.email=test@example.org commit -qm Attributes");
        using var repo = await Repository.Factory.OpenPrimitiveAsync(Repo);
        var id = (await repo.GetCurrentHeadReferenceAsync())!.Value.Target;
        var tree = (await repo.GetCommitAsync(id))!.Value.TreeRoot;
        var dir = Directory.CreateDirectory(Path.Combine(root, "checkout"));
        Assert.ThrowsAsync<NotSupportedException>(() =>
            TreeExport.WriteAsync(repo, tree, dir.FullName, 65536, default, new CheckoutIndex()));
        Assert.That(dir.GetFileSystemInfos(), Is.Empty);
    }
}
