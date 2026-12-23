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
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader;

/// <summary>
/// Represents a base class for Git repository access.
/// </summary>
public abstract class Repository : IDisposable
{
    internal BufferPool pool = new();
    internal IConcurrentScope concurrentScope;
    internal IFileSystem fileSystem;
    internal FileStreamCache fileStreamCache;
    internal ObjectAccessor objectAccessor = null!;
    internal ReadOnlyDictionary<string, string> remoteUrls = null!;
    internal IReferenceStore references = null!;
    internal System.Collections.Generic.HashSet<Hash>? shallowCommits;
    internal string WorktreeGitPath => TryingPathList[0];
    internal string workingPath;

    private protected Repository(
        string gitPath,
        string[] alternativeGitPaths,
        IFileSystem fileSystem,
        IConcurrentScope concurrentScope)
    {
        this.GitPath = gitPath;
        this.workingPath = fileSystem.GetDirectoryPath(gitPath);
        this.TryingPathList = [..alternativeGitPaths, gitPath];
        this.concurrentScope = concurrentScope;
        this.fileSystem = fileSystem;
        this.fileStreamCache = new(this.fileSystem);
    }

    /// <summary>Gets the object ID format selected by this repository's configuration.</summary>
    public ObjectFormat ObjectFormat { get; private set; }

    internal void InitializeObjects(ObjectFormat format)
    {
        ObjectFormat = format;
        this.objectAccessor = new(this.pool, this.concurrentScope, this.fileSystem, this.fileStreamCache, GitPath, format);
    }

    /// <summary>
    /// Disposes the repository and releases all resources.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref this.objectAccessor, null!) is { } objectAccessor)
        {
            objectAccessor.Dispose();
        }
        if (Interlocked.Exchange(ref this.fileStreamCache, null!) is { } fileStreamCache)
        {
            fileStreamCache.Dispose();
        }
    }

    /// <summary>
    /// Gets the path to the Git repository.
    /// </summary>
    public string GitPath { get; }

    /// <summary>
    /// Gets the list of paths that were tried when opening the repository.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Advanced)]
    public string[] TryingPathList { get; }

    /// <summary>
    /// Gets the remote URLs configured for this repository.
    /// </summary>
    public ReadOnlyDictionary<string, string> RemoteUrls =>
        this.remoteUrls;

#if DEBUG
    /// <summary>
    /// Gets the number of cache hits (debug builds only).
    /// </summary>
    public int HitCount =>
        this.objectAccessor.hitCount;
    
    /// <summary>
    /// Gets the number of cache misses (debug builds only).
    /// </summary>
    public int MissCount =>
        this.objectAccessor.missCount;
#endif

    /// <summary>
    /// Gets the default repository factory instance.
    /// </summary>
    public static readonly RepositoryFactory Factory = new();

    /// <summary>
    /// Opens a raw object stream for the specified object ID.
    /// </summary>
    /// <param name="objectId">The hash of the object to open.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <returns>A task that returns an ObjectStreamResult containing the stream and object type.</returns>
    /// <exception cref="System.IO.InvalidDataException">The object could not be found.</exception>
    [EditorBrowsable(EditorBrowsableState.Advanced)]
    public Task<ObjectStreamResult> OpenRawObjectStreamAsync(
        Hash objectId,
        CancellationToken ct = default) =>
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
        RepositoryAccessor.OpenRawObjectStreamAsync(this, objectId, ct).AsTask();
#else
        RepositoryAccessor.OpenRawObjectStreamAsync(this, objectId, ct);
#endif
}
