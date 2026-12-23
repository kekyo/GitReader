////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

namespace GitReader.Fetch;

/// <summary>Settings for a new local repository.</summary>
public sealed class CloneOptions
{
    /// <summary>Initial local branch without refs/heads/. Defaults to the remote symbolic HEAD.</summary>
    public string? Branch { get; set; }

    /// <summary>Download only the chosen branch and tags included with its history.</summary>
    public bool SingleBranch { get; set; }

    /// <summary>Positive history depth for the selected branches. Null requests all history.</summary>
    /// <remarks>Set SingleBranch separately to limit the number of branch tips.</remarks>
    public int? Depth { get; set; }

    /// <summary>Also materialize the initial commit and write the Git index. Defaults to false.</summary>
    /// <remarks>Symbolic links, submodules, filters and text conversions are unsupported.</remarks>
    public bool Checkout { get; set; }

    /// <summary>Communication, progress and resource limits.</summary>
    public FetchOptions Transfer { get; set; } = new();
}
