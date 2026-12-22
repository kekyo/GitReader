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

    [TestCase("")]
    [TestCase("[core]\nrepositoryFormatVersion=0\n[extensions]\npreciousObjects=true\nunknown=unused")]
    [TestCase("[extensions]\nobjectformat = \"sha1\" # comment\nrefStorage=files\n[core]\nrepositoryformatversion=1")]
    public async Task ReadUnbornRepository(string config)
    {
        var path = Create(config + "\n[remote \"origin\"]\nurl = https://example.com/test?x=y\n");
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        Assert.That(await primitive.GetCurrentHeadReferenceAsync(), Is.Null);
        using var structured = await Repository.Factory.OpenStructureAsync(path);
        Assert.That(structured.Head, Is.Null);
        Assert.That(structured.RemoteUrls["origin"], Is.EqualTo("https://example.com/test?x=y"));
    }

    [TestCase("[core]\nrepositoryFormatVersion=2", "repositoryformatversion")]
    [TestCase("[CORE]\nRepositoryFormatVERSION = \"1\"\n[Extensions] ; comment\nObjectFormat = \"sha256\" # comment", "objectformat")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\nrefStorage=reftable", "refstorage")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\nrefStorage=other", "refstorage")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\nrefStorage=files:///somewhere", "refstorage")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\nfuture=yes", "future")]
    [TestCase("[core]\nrepositoryformatversion=1\n[extensions]\nobjectStorage=other", "objectstorage")]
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
}
