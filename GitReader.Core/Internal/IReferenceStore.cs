////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Primitive;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Internal;

internal readonly struct ReferenceValue
{
    public readonly Hash Hash;
    public readonly Hash? Peeled;
    public readonly string? Target;

    public ReferenceValue(Hash hash, Hash? peeled = null)
    {
        Hash = hash;
        Peeled = peeled;
        Target = null;
    }

    public ReferenceValue(string target)
    {
        Hash = default;
        Peeled = null;
        Target = target;
    }

    // HEAD and its log are private to a worktree. Its target normally isn't.
    public static bool IsShared(string name) =>
        name.StartsWith("refs/", StringComparison.Ordinal) &&
        !name.StartsWith("refs/bisect/", StringComparison.Ordinal) &&
        !name.StartsWith("refs/worktree/", StringComparison.Ordinal) &&
        !name.StartsWith("refs/rewritten/", StringComparison.Ordinal);
}

internal interface IReferenceStore
{
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    ValueTask<ReferenceValue?> ReadAsync(string gitPath, string name, CancellationToken ct);
    ValueTask<string[]> GetNamesAsync(string prefix, CancellationToken ct);
#else
    Task<ReferenceValue?> ReadAsync(string gitPath, string name, CancellationToken ct);
    Task<string[]> GetNamesAsync(string prefix, CancellationToken ct);
#endif
    Task<PrimitiveReflogEntry[]> ReadReflogAsync(string name, CancellationToken ct);
}
