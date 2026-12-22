// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0

#if NET10_0_OR_GREATER
using GitReader.Primitive;
using GitReader.Structures;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace GitReader;

internal static class Manifest
{
    // Emit git ls-tree -rtz records in tree order. Never write repository paths
    // to the filesystem. Copy a bounded sample of blobs by object ID only.
    internal static async Task ReadAsync(string path, string id, string samples)
    {
        using var primitive = await Repository.Factory.OpenPrimitiveAsync(path);
        using var structured = await Repository.Factory.OpenStructureAsync(path);
        var commit = await structured.GetCommitAsync(id);
        var raw = (await primitive.GetCommitAsync(id))!.Value;
        var root = await commit!.GetTreeRootAsync();
        if (!root.Hash.Equals(raw.TreeRoot) || !root.CommitHash.Equals(raw.Hash))
            throw new InvalidDataException($"Root {root.Hash} from {root.CommitHash}, expected {raw.TreeRoot} from {raw.Hash}");
        Directory.CreateDirectory(samples);
        File.WriteAllText(samples + ".root", $"{root.Hash} {root.CommitHash}");
        using var selected = File.CreateText(samples + ".paths");
        var files = 0;
        var links = 0;

        async Task VisitAsync(Hash tree, TreeEntry[] children, string prefix)
        {
            var entries = (await primitive.GetTreeAsync(tree)).Children;
            if (entries.Count != children.Length)
                throw new InvalidDataException($"Child count differs at {tree} {prefix}");
            for (var i = 0; i < children.Length; i++)
            {
                var entry = entries[i];
                var child = children[i];
                var name = prefix + entry.Name;
                if (!entry.Hash.Equals(child.Hash) || entry.Name != child.Name ||
                    ((int)entry.Modes & 0x1ff) != (int)child.Modes)
                    throw new InvalidDataException(name);
                var mode = Convert.ToString((int)entry.Modes, 8).PadLeft(6, '0');
                // git ls-tree canonicalizes regular files, e.g. the initial
                // git/git tree stores 100664 but ls-tree reports 100644.
                if (entry.SpecialModes == PrimitiveSpecialModes.Blob)
                {
                    var canonical = (entry.Modes & PrimitiveModeFlags.OwnerExecute) != 0 ? "100755" : "100644";
                    if (canonical != mode)
                        Console.Error.WriteLine($"{tree} {name}: {mode} -> {canonical}");
                    mode = canonical;
                }
                var type = child switch
                {
                    TreeDirectoryEntry => "tree",
                    TreeSubModuleEntry => "commit",
                    TreeBlobEntry => "blob",
                    _ => throw new InvalidDataException(name),
                };
                Console.Write($"{mode} {type} {entry.Hash}\t{name}\0");
                if (child is TreeDirectoryEntry directory)
                    await VisitAsync(entry.Hash, directory.Children, name + "/");
                else if (child is TreeBlobEntry blob && (mode == "120000" ? ++links <= 4 : ++files <= 16))
                {
                    using var a = await primitive.OpenBlobAsync(entry.Hash);
                    using var b = await blob.OpenBlobAsync();
                    using var output = File.Create(Path.Combine(samples, entry.Hash.ToString()));
                    var buffer = new byte[65536];
                    var other = new byte[buffer.Length];
                    int n;
                    while ((n = await a.ReadAsync(buffer)) != 0)
                    {
                        await b.ReadExactlyAsync(other.AsMemory(0, n));
                        if (!buffer.AsSpan(0, n).SequenceEqual(other.AsSpan(0, n)))
                            throw new InvalidDataException(name);
                        await output.WriteAsync(buffer.AsMemory(0, n));
                    }
                    if (b.ReadByte() != -1)
                        throw new InvalidDataException(name);
                    selected.Write($"{entry.Hash}\t{name}\0");
                }
            }
        }

        await VisitAsync(root.Hash, root.Children, "");
    }
}
#endif
