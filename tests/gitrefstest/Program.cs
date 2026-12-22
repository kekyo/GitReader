////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Primitive;
using System;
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
        if (args.Length != 1)
        {
            Console.Error.WriteLine("Usage: gitrefstest <working-directory>");
            return 1;
        }

        try
        {
            // Waiting on an incomplete .NET 3.5 TPL task can invoke a
            // Windows-only thread primitive under Mono.
            using var done = new ManualResetEvent(false);
            var read = ReadAsync(args[0]);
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

    private static async Task ReadAsync(string path)
    {
        using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
        var head = await repository.GetCurrentHeadReferenceAsync();
        if (head is { } current)
        {
            Console.WriteLine($"HEAD {current.Name} {current.Target}");
            foreach (var entry in (await repository.GetRelatedReflogsAsync(current)).Reverse())
            {
                Console.WriteLine($"log {entry.Current} {entry.Message}");
            }
        }
        var refs = (await repository.GetBranchHeadReferencesAsync()).
            Concat(await repository.GetRemoteBranchHeadReferencesAsync()).
            Select(r => $"{r.RelativePath} {r.Target}").
            Concat((await repository.GetTagReferencesAsync()).
                Select(t => $"{t.RelativePath} {t.ObjectOrCommitHash}"));
        foreach (var reference in refs.OrderBy(r => r, StringComparer.Ordinal))
        {
            Console.WriteLine(reference);
        }
        foreach (var entry in (await repository.GetStashesAsync()).Reverse())
        {
            Console.WriteLine($"stash {entry.Current} {entry.Message}");
        }
    }
}
