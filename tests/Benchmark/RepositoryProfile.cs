// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0

#if NET10_0_OR_GREATER
using System.Diagnostics;
using System.Globalization;
using GitReader;
using GitReader.IO;
using GitReader.Primitive;
using GitReader.Structures;

// One invocation per fixed input and library version. A separate first
// iteration counts file operations. Timed samples use StandardFileSystem.
internal static class RepositoryProfile
{
    private readonly record struct Point(long Time, long Allocated, int Opens, int Lists,
        int Exists, int IndexOpens, int PackOpens, long Bytes);
    private readonly record struct Step(string Operation, int Result, Point Start, Point End);

    internal static async Task RunAsync(string[] args)
    {
        if (args.Length != 7)
            throw new ArgumentException("Expected PATH SAMPLES WARMUPS CONCURRENCY TAG COMMITS FILE");
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var path = Path.GetFullPath(args[0]);
        var samples = int.Parse(args[1]);
        var warmups = int.Parse(args[2]);
        var degree = int.Parse(args[3]);
        var name = args[4];
        var depth = int.Parse(args[5]);
        var file = args[6];
        var scope = degree == 0 ? LooseConcurrentScope.Default : new LooseConcurrentScope(degree);
        using var process = Process.GetCurrentProcess();
        Console.WriteLine("sample,operation,ms,allocated_bytes,result,opens,lists,exists,idx,pack,object_bytes,peak_bytes,live_streams");
        for (var sample = -warmups - 1; sample < samples; ++sample)
        {
            var trace = sample == -warmups - 1;
            var probe = new TagFileSystem();
            IFileSystem fs = trace ? probe : new StandardFileSystem(65536);
            var steps = new List<Step>(32);
            Point Now() => new(Stopwatch.GetTimestamp(), GC.GetTotalAllocatedBytes(true),
                probe.Opens, probe.Lists, probe.Exists, probe.IndexOpens, probe.PackOpens, probe.Bytes);
            var start = Now();
            var previous = start;
            void Mark(string operation, int result)
            {
                var end = Now();
                steps.Add(new Step(operation, result, previous, end));
                previous = end;
            }
            void Total(string operation, int result) => steps.Add(new Step(operation, result, start, previous));

            int tagCount;
            int branchCount;
            Hash target;
            using (var primitive = await Repository.Factory.OpenPrimitiveAsync(path, fs, scope))
            {
                Mark("primitive-open", 1);
                branchCount = (await primitive.GetBranchHeadReferencesAsync()).Length +
                    (await primitive.GetRemoteBranchHeadReferencesAsync()).Length;
                Mark("primitive-branches", branchCount);
                var references = await primitive.GetTagReferencesAsync();
                tagCount = references.Length;
                Mark("primitive-tags", tagCount);
                var reference = await primitive.GetTagReferenceAsync(name);
                var tag = await primitive.GetTagAsync(reference);
                target = tag.Hash;
                Mark("primitive-lookup", tag.Message?.Length ?? 0);
                var resolved = await scope.WhenAll(default, references.Select(r => primitive.GetTagAsync(r)));
                Mark("primitive-resolve", resolved.Length);
                Total("primitive-before-dispose", tagCount);
            }
            Mark("primitive-dispose", 1);
            Total("primitive-total", tagCount);

            start = previous = Now();
            using (var repository = await Repository.Factory.OpenStructureAsync(path, fs, scope))
            {
                Mark("structured-open", repository.Tags.Count);
                var branches = repository.BranchesAll.Values.Sum(group => group.Length);
                var names = repository.Tags.Values.Count(_ => true);
                Mark("structured-enumerate", names + branches);
                if (names != tagCount || branches != branchCount)
                    throw new InvalidDataException("Reference counts differ.");
                var tag = repository.Tags[name];
                if (!tag.ObjectHash.Equals(target))
                    throw new InvalidDataException(name);
                if (tag.HasAnnotation)
                {
                    var first = await tag.GetAnnotationAsync();
                    Mark("annotation-first", first.Message?.Length ?? 0);
                    var second = await tag.GetAnnotationAsync();
                    Mark("annotation-repeat", second.Message?.Length ?? 0);
                }
                var annotations = await scope.WhenAll(default,
                    repository.Tags.Values.Where(t => t.HasAnnotation).Select(t => t.GetAnnotationAsync()));
                Mark("annotations-all", annotations.Sum(a => a.Message?.Length ?? 0));
                Total("structured-through-tags", tagCount);
                var head = await repository.Head!.GetHeadCommitAsync();
                var commits = new List<Commit> { head };
                while (commits.Count < depth && await commits[^1].GetPrimaryParentCommitAsync() is { } parent)
                    commits.Add(parent);
                Mark("history", commits.Count);
                Mark("inverse-first", head.Tags.Count);
                Mark("inverse-rest", commits.Skip(1).Sum(c => c.Tags.Count));
                Mark("inverse-repeat", commits.Sum(c => c.Tags.Count));
                if (file != "-")
                {
                    var root = await head.GetTreeRootAsync();
                    var entry = root.Children.OfType<TreeBlobEntry>().Single(e => e.Name == file);
                    Mark("tree", 1);
                    using var stream = await entry.OpenBlobAsync();
                    using var blob = new MemoryStream();
                    await stream.CopyToAsync(blob);
                    Mark("blob", (int)blob.Length);
                }
                Total("structured-before-dispose", tagCount);
            }
            Mark("structured-dispose", 1);
            Total("structured-total", tagCount);

            if (trace || sample >= 0)
            {
                process.Refresh();
                var peak = process.PeakWorkingSet64;
                foreach (var (operation, result, a, b) in steps)
                    Console.WriteLine($"{sample},{operation},{Stopwatch.GetElapsedTime(a.Time, b.Time).TotalMilliseconds:F6}," +
                        $"{b.Allocated-a.Allocated},{result},{b.Opens-a.Opens},{b.Lists-a.Lists},{b.Exists-a.Exists}," +
                        $"{b.IndexOpens-a.IndexOpens},{b.PackOpens-a.PackOpens},{b.Bytes-a.Bytes},{peak},{probe.Live}");
            }
        }
    }
}
#endif
