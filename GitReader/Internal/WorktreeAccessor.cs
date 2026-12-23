////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Collections;
using GitReader.IO;
using GitReader.Primitive;
using GitReader.Structures;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Internal;

internal static class WorktreeAccessor
{
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    /// <summary>
    /// Gets primitive worktree information for the specified repository.
    /// </summary>
    /// <param name="repository">The repository to get worktrees from.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A ValueTask containing an array of primitive worktrees.</returns>
    public static async ValueTask<ReadOnlyArray<PrimitiveWorktree>> GetPrimitiveWorktreesAsync(
        Repository repository, CancellationToken ct)
#else
    /// <summary>
    /// Gets primitive worktree information for the specified repository.
    /// </summary>
    /// <param name="repository">The repository to get worktrees from.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A Task containing an array of primitive worktrees.</returns>
    public static async Task<ReadOnlyArray<PrimitiveWorktree>> GetPrimitiveWorktreesAsync(
        Repository repository, CancellationToken ct)
#endif
    {
        var worktrees = new List<PrimitiveWorktree>();

        // Add main worktree
        var mainWorktreePath = repository.fileSystem.GetDirectoryPath(repository.GitPath);
        
        worktrees.Add(new PrimitiveWorktree(
            repository,
            "(main)",
            mainWorktreePath,
            await repository.references.ReadAsync(repository.GitPath, "HEAD", ct) is { Target: null } ?
                WorktreeStatus.Detached : WorktreeStatus.Normal));

        // Get additional worktrees from worktrees directory
        var worktreesPath = repository.fileSystem.Combine(repository.GitPath, "worktrees");
        if (await repository.fileSystem.IsDirectoryExistsAsync(worktreesPath, ct))
        {
            var worktreeDirectories = await repository.fileSystem.GetDirectoryEntriesAsync(worktreesPath, ct);
            
            worktrees.AddRange((await repository.concurrentScope.WhenAll(ct,
                worktreeDirectories.Select((async worktreeDir =>
                {
                    if (await repository.fileSystem.IsDirectoryExistsAsync(worktreeDir, ct))
                    {
                        var worktreeName = repository.fileSystem.GetFileName(worktreeDir);
                        return await GetWorktreeInfoAsync(repository, worktreeDir, worktreeName, ct);
                    }
                    else
                    {
                        return null;
                    }
                })))).
                CollectValue(worktree => worktree));
        }

        return worktrees.ToArray();
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    /// <summary>
    /// Gets structured worktree information for the specified repository.
    /// </summary>
    /// <param name="repository">The structured repository to get worktrees from.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A ValueTask containing an array of structured worktrees.</returns>
    public static async ValueTask<ReadOnlyArray<Worktree>> GetStructuredWorktreesAsync(
        StructuredRepository repository, CancellationToken ct)
#else
    /// <summary>
    /// Gets structured worktree information for the specified repository.
    /// </summary>
    /// <param name="repository">The structured repository to get worktrees from.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A Task containing an array of structured worktrees.</returns>
    public static async Task<ReadOnlyArray<Worktree>> GetStructuredWorktreesAsync(
        StructuredRepository repository, CancellationToken ct)
#endif
    {
        var primitiveWorktrees = await GetPrimitiveWorktreesAsync(repository, ct);
        return await repository.concurrentScope.WhenAll(ct,
            primitiveWorktrees.Select((async worktree =>
            {
                var head = await GetWorktreeHeadAsync(worktree, ct);
                var branch = await GetWorktreeBranchAsync(worktree, ct);
                return new Worktree(worktree.Name, worktree.Path, head, branch, worktree.Status);
            })));
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    internal static async ValueTask<Hash?> GetWorktreeHeadAsync(
        PrimitiveWorktree worktree, CancellationToken ct)
#else
    internal static async Task<Hash?> GetWorktreeHeadAsync(
        PrimitiveWorktree worktree, CancellationToken ct)
#endif
    {
        var result = await RepositoryAccessor.ReadHashAsync(
            worktree.Repository, "HEAD", ct, worktree.WorktreeDir ?? worktree.Repository.GitPath);
        return result?.Hash;
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    internal static async ValueTask<string?> GetWorktreeBranchAsync(
        PrimitiveWorktree worktree, CancellationToken ct)
#else
    internal static async Task<string?> GetWorktreeBranchAsync(
        PrimitiveWorktree worktree, CancellationToken ct)
#endif
    {
        var head = await worktree.Repository.references.ReadAsync(
            worktree.WorktreeDir ?? worktree.Repository.GitPath, "HEAD", ct);
        return head?.Target is { } target && target.StartsWith("refs/heads/", StringComparison.Ordinal) ?
            target.Substring(11) : null;
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    private static async ValueTask<PrimitiveWorktree?> GetWorktreeInfoAsync(
        Repository repository, string worktreeDir, string worktreeName, CancellationToken ct)
#else
    private static async Task<PrimitiveWorktree?> GetWorktreeInfoAsync(
        Repository repository, string worktreeDir, string worktreeName, CancellationToken ct)
#endif
    {
        try
        {
            // Read gitdir file to get worktree path
            var gitdirPath = repository.fileSystem.Combine(worktreeDir, "gitdir");
            if (!await repository.fileSystem.IsFileExistsAsync(gitdirPath, ct))
            {
                return null;
            }

            using var fs = await repository.fileSystem.OpenAsync(gitdirPath, false, ct);
            var tr = new AsyncTextReader(fs);
            var worktreePath = (await tr.ReadToEndAsync(ct)).Trim();
            
            if (string.IsNullOrEmpty(worktreePath))
            {
                return null;
            }

            // If gitdir points to a .git file, get the parent directory
            if (repository.fileSystem.GetFileName(worktreePath) == ".git")
            {
                worktreePath = repository.fileSystem.GetDirectoryPath(worktreePath);
            }

            // Check if worktree path exists
            if (!await repository.fileSystem.IsDirectoryExistsAsync(worktreePath, ct))
            {
                return new PrimitiveWorktree(
                    repository,
                    worktreeName,
                    worktreePath,
                    WorktreeStatus.Prunable,
                    worktreeDir);
            }

            // Check if worktree is locked
            var lockedPath = repository.fileSystem.Combine(worktreeDir, "locked");
            var isLocked = await repository.fileSystem.IsFileExistsAsync(lockedPath, ct);

            // Determine status
            var status = WorktreeStatus.Normal;
            if (isLocked)
            {
                status = WorktreeStatus.Locked;
            }
            else if (await repository.references.ReadAsync(worktreeDir, "HEAD", ct) is { Target: null })
            {
                // Direct hash (detached HEAD)
                status = WorktreeStatus.Detached;
            }

            return new PrimitiveWorktree(
                repository,
                worktreeName,
                worktreePath,
                status,
                worktreeDir);
        }
        catch (IOException)
        {
            // A linked worktree can be removed during enumeration.
            return null;
        }
    }

    // Legacy methods for compatibility (removed since they're no longer needed)
} 