// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0

#if NET10_0_OR_GREATER
using System.Diagnostics;
using GitReader;
using GitReader.IO;
using GitReader.Primitive;

internal static class ReadStress
{
    // The shell driver maintains only its disposable repositories. The request
    // file stops a reader after index lookup but before opening the old pack.
    private static async Task<int> RunRepositoryAsync(string path, TagFileSystem fs, LooseConcurrentScope scope,
        bool maintain, int round)
    {
        var ids = File.ReadAllLines(Path.Combine(path, "ids")).Select(Hash.Parse).ToArray();
        var data = File.ReadAllBytes(Path.Combine(path, "data"));
        var blob = Hash.Parse(File.ReadAllText(Path.Combine(path, "blob")).Trim());
        var name = Path.GetFileName(path);
        using var original = await Repository.Factory.OpenPrimitiveAsync(path, fs, scope);
        using var held = await original.OpenBlobAsync(blob);
        if (held.ReadByte() != data[0])
            throw new InvalidDataException(name);
        using var reader = await Repository.Factory.OpenPrimitiveAsync(path, fs, scope);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        fs.BeforePackOpen = (_, ct) =>
        {
            started.SetResult();
            return Task.Delay(Timeout.Infinite, ct);
        };
        var skipped = reader.GetCommitAsync(ids[0], cancel.Token);
        await started.Task;
        fs.BeforePackOpen = null;
        cancel.Cancel();
        try
        {
            await skipped;
            throw new InvalidDataException("Cancelled request completed.");
        }
        catch (OperationCanceledException) when (skipped.IsCanceled)
        {
            Console.Error.WriteLine($"{round} {name} cancelled {ids[0]}");
        }

        if (maintain)
        {
            fs.BeforePackOpen = async (pack, ct) =>
            {
                fs.BeforePackOpen = null;
                var request = Path.Combine(path, "maintenance");
                Console.Error.WriteLine($"{round} {name} before open {pack}");
                await File.WriteAllTextAsync(request, pack, ct);
                while (File.Exists(request))
                    await Task.Delay(25, ct);
                if (File.Exists(pack))
                    throw new InvalidDataException($"Old pack still exists: {pack}");
            };
        }
        var previousLists = fs.IndexLists;
        async Task ReadCommitAsync(int i)
        {
            var commit = await reader.GetCommitAsync(ids[i]);
            if (commit?.Message != $"{name}-{i}\n" || !commit.Value.Hash.Equals(ids[i]))
                throw new InvalidDataException($"{name} commit {i}");
        }
        await ReadCommitAsync(0);
        if (maintain && fs.IndexLists == previousLists)
            throw new InvalidDataException("Missing pack did not cause an index refresh.");

        var completed = 1;
        async Task ReadAsync(int i)
        {
            await Task.Yield();
            await ReadCommitAsync(i % 2 == 0 ? 0 : (i / 2) % ids.Length);
            using var stream = await reader.OpenBlobAsync(blob);
            var bytes = new byte[data.Length];
            var n = i % 2 == 0 ? stream.Read(bytes, 0, 41) : await stream.ReadAsync(bytes, 0, 97);
            await stream.ReadExactlyAsync(bytes.AsMemory(n));
            if (stream.ReadByte() != -1 || !bytes.AsSpan().SequenceEqual(data))
                throw new InvalidDataException($"{name} blob {i}");
            Interlocked.Increment(ref completed);
        }

        // Interleave a hot cached commit with more than 16 distinct entries.
        await scope.WhenAll(default, Enumerable.Range(0, ids.Length * 2).Select(ReadAsync));
        var rest = new byte[data.Length - 1];
        await held.ReadExactlyAsync(rest);
        if (!rest.AsSpan().SequenceEqual(data.AsSpan(1)) || held.ReadByte() != -1)
            throw new InvalidDataException($"{name} held blob");
        if (completed != 1 + ids.Length * 2)
            throw new InvalidDataException($"{name} incomplete batch");
        return completed;
    }

    internal static async Task RunAsync(string root, int seconds)
    {
        var repositories = Directory.GetDirectories(root).OrderBy(path => path, StringComparer.Ordinal).ToArray();
        if (repositories.Length == 0)
            throw new InvalidDataException("No repositories in the stress-test directory.");
        var degrees = new[] { 1, 2, 4, 8, 16, 0 };
        using var process = Process.GetCurrentProcess();
        var timer = Stopwatch.StartNew();
        Console.WriteLine("round,ms,degree,maintenance,completed,cancelled,index_lists,pack_opens,live,heap,handles,peak");
        var nextMaintenance = 0L;
        for (var round = 0; ; ++round)
        {
            var degree = degrees[round % degrees.Length];
            var maintain = timer.ElapsedMilliseconds >= nextMaintenance;
            if (maintain)
                nextMaintenance += 30000;
            var readers = repositories.Select(_ => new TagFileSystem()).ToArray();
            LooseConcurrentScope Scope() => degree == 0 ? LooseConcurrentScope.Default : new LooseConcurrentScope(degree);
            var tasks = repositories.Select((path, i) =>
                RunRepositoryAsync(path, readers[i], Scope(), maintain, round)).ToArray();
            var all = Task.WhenAll(tasks);
            using var watch = new CancellationTokenSource();
            if (await Task.WhenAny(all, Task.Delay(20000, watch.Token)) != all)
                Console.Error.WriteLine($"Waiting round {round}: {string.Join(" ", tasks.Select(task => task.Status))}");
            watch.Cancel();
            var completed = (await all).Sum();
            var heap = GC.GetTotalMemory(true);
            process.Refresh();
            Console.WriteLine($"{round},{timer.ElapsedMilliseconds},{degree},{(maintain ? 1 : 0)},{completed},{tasks.Length}," +
                $"{readers.Sum(fs => fs.IndexLists)},{readers.Sum(fs => fs.PackOpens)},{readers.Sum(fs => fs.Live)}," +
                $"{heap},{process.HandleCount},{process.PeakWorkingSet64}");
            if (readers.Any(fs => fs.Live != 0))
                throw new InvalidDataException("Live object streams after disposal.");
            if (round + 1 >= degrees.Length && timer.Elapsed.TotalSeconds >= seconds)
                break;
            if (seconds > 0)
                await Task.Delay(750);
        }
    }
}
#endif
