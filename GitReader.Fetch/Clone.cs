////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Fetch;

internal static class Clone
{
    internal static async Task CreateAsync(RepositoryFactory factory, Uri url, string path,
        CloneOptions options, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (options.Depth is <= 0)
            throw new ArgumentOutOfRangeException(nameof(options.Depth), "Depth must be positive.");
        var client = new UploadPack(url, options.Transfer);
        using var stage = new NewDirectory(path);
        var remote = await client.DiscoverAsync(ct);
        var branch = options.Branch ?? remote.DefaultBranch ??
            throw new InvalidDataException("Remote HEAD does not name a branch. Specify a branch.");
        GitPaths.CheckRef(branch);
        var head = remote.Branches.FirstOrDefault(b => b.Name == branch);
        if (head == null && (branch != remote.DefaultBranch || remote.Branches.Count != 0))
            throw new ArgumentException("The selected branch was not advertised.", nameof(options));

        var branches = remote.Branches.Where(b => !options.SingleBranch || b.Name == branch).ToArray();
        GitPaths.CheckNames(branches.Select(b => b.Name), true);
        GitPaths.CheckNames(remote.Tags.Select(t => t.Name), false);
        var git = Directory.CreateDirectory(Path.Combine(stage.Root, ".git")).FullName;
        var packs = Directory.CreateDirectory(Path.Combine(git, "objects", "pack")).FullName;
        Directory.CreateDirectory(Path.Combine(git, "refs", "heads"));
        Directory.CreateDirectory(Path.Combine(git, "refs", "tags"));
        var selector = options.SingleBranch ? branch : "*";
        var sha256 = remote.ObjectFormat == ObjectFormat.Sha256;
        GitPaths.Write(git, "config",
            "[core]\n\trepositoryformatversion = " + (sha256 ? "1" : "0") + "\n\tbare = false\n" +
            (options.Checkout ? "\tautocrlf = false\n" + (TreeExport.CanSetMode ? "" : "\tfilemode = false\n") : "") +
            (sha256 ? "[extensions]\n\tobjectformat = sha256\n" : "") +
            $"[remote \"origin\"]\n\turl = \"{url.AbsoluteUri}\"\n" +
            $"\tfetch = \"+refs/heads/{selector}:refs/remotes/origin/{selector}\"\n" +
            $"[branch \"{branch}\"]\n\tremote = origin\n\tmerge = \"refs/heads/{branch}\"\n");
        GitPaths.Write(git, "gitreader-fetch", "1\n" + selector + "\n" + url.AbsoluteUri + "\n");
        GitPaths.Write(git, "HEAD", "ref: refs/heads/" + branch + "\n");
        if (head != null)
            GitPaths.Write(git, "refs/heads/" + branch, head.Hash + "\n");
        if (branches.Any(b => b.Name == remote.DefaultBranch))
            GitPaths.Write(git, "refs/remotes/origin/HEAD", "ref: refs/remotes/origin/" + remote.DefaultBranch + "\n");

        var wants = branches.Select(b => b.Hash).ToList();
        var followTags = options.SingleBranch || options.Depth.HasValue;
        if (!followTags)
            wants.AddRange(remote.Tags.Select(tag => tag.Hash));
        if (wants.Count > 0)
        {
            var (_, boundaries) = await client.DownloadAsync(
                packs, wants, Array.Empty<Hash>(), ct, followTags, options.Depth);
            if (boundaries.Count > 0)
                GitPaths.Write(git, "shallow", string.Join("\n", boundaries) + "\n");
        }

        using (var repository = await factory.OpenPrimitiveAsync(stage.Root, ct))
        {
            var tags = new List<RemoteReference>();
            foreach (var tag in remote.Tags)
            {
                if (!followTags || await repository.objectAccessor.GetObjectTypeAsync(tag.Hash, ct) != null)
                    tags.Add(tag);
            }
            await ObjectGraph.CheckAsync(repository, branches, tags, ct);
            WriteRefs(git, branches, tags);
            if (options.Checkout)
            {
                var index = new CheckoutIndex();
                if (head != null)
                {
                    var commit = await repository.GetCommitAsync(head.Hash, ct) ??
                        throw new InvalidDataException("Missing checkout commit.");
                    await TreeExport.WriteAsync(repository, commit.TreeRoot, stage.Root,
                        options.Transfer.MaxExpandedBytes, ct, index);
                }
                index.Write(git, remote.ObjectFormat, ct);
            }
        }
        // Check that the final configuration and refs can be opened before publishing.
        using (await factory.OpenStructureAsync(stage.Root, ct)) { }
        stage.Publish(ct);
    }

    private static void WriteRefs(string git, IEnumerable<RemoteReference> branches, IEnumerable<RemoteReference> tags)
    {
        var refs = new StringBuilder();
        foreach (var branch in branches)
            refs.Append(branch.Hash).Append(" refs/remotes/origin/").Append(branch.Name).Append('\n');
        foreach (var tag in tags)
        {
            refs.Append(tag.Hash).Append(" refs/tags/").Append(tag.Name).Append('\n');
            if (tag.Peeled is { } target)
                refs.Append('^').Append(target).Append('\n');
        }
        GitPaths.Write(git, "packed-refs", refs.ToString());
    }
}
