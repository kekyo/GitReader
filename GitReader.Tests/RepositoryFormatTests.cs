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
using System.Threading.Tasks;

namespace GitReader;

public sealed class RepositoryFormatTests
{
    private string Create(string config)
    {
        var path = RepositoryTestsSetUp.GetBasePath(Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(path, ".git"));
        File.WriteAllText(Path.Combine(path, ".git", "config"), config);
        File.WriteAllText(Path.Combine(path, ".git", "HEAD"), "ref: refs/heads/topic\n");
        return path;
    }

    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\nobjectFormat=sha256")]
    [TestCase("[CORE]\nRepositoryFormatVERSION = \"1\"\n[Extensions] ; comment\nObjectFormat = \"sha256\" # comment")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions] # [ignored]\nobjectFormat=sha256")]
    [TestCase("")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\nobjectStorage=files")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\nobjectformat=sha\\\n1")]
    [TestCase("[core]\nrepositoryFormatVersion=0\n[extensions]\npreciousObjects=true\nunknown=unused")]
    [TestCase("[core]\nrepositoryFormatVersion=0\n[extensions \"future\"]\nunknown=unused")]
    [TestCase("[extensions]\nobjectformat = \"sha1\" # comment\nrefStorage=files\n[core]\nrepositoryformatversion=1")]
    public async Task ReadUnbornRepository(string config)
    {
        var path = Create(config + "\n[remote \"origin\"]\nurl = https://example.com/test?x=y\n");
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        Assert.That(await primitive.GetCurrentHeadReferenceAsync(), Is.Null);
        using var structured = await Repository.Factory.OpenStructureAsync(path);
        var expected = config.Contains("sha256") ? ObjectFormat.Sha256 : ObjectFormat.Sha1;
        Assert.That(structured.ObjectFormat, Is.EqualTo(expected));
        Assert.That(primitive.ObjectFormat, Is.EqualTo(expected));
        Assert.That(structured.Head, Is.Null);
        Assert.That(structured.RemoteUrls["origin"], Is.EqualTo("https://example.com/test?x=y"));
    }

    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\nobjectFormat=unknown", "objectformat")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\ncompatObjectFormat=sha256", "compatobjectformat")]
    [TestCase("[core]\nrepositoryFormatVersion=2", "repositoryformatversion")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\nrefStorage=other", "refstorage")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\nrefStorage=files:///somewhere", "refstorage")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\nfuture=yes", "future")]
    [TestCase("[core]\nrepositoryformatversion=1\n[Extensions \"future\"]\nexample=yes", "extensions.future.example")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions.future]\nexample=yes", "extensions.future.example")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\nobjectStorage=other", "objectstorage")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\nobjectStorage=files:///other", "objectstorage")]
    public void RejectUnsupportedFormatsBeforeReferences(string config, string key)
    {
        var path = Create(config);
        File.WriteAllText(Path.Combine(path, ".git", "packed-refs"), "invalid refs/heads/topic\n");
        var first = Assert.ThrowsAsync<NotSupportedException>(async () =>
        {
            using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
        });
        var second = Assert.ThrowsAsync<NotSupportedException>(async () =>
        {
            using var repository = await Repository.Factory.OpenStructureAsync(path);
        });
        Assert.That(first!.Message, Does.Contain(key).IgnoreCase);
        Assert.That(second!.Message, Is.EqualTo(first.Message));
    }

    [TestCase("[core]\nrepositoryformatversion=invalid")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\npreciousObjects=invalid")]
    [TestCase("[extensions]\nobjectFormat=sha256")]
    [TestCase("[core]\nrepositoryFormatVersion=0\n[extensions]\nrefStorage=reftable")]
    [TestCase("[core]\nrepositoryFormatVersion=1\n[extensions]\nobjectFormat=")]
    [TestCase("[core]\nrepositoryFormatVersion=1\n[extensions]\nrefStorage=\"files")]
    [TestCase("[core]\nrepositoryFormatVersion=1\n[extensions]\nobjectFormat=sha256\nobjectFormat=sha1")]
    public void RejectInvalidConfig(string config)
    {
        var path = Create(config);
        Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
        });
    }

    /// <summary>A repository must reject an ID of a different format at its source.</summary>
    [TestCase("HEAD", "{0}\n")]
    [TestCase("packed-refs", "{0} refs/heads/topic\n")]
    [TestCase("packed-refs", "{1} refs/tags/v1\n^{0}\n")]
    [TestCase("FETCH_HEAD", "{0}\t\ttag 'v1' of local\n")]
    [TestCase("logs/HEAD", "{0} {0} Test <user@example.org> 1700000000 +0000\tmessage\n")]
    [TestCase("logs/HEAD", "{1} {0} Test <user@example.org> 1700000000 +0000\tmessage\n")]
    public void WrongFormatInFile(string file, string pattern)
    {
        CheckWrongFormat(file, pattern, true);
        CheckWrongFormat(file, pattern, false);
    }

    private void CheckWrongFormat(string file, string pattern, bool sha256)
    {
        var path = Create("[core]\nrepositoryformatversion=1\n[extensions]\nobjectformat=" +
            (sha256 ? "sha256" : "sha1"));
        if (file == "logs/HEAD")
            File.WriteAllText(Path.Combine(path, ".git", "HEAD"), new string('b', sha256 ? 64 : 40));
        var target = Path.Combine(path, ".git", file);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, string.Format(pattern, new string('a', sha256 ? 40 : 64),
            new string('b', sha256 ? 64 : 40)));
        Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
            var head = await repository.GetCurrentHeadReferenceAsync();
            if (head is { } reference)
                await repository.GetRelatedReflogsAsync(reference);
        });
    }

    [Test]
    public async Task CheckSubmoduleFormatIndependently()
    {
        var path = Create("[core]\nrepositoryformatversion = 0");
        var submodule = Directory.CreateDirectory(Path.Combine(path, ".git/modules/child"));
        File.WriteAllText(Path.Combine(submodule.FullName, "config"),
            "[core]\nrepositoryformatversion = 1\n[extensions]\nobjectformat = sha256");
        using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
        var entry = new PrimitiveTreeEntry(default, "child", PrimitiveModeFlags.SubModule);
        File.WriteAllText(Path.Combine(submodule.FullName, "HEAD"), "ref: refs/heads/topic\n");
        using var child = await repository.OpenSubModuleAsync(new[] { entry });
        Assert.That(child.ObjectFormat, Is.EqualTo(ObjectFormat.Sha256));
        Assert.That(repository.ObjectFormat, Is.EqualTo(ObjectFormat.Sha1));
    }
}
