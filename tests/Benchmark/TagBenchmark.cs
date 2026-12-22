////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

#if NET10_0_OR_GREATER
using System.Diagnostics;
using System.Globalization;
using GitReader;
using GitReader.IO;
using GitReader.Primitive;
using GitReader.Structures;

// Keep the measurements independent of the cost of enumerating branches and stashes.
// --tags PATH MODE [SAMPLES [WARMUPS [CONCURRENCY [TAG]]]]
internal static class TagBenchmark
{
    internal static async Task RunAsync(string[] args)
    {
        if (args.Length < 2)
            throw new ArgumentException("Expected PATH MODE [SAMPLES [WARMUPS [CONCURRENCY [TAG]]]]");
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var path = Path.GetFullPath(args[0]);
        var mode = args[1];
        var samples = int.Parse(args.ElementAtOrDefault(2) ?? "16");
        var warmups = int.Parse(args.ElementAtOrDefault(3) ?? "3");
        var degree = int.Parse(args.ElementAtOrDefault(4) ?? "0");
        var name = args.ElementAtOrDefault(5);
        var scope = degree == 0 ? LooseConcurrentScope.Default : new LooseConcurrentScope(degree);
        var standard = new StandardFileSystem(65536);
        var probe = new TagFileSystem();
        Console.WriteLine("sample,ms,allocated_bytes,count,idx_lists,idx_opens,pack_opens,loose_opens,bytes_read,live_streams,heap_bytes,handles,delta_reads,delta_headers,open_heap_bytes");

        // Probe once, outside all timed runs. Counts are per repository, including setup.
        for (var i = -warmups - 1; i < samples; i++)
        {
            var trace = i == -warmups - 1;
            IFileSystem fs = trace ? probe : standard;
            int result;
            long elapsed, allocated;
            long openHeap = 0;
            var size = GC.GetTotalAllocatedBytes(true);
            var start = Stopwatch.GetTimestamp();
            if (mode is "refs" or "lookup" or "resolve" or "related" or "branches" or "reflog" or "blob")
            {
                using var repository = await Repository.Factory.OpenPrimitiveAsync(path, fs, scope);
                switch (mode)
                {
                    case "branches":
                        result = (await repository.GetBranchHeadReferencesAsync()).Length;
                        break;
                    case "reflog":
                        var current = await repository.GetCurrentHeadReferenceAsync();
                        result = (await repository.GetRelatedReflogsAsync(current!.Value)).Length;
                        break;
                    case "blob":
                        var blob = await repository.GetTagReferenceAsync(name!);
                        using (var stream = await repository.OpenBlobAsync(blob.ObjectOrCommitHash))
                        using (var text = new StreamReader(stream))
                            result = (await text.ReadToEndAsync()).Length;
                        break;
                    case "refs":
                        result = (await repository.GetTagReferencesAsync()).Length;
                        break;
                    case "lookup":
                        var reference = await repository.GetTagReferenceAsync(name!);
                        result = (await repository.GetTagAsync(reference)).Message?.Length ?? 0;
                        break;
                    case "related":
                        var head = await repository.GetCurrentHeadReferenceAsync();
                        result = (await repository.GetRelatedTagReferencesAsync(head!.Value.Target)).Length;
                        break;
                    default:
                        var refs = await repository.GetTagReferencesAsync();
                        result = (await scope.WhenAll(default, refs.Select(r => repository.GetTagAsync(r)))).Length;
                        break;
                }
                elapsed = Stopwatch.GetTimestamp() - start;
                allocated = GC.GetTotalAllocatedBytes(true) - size;
            }
            else
            {
                long disposeStart;
                using (var repository = await Repository.Factory.OpenStructureAsync(path, fs, scope))
                {
                    switch (mode)
                    {
                        case "lifetime":
                        case "open":
                            result = repository.Tags.Count;
                            break;
                        case "one":
                        case "first":
                        case "repeat":
                            var tag = name == null ? repository.Tags.Values.First(t => t.HasAnnotation) : repository.Tags[name];
                            if (mode == "repeat")
                                await tag.GetAnnotationAsync();
                            if (mode != "one")
                            {
                                size = GC.GetTotalAllocatedBytes(true);
                                start = Stopwatch.GetTimestamp();
                            }
                            result = (await tag.GetAnnotationAsync()).Message?.Length ?? 0;
                            break;
                        case "all":
                            var annotations = await scope.WhenAll(default,
                                repository.Tags.Values.Where(t => t.HasAnnotation).Select(t => t.GetAnnotationAsync()));
                            result = annotations.Sum(a => a.Message?.Length ?? 0);
                            break;
                        case "inverse":
                        case "again":
                        case "history":
                            // Commit.Tags caches its own answer. Use a different commit on each access.
                            var commits = new List<Commit>();
                            for (Commit? c = await repository.Head!.GetHeadCommitAsync(); c != null;
                                c = await c.GetPrimaryParentCommitAsync())
                            {
                                commits.Add(c);
                                if (mode != "history")
                                    break;
                            }
                            if (mode == "again")
                                _ = (await repository.Head!.GetHeadCommitAsync()).Tags.Count;
                            size = GC.GetTotalAllocatedBytes(true);
                            start = Stopwatch.GetTimestamp();
                            result = commits.Sum(c => c.Tags.Count);
                            break;
                        default:
                            throw new ArgumentException("Use refs, lookup, resolve, related, branches, reflog, blob, open, one, first, repeat, all, inverse, again, history or lifetime.");
                    }
                    elapsed = Stopwatch.GetTimestamp() - start;
                    allocated = GC.GetTotalAllocatedBytes(true) - size;
                    if (trace || i == samples - 1 || mode == "lifetime")
                    {
                        openHeap = GC.GetTotalMemory(true);
                        GC.KeepAlive(repository);
                    }
                    disposeStart = Stopwatch.GetTimestamp();
                }
                if (mode == "lifetime")
                    elapsed += Stopwatch.GetTimestamp() - disposeStart;
            }
            if (i >= 0 || trace)
            {
                var heap = trace || i == samples - 1 || mode == "lifetime" ? GC.GetTotalMemory(true) : 0;
                var handles = OperatingSystem.IsLinux() ? Directory.GetFiles("/proc/self/fd").Length : 0;
                Console.WriteLine($"{i},{Stopwatch.GetElapsedTime(0, elapsed).TotalMilliseconds:F6},{allocated},{result}," +
                    $"{probe.IndexLists},{probe.IndexOpens},{probe.PackOpens},{probe.LooseOpens},{probe.Bytes},{probe.Live},{heap},{handles}," +
                    $"{probe.DeltaReads},{probe.DeltaHeaders},{openHeap}");
            }
        }
    }
}
#endif
