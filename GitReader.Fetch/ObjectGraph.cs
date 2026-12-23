////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Internal;
using GitReader.Primitive;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Fetch;

internal static class ObjectGraph
{
    // Validate reachability independently of the pack checksum. A valid pack
    // can still omit a referenced object or contain the wrong type.
    internal static async Task CheckAsync(Repository repository, IEnumerable<RemoteReference> branches,
        IEnumerable<RemoteReference> tags, CancellationToken ct)
    {
        var seen = new Dictionary<Hash, ObjectTypes>();
        var pending = new Stack<(Hash Id, ObjectTypes Type)>();
        foreach (var branch in branches)
            pending.Push((branch.Hash, ObjectTypes.Commit));
        foreach (var tag in tags)
        {
            var id = tag.Hash;
            var type = await repository.objectAccessor.GetObjectTypeAsync(id, ct) ??
                throw new InvalidDataException("Missing tag target.");
            var chain = new HashSet<Hash>();
            while (type == ObjectTypes.Tag)
            {
                if (!chain.Add(id))
                    throw new InvalidDataException("Circular tag.");
                var annotation = await RepositoryAccessor.ReadTagAsync(repository, id, tag.Name, ct, false) ??
                    throw new InvalidDataException("Missing tag.");
                if (annotation.Hash.Equals(id))
                    throw new InvalidDataException("Incorrect tag target type.");
                id = annotation.Hash;
                type = annotation.Type;
            }
            if (tag.Peeled is { } peeled && !peeled.Equals(id))
                throw new InvalidDataException("Incorrect peeled tag.");
            pending.Push((id, type));
        }
        while (pending.Count != 0)
        {
            ct.ThrowIfCancellationRequested();
            var (id, expected) = pending.Pop();
            if (seen.TryGetValue(id, out var previous))
            {
                if (previous != expected)
                    throw new InvalidDataException("Conflicting object types.");
                continue;
            }
            seen.Add(id, expected);
            switch (expected)
            {
                case ObjectTypes.Commit:
                    var commit = await RepositoryAccessor.ReadCommitAsync(repository, id, ct) ??
                        throw new InvalidDataException($"Missing commit {id}.");
                    foreach (var parent in commit.Parents)
                        pending.Push((parent, ObjectTypes.Commit));
                    pending.Push((commit.TreeRoot, ObjectTypes.Tree));
                    break;
                case ObjectTypes.Tree:
                    var tree = await RepositoryAccessor.ReadTreeAsync(repository, id, ct);
                    foreach (var child in tree.Children)
                    {
                        if (child.SpecialModes == PrimitiveSpecialModes.SubModule)
                            continue;
                        var type = child.SpecialModes == PrimitiveSpecialModes.Directory ?
                            ObjectTypes.Tree : ObjectTypes.Blob;
                        pending.Push((child.Hash, type));
                    }
                    break;
                case ObjectTypes.Blob:
                    if (await repository.objectAccessor.GetObjectTypeAsync(id, ct) != ObjectTypes.Blob)
                        throw new InvalidDataException($"Missing blob {id}.");
                    break;
                default:
                    throw new InvalidDataException("Invalid object type.");
            }
        }
    }
}
