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
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Structures;

internal static class StructuredRepositoryFacade
{
    public readonly struct RepositoryReferenceExtracted
    {
        public readonly StructuredRepository Repository;
        public readonly WeakReference WeakReference;

        public RepositoryReferenceExtracted(
            StructuredRepository repository, WeakReference weakReference)
        {
            this.Repository = repository;
            this.WeakReference = weakReference;
        }

        public void Deconstruct(out StructuredRepository repository, out WeakReference weakReference)
        {
            repository = this.Repository;
            weakReference = this.WeakReference;
        }
    }

    public static RepositoryReferenceExtracted GetRelatedRepository(
        this IRepositoryReference repositoryReference)
    {
        if (repositoryReference.Repository.Target is not StructuredRepository repository ||
            repository.objectAccessor == null)
        {
            throw new InvalidOperationException(
                "The repository already discarded.");
        }
        return new(repository, repositoryReference.Repository);
    }

    //////////////////////////////////////////////////////////////////////////

    private static async Task<Branch?> GetCurrentHeadAsync(
        StructuredRepository repository,
        WeakReference rwr,
        CancellationToken ct)
    {
        if (await RepositoryAccessor.ReadHashAsync(
            repository, "HEAD", ct) is { } results)
        {
            return new(rwr, results.Name, results.Hash, false);
        }
        else
        {
            return null;
        }
    }

    //////////////////////////////////////////////////////////////////////////

    private static async Task<ReadOnlyDictionary<string, Branch[]>> GetStructuredBranchesAsync(
        StructuredRepository repository,
        WeakReference rwr,
        CancellationToken ct)
    {
        Debug.Assert(object.ReferenceEquals(rwr.Target, repository));

        var (references, remoteReferences) = await repository.concurrentScope.Join(
            RepositoryAccessor.ReadReferencesAsync(
                repository, ReferenceTypes.Branches, ct),
            RepositoryAccessor.ReadReferencesAsync(
                repository, ReferenceTypes.RemoteBranches, ct));

        return references.
            Select(r => new Branch(rwr, r.Name, r.Target, false)).
            Concat(remoteReferences.Select(r => new Branch(rwr, r.Name, r.Target, true))).
            GroupBy(b => b.Name).
            ToDictionary(g => g.Key, g => g.ToArray());
    }

    private static async Task<ReadOnlyDictionary<string, Tag>> GetStructuredTagsAsync(
        StructuredRepository repository,
        WeakReference rwr,
        CancellationToken ct)
    {
        var tagReferences = await RepositoryAccessor.ReadTagReferencesAsync(
            repository, ct);

        // Share only the type and final ID by peeled target. A tag's name
        // belongs to its ref and its annotation belongs to its outer object.
        var targets = new Dictionary<Hash, int>(tagReferences.Length);
        var unique = new List<PrimitiveTagReference>();
        foreach (var reference in tagReferences)
        {
            var key = reference.CommitHash ?? reference.ObjectOrCommitHash;
            if (!targets.ContainsKey(key))
            {
                targets.Add(key, unique.Count);
                unique.Add(reference);
            }
        }
        var resolved = await repository.concurrentScope.WhenAll(ct,
            unique.Select(async reference => await PrimitiveRepositoryFacade.GetTagAsync(
                repository, reference, ct, includeAnnotation: false)));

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
            var tag = new Tag(rwr, tagHash, target.Type, target.Hash, reference.Name, source);
            tags.Add(reference.Name, tag);
            if (tagHash.HasValue && source == null)
            {
                annotations.Add(outer, tag);
            }
        }
        return tags;
    }

    private static async Task<Stash[]> GetStructuredStashesAsync(
        StructuredRepository repository,
        WeakReference rwr,
        CancellationToken ct)
    {
        var primitiveStashes = await RepositoryAccessor.ReadStashesAsync(repository, ct);
        
        return primitiveStashes.Select(stash =>
            new Stash(rwr, stash.Current, stash.Committer, stash.Message)).
            Reverse().
            ToArray();
    }
    
    public static async Task<ReflogEntry[]> GetHeadReflogsAsync(
        StructuredRepository repository,
        WeakReference rwr,
        CancellationToken ct)
    {
        var primitiveReflogEntries = await RepositoryAccessor.ReadReflogEntriesAsync(repository, "HEAD", ct);

        return primitiveReflogEntries.Select(stash =>
            new ReflogEntry(rwr, stash.Current, stash.Old, stash.Committer, stash.Message)).
            Reverse().
            ToArray();
    }

    //////////////////////////////////////////////////////////////////////////

    private static async Task<StructuredRepository> InternalOpenStructuredAsync(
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
            var rwr = new WeakReference(repository);
            var (head, branchesAll, tags, stashes) = await repository.concurrentScope.Join(
                GetCurrentHeadAsync(repository, rwr, ct),
                GetStructuredBranchesAsync(repository, rwr, ct),
                GetStructuredTagsAsync(repository, rwr, ct),
                GetStructuredStashesAsync(repository, rwr, ct));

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

    public static async Task<StructuredRepository> OpenStructuredAsync(
        string path,
        IFileSystem fileSystem,
        IConcurrentScope concurrentScope,
        CancellationToken ct)
    {
        var (gitPath, alternativePaths, workingPath) = await RepositoryAccessor.DetectLocalRepositoryPathAsync(
            path, fileSystem, ct);
        var repository = await InternalOpenStructuredAsync(
            gitPath, alternativePaths, fileSystem, concurrentScope, ct);
        repository.workingPath = workingPath;
        return repository;
    }

    //////////////////////////////////////////////////////////////////////////

    public static async Task<Commit?> GetCommitDirectlyAsync(
        StructuredRepository repository,
        Hash hash,
        CancellationToken ct)
    {
        var commit = await RepositoryAccessor.ReadCommitAsync(
            repository, hash, ct);
        return commit is { } c ?
            new(new(repository), c) : null;
    }

    public static async Task<Commit> GetCommitAsync(
        IInternalCommitReference commitReference,
        CancellationToken ct)
    {
        var (repository, rwr) = GetRelatedRepository(commitReference);

        var commit = await RepositoryAccessor.ReadCommitAsync(
            repository, commitReference.Hash, ct);
        return new(rwr, commit ?? throw new InvalidDataException(
            $"Missing commit: {commitReference.Hash}"));
    }

    public static async Task<Commit> GetCommitAsync(
        IRepositoryReference repositoryReference,
        Hash hash,
        CancellationToken ct)
    {
        var (repository, rwr) = GetRelatedRepository(repositoryReference);

        var commit = await RepositoryAccessor.ReadCommitAsync(
            repository, hash, ct);
        return new(rwr, commit!.Value);
    }

    public static async Task<Annotation> GetAnnotationAsync(
        Tag tag,
        CancellationToken ct)
    {
        tag = tag.annotationSource ?? tag;
        if (tag.annotation is { } cached)
        {
            return cached;
        }
        if (tag.TagHash is not { } tagHash)
        {
            throw new InvalidOperationException($"Tag {tag.Name} does not have annotation.");
        }
        ct.ThrowIfCancellationRequested();
        var gate = tag.annotationLock;
        if (gate == null)
        {
            gate = new AsyncLock();
            gate = Interlocked.CompareExchange(ref tag.annotationLock, gate, null) ?? gate;
        }
        using var _ = await gate.LockAsync(ct);
        if (tag.annotation is { } loaded)
        {
            return loaded;
        }
        var repository = GetRelatedRepository(tag).Repository;
        var t = await RepositoryAccessor.ReadTagAsync(repository, tagHash, tag.Name, ct);
        if (t is not { } value || value.Message == null)
        {
            throw new InvalidDataException($"Missing tag object: {tagHash} ({tag.Name})");
        }
        return tag.annotation = new Annotation(value.Tagger, value.Message);
    }

    public static async Task<Commit?> GetPrimaryParentAsync(
        Commit commit,
        CancellationToken ct)
    {
        if (commit.parents.Count == 0)
        {
            return null;
        }

        var (repository, rwr) = GetRelatedRepository(commit);

        var pc = await RepositoryAccessor.ReadCommitAsync(
            repository, commit.parents[0], ct);
        return pc is { } ?
            new(rwr, pc!.Value) :
            throw new InvalidDataException(
                $"Could not find a commit: {commit.parents[0]}");
    }

    public static Task<Commit[]> GetParentsAsync(
        Commit commit,
        CancellationToken ct)
    {
        var (repository, rwr) = GetRelatedRepository(commit);

        return repository.concurrentScope.WhenAll(ct,
            commit.parents.Select((async parent =>
            {
                var pc = await RepositoryAccessor.ReadCommitAsync(
                    repository, parent, ct);
                return pc is { } ?
                    new Commit(rwr, pc!.Value) :
                    throw new InvalidDataException(
                        $"Could not find a commit: {parent}");
            })));
    }

    public static Branch[] GetRelatedBranches(Commit commit)
    {
        var (repository, _) = GetRelatedRepository(commit);

        return repository.Branches.Values.
            Collect(branch => branch.Head.Equals(commit.Hash) ? branch : null).
            ToArray();
    }

    public static Tag[] GetRelatedTags(Commit commit)
    {
        var (repository, _) = GetRelatedRepository(commit);

        return repository.TagsByCommit[commit.Hash].ToArray();
    }

    public static async Task<TreeRoot> GetTreeAsync(
        Commit commit,
        CancellationToken ct)
    {
        var (repository, rwr) = GetRelatedRepository(commit);

        var rootTree = await RepositoryAccessor.ReadTreeAsync(
            repository, commit.treeRoot, ct);

        // This is a rather aggressive algorithm that recursively and in parallel searches all entries
        // in the tree and builds all elements.
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
        async ValueTask<TreeEntry[]> GetChildrenAsync(
            ReadOnlyArray<PrimitiveTreeEntry> entries, Tree parent) =>
#else
        async Task<TreeEntry[]> GetChildrenAsync(
            ReadOnlyArray<PrimitiveTreeEntry> entries, Tree parent) =>
#endif
            (await repository.concurrentScope.WhenAll(ct,
                entries.Select((async entry =>
                {
                    var modeFlags = (ModeFlags)((int)entry.Modes & 0x1ff);
                    switch (entry.SpecialModes)
                    {
                        case PrimitiveSpecialModes.Directory:
                            var tree = await RepositoryAccessor.ReadTreeAsync(
                                repository!, entry.Hash, ct);
                            var directory = new TreeDirectoryEntry(
                                entry.Hash, entry.Name, modeFlags, parent);
                            var children = await GetChildrenAsync(tree.Children, directory);
                            directory.SetChildren(children);
                            return (TreeEntry)directory;
                        case PrimitiveSpecialModes.Blob:
                        case PrimitiveSpecialModes.Tree: // 120000 is a symlink. Its blob contains the link target.
                            return new TreeBlobEntry(
                                rwr, entry.Hash, entry.Name, modeFlags, parent);
                        case PrimitiveSpecialModes.SubModule:
                            return new TreeSubModuleEntry(
                                rwr, entry.Hash, entry.Name, modeFlags, parent);
                        default:
                            // TODO:
                            return null!;
                    }
                })))).
            Where(entry => entry != null).
            ToArray();

        var treeRoot = new TreeRoot(rootTree.Hash, commit.Hash);
        var children = await GetChildrenAsync(rootTree.Children, treeRoot);
        treeRoot.SetChildren(children);

        return treeRoot;
    }

    public static async Task<StructuredRepository> OpenSubModuleAsync(
        TreeSubModuleEntry subModule,
        CancellationToken ct)
    {
        var (repository, _) = GetRelatedRepository(subModule);

        if (await RepositoryAccessor.GetCandidateFilePathAsync(
            repository, repository.fileSystem.Combine(
                "modules",
                repository.fileSystem.Combine(subModule.
                    Traverse<TreeEntry>(tree => tree.Parent as TreeEntry).
                    Select(tree => tree.Name).
                    Reverse().
                    ToArray()),
                "config"), ct) is not { } cp)
        {
            throw new ArgumentException("Submodule repository does not exist.");
        }

        return await InternalOpenStructuredAsync(
            cp.BasePath, [], repository.fileSystem, repository.concurrentScope, ct);
    }

    public static Task<Stream> OpenBlobAsync(
        TreeBlobEntry entry,
        CancellationToken ct)
    {
        var (repository, rwr) = GetRelatedRepository(entry);

        return RepositoryAccessor.OpenBlobAsync(
            repository, entry.Hash, ct)
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
            .AsTask()
#endif
            ;
    }

    //////////////////////////////////////////////////////////////////////////

    /// <summary>
    /// Gets structured working directory status information for the specified repository with a custom filter.
    /// </summary>
    /// <param name="repository">The structured repository to get working directory status from.</param>
    /// <param name="overrideGlobFilter">The path filter to apply.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A ValueTask containing the structured working directory status.</returns>
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public static async ValueTask<WorkingDirectoryStatus> GetWorkingDirectoryStatusAsync(
        StructuredRepository repository, GlobFilter overrideGlobFilter, CancellationToken ct = default)
#else
    public static async Task<WorkingDirectoryStatus> GetWorkingDirectoryStatusAsync(
        StructuredRepository repository, GlobFilter overrideGlobFilter, CancellationToken ct = default)
#endif
    {
        var primitiveStatus = await PrimitiveRepositoryFacade.GetWorkingDirectoryStatusAsync(
            repository, ct);
        var primitiveUntrackedFiles = await PrimitiveRepositoryFacade.GetUntrackedFilesAsync(
            repository, primitiveStatus, overrideGlobFilter, ct);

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
}
