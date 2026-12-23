////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using System.Collections.Generic;

namespace GitReader.Fetch;

/// <summary>A branch or tag advertised by the server.</summary>
public sealed class RemoteReference
{
    internal RemoteReference(string name, Hash hash, Hash? peeled)
    {
        Name = name;
        Hash = hash;
        Peeled = peeled;
    }

    /// <summary>Branch or tag name without the namespace prefix.</summary>
    public string Name { get; }

    /// <summary>Object ID at the reference.</summary>
    public Hash Hash { get; }

    /// <summary>Target of an annotated tag when supplied by the server.</summary>
    public Hash? Peeled { get; }
}

/// <summary>A snapshot of the server's references. No pack has been downloaded.</summary>
public sealed class RemoteRepository
{
    internal RemoteRepository(ObjectFormat format, string? branch,
        List<RemoteReference> branches, List<RemoteReference> tags)
    {
        ObjectFormat = format;
        DefaultBranch = branch;
        Branches = branches.AsReadOnly();
        Tags = tags.AsReadOnly();
    }

    /// <summary>Object ID format negotiated with the server.</summary>
    public ObjectFormat ObjectFormat { get; }

    /// <summary>Symbolic HEAD branch, including an unborn branch, or null if unknown.</summary>
    public string? DefaultBranch { get; }

    /// <summary>Advertised branches.</summary>
    public IReadOnlyList<RemoteReference> Branches { get; }

    /// <summary>Advertised tags.</summary>
    public IReadOnlyList<RemoteReference> Tags { get; }
}
