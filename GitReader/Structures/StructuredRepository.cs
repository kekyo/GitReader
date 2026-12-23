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
using GitReader.Primitive;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Structures;

/// <summary>
/// Represents a structured Git repository that provides high-level access to Git objects and operations.
/// </summary>
public sealed class StructuredRepository : Repository
{
    private readonly WeakReference rwr;
    private Branch? head;
    private ReadOnlyDictionary<string, Branch[]> branchesAll = null!;
    private ReadOnlyDictionary<string, Tag> tags = null!;
    private ReadOnlyArray<Stash> stashes = null!;

    private ReadOnlyDictionary<string, Branch>? branches;
    private readonly object tagIndexLock = new();
    private volatile ILookup<Hash, Tag>? tagsByCommit;

    // Most callers only enumerate Tags. Build this index on the first
    // Commit.Tags query, preserving the enumeration order within each group.
    internal ILookup<Hash, Tag> TagsByCommit
    {
        get
        {
            if (this.tagsByCommit == null)
            {
                lock (this.tagIndexLock)
                {
                    this.tagsByCommit ??= this.tags.Values.
                        Where(tag => tag.Type == ObjectTypes.Commit).
                        ToLookup(tag => tag.ObjectHash);
                }
            }
            return this.tagsByCommit;
        }
    }

    /// <summary>
    /// Initializes a new instance of the StructuredRepository class.
    /// </summary>
    /// <param name="gitPath">The path to the Git repository.</param>
    /// <param name="alternativePaths">Alternative paths to try when accessing the repository.</param>
    /// <param name="fileSystem">The file system implementation to use.</param>
    /// <param name="concurrentScope">Concurrent scope.</param>
    internal StructuredRepository(
        string gitPath,
        string[] alternativePaths,
        IFileSystem fileSystem,
        IConcurrentScope concurrentScope) :
        base(gitPath, alternativePaths, fileSystem, concurrentScope)
    {
        this.rwr = new(this);
    }

    /// <summary>
    /// Gets the branch or detached commit identified by HEAD, or null if HEAD cannot be resolved.
    /// </summary>
    public Branch? Head =>
        this.head;

    /// <summary>
    /// Gets a dictionary of all branches in the repository, keyed by branch name.
    /// When multiple branches have the same name (e.g., local and remote), only the first one is included.
    /// </summary>
    public ReadOnlyDictionary<string, Branch> Branches
    {
        get
        {
            if (this.branches == null)
            {
                // Ignored race condition.
                this.branches = this.branchesAll.ToDictionary(
                    entry => entry.Key, entry => entry.Value[0]);
            }
            return this.branches;
        }
    }

    /// <summary>
    /// Gets a dictionary of all tags in the repository, keyed by tag name.
    /// </summary>
    public ReadOnlyDictionary<string, Tag> Tags =>
        this.tags;

    /// <summary>
    /// Gets a dictionary of all branches in the repository, including multiple entries for the same branch name.
    /// This includes both local and remote branches that may have the same name.
    /// </summary>
    public ReadOnlyDictionary<string, Branch[]> BranchesAll =>
        this.branchesAll;

    /// <summary>
    /// Gets an array of all stashes in the repository.
    /// </summary>
    public ReadOnlyArray<Stash> Stashes =>
        this.stashes;

    internal static StructuredRepository FromReference(WeakReference reference)
    {
        if (reference.Target is not StructuredRepository repository ||
            repository.objectAccessor == null)
        {
            throw new InvalidOperationException(
                "The repository already discarded.");
        }
        return repository;
    }

    internal static async Task<Commit> ReadRequiredCommitAsync(
        WeakReference rwr, Hash hash, CancellationToken ct)
    {
        var repository = FromReference(rwr);

        var commit = await RepositoryAccessor.ReadCommitAsync(
            repository, hash, ct);
        return new(rwr, commit ?? throw new InvalidDataException(
            $"Missing commit: {hash}"));
    }

    private async Task<Branch?> GetCurrentHeadAsync(
        CancellationToken ct)
    {
        if (await RepositoryAccessor.GetCurrentHeadReferenceAsync(this, ct) is { } results)
        {
            return new(this.rwr, results.Name, results.Target, false);
        }
        else
        {
            return null;
        }
    }

    //////////////////////////////////////////////////////////////////////////

    private async Task<ReadOnlyDictionary<string, Branch[]>> GetStructuredBranchesAsync(
        CancellationToken ct)
    {
        var (references, remoteReferences) = await this.concurrentScope.Join(
            RepositoryAccessor.ReadReferencesAsync(
                this, ReferenceTypes.Branches, ct),
            RepositoryAccessor.ReadReferencesAsync(
                this, ReferenceTypes.RemoteBranches, ct));

        return references.
            Select(r => new Branch(this.rwr, r.Name, r.Target, false)).
            Concat(remoteReferences.Select(r => new Branch(this.rwr, r.Name, r.Target, true))).
            GroupBy(b => b.Name).
            ToDictionary(g => g.Key, g => g.ToArray());
    }

    private async Task<ReadOnlyDictionary<string, Tag>> GetStructuredTagsAsync(
        CancellationToken ct)
    {
        var tagReferences = await RepositoryAccessor.ReadTagReferencesAsync(
            this, ct);

        // Share only the type and final ID by peeled target. A tag's name
        // belongs to its ref and its annotation belongs to its outer object.
        var targets = new Dictionary<Hash, int>(tagReferences.Length);
        var unique = new List<int>();
        for (var i = 0; i < tagReferences.Length; i++)
        {
            var reference = tagReferences[i];
            var key = reference.CommitHash ?? reference.ObjectOrCommitHash;
            if (!targets.ContainsKey(key))
            {
                targets.Add(key, unique.Count);
                unique.Add(i);
            }
        }
        var resolved = await this.concurrentScope.WhenAll(ct,
            unique.Select(async i => await RepositoryAccessor.ResolveTagAsync(
                this, tagReferences[i], ct, includeAnnotation: false)));

        var tags = new Dictionary<string, Tag>(tagReferences.Length);
        var annotations = new Dictionary<Hash, Tag>();
        foreach (var reference in tagReferences)
        {
            ct.ThrowIfCancellationRequested();
            if (tags.ContainsKey(reference.Name))
            {
                continue;
            }
            var outer = reference.ObjectOrCommitHash;
            var target = resolved[targets[reference.CommitHash ?? outer]];
            // TagHash is the hash of the tag object itself (for annotated tags), or null for lightweight tags
            var tagHash = target.Hash.Equals(outer) ? (Hash?)null : outer;
            annotations.TryGetValue(outer, out var source);
            var tag = new Tag(this.rwr, tagHash, target.Type, target.Hash, reference.Name, source);
            tags.Add(reference.Name, tag);
            if (tagHash.HasValue && source == null)
            {
                annotations.Add(outer, tag);
            }
        }
        return tags;
    }

    private async Task<Stash[]> GetStructuredStashesAsync(
        CancellationToken ct)
    {
        var primitiveStashes = await RepositoryAccessor.ReadStashesAsync(this, ct);

        return primitiveStashes.Select(stash =>
            new Stash(this.rwr, stash.Current, stash.Committer, stash.Message)).
            Reverse().
            ToArray();
    }

    internal static async Task<StructuredRepository> OpenAsync(
        string repositoryPath,
        string[] alternativePaths,
        IFileSystem fileSystem,
        IConcurrentScope concurrentScope,
        CancellationToken ct)
    {
        var repository = new StructuredRepository(
            repositoryPath, alternativePaths, fileSystem, concurrentScope);

        try
        {
            await RepositoryAccessor.InitializeAsync(repository, ct);

            // Read all other requirements.
            var (head, branchesAll, tags, stashes) = await repository.concurrentScope.Join(
                repository.GetCurrentHeadAsync(ct),
                repository.GetStructuredBranchesAsync(ct),
                repository.GetStructuredTagsAsync(ct),
                repository.GetStructuredStashesAsync(ct));

            repository.head = head;
            repository.branchesAll = branchesAll;
            repository.tags = tags;
            repository.stashes = stashes;

            return repository;
        }
        catch
        {
            repository.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets a commit from the repository by its hash.
    /// </summary>
    /// <param name="commit">The commit hash to retrieve.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns the commit, or null if not found.</returns>
    /// <exception cref="InvalidDataException">The object exists but is not a valid commit.</exception>
    /// <exception cref="ArgumentException">The ID format differs from this repository's format.</exception>
    public async Task<Commit?> GetCommitAsync(
        Hash commit, CancellationToken ct = default)
    {
        var result = await RepositoryAccessor.ReadCommitAsync(this, commit, ct);
        return result is { } value ? new(this.rwr, value) : null;
    }

    /// <summary>
    /// Gets the head reflog entries for the repository.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns an array of reflog entries.</returns>
    public async Task<ReflogEntry[]> GetHeadReflogsAsync(
        CancellationToken ct = default)
    {
        var primitiveReflogEntries = await RepositoryAccessor.ReadReflogEntriesAsync(this, "HEAD", ct);

        return primitiveReflogEntries.Select(stash =>
            new ReflogEntry(this.rwr, stash.Current, stash.Old, stash.Committer, stash.Message)).
            Reverse().
            ToArray();
    }

    /// <summary>
    /// Gets working directory status.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A Task containing the structured working directory status.</returns>
    public Task<WorkingDirectoryStatus> GetWorkingDirectoryStatusAsync(
        CancellationToken ct = default) =>
        this.GetWorkingDirectoryStatusAsync(Internal.Glob.nothingFilter, ct);

    /// <summary>
    /// Gets staged and unstaged changes and applies a glob filter to untracked files.
    /// </summary>
    /// <param name="overrideGlobFilter">A filter applied after the repository's ignore rules.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A Task containing the structured working directory status.</returns>
    public async Task<WorkingDirectoryStatus> GetWorkingDirectoryStatusAsync(
        GlobFilter overrideGlobFilter,
        CancellationToken ct = default)
    {
        var primitiveStatus = await WorkingDirectoryAccessor.GetWorkingDirectoryStatusAsync(
            this, ct);
        var primitiveUntrackedFiles = await WorkingDirectoryAccessor.GetUntrackedFilesAsync(
            this, primitiveStatus, overrideGlobFilter, ct);

        var stagedFiles = primitiveStatus.StagedFiles.
            Select(pf => new WorkingDirectoryFile(
                pf.Path, pf.Status, pf.IndexHash, pf.WorkingTreeHash)).
            ToArray();

        var unstagedFiles = primitiveStatus.UnstagedFiles.
            Select(pf => new WorkingDirectoryFile(
                pf.Path, pf.Status, pf.IndexHash, pf.WorkingTreeHash)).
            ToArray();

        var untrackedFiles = primitiveUntrackedFiles.
            Select(pf => new WorkingDirectoryFile(
                pf.Path, pf.Status, pf.IndexHash, pf.WorkingTreeHash)).
            ToArray();

        return new WorkingDirectoryStatus(
            new ReadOnlyArray<WorkingDirectoryFile>(stagedFiles),
            new ReadOnlyArray<WorkingDirectoryFile>(unstagedFiles),
            new ReadOnlyArray<WorkingDirectoryFile>(untrackedFiles));
    }

    /// <summary>
    /// Gets all worktrees associated with the repository.
    /// </summary>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns a read-only array of worktrees.</returns>
    public Task<ReadOnlyArray<Worktree>> GetWorktreesAsync(
        CancellationToken ct = default) =>
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
        WorktreeAccessor.GetStructuredWorktreesAsync(this, ct).AsTask();
#else
        WorktreeAccessor.GetStructuredWorktreesAsync(this, ct);
#endif

    /// <summary>
    /// Deconstructs a StructuredRepository into its component parts (including all branches).
    /// </summary>
    /// <param name="gitPath">The Git repository path.</param>
    /// <param name="remoteUrls">The remote URLs configured for the repository.</param>
    /// <param name="head">The current HEAD, or null if it cannot be resolved.</param>
    /// <param name="branchesAll">All branches grouped by name (including remote branches).</param>
    /// <param name="tags">All tags in the repository.</param>
    public void Deconstruct(
        out string gitPath,
        out ReadOnlyDictionary<string, string> remoteUrls,
        out Branch? head,
        out ReadOnlyDictionary<string, Branch[]> branchesAll,
        out ReadOnlyDictionary<string, Tag> tags)
    {
        gitPath = this.GitPath;
        remoteUrls = this.RemoteUrls;
        head = this.head;
        branchesAll = this.branchesAll;
        tags = this.tags;
    }

    /// <summary>
    /// Deconstructs a StructuredRepository into its component parts (primary branches only).
    /// </summary>
    /// <param name="gitPath">The Git repository path.</param>
    /// <param name="remoteUrls">The remote URLs configured for the repository.</param>
    /// <param name="head">The current HEAD, or null if it cannot be resolved.</param>
    /// <param name="branches">The primary branches in the repository.</param>
    /// <param name="tags">All tags in the repository.</param>
    public void Deconstruct(
        out string gitPath,
        out ReadOnlyDictionary<string, string> remoteUrls,
        out Branch? head,
        out ReadOnlyDictionary<string, Branch> branches,
        out ReadOnlyDictionary<string, Tag> tags)
    {
        gitPath = this.GitPath;
        remoteUrls = this.RemoteUrls;
        head = this.head;
        branches = this.Branches;
        tags = this.Tags;
    }
}
