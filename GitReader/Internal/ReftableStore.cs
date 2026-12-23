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
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Internal;

internal sealed class ReftableStore : IReferenceStore
{
    private readonly Repository repository;
    private readonly ReftableStack common;
    private readonly ReftableStack current;
    private readonly Dictionary<string, ReftableStack> worktrees = new();

    private ReftableStore(Repository repository, ReftableStack common, ReftableStack current)
    {
        this.repository = repository;
        this.common = common;
        this.current = current;
    }

    public static async Task<ReftableStore> OpenAsync(Repository repository, CancellationToken ct)
    {
        var common = await ReftableStack.ReadAsync(
            repository.GitPath, repository.fileSystem, repository.pool, repository.ObjectFormat, ct);
        var current = repository.WorktreeGitPath == repository.GitPath ? common :
            await ReftableStack.ReadAsync(
                repository.WorktreeGitPath, repository.fileSystem, repository.pool, repository.ObjectFormat, ct);
        return new(repository, common, current);
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public async ValueTask<ReferenceValue?> ReadAsync(
#else
    public async Task<ReferenceValue?> ReadAsync(
#endif
        string gitPath, string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var stack = ReferenceValue.IsShared(name) || gitPath == repository.GitPath ? common :
            gitPath == repository.WorktreeGitPath ? current :
            await ReadWorktreeAsync(gitPath, ct);
        return stack.References.TryGetValue(name, out var value) ? value : null;
    }

    // Only enumerate other worktree stacks when requested. Keep the same
    // snapshot for status, branch name and commit, even if HEAD changes.
    private async Task<ReftableStack> ReadWorktreeAsync(string gitPath, CancellationToken ct)
    {
        lock (worktrees)
        {
            if (worktrees.TryGetValue(gitPath, out var cached))
            {
                return cached;
            }
        }
        var stack = await ReftableStack.ReadAsync(gitPath, repository.fileSystem, repository.pool, repository.ObjectFormat, ct);
        lock (worktrees)
        {
            if (worktrees.TryGetValue(gitPath, out var cached))
            {
                return cached;
            }
            return worktrees[gitPath] = stack;
        }
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public ValueTask<string[]> GetNamesAsync(string prefix, CancellationToken ct)
#else
    public Task<string[]> GetNamesAsync(string prefix, CancellationToken ct)
#endif
    {
        ct.ThrowIfCancellationRequested();
        var names = common.References.Keys.
            Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
        return new(names);
#else
        return Utilities.FromResult(names);
#endif
    }

    public Task<PrimitiveReflogEntry[]> ReadReflogAsync(string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Utilities.FromResult((ReferenceValue.IsShared(name) ? common : current).ReadReflog(name));
    }
}
