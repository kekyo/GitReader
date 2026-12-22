// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0

#if NET10_0_OR_GREATER
using GitReader.Primitive;
using GitReader.Structures;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace GitReader;

internal static class Graph
{
    // Keep parent order and message whitespace. Only normalize the sign of zero
    // (DateTimeOffset has no negative zero) and the API's spacing of identities.
    private static string Identity(string value)
    {
        var raw = string.Join(" ", value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return raw.EndsWith(" -0000", StringComparison.Ordinal) ? raw[..^5] + "+0000" : raw;
    }

    private static void Write(string id, string tree, string parents,
        string author, string committer, string message) =>
        Console.WriteLine($"{id}\t{tree}\t{parents}\t{Identity(author)}\t{Identity(committer)}\t" +
            Convert.ToBase64String(Encoding.UTF8.GetBytes(message)));

    // Git supplies the expected object bytes independently of GitReader's parser.
    internal static void ReadGit()
    {
        using var stream = new BufferedStream(Console.OpenStandardInput());
        while (stream.ReadByte() is var first && first != -1)
        {
            var header = new StringBuilder();
            for (int ch = first; ch != '\n'; ch = stream.ReadByte())
            {
                if (ch < 0 || header.Length > 100)
                    throw new InvalidDataException("Invalid git cat-file header.");
                header.Append((char)ch);
            }
            var fields = header.ToString().Split(' ');
            if (fields.Length != 3 || fields[1] != "commit")
                throw new InvalidDataException(header.ToString());
            var bytes = new byte[int.Parse(fields[2])];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != '\n')
                throw new InvalidDataException(fields[0]);
            var body = Encoding.UTF8.GetString(bytes);
            var separator = body.IndexOf("\n\n", StringComparison.Ordinal);
            var lines = body[..separator].Split('\n');
            string Header(string key) =>
                lines.First(l => l.StartsWith(key, StringComparison.Ordinal))[key.Length..];
            Write(fields[0], Header("tree "),
                string.Join(" ", lines.Where(l => l.StartsWith("parent ", StringComparison.Ordinal))
                    .Select(l => l[7..])), Header("author "), Header("committer "), body[(separator + 2)..]);
        }
    }

    internal static async Task ReadAsync(string path, string roots)
    {
        using var repository = await Repository.Factory.OpenPrimitiveAsync(path);
        using var structured = await Repository.Factory.OpenStructureAsync(path);
        var seen = new HashSet<Hash>();
        var pending = new Queue<Commit>();
        foreach (var id in File.ReadLines(roots).Select(Hash.Parse))
            if (seen.Add(id))
                pending.Enqueue(await structured.GetCommitAsync(id) ?? throw new InvalidDataException(id.ToString()));

        async Task<(PrimitiveCommit, Commit[])> ReadBothAsync(Commit commit)
        {
            var raw = await repository.GetCommitAsync(commit.Hash) ?? throw new InvalidDataException(commit.Hash.ToString());
            var parents = await commit.GetParentCommitsAsync();
            if (!raw.Hash.Equals(commit.Hash) || !raw.Author.Equals(commit.Author) ||
                !raw.Committer.Equals(commit.Committer) || raw.Message != commit.GetMessage() ||
                !raw.Parents.SequenceEqual(parents.Select(p => p.Hash)))
                throw new InvalidDataException($"Commit APIs differ at {commit.Hash}.");
            return (raw, parents);
        }

        // Traverse from the tips independently. Never take the list of parents from Git.
        while (pending.Count > 0)
        {
            var batch = new Task<(PrimitiveCommit, Commit[])>[Math.Min(16, pending.Count)];
            for (var i = 0; i < batch.Length; i++)
                batch[i] = ReadBothAsync(pending.Dequeue());
            foreach (var (commit, parents) in await Task.WhenAll(batch))
            {
                Write(commit.Hash.ToString(), commit.TreeRoot.ToString(), string.Join(" ", commit.Parents),
                    commit.Author.RawFormat, commit.Committer.RawFormat, commit.Message);
                foreach (var parent in parents)
                    if (seen.Add(parent.Hash))
                        pending.Enqueue(parent);
            }
        }
    }
}
#endif
