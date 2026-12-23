////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Structures;
using NUnit.Framework;
using System;
using System.IO;
using System.Threading.Tasks;

namespace GitReader.Tests;

/// <summary>Only explicitly shallow commits terminate an incomplete history.</summary>
[TestFixture]
public sealed class ShallowFetchTests
{
    /// <summary>A missing parent is permitted only when the child is listed as shallow.</summary>
    /// <param name="format">Object format of the local repository.</param>
    [TestCase(ObjectFormat.Sha1)]
    [TestCase(ObjectFormat.Sha256)]
    public async Task BoundaryAndMissingParent(ObjectFormat format)
    {
        var path = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            await TestUtilities.InitializeAsync(path, format);
            async Task<string> Git(string args) =>
                (await TestUtilities.RunGitCommandWithOutputAsync(path, args)).Trim();
            const string commit = "-c user.name=Reader -c user.email=test@example.org commit --allow-empty -qm ";
            await Git(commit + "One");
            var first = await Git("rev-parse HEAD");
            await Git(commit + "Two");
            var last = await Git("rev-parse HEAD");
            var shallow = Path.Combine(path, ".git/shallow");
            File.Delete(Path.Combine(path, ".git/objects", first.Substring(0, 2), first.Substring(2)));
            File.WriteAllText(shallow, last + "\n");
            using (var repo = await Repository.Factory.OpenStructureAsync(path))
            {
                var head = await repo.Head!.GetHeadCommitAsync();
                Assert.That(await head.GetPrimaryParentCommitAsync(), Is.Null);
                Assert.That(await head.GetParentCommitsAsync(), Is.Empty);
                Assert.That((await head.GetTreeRootAsync()).Hash.ToString(), Is.EqualTo(await Git("rev-parse HEAD^{tree}")));
            }
            using (var primitive = await Repository.Factory.OpenPrimitiveAsync(path))
            {
                var head = (await primitive.GetCommitAsync(Hash.Parse(last)))!.Value;
                Assert.That(head.Parents.Count, Is.Zero);
            }

            File.WriteAllText(shallow, first + "\n");
            using (var repo = await Repository.Factory.OpenStructureAsync(path))
            {
                var head = await repo.Head!.GetHeadCommitAsync();
                Assert.ThrowsAsync<InvalidDataException>(() => head.GetPrimaryParentCommitAsync());
                Assert.ThrowsAsync<InvalidDataException>(() => head.GetParentCommitsAsync());
            }
            File.WriteAllText(shallow, "invalid\n");
            Assert.ThrowsAsync<InvalidDataException>(() => Repository.Factory.OpenPrimitiveAsync(path));
        }
        finally
        {
            Directory.Delete(path, true);
        }
    }
}
