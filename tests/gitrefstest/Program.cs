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
using System.Threading;
using System.Threading.Tasks;

namespace GitReader;

// Produce comparable output on the Task and ValueTask implementations.
// The path can be a Git checkout or an extracted test repository.
internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length != 1 && (args.Length != 2 || args[1] != "--details"))
        {
            Console.Error.WriteLine("Usage: gitrefstest <working-directory> [--details]");
            return 1;
        }

        try
        {
            // Waiting on an incomplete .NET 3.5 TPL task can invoke a
            // Windows-only thread primitive under Mono.
            using var done = new ManualResetEvent(false);
            var read = args.Length == 2 ? ReadDetailsAsync(args[0]) : ReadAsync(args[0]);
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

    private static async Task ReadAsync(string path)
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
            var logs = (await repository.GetRelatedReflogsAsync(current)).Reverse().ToArray();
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
        foreach (var group in branches.GroupBy(b => b.Name))
        {
            var matches = await repository.GetBranchAllHeadReferenceAsync(group.Key);
            if (!matches.SequenceEqual(group) ||
                !(await repository.GetBranchHeadReferenceAsync(group.Key)).Equals(group.First()))
            {
                throw new InvalidDataException($"Individual branch lookup differs for {group.Key}.");
            }
        }
        var refs = paths.
            Concat((await repository.GetTagReferencesAsync()).
                Select(t => $"{t.RelativePath} {t.ObjectOrCommitHash}"));
        foreach (var reference in refs.OrderBy(r => r, StringComparer.Ordinal))
        {
            Console.WriteLine(reference);
        }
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
