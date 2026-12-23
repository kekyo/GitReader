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
using System;

var remote = await Repository.Factory.GetRemoteAsync(new Uri(args[0]));
Console.WriteLine($"HEAD {remote.DefaultBranch} {remote.ObjectFormat}");
foreach (var branch in remote.Branches)
    Console.WriteLine($"branch {branch.Name} {branch.Hash}");
foreach (var tag in remote.Tags)
    Console.WriteLine($"tag {tag.Name} {tag.Hash} {tag.Peeled}");
