////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.IO;
using GitReader.Primitive;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Internal;

internal enum ReferenceTypes
{
    Branches,
    RemoteBranches,
}

internal readonly record struct HashResults(Hash Hash, string Path, Hash? Peeled)
{
    // Only HEAD needs the short name of the resolved reference.
    public string Name =>
        Path.StartsWith("refs/heads/", StringComparison.Ordinal) ? Path.Substring(11) :
        Path.StartsWith("refs/remotes/", StringComparison.Ordinal) ? Path.Substring(13) :
        Path.StartsWith("refs/tags/", StringComparison.Ordinal) ? Path.Substring(10) : Path;
}

internal static class RepositoryAccessor
{
    public readonly record struct CandidateRepositoryPaths(
        string GitPath,
        string[] AlternativePaths, string WorkingPath);
    
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public static async ValueTask<CandidateRepositoryPaths> DetectLocalRepositoryPathAsync(
        string startPath, IFileSystem fileSystem, CancellationToken ct)
#else
    public static async Task<CandidateRepositoryPaths> DetectLocalRepositoryPathAsync(
        string startPath, IFileSystem fileSystem, CancellationToken ct)
#endif
    {
        var currentPath = fileSystem.GetFullPath(startPath);

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var candidatePath = Path.GetFileName(currentPath) != ".git" ?
                fileSystem.Combine(currentPath, ".git") : currentPath;

            if (await fileSystem.IsFileExistsAsync(fileSystem.Combine(candidatePath, "config"), ct))
            {
                return new(candidatePath, Utilities.Empty<string>(),
                    currentPath == candidatePath ? fileSystem.GetDirectoryPath(candidatePath) : currentPath);
            }

            // Issue #11
            if (await fileSystem.IsFileExistsAsync(candidatePath, ct))
            {
                using var fs = await fileSystem.OpenAsync(candidatePath, false, ct);
                var tr = new AsyncTextReader(fs);

                while (true)
                {
                    var line = await tr.ReadLineAsync(ct);
                    if (line == null)
                    {
                        break;
                    }

                    line = line.Trim();
                    if (line.StartsWith("gitdir:"))
                    {
                        // Resolve to full path (And normalize path directory separators)
                        var gitDirPath = line.Substring(7).TrimStart();
                        candidatePath = fileSystem.ResolveRelativePath(currentPath, gitDirPath);

                        if (await fileSystem.IsFileExistsAsync(fileSystem.Combine(candidatePath, "config"), ct))
                        {
                            return new(candidatePath, Utilities.Empty<string>(), currentPath);
                        }

                        // Worktree
                        var commonDirPath = fileSystem.Combine(candidatePath, "commondir");
                        if (await fileSystem.IsFileExistsAsync(commonDirPath, ct))
                        {
                            using var fs2 = await fileSystem.OpenAsync(commonDirPath, false, ct);
                            var tr2 = new AsyncTextReader(fs2);

                            var relativePath = (await tr2.ReadToEndAsync(ct)).Trim();
                            var gitPath = fileSystem.GetFullPath(fileSystem.Combine(candidatePath, relativePath));
                            return new(gitPath, [candidatePath], currentPath);
                        }

                        break;
                    }
                }

                throw new ArgumentException(
                    "Repository does not exist. `.git` file exists. But failed to `gitdir` or specified directory is not exists.");
            }

            if (Path.GetPathRoot(currentPath) == currentPath)
            {
                throw new ArgumentException("Repository does not exist.");
            }

            currentPath = fileSystem.GetDirectoryPath(currentPath);
        }
    }

    internal readonly struct CandidateFilePath
    {
        public readonly string BasePath;
        public readonly string Path;
        
        public CandidateFilePath(string basePath, string path)
        {
            this.BasePath = basePath;
            this.Path = path;
        }
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public static async ValueTask<CandidateFilePath?> GetCandidateFilePathAsync(
#else
    public static async Task<CandidateFilePath?> GetCandidateFilePathAsync(
#endif
        Repository repository,
        string relativePathFromGitPath,
        CancellationToken ct)
    {
        foreach (var gitPath in repository.TryingPathList)
        {
            var candidatePath = repository.fileSystem.Combine(gitPath, relativePathFromGitPath);
            if (await repository.fileSystem.IsFileExistsAsync(candidatePath, ct))
            {
                return new(repository.fileSystem.GetDirectoryPath(candidatePath), candidatePath);
            }
        }
        return null;
    }

    public static async Task InitializeAsync(Repository repository, CancellationToken ct)
    {
        // Must set remote URLs before reading FETCH_HEAD.
        var format = await RepositoryConfig.ReadAsync(repository, ct);
        repository.InitializeObjects(format.ObjectFormat);
        // Shallow boundaries belong to the common object store, including
        // when this repository was opened through a linked worktree.
        var path = repository.fileSystem.Combine(repository.GitPath, "shallow");
        if (await repository.fileSystem.IsFileExistsAsync(path, ct))
        {
            using var stream = await repository.fileSystem.OpenAsync(path, false, ct);
            var reader = new AsyncTextReader(stream);
            var boundaries = new HashSet<Hash>();
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                ct.ThrowIfCancellationRequested();
                var id = format.ObjectFormat.ReadHash(line);
                if (id.IsZero)
                    throw new InvalidDataException("Invalid shallow boundary.");
                boundaries.Add(id);
            }
            repository.shallowCommits = boundaries;
        }
        repository.references = format.RefStorage == RefStorage.Reftable ?
            await ReftableStore.OpenAsync(repository, ct) :
            await FileReferenceStore.OpenAsync(repository, ct);
    }

    private static void CheckReferenceName(string name)
    {
        if (name != "HEAD" && (!name.StartsWith("refs/", StringComparison.Ordinal) ||
            name.Contains("..") || name.Contains("//") || name.IndexOf('\\') >= 0 ||
            name.IndexOf(':') >= 0 || name.IndexOf('\0') >= 0))
        {
            throw new InvalidDataException($"Invalid reference name: {name}");
        }
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public static async ValueTask<HashResults?> ReadHashAsync(
#else
    public static async Task<HashResults?> ReadHashAsync(
#endif
        Repository repository, string name, CancellationToken ct, string? gitPath = null)
    {
        gitPath ??= repository.WorktreeGitPath;
        // Resolve symbolic references through the same store, including HEAD
        // in a linked worktree pointing at a shared branch.
        var seen = default(HashSet<string>);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            CheckReferenceName(name);
            if (await repository.references.ReadAsync(gitPath, name, ct) is not { } value)
            {
                return null;
            }
            if (value.Target == null)
            {
                return new(value.Hash, name, value.Peeled);
            }
            seen ??= new();
            if (!seen.Add(name))
            {
                throw new InvalidDataException($"Circular symbolic reference: {name}");
            }
            name = value.Target;
        }
    }

    public static Task<PrimitiveReflogEntry[]> ReadStashesAsync(
        Repository repository, CancellationToken ct) =>
        ReadReflogEntriesAsync(repository, "refs/stash", ct);

    public static Task<PrimitiveReflogEntry[]> ReadReflogEntriesAsync(
        Repository repository, PrimitiveReference reference, CancellationToken ct) =>
        ReadReflogEntriesAsync(repository, reference.RelativePath, ct);

    public static Task<PrimitiveReflogEntry[]> ReadReflogEntriesAsync(
        Repository repository, string refRelativePath, CancellationToken ct)
    {
        CheckReferenceName(refRelativePath);
        return repository.references.ReadReflogAsync(refRelativePath, ct);
    }

    public static async Task<PrimitiveReference[]> ReadReferencesAsync(
        Repository repository, ReferenceTypes type, CancellationToken ct)
    {
        var prefix = type == ReferenceTypes.Branches ? "refs/heads/" : "refs/remotes/";
        var names = await repository.references.GetNamesAsync(prefix, ct);
        return (await repository.concurrentScope.WhenAll(ct, names.Select(async name =>
            await ReadHashAsync(repository, name, ct) is { } value ?
                new PrimitiveReference(name.Substring(prefix.Length), name, value.Hash) :
                default(PrimitiveReference?)))).
            CollectValue(reference => reference).ToArray();
    }

    public static async Task<PrimitiveTagReference[]> ReadTagReferencesAsync(
        Repository repository, CancellationToken ct)
    {
        const string prefix = "refs/tags/";
        var names = await repository.references.GetNamesAsync(prefix, ct);
        var references = new PrimitiveTagReference[names.Length];
        await repository.concurrentScope.WhenAll(ct, names.Select(async (name, index) =>
        {
            if (await ReadHashAsync(repository, name, ct) is { } value)
            {
                references[index] = new PrimitiveTagReference(
                    name.Substring(prefix.Length), name, value.Hash, value.Peeled);
            }
        }));
        // Only copy the IDs if a dangling symbolic reference left an empty slot.
        return references.All(r => r.Name != null) ?
            references : references.Where(r => r.Name != null).ToArray();
    }

    //////////////////////////////////////////////////////////////////////////

    internal static ObjectAccessor GetObjectAccessor(
        Repository repository)
    {
        if (repository.objectAccessor == null)
        {
            throw new InvalidOperationException(
                "The repository already discarded.");
        }
        return repository.objectAccessor;
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    private static async ValueTask<string?> ParseObjectBodyAsync(
        Repository repository,
        Hash hash,
        Func<ObjectTypes, bool> validateType,
        Action<string, string> gotLine,
        CancellationToken ct, bool headerOnly = false)
#else
    private static async Task<string?> ParseObjectBodyAsync(
        Repository repository,
        Hash hash,
        Func<ObjectTypes, bool> validateType,
        Action<string, string> gotLine,
        CancellationToken ct, bool headerOnly = false)
#endif
    {
        var accessor = GetObjectAccessor(repository);
        if (await accessor.OpenAsync(hash, false, ct) is not { } streamResult)
        {
            return null;
        }

        try
        {
            if (!validateType(streamResult.Type))
            {
                return null;
            }

            if (headerOnly)
            {
                var tr = new AsyncTextReader(streamResult.Stream);
                // Stop at the separator even when the annotation contains a large signature.
                while (await tr.ReadLineAsync(ct) is { } header)
                {
                    if (header.Length == 0)
                    {
                        return string.Empty;
                    }
                    var separator = header.IndexOf(' ');
                    if (separator <= 0)
                    {
                        throw new InvalidDataException($"Invalid tag header: {hash}");
                    }
                    gotLine(header.Substring(0, separator), header.Substring(separator + 1));
                }
                throw new InvalidDataException($"Incomplete tag header: {hash}");
            }
            string body;
            if (streamResult.Type == ObjectTypes.Commit)
            {
                // Historical commits can contain undeclared non-UTF-8 author names
                // and messages. Decode the complete byte sequence, including a
                // possible incomplete final character. Keep tag and ref parsing strict.
                using var bytes = new MemoryStream();
                await streamResult.Stream.CopyToAsync(bytes, 4096, repository.pool, ct);
#if NETSTANDARD1_6
                body = Encoding.UTF8.GetString(bytes.ToArray(), 0, (int)bytes.Length);
#else
                body = Encoding.UTF8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
#endif
            }
            else
            {
                body = await new AsyncTextReader(streamResult.Stream).ReadToEndAsync(ct);
            }

            var start = 0;
            var index = 0;

            while (true)
            {
                if (index >= body.Length)
                {
                    throw new InvalidDataException(
                        $"Invalid {streamResult.Type.ToString().ToLowerInvariant()} object format: Step=1");
                }

                var ch = body[index++];
                if (ch != '\n')
                {
                    continue;
                }

                var length = index - start - 1;
                if (length == 0)
                {
                    break;
                }

                var line = body.Substring(start, length);

                var separatorIndex = line.IndexOf(' ');
                if (separatorIndex == -1)
                {
                    throw new InvalidDataException(
                        $"Invalid {streamResult.Type.ToString().ToLowerInvariant()} object format: Step=2");
                }

                gotLine(
                    line.Substring(0, separatorIndex),
                    line.Substring(separatorIndex + 1));

                start = index;
            }

            return body.Substring(index);
        }
        finally
        {
            streamResult.Stream.Dispose();
        }
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public static async ValueTask<PrimitiveCommit?> ReadCommitAsync(
        Repository repository,
        Hash hash, CancellationToken ct)
#else
    public static async Task<PrimitiveCommit?> ReadCommitAsync(
        Repository repository,
        Hash hash, CancellationToken ct)
#endif
    {
        var tree = default(Hash?);
        var parents = new List<Hash>();
        var author = default(Signature?);
        var committer = default(Signature?);

        if (await ParseObjectBodyAsync(
            repository,
            hash,
            type => type switch
            {
                ObjectTypes.Commit => true,
                _ => throw new InvalidDataException(
                    $"It isn't commit object: {hash}"),
            },
            (key, operand) =>
            {
                switch (key)
                {
                    case "tree":
                        tree = repository.ObjectFormat.ReadHash(operand);
                        break;
                    case "parent":
                        parents.Add(repository.ObjectFormat.ReadHash(operand));
                        break;
                    case "author":
                        author = Signature.Parse(operand);
                        break;
                    case "committer":
                        committer = Signature.Parse(operand);
                        break;
                }
            },
            ct) is not { } message)
        {
            return null;
        }

        if (tree is { } t && author is { } a && committer is { } c)
        {
            // Parse and validate the original parent IDs but expose a shallow
            // boundary as a root to both primitive and structured traversals.
            if (repository.shallowCommits?.Contains(hash) == true)
                parents.Clear();
            return new(hash, t, a, c, parents, message);
        }
        else
        {
            throw new InvalidDataException(
                "Invalid commit object format: Step=3");
        }
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public static async ValueTask<PrimitiveTag?> ReadTagAsync(
        Repository repository,
        Hash hash,
        string name,
        CancellationToken ct, bool includeAnnotation = true)
#else
    public static async Task<PrimitiveTag?> ReadTagAsync(
        Repository repository,
        Hash hash,
        string name,
        CancellationToken ct, bool includeAnnotation = true)
#endif
    {
        var obj = default(Hash?);
        var objectType = default(ObjectTypes?);
        var tagName = default(string);
        var tagger = default(Signature?);
        var directType = default(ObjectTypes?);

        if (await ParseObjectBodyAsync(
            repository,
            hash,
            type =>
            {
                // A lightweight tag can point directly to a commit, tree or
                // blob. Its type is in the object header, not the ref table.
                directType = type;
                return type == ObjectTypes.Tag;
            },
            (key, operand) =>
            {
                switch (key)
                {
                    case "object":
                        obj = repository.ObjectFormat.ReadHash(operand);
                        break;
                    case "type":
                        objectType = Utilities.TryParse<ObjectTypes>(operand, true, out var ot_) ?
                            ot_ : throw new InvalidDataException(
                                $"Invalid tag type: {operand}");
                        break;
                    case "tag":
                        tagName = operand;
                        break;
                    case "tagger" when includeAnnotation:
                        tagger = Signature.Parse(operand);
                        break;
                }
            },
            ct, !includeAnnotation) is not { } message)
        {
            return directType is { } type ? new PrimitiveTag(hash, type, name, null, null) : null;
        }

        if (obj is { } o && objectType is { } ot && tagName is { } tn)
        {
            return new(o, ot, tn, tagger, includeAnnotation ? message : null);
        }
        else
        {
            throw new InvalidDataException(
                "Invalid tag object format: Step=3");
        }
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public static async ValueTask<PrimitiveTree> ReadTreeAsync(
        Repository repository,
        Hash hash,
        CancellationToken ct)
#else
    public static async Task<PrimitiveTree> ReadTreeAsync(
        Repository repository,
        Hash hash,
        CancellationToken ct)
#endif
    {
        var accessor = GetObjectAccessor(repository);

        // Since it is unlikely that the internally used `Stream` will be
        // reused during tree process, stream caching is disabled.
        if (await accessor.OpenAsync(hash, true, ct) is not { } streamResult)
        {
            throw new InvalidDataException(
                $"Couldn't find tree object: {hash}");
        }

        try
        {
            if (streamResult.Type != ObjectTypes.Tree)
            {
                throw new InvalidDataException(
                    $"It isn't tree object: {hash}");
            }

            var ms = new MemoryStream();
            await streamResult.Stream.CopyToAsync(ms, 4096, repository.pool, ct);

            var buffer = ms.ToArray();

            var children = new List<PrimitiveTreeEntry>();
            var index = 0;
            while (index < buffer.Length)
            {
                var start = index;
                while (true)
                {
                    if (buffer[index++] == 0x20)
                    {
                        break;
                    }

                    if (index >= buffer.Length)
                    {
                        throw new InvalidDataException(
                            $"Invalid tree object format: Step=1");
                    }
                }

                var modeFlagsString = Utilities.UTF8.GetString(
                    buffer, start, index - start - 1);
                PrimitiveModeFlags modeFlags;
                try
                {
                    modeFlags = (PrimitiveModeFlags)Convert.ToUInt16(modeFlagsString, 8);
                }
                catch
                {
                    throw new InvalidDataException(
                        $"Invalid tree object format: Step=2");
                }

                start = index;

                while (index < buffer.Length && buffer[index] != 0)
                    index++;
                if (index == buffer.Length)
                    throw new InvalidDataException("Invalid tree object format: Step=3");
                index++;

                var nameString = Utilities.UTF8.GetString(
                    buffer, start, index - start - 1);
                if (nameString.Length == 0)
                {
                    throw new InvalidDataException(
                        $"Invalid tree object format: Step=4");
                }

                if (buffer.Length - index < repository.ObjectFormat.ByteLength())
                {
                    throw new InvalidDataException(
                        $"Invalid tree object format: Step=5");
                }

                var dataHash = new Hash(buffer, index, repository.ObjectFormat);
                index += dataHash.ByteLength;

                children.Add(new(dataHash, nameString, modeFlags));
            }

            return new(hash, children);
        }
        finally
        {
            streamResult.Stream.Dispose();
        }
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public static async ValueTask<Stream> OpenBlobAsync(
        Repository repository,
        Hash hash,
        CancellationToken ct)
#else
    public static async Task<Stream> OpenBlobAsync(
        Repository repository,
        Hash hash,
        CancellationToken ct)
#endif
    {
        var accessor = GetObjectAccessor(repository);
        if (await accessor.OpenAsync(hash, true, ct) is not { } streamResult)
        {
            throw new InvalidDataException(
                $"Couldn't find tree object: {hash}");
        }

        try
        {
            if (streamResult.Type != ObjectTypes.Blob)
            {
                throw new InvalidDataException(
                    $"It isn't blob object: {hash}");
            }

            return streamResult.Stream;
        }
        catch
        {
            streamResult.Stream.Dispose();
            throw;
        }
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public static async ValueTask<ObjectStreamResult> OpenRawObjectStreamAsync(
        Repository repository,
        Hash objectId,
        CancellationToken ct)
#else
    public static async Task<ObjectStreamResult> OpenRawObjectStreamAsync(
        Repository repository,
        Hash objectId,
        CancellationToken ct)
#endif
    {
        var accessor = GetObjectAccessor(repository);
        if (await accessor.OpenAsync(objectId, true, ct) is not { } streamResult)
        {
            throw new InvalidDataException(
                $"Couldn't find an object: {objectId}");
        }

        return streamResult;
    }

    public static async Task<PrimitiveReference?> GetCurrentHeadReferenceAsync(
        Repository repository,
        CancellationToken ct)
    {
        var relativePathOrLocation = "HEAD";
        var results = await ReadHashAsync(
            repository, relativePathOrLocation, ct);
        return results is { } r ?
            new PrimitiveReference(r.Name, relativePathOrLocation, r.Hash) :
            null;
    }

    /// <summary>
    /// Gets a primitive tag from the specified tag reference with proper peeled-tag handling.
    /// </summary>
    /// <param name="repository">The repository.</param>
    /// <param name="tagReference">The tag reference.</param>
    /// <param name="ct">The cancellation token.</param>
    /// <param name="includeAnnotation">Read the outer annotation when requested.</param>
    /// <returns>A task that returns the primitive tag.</returns>
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public static async ValueTask<PrimitiveTag> ResolveTagAsync(
        Repository repository,
        PrimitiveTagReference tagReference,
        CancellationToken ct, bool includeAnnotation = true)
#else
    public static async Task<PrimitiveTag> ResolveTagAsync(
        Repository repository,
        PrimitiveTagReference tagReference,
        CancellationToken ct, bool includeAnnotation = true)
#endif
    {
        // A peeled ID identifies the final object, but neither its type nor
        // the annotation. Only skip the outer tag when no annotation was requested.
        var name = tagReference.Name;
        if (!includeAnnotation || !tagReference.CommitHash.HasValue)
        {
            var candidate = tagReference.CommitHash ?? tagReference.ObjectOrCommitHash;
            if (await GetObjectAccessor(repository).
                GetObjectTypeAsync(candidate, ct) is { } type && type != ObjectTypes.Tag)
            {
                return new PrimitiveTag(candidate, type, name, null, null);
            }
        }

        if (await ReadTagAsync(
            repository, tagReference.ObjectOrCommitHash, name, ct, includeAnnotation) is not { } outer)
        {
            // Repositories without local objects can still enumerate references,
            // but there is no reliable fallback type for a missing object.
            throw new InvalidDataException(
                $"Missing tag object: {tagReference.ObjectOrCommitHash} ({name})");
        }

        var target = outer;
        HashSet<Hash>? seen = null;
        while (target.Type == ObjectTypes.Tag)
        {
            seen ??= new() { tagReference.ObjectOrCommitHash };
            if (!seen.Add(target.Hash))
            {
                throw new InvalidDataException($"Circular tag reference: {name}");
            }
            target = await ReadTagAsync(repository, target.Hash, name, ct, false) ??
                throw new InvalidDataException($"Missing nested tag: {target.Hash}");
        }
        return new PrimitiveTag(target.Hash, target.Type, name, outer.Tagger, outer.Message);
    }
}
