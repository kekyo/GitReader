////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Collections;
using GitReader.Internal;
using GitReader.IO;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Primitive;

/// <summary>
/// Represents a primitive Git repository that provides low-level access to Git objects and operations.
/// </summary>
public sealed class PrimitiveRepository : Repository
{
    /// <summary>
    /// Initializes a new instance of the PrimitiveRepository class.
    /// </summary>
    /// <param name="gitPath">The path to the Git repository.</param>
    /// <param name="alternativePaths">Alternative paths to try when accessing the repository.</param>
    /// <param name="fileSystem">The file system implementation to use.</param>
    /// <param name="concurrentScope">Concurrent scope.</param>
    internal PrimitiveRepository(
        string gitPath,
        string[] alternativePaths,
        IFileSystem fileSystem,
        IConcurrentScope concurrentScope) :
        base(gitPath, alternativePaths, fileSystem, concurrentScope)
    {
    }

    internal static async Task<PrimitiveRepository> OpenAsync(
        string repositoryPath,
        string[] alternativePaths,
        IFileSystem fileSystem,
        IConcurrentScope concurrentScope,
        CancellationToken ct)
    {
        var repository = new PrimitiveRepository(
            repositoryPath, alternativePaths, fileSystem, concurrentScope);

        try
        {
            await RepositoryAccessor.InitializeAsync(repository, ct);

            return repository;
        }
        catch
        {
            repository.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the current head reference from the repository.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns the current head reference, or null if not found.</returns>
    public Task<PrimitiveReference?> GetCurrentHeadReferenceAsync(
        CancellationToken ct = default) =>
        RepositoryAccessor.GetCurrentHeadReferenceAsync(this, ct);

    /// <summary>
    /// Gets the head reference for the specified branch.
    /// </summary>
    /// <param name="branchName">The name of the branch.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>The local branch head, or the remote branch head if no local branch has this name.</returns>
    /// <exception cref="ArgumentException">No local or remote branch has this name.</exception>
    public async Task<PrimitiveReference> GetBranchHeadReferenceAsync(
        string branchName, CancellationToken ct = default)
    {
        var path = $"refs/heads/{branchName}";
        var remotePath = $"refs/remotes/{branchName}";
        var (results, remoteResults) = await this.concurrentScope.Join(
            RepositoryAccessor.ReadHashAsync(this, path, ct),
            RepositoryAccessor.ReadHashAsync(this, remotePath, ct));
        return results is { } r ?
            new PrimitiveReference(branchName, path, r.Hash) :
            remoteResults is { } rr ?
            new PrimitiveReference(branchName, remotePath, rr.Hash) :
            throw new ArgumentException($"Could not find a branch: {branchName}");
    }

    /// <summary>
    /// Gets all head references for the specified branch (including remote branches).
    /// </summary>
    /// <param name="branchName">The name of the branch.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>Matching local and remote branch heads, or an empty array if neither exists.</returns>
    public async Task<PrimitiveReference[]> GetBranchAllHeadReferenceAsync(
        string branchName, CancellationToken ct = default)
    {
        var path = $"refs/heads/{branchName}";
        var remotePath = $"refs/remotes/{branchName}";
        var (results, remoteResults) = await this.concurrentScope.Join(
            RepositoryAccessor.ReadHashAsync(this, path, ct),
            RepositoryAccessor.ReadHashAsync(this, remotePath, ct));
        return (results is { } r ?
            [ new PrimitiveReference(branchName, path, r.Hash) ] : Utilities.Empty<PrimitiveReference>()).
            Concat(remoteResults is { } rr ?
                [ new PrimitiveReference(branchName, remotePath, rr.Hash) ] : Utilities.Empty<PrimitiveReference>()).
            ToArray();
    }

    /// <summary>
    /// Gets the tag reference for the specified tag name.
    /// </summary>
    /// <param name="tagName">The name of the tag.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns the tag reference.</returns>
    /// <exception cref="ArgumentException">No tag has this name.</exception>
    public async Task<PrimitiveTagReference> GetTagReferenceAsync(
        string tagName, CancellationToken ct = default)
    {
        var relativePathOrLocation = $"refs/tags/{tagName}";
        var results = await RepositoryAccessor.ReadHashAsync(
            this, relativePathOrLocation, ct);
        return results is { } r ?
            new PrimitiveTagReference(tagName, relativePathOrLocation, r.Hash, r.Peeled) :
            throw new ArgumentException($"Could not find a tag: {tagName}");
    }

    /// <summary>
    /// Gets a commit by its hash from the repository.
    /// </summary>
    /// <param name="commit">The commit hash to retrieve.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns the commit, or null if not found.</returns>
    /// <exception cref="InvalidDataException">The object exists but is not a valid commit.</exception>
    /// <exception cref="ArgumentException">The ID format differs from this repository's format.</exception>
    public Task<PrimitiveCommit?> GetCommitAsync(
        Hash commit, CancellationToken ct = default) =>
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
        RepositoryAccessor.ReadCommitAsync(this, commit, ct).AsTask();
#else
        RepositoryAccessor.ReadCommitAsync(this, commit, ct);
#endif

    /// <summary>
    /// Gets a tag from the specified tag reference.
    /// </summary>
    /// <param name="tag">The tag reference.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns the primitive tag.</returns>
    /// <exception cref="System.IO.InvalidDataException">A required tag object is missing or invalid.</exception>
    public Task<PrimitiveTag> GetTagAsync(
        PrimitiveTagReference tag, CancellationToken ct = default) =>
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
        RepositoryAccessor.ResolveTagAsync(this, tag, ct).AsTask();
#else
        RepositoryAccessor.ResolveTagAsync(this, tag, ct);
#endif

    /// <summary>
    /// Gets all branch head references from the repository.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns an array of branch head references.</returns>
    public Task<PrimitiveReference[]> GetBranchHeadReferencesAsync(
        CancellationToken ct = default) =>
        RepositoryAccessor.ReadReferencesAsync(this, ReferenceTypes.Branches, ct);

    /// <summary>
    /// Gets all remote branch head references from the repository.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns an array of remote branch head references.</returns>
    public Task<PrimitiveReference[]> GetRemoteBranchHeadReferencesAsync(
        CancellationToken ct = default) =>
        RepositoryAccessor.ReadReferencesAsync(this, ReferenceTypes.RemoteBranches, ct);

    /// <summary>
    /// Gets all tag references from the repository.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns an array of tag references.</returns>
    public Task<PrimitiveTagReference[]> GetTagReferencesAsync(
        CancellationToken ct = default) =>
        RepositoryAccessor.ReadTagReferencesAsync(this, ct);

    /// <summary>
    /// Gets all branch head references that point to the specified commit.
    /// </summary>
    /// <param name="commitHash">The commit hash to find related branches for.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns an array of related branch head references.</returns>
    public async Task<PrimitiveReference[]> GetRelatedBranchHeadReferencesAsync(
        Hash commitHash, CancellationToken ct = default)
    {
        // Get both local and remote branches in parallel
        var (localBranches, remoteBranches) = await this.concurrentScope.Join(
            RepositoryAccessor.ReadReferencesAsync(this, ReferenceTypes.Branches, ct),
            RepositoryAccessor.ReadReferencesAsync(this, ReferenceTypes.RemoteBranches, ct));

        // Extract branch references that point to the specified commit hash
        return localBranches.
            Where(branch => branch.Target.Equals(commitHash)).
            Concat(remoteBranches.Where(branch => branch.Target.Equals(commitHash))).
            ToArray();
    }

    /// <summary>
    /// Gets all tag references that point to the specified commit.
    /// </summary>
    /// <param name="commitHash">The commit hash to find related tags for.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns an array of related tag references.</returns>
    public async Task<PrimitiveTagReference[]> GetRelatedTagReferencesAsync(
        Hash commitHash, CancellationToken ct = default)
    {
        // Get all tag references
        var allTagReferences = await RepositoryAccessor.ReadTagReferencesAsync(this, ct);

        // Filter tags that point to the specified commit
        var relatedTags = await this.concurrentScope.WhenAll(ct,
            allTagReferences.Select(async tagReference =>
            {
                // If we have peeled-tag information available, use it for efficient comparison
                if (tagReference.CommitHash is { } commitTarget)
                {
                    return commitTarget.Equals(commitHash) ?
                        tagReference : (PrimitiveTagReference?)null;
                }

                // For lightweight tags or when peeled-tag info is not available,
                // we need to check if ObjectOrCommitHash directly points to our commit
                if (tagReference.ObjectOrCommitHash.Equals(commitHash))
                {
                    return tagReference;
                }

                // For annotated tags without peeled-tag info, we need to read the tag object
                // to determine the actual commit it points to
                var primitiveTag = await RepositoryAccessor.ResolveTagAsync(this, tagReference, ct);

                return primitiveTag.Hash.Equals(commitHash) ?
                    tagReference : (PrimitiveTagReference?)null;
            }));

        return relatedTags.
            Where(tag => tag.HasValue).
            Select(tag => tag!.Value).
            ToArray();
    }

    /// <summary>
    /// Gets all tags that point to the specified commit.
    /// </summary>
    /// <param name="commitHash">The commit hash to find related tags for.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns an array of related tags.</returns>
    public async Task<PrimitiveTag[]> GetRelatedTagsAsync(
        Hash commitHash, CancellationToken ct = default)
    {
        // Get all tag references
        var allTagReferences = await RepositoryAccessor.ReadTagReferencesAsync(this, ct);

        // Filter tags that point to the specified commit
        var relatedTags = await this.concurrentScope.WhenAll(ct,
            allTagReferences.Select(async tagReference =>
            {
                // If we have peeled-tag information available, use it for efficient comparison
                if (tagReference.CommitHash is { } commitTarget)
                {
                    if (commitTarget.Equals(commitHash))
                    {
                        // Need to get the actual tag object
                        return await RepositoryAccessor.ResolveTagAsync(this, tagReference, ct);
                    }
                    return (PrimitiveTag?)null;
                }

                // For lightweight tags or when peeled-tag info is not available,
                // we need to check if ObjectOrCommitHash directly points to our commit
                if (tagReference.ObjectOrCommitHash.Equals(commitHash))
                {
                    return await RepositoryAccessor.ResolveTagAsync(this, tagReference, ct);
                }

                // For annotated tags without peeled-tag info, we need to read the tag object
                // to determine the actual commit it points to
                var primitiveTag = await RepositoryAccessor.ResolveTagAsync(this, tagReference, ct);

                return primitiveTag.Hash.Equals(commitHash) ?
                    primitiveTag : (PrimitiveTag?)null;
            }));

        return relatedTags.
            Where(tag => tag.HasValue).
            Select(tag => tag!.Value).
            ToArray();
    }

    /// <summary>
    /// Gets all stashes from the repository.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns an array of stash reflog entries.</returns>
    public Task<PrimitiveReflogEntry[]> GetStashesAsync(
        CancellationToken ct = default) =>
        RepositoryAccessor.ReadStashesAsync(this, ct);

    /// <summary>
    /// Gets reflog entries related to the specified reference.
    /// </summary>
    /// <param name="reference">The reference to get reflog entries for.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns an array of reflog entries.</returns>
    public Task<PrimitiveReflogEntry[]> GetRelatedReflogsAsync(
        PrimitiveReference reference,
        CancellationToken ct = default) =>
        RepositoryAccessor.ReadReflogEntriesAsync(this, reference, ct);

    /// <summary>
    /// Gets a tree by its hash from the repository.
    /// </summary>
    /// <param name="tree">The tree hash to retrieve.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns the primitive tree.</returns>
    /// <exception cref="InvalidDataException">The tree is missing or invalid.</exception>
    public Task<PrimitiveTree> GetTreeAsync(
        Hash tree,
        CancellationToken ct = default) =>
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
        RepositoryAccessor.ReadTreeAsync(this, tree, ct).AsTask();
#else
        RepositoryAccessor.ReadTreeAsync(this, tree, ct);
#endif

    /// <summary>
    /// Opens a blob stream by its hash from the repository.
    /// </summary>
    /// <param name="blob">The blob hash to open.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns a stream for reading the blob content.</returns>
    /// <exception cref="InvalidDataException">The object is missing or is not a blob.</exception>
    public Task<Stream> OpenBlobAsync(
        Hash blob,
        CancellationToken ct = default) =>
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
        RepositoryAccessor.OpenBlobAsync(this, blob, ct).AsTask();
#else
        RepositoryAccessor.OpenBlobAsync(this, blob, ct);
#endif

    /// <summary>
    /// Opens a submodule repository from the specified tree path.
    /// </summary>
    /// <param name="treePath">The tree path to the submodule.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns the submodule repository.</returns>
    /// <exception cref="ArgumentException">The path is empty, does not end in a submodule, or the submodule is missing.</exception>
    public async Task<PrimitiveRepository> OpenSubModuleAsync(
        PrimitiveTreeEntry[] treePath,
        CancellationToken ct = default)
    {
        if (treePath.Length == 0)
        {
            throw new ArgumentException("Could not empty tree path.");
        }
        if (treePath[treePath.Length - 1].SpecialModes != PrimitiveSpecialModes.SubModule)
        {
            throw new ArgumentException($"Could not use non-submodule entry: {treePath[treePath.Length - 1]}");
        }

        if (await RepositoryAccessor.GetCandidateFilePathAsync(
            this, this.fileSystem.Combine(
                "modules",
                this.fileSystem.Combine(treePath.Select(tree => tree.Name).ToArray()),
                "config"), ct) is not { } cp)
        {
            throw new ArgumentException("Submodule repository does not exist.");
        }

        return await OpenAsync(
            cp.BasePath, [], this.fileSystem, this.concurrentScope, ct);
    }

    /// <summary>
    /// Gets staged and unstaged changes in the working directory.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A Task containing the primitive working directory status.</returns>
    public Task<PrimitiveWorkingDirectoryStatus> GetWorkingDirectoryStatusAsync(
        CancellationToken ct = default) =>
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
        WorkingDirectoryAccessor.GetWorkingDirectoryStatusAsync(this, ct).AsTask();
#else
        WorkingDirectoryAccessor.GetWorkingDirectoryStatusAsync(this, ct);
#endif

    /// <summary>
    /// Gets all untracked files in the working directory.
    /// </summary>
    /// <param name="workingDirectoryStatus">The working directory status.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns the untracked files in path order.</returns>
    public Task<ReadOnlyArray<PrimitiveWorkingDirectoryFile>> GetUntrackedFilesAsync(
        PrimitiveWorkingDirectoryStatus workingDirectoryStatus,
        CancellationToken ct = default) =>
        this.GetUntrackedFilesAsync(workingDirectoryStatus, Internal.Glob.nothingFilter, ct);

    /// <summary>
    /// Gets all untracked files in the working directory.
    /// </summary>
    /// <param name="workingDirectoryStatus">The working directory status.</param>
    /// <param name="overrideGlobFilter">The glob filter to use.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns the untracked files in path order.</returns>
    public Task<ReadOnlyArray<PrimitiveWorkingDirectoryFile>> GetUntrackedFilesAsync(
        PrimitiveWorkingDirectoryStatus workingDirectoryStatus,
        GlobFilter overrideGlobFilter,
        CancellationToken ct = default) =>
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
        WorkingDirectoryAccessor.GetUntrackedFilesAsync(
            this, workingDirectoryStatus, overrideGlobFilter, ct).AsTask();
#else
        WorkingDirectoryAccessor.GetUntrackedFilesAsync(
            this, workingDirectoryStatus, overrideGlobFilter, ct);
#endif

    /// <summary>
    /// Gets all worktrees associated with the repository.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns a read-only array of worktrees.</returns>
    public Task<ReadOnlyArray<PrimitiveWorktree>> GetWorktreesAsync(
        CancellationToken ct = default) =>
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
        WorktreeAccessor.GetPrimitiveWorktreesAsync(this, ct).AsTask();
#else
        WorktreeAccessor.GetPrimitiveWorktreesAsync(this, ct);
#endif

    /// <summary>
    /// Deconstructs a PrimitiveRepository into its component parts.
    /// </summary>
    /// <param name="gitPath">The Git repository path.</param>
    /// <param name="remoteUrls">The remote URLs configured for the repository.</param>
    public void Deconstruct(
        out string gitPath,
        out ReadOnlyDictionary<string, string> remoteUrls)
    {
        gitPath = this.GitPath;
        remoteUrls = this.RemoteUrls;
    }
}
