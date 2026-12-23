////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.IO;
using GitReader.Primitive;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Internal;

internal sealed class ReftableStack(ObjectFormat format)
{
    internal readonly ObjectFormat Format = format;
    public readonly Dictionary<string, ReferenceValue> References = new();
    private readonly HashSet<string> deleted = new();

    private readonly Dictionary<string, SortedDictionary<ulong, PrimitiveReflogEntry?>> logs = new();

    public PrimitiveReflogEntry[] ReadReflog(string name) =>
        logs.TryGetValue(name, out var entries) ?
            entries.Values.Where(value => value.HasValue).Select(value => value!.Value).ToArray() :
            Utilities.Empty<PrimitiveReflogEntry>();

    internal void AddLog(string name, ulong update, PrimitiveReflogEntry? entry)
    {
        if (!logs.TryGetValue(name, out var entries))
        {
            entries = new();
            logs.Add(name, entries);
        }
        // The same update may be rewritten or deleted in a newer table.
        if (!entries.ContainsKey(update))
        {
            entries.Add(update, entry);
        }
    }

    internal void AddReference(string name, ReferenceValue? value)
    {
        // Newest table first. A tombstone also shadows all earlier values.
        if (!References.ContainsKey(name) && !deleted.Contains(name))
        {
            if (value is { } reference)
            {
                References.Add(name, reference);
            }
            else
            {
                deleted.Add(name);
            }
        }
    }

    private static async Task<List<string>> ReadListAsync(
        string directory, IFileSystem fileSystem, CancellationToken ct)
    {
        var names = new List<string>();
        using var stream = await fileSystem.OpenAsync(fileSystem.Combine(directory, "tables.list"), false, ct);
        var reader = new AsyncTextReader(stream);
        while (await reader.ReadLineAsync(ct) is { } name)
        {
            ct.ThrowIfCancellationRequested();
            if (name.Length == 0)
            {
                continue;
            }
            if (name == "." || name == ".." || name.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
            {
                throw new InvalidDataException("Invalid reftable filename.");
            }
            names.Add(name);
        }
        return names;
    }

    public static async Task<ReftableStack> ReadAsync(
        string gitPath, IFileSystem fileSystem, BufferPool pool, ObjectFormat format, CancellationToken ct)
    {
        var directory = fileSystem.Combine(gitPath, "reftable");
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var stack = new ReftableStack(format);
            try
            {
                var names = await ReadListAsync(directory, fileSystem, ct);
                for (var i = names.Count - 1; i >= 0; i--)
                {
                    ct.ThrowIfCancellationRequested();
                    var path = fileSystem.Combine(directory, names[i]);
                    using var stream = await fileSystem.OpenAsync(path, true, ct);
                    await ReftableReader.ReadAsync(stream, pool, stack, ct);
                }
                return stack;
            }
            catch (IOException ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
                // Compaction may have replaced the list and removed an old
                // table. Discard this entire snapshot before reading it again.
                if (attempt >= 2)
                {
                    throw new InvalidDataException($"Missing reftable data in {directory}.", ex);
                }
            }
        }
    }
}
