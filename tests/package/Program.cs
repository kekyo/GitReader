////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Repository = GitReader.Repository;

// Import only the type so extension methods cannot satisfy these calls.
var ct = CancellationToken.None;
using var primitive = await Repository.Factory.OpenPrimitiveAsync(path: args[0], ct: ct);
using var repository = await Repository.Factory.OpenStructureAsync(args[0]);
var head = repository.Head ?? throw new InvalidDataException("Missing HEAD.");
Task<GitReader.Structures.Commit> read = head.GetHeadCommitAsync(ct: ct);
var commit = await read;
var (hash, _, _, message) = commit;
var raw = await primitive.GetCommitAsync(commit: hash, ct: ct)
    ?? throw new InvalidDataException("Missing commit.");
var (id, tree, _, _, _, text) = raw;
var root = await commit.GetTreeRootAsync();
if (hash.Format != repository.ObjectFormat || primitive.ObjectFormat != repository.ObjectFormat ||
    hash.ByteLength != (hash.Format == GitReader.ObjectFormat.Sha256 ? 32 : 20) ||
    !GitReader.Hash.TryParse(hash.ToString(), repository.ObjectFormat, out var parsed) ||
    !parsed.Equals(new GitReader.Hash(id.HashCode, 0, repository.ObjectFormat)) ||
    !hash.Equals(id) || !tree.Equals(root.Hash) || message != text ||
    !repository.Branches.TryGetValue(head.Name, out var branch) || !branch.Head.Equals(id) ||
    !commit.Branches.Contains(branch) || !commit.Branches.Clone()[0].Equals(branch))
{
    throw new InvalidDataException("The two APIs returned different commit data.");
}
Console.WriteLine(hash);
