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
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Internal;

internal sealed class FileReferenceStore : IReferenceStore
{
    private readonly Repository repository;
    private readonly Dictionary<string, ReferenceValue> packed;

    private FileReferenceStore(Repository repository, Dictionary<string, ReferenceValue> packed)
    {
        this.repository = repository;
        this.packed = packed;
    }

    public static async Task<FileReferenceStore> OpenAsync(Repository repository, CancellationToken ct)
    {
        // Read FETCH_HEAD and packed-refs. Only the files backend uses the
        // historical FETCH_HEAD fallback. A fetch is not a reftable update.
        var (fetch, refs) = await repository.concurrentScope.Join(
            ReadFetchHeadsAsync(repository, ct), ReadPackedRefsAsync(repository, ct));
        foreach (var entry in refs)
        {
            fetch[entry.Key] = entry.Value;
        }
        return new(repository, fetch);
    }

    private static async Task<Dictionary<string, ReferenceValue>> ReadFetchHeadsAsync(
       Repository repository,
       CancellationToken ct)
    {
        Debug.Assert(repository.remoteUrls != null);

        var remoteNameByUrl = repository.remoteUrls.
            GroupBy(entry => entry.Value).
            ToDictionary(group => group.Key, group => group.First().Key);

        if (await RepositoryAccessor.GetCandidateFilePathAsync(repository, "FETCH_HEAD", ct) is not { } cp)
        {
            return new();
        }

        using var fs = await repository.fileSystem.OpenAsync(cp.Path, false, ct);
        var tr = new AsyncTextReader(fs);

        var entries = new Dictionary<string, ReferenceValue>();

        while (true)
        {
            var line = await tr.ReadLineAsync(ct);
            if (line == null)
            {
                break;
            }

            var columns = line.Split('\t');
            if (columns.Length < 3)
            {
                continue;
            }

            var hashCodeString = columns[0].Trim();
            var descriptorString = columns[2].Trim();

            var hash = repository.ObjectFormat.ReadHash(hashCodeString);

            var column0Separator = descriptorString.IndexOfAny(new[] { ' ', '\t' });
            if (column0Separator < 0)
            {
                continue;
            }

            var typeString = descriptorString.Substring(0, column0Separator);
            if (typeString != "branch" && typeString != "tag")
            {
                continue;
            }

            // FETCH_HEAD file is a log file, so will be overwrite dictionary entry.

            descriptorString = descriptorString.Substring(column0Separator + 1);
            if (descriptorString.StartsWith("\'"))
            {
                var qi = descriptorString.IndexOf('\'', 1);
                if (qi < 0)
                {
                    continue;
                }

                var name = descriptorString.Substring(1, qi - 1);

                if (typeString == "branch")
                {
                    var urlString = descriptorString.Split(' ').Last();
                    if (remoteNameByUrl.TryGetValue(urlString, out var remoteName))
                    {
                        entries[$"refs/remotes/{remoteName}/{name}"] = new(hash);
                    }
                }
                else
                {
                    entries["refs/tags/" + name] = new(hash);
                }
            }
            else
            {
                if (typeString == "branch")
                {
                    entries["refs/remotes/" + descriptorString] = new(hash);
                }
                else
                {
                    entries["refs/tags/" + descriptorString] = new(hash);
                }
            }
        }

        return entries;
    }

    private static async Task<Dictionary<string, ReferenceValue>> ReadPackedRefsAsync(
        Repository repository,
        CancellationToken ct)
    {
        if (await RepositoryAccessor.GetCandidateFilePathAsync(repository, "packed-refs", ct) is not { } cp)
        {
            return new();
        }

        using var fs = await repository.fileSystem.OpenAsync(cp.Path, false, ct);
        var tr = new AsyncTextReader(fs);

        var entries = new Dictionary<string, ReferenceValue>();

        string? tagName = null;
        while (await tr.ReadLineAsync(ct) is { } line)
        {
            if (tagName != null && line.StartsWith("^", StringComparison.Ordinal))
            {
                // Detected peeled-tag. The previous entry already holds the tag object.
                var commitHash = repository.ObjectFormat.ReadHash(line.Substring(1));
                entries[tagName] = new(entries[tagName].Hash, commitHash);
                tagName = null;
                continue;
            }

            tagName = null;
            var separator = line.IndexOf(' ');
            if (line.Length == 0 || line[0] == '#')
                continue;
            if (separator <= 0)
                throw new InvalidDataException("Invalid packed reference.");
            var hash = repository.ObjectFormat.ReadHash(line.Substring(0, separator));
            var name = line.Substring(separator + 1);
            entries[name] = new(hash);
            if (name.StartsWith("refs/tags/", StringComparison.Ordinal))
            {
                // Scheduled unspecified tag. Until a peeled entry follows, this
                // may be a tag object or a commit. See GetStructuredTagsAsync().
                tagName = name;
            }
        }
        return entries;
    }

    private string GetPath(string gitPath, string name, bool log)
    {
        var root = ReferenceValue.IsShared(name) ? repository.GitPath : gitPath;
        var relative = name.Replace('/', Path.DirectorySeparatorChar);
        return log ? repository.fileSystem.Combine(root, "logs", relative) :
            repository.fileSystem.Combine(root, relative);
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public async ValueTask<ReferenceValue?> ReadAsync(
#else
    public async Task<ReferenceValue?> ReadAsync(
#endif
        string gitPath, string name, CancellationToken ct)
    {
        var path = GetPath(gitPath, name, false);
        if (!await repository.fileSystem.IsFileExistsAsync(path, ct))
        {
            return packed.TryGetValue(name, out var value) ? value : null;
        }

        using var fs = await repository.fileSystem.OpenAsync(path, false, ct);
        var line = (await new AsyncTextReader(fs).ReadLineAsync(ct))?.Trim();
        if (line != null && line.StartsWith("ref: ", StringComparison.Ordinal))
        {
            return new ReferenceValue(line.Substring(5));
        }
        if (line == null || !Hash.TryParse(line, repository.ObjectFormat, out var hash))
        {
            throw new InvalidDataException($"Could not parse {name}.");
        }
        return new ReferenceValue(hash);
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public async ValueTask<string[]> GetNamesAsync(string prefix, CancellationToken ct)
#else
    public async Task<string[]> GetNamesAsync(string prefix, CancellationToken ct)
#endif
    {
        var directory = GetPath(repository.GitPath, prefix.TrimEnd('/'), false);
        var paths = await repository.fileSystem.GetFilesAsync(directory, "*", ct);
        // Branches and tags may not all be placed in refs/*/. Include packed
        // entries and FETCH_HEAD, resolving loose overrides in ReadAsync.
        return paths.Where(path => !path.EndsWith(".lock", StringComparison.Ordinal)).
            Select(path => path.Substring(repository.GitPath.Length + 1).Replace(Path.DirectorySeparatorChar, '/')).
            Concat(packed.Keys.Where(name => name.StartsWith(prefix, StringComparison.Ordinal))).
            Distinct().ToArray();
    }

    public async Task<PrimitiveReflogEntry[]> ReadReflogAsync(string name, CancellationToken ct)
    {
        var path = GetPath(repository.WorktreeGitPath, name, true);
        if (!await repository.fileSystem.IsFileExistsAsync(path, ct))
        {
            return Utilities.Empty<PrimitiveReflogEntry>();
        }

        using var fs = await repository.fileSystem.OpenAsync(path, false, ct);
        var tr = new AsyncTextReader(fs);

        var entries = new List<PrimitiveReflogEntry>();
        while (true)
        {
            var line = await tr.ReadLineAsync(ct);
            if (line == null)
            {
                break;
            }

            if (line.Length == 0)
                continue;
            if (!PrimitiveReflogEntry.TryParse(line, out var entry) ||
                entry.Old.Format != repository.ObjectFormat)
                throw new InvalidDataException($"Invalid reflog entry in {name}.");
            entries.Add(entry);
        }

        return entries.ToArray();
    }
}
