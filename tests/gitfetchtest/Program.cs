////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader;
using GitReader.Fetch;
using GitReader.Structures;
using System;
using System.IO;
using System.Linq;

if (args[0] == "clone")
{
    var options = new CloneOptions
    {
        Checkout = args.Contains("--checkout"),
        Depth = args.FirstOrDefault(x => x.StartsWith("--depth=")) is { } depth ?
            int.Parse(depth.Substring(8)) : null,
        Branch = args.FirstOrDefault(x => x.StartsWith("--branch="))?.Substring(9),
        SingleBranch = args.Contains("--single")
    };
    var url = new Uri(args[1]);
    using Repository cloned = args.Contains("--primitive") ?
        await Repository.Factory.ClonePrimitiveAsync(url, args[2], options) :
        await Repository.Factory.CloneStructureAsync(url, args[2], options);
    if (options.Checkout && cloned is StructuredRepository working)
    {
        var status = await working.GetWorkingDirectoryStatusAsync();
        if (status.StagedFiles.Count + status.UnstagedFiles.Count + status.UntrackedFiles.Count != 0)
            throw new InvalidDataException("Checkout has changes.");
    }
    Console.WriteLine(cloned.ObjectFormat);
    return;
}

if (args[0] == "fetch")
{
    await Repository.Factory.FetchAsync(args[1]);
    return;
}

if (args[0] == "export")
{
    using var repository = await Repository.Factory.OpenStructureAsync(args[1]);
    var selected = await repository.GetCommitAsync(Hash.Parse(args[2])) ?? throw new InvalidDataException();
    await selected.ExportAsync(args[3]);
    return;
}

if (args[0] == "read")
{
    using var repository = await Repository.Factory.OpenStructureAsync(args[1]);
    foreach (var branch in repository.Branches.Values)
        Console.WriteLine($"branch {branch.Name} {branch.Head}");
    foreach (var tag in repository.Tags.Values)
        Console.WriteLine($"tag {tag.Name}");
    using var primitive = await Repository.Factory.OpenPrimitiveAsync(args[1]);
    Commit? commit = await repository.Head!.GetHeadCommitAsync();
    while (commit != null)
    {
        Console.WriteLine($"commit {commit.Hash}");
        var raw = await primitive.GetCommitAsync(commit.Hash) ?? throw new InvalidDataException();
        var tree = await primitive.GetTreeAsync(raw.TreeRoot);
        if (!(await commit.GetTreeRootAsync()).Hash.Equals(tree.Hash))
            throw new InvalidDataException();
        commit = await commit.GetPrimaryParentCommitAsync();
    }
    return;
}

if (args[0] == "blob")
{
    using var repository = await Repository.Factory.OpenPrimitiveAsync(args[1]);
    using var blob = await repository.OpenBlobAsync(Hash.Parse(args[2]));
    await blob.CopyToAsync(Console.OpenStandardOutput());
    return;
}

var remote = await Repository.Factory.GetRemoteAsync(new Uri(args[0]));
Console.WriteLine($"HEAD {remote.DefaultBranch} {remote.ObjectFormat}");
foreach (var branch in remote.Branches)
    Console.WriteLine($"branch {branch.Name} {branch.Hash}");
foreach (var tag in remote.Tags)
    Console.WriteLine($"tag {tag.Name} {tag.Hash} {tag.Peeled}");
