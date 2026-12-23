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
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader;

// Produce comparable output on the Task and ValueTask implementations.
// The path can be a Git checkout or an extracted test repository.
internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length != 1 && (args.Length != 2 ||
            args[1] is not ("--details" or "--bulk" or "--annotations" or "--submodule" or "--snapshot" or "--checkpoint" or "--status")))
        {
            Console.Error.WriteLine("Usage: gitrefstest <working-directory> [--details|--bulk|--annotations|--submodule|--snapshot|--checkpoint|--status]");
            return 1;
        }

        try
        {
            // Waiting on an incomplete .NET 3.5 TPL task can invoke a
            // Windows-only thread primitive under Mono.
            using var done = new ManualResetEvent(false);
            var read = args.ElementAtOrDefault(1) switch
            {
                "--details" => ReadDetailsAsync(args[0]),
                "--bulk" => ReadBulkAsync(args[0]),
                "--annotations" => ReadBulkAsync(args[0], true),
                "--submodule" => ReadSubmoduleAsync(args[0]),
                "--snapshot" => ReadAsync(args[0], snapshotOnly: true),
                "--status" => ReadStatusAsync(args[0]),
                "--checkpoint" => ReadAsync(args[0], branchLogs: true),
                _ => ReadAsync(args[0]),
            };
            read.ContinueWith(_ => done.Set());
            done.WaitOne();
            read.GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetBaseException());
            return 1;
        }
    }

    private static string FormatLog(Hash hash, Signature committer, string message) =>
        $"{hash} {committer.RawFormat} {message}";

    // A single enumeration avoids a per-name scan of a large files backend.
    private static async Task ReadBulkAsync(string path, bool annotations = false)
    {
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        using var structured = await Repository.Factory.OpenStructureAsync(path);
        var refs = await primitive.GetTagReferencesAsync();
        if (refs.Length != structured.Tags.Count)
            throw new InvalidDataException("Tag counts differ.");
        foreach (var reference in refs.OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            var tag = structured.Tags[reference.Name];
            var resolved = await primitive.GetTagAsync(reference);
            var annotation = tag.HasAnnotation ? await tag.GetAnnotationAsync() : null;
            var outer = tag.TagHash ?? tag.ObjectHash;
            if (!outer.Equals(reference.ObjectOrCommitHash) || tag.Name != resolved.Name ||
                tag.Type != resolved.Type || !tag.ObjectHash.Equals(resolved.Hash) ||
                !Nullable.Equals(annotation?.Tagger, resolved.Tagger) || annotation?.Message != resolved.Message)
                throw new InvalidDataException($"Tag data differs for {reference.Name}.");
            var line = $"{reference.RelativePath} {outer} {tag.Type.ToString().ToLowerInvariant()} {tag.ObjectHash}";
            Console.WriteLine(annotations ? line : $"{line} {Encoding.UTF8.GetByteCount(resolved.Message ?? string.Empty)}");
        }
        if (!annotations)
            return;
        foreach (var tag in structured.Tags.Values.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            var annotation = tag.HasAnnotation ? await tag.GetAnnotationAsync() : null;
            Console.Write($"{annotation?.Tagger?.RawFormat}\0{annotation?.Message}\0\n");
        }
        foreach (var id in structured.Tags.Values.Where(t => t.Type == ObjectTypes.Commit).
            Select(t => t.ObjectHash).Distinct().OrderBy(id => id.ToString(), StringComparer.Ordinal))
        {
            var commit = await structured.GetCommitAsync(id);
            foreach (var tag in commit!.Tags.OrderBy(t => t.Name, StringComparer.Ordinal))
                Console.WriteLine($"{id} refs/tags/{tag.Name}");
        }
    }

    private static async Task ReadSubmoduleAsync(string path)
    {
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        using var structured = await Repository.Factory.OpenStructureAsync(path);
        var head = (await primitive.GetCurrentHeadReferenceAsync())!.Value.Target;
        var commit = (await primitive.GetCommitAsync(head))!.Value;
        var tree = await primitive.GetTreeAsync(commit.TreeRoot);
        using var child = await primitive.OpenSubModuleAsync(new[] { tree.Children.Single(e => e.Name == "child") });
        var root = await (await structured.Head!.GetHeadCommitAsync()).GetTreeRootAsync();
        using var module = await root.Children.OfType<TreeSubModuleEntry>().Single().OpenSubModuleAsync();
        var current = (await child.GetCurrentHeadReferenceAsync())!.Value;
        var tag = await child.GetTagAsync(await child.GetTagReferenceAsync("inside"));
        if (!module.Head!.Head.Equals(current.Target) || module.Head.Name != current.Name ||
            !module.Tags["inside"].ObjectHash.Equals(tag.Hash) ||
            (await module.Tags["inside"].GetAnnotationAsync()).Message != tag.Message)
            throw new InvalidDataException("Submodule snapshots differ.");
        Console.WriteLine($"{current.Name} {current.Target} {tag.Hash} {tag.Message?.TrimEnd()}");
    }

    // The status fixtures use one added, one modified and one untracked path,
    // or a clean checkout. Print the same fields as the Git commands in verify.sh.
    private static async Task ReadStatusAsync(string path)
    {
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        using var structured = await Repository.Factory.OpenStructureAsync(path);
        var commit = await structured.Head!.GetHeadCommitAsync();
        var raw = (await primitive.GetCommitAsync(commit.Hash))!.Value;
        var parents = await commit.GetParentCommitsAsync();
        if (!raw.Parents.SequenceEqual(parents.Select(c => c.Hash)))
            throw new InvalidDataException("Commit parents differ between the two APIs.");
        Console.WriteLine(commit.Hash + string.Concat(parents.Select(c => " " + c.Hash).ToArray()));

        var status = await primitive.GetWorkingDirectoryStatusAsync();
        var untracked = await primitive.GetUntrackedFilesAsync(status);
        var view = await structured.GetWorkingDirectoryStatusAsync();
        void Compare(PrimitiveWorkingDirectoryFile[] files, WorkingDirectoryFile[] entries)
        {
            if (files.Length != entries.Length)
                throw new InvalidDataException("File counts differ between the two APIs.");
            for (var i = 0; i < files.Length; i++)
            {
                var a = files[i];
                var b = entries[i];
                if (a.Path != b.Path || a.Status != b.Status || !Nullable.Equals(a.IndexHash, b.IndexHash) ||
                    !Nullable.Equals(a.WorkingTreeHash, b.WorkingTreeHash))
                    throw new InvalidDataException($"Status differs for {a.Path}.");
            }
        }
        Compare(status.StagedFiles.ToArray(), view.StagedFiles.ToArray());
        Compare(status.UnstagedFiles.ToArray(), view.UnstagedFiles.ToArray());
        Compare(untracked.ToArray(), view.UntrackedFiles.ToArray());
        foreach (var file in view.StagedFiles)
            Console.WriteLine($"{file.Status.ToString()[0]}  {file.Path}");
        foreach (var file in view.UnstagedFiles)
            Console.WriteLine($" {file.Status.ToString()[0]} {file.Path}");
        foreach (var file in view.UntrackedFiles)
            Console.WriteLine($"?? {file.Path}");
        if (view.StagedFiles.Count != 0)
        {
            Console.WriteLine(view.StagedFiles.Single().WorkingTreeHash);
            var modified = view.UnstagedFiles.Single();
            Console.WriteLine(modified.IndexHash);
            Console.WriteLine(modified.WorkingTreeHash);
        }
    }

    private static async Task ReadDetailsAsync(string path)
    {
        using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
        using var structured = await Repository.Factory.OpenStructureAsync(path);
        foreach (var reference in (await repository.GetTagReferencesAsync()).OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            var individual = await repository.GetTagReferenceAsync(reference.Name);
            var listed = await repository.GetTagAsync(reference);
            var direct = await repository.GetTagAsync(individual);
            var tag = structured.Tags[reference.Name];
            var message = tag.HasAnnotation ? (await tag.GetAnnotationAsync()).Message : null;
            if (!individual.Equals(reference) || !listed.Equals(direct) ||
                listed.Type != tag.Type || !listed.Hash.Equals(tag.ObjectHash) || listed.Message != message)
            {
                throw new InvalidDataException($"Tag lookups differ for {reference.Name}.");
            }
            Console.WriteLine($"tag {tag.Name} {tag.TagHash ?? tag.ObjectHash} " +
                $"{tag.Type.ToString().ToLowerInvariant()} {tag.ObjectHash} {message?.TrimEnd()}");
        }
        foreach (var tree in (await structured.GetWorktreesAsync()).OrderBy(t => t.Path, StringComparer.Ordinal))
        {
            Console.WriteLine($"worktree {tree.Path} {tree.Head} {tree.Status} {tree.Branch}");
        }
    }

    private static async Task ReadAsync(string path, bool snapshotOnly = false, bool branchLogs = false)
    {
        using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
        using var structured = await Repository.Factory.OpenStructureAsync(path);
        var head = await repository.GetCurrentHeadReferenceAsync();
        if (head?.Name != structured.Head?.Name || !Nullable.Equals(head?.Target, structured.Head?.Head))
        {
            throw new InvalidDataException("HEAD differs between the two APIs.");
        }
        if (head is { } current)
        {
            Console.WriteLine($"HEAD {current.Name} {current.Target}");
        }
        if (!snapshotOnly && head is { } logged)
        {
            var logs = (await repository.GetRelatedReflogsAsync(logged)).Reverse().ToArray();
            var entries = await structured.GetHeadReflogsAsync();
            if (!logs.Select(e => $"{e.Old} {FormatLog(e.Current, e.Committer, e.Message)}").
                SequenceEqual(entries.Select(e => $"{e.OldCommit} {FormatLog(e.Commit, e.Committer, e.Message)}")))
            {
                throw new InvalidDataException("HEAD reflogs differ between the two APIs.");
            }
            foreach (var entry in logs)
            {
                Console.WriteLine($"log {FormatLog(entry.Current, entry.Committer, entry.Message)}");
            }
        }
        var branches = (await repository.GetBranchHeadReferencesAsync()).
            Concat(await repository.GetRemoteBranchHeadReferencesAsync()).ToArray();
        var paths = branches.Select(r => $"{r.RelativePath} {r.Target}");
        var structuredPaths = structured.BranchesAll.Values.SelectMany(b => b).
            Select(b => $"refs/{(b.IsRemote ? "remotes" : "heads")}/{b.Name} {b.Head}");
        if (!paths.OrderBy(p => p, StringComparer.Ordinal).
            SequenceEqual(structuredPaths.OrderBy(p => p, StringComparer.Ordinal)))
        {
            throw new InvalidDataException("Branch lists differ between the two APIs.");
        }
        // Large snapshots compare the complete enumeration without rescanning it per name.
        foreach (var group in branches.Where(_ => !snapshotOnly && !branchLogs).GroupBy(b => b.Name))
        {
            var matches = await repository.GetBranchAllHeadReferenceAsync(group.Key);
            if (!matches.SequenceEqual(group) ||
                !(await repository.GetBranchHeadReferenceAsync(group.Key)).Equals(group.First()))
            {
                throw new InvalidDataException($"Individual branch lookup differs for {group.Key}.");
            }
        }
        var tags = await repository.GetTagReferencesAsync();
        if (tags.Length != structured.Tags.Count ||
            tags.Any(t => !(structured.Tags[t.Name].TagHash ?? structured.Tags[t.Name].ObjectHash).
                Equals(t.ObjectOrCommitHash)))
            throw new InvalidDataException("Tag references differ between the two APIs.");
        var refs = paths.Concat(tags.Select(t => $"{t.RelativePath} {t.ObjectOrCommitHash}"));
        foreach (var reference in refs.OrderBy(r => r, StringComparer.Ordinal))
        {
            Console.WriteLine(reference);
        }
        if (snapshotOnly)
            return;
        var stashes = (await repository.GetStashesAsync()).Reverse().
            Select(e => FormatLog(e.Current, e.Committer, e.Message)).ToArray();
        if (!stashes.SequenceEqual(structured.Stashes.Select(e => FormatLog(e.Hash, e.Committer, e.Message))))
        {
            throw new InvalidDataException("Stashes differ between the two APIs.");
        }
        foreach (var entry in stashes)
        {
            Console.WriteLine($"stash {entry}");
        }
        if (branchLogs)
        {
            foreach (var branch in branches.Where(b => b.RelativePath.StartsWith("refs/heads/", StringComparison.Ordinal)).
                OrderBy(b => b.Name, StringComparer.Ordinal))
                foreach (var entry in (await repository.GetRelatedReflogsAsync(branch)).Reverse())
                    Console.WriteLine($"{branch.Name} {FormatLog(entry.Current, entry.Committer, entry.Message)}");
        }
        // The controlled history also checks Old, which git reflog show omits.
        foreach (var branch in branches.Where(b => b.RelativePath == "refs/heads/sequence"))
        {
            foreach (var entry in await repository.GetRelatedReflogsAsync(branch))
            {
                Console.WriteLine($"sequence {entry.Old} {FormatLog(entry.Current, entry.Committer, entry.Message)}");
            }
        }
    }
}
