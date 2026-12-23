////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Internal;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Fetch;

internal static class TrackingUpdate
{
    private const string Prefix = "refs/remotes/origin/";

    internal static async Task RunAsync(RepositoryFactory factory, string path, FetchOptions options, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var git = Path.Combine(Path.GetFullPath(path), ".git");
        foreach (var component in new[] { "", "config", "gitreader-fetch", "packed-refs",
            "refs", "refs/remotes", "refs/remotes/origin", "objects", "objects/pack", "shallow" })
            RejectLink(Path.Combine(git, component));
        var marker = Path.Combine(git, "gitreader-fetch");
        if (!File.Exists(marker) || !File.Exists(Path.Combine(git, "config")) ||
            !Directory.Exists(Path.Combine(git, "objects/pack")) || File.Exists(Path.Combine(git, "commondir")))
            throw new NotSupportedException("Not a GitReader.Fetch clone.");
        var identity = File.ReadAllLines(marker, Packets.Utf8);
        if (identity.Length != 3 || identity[0] != "1")
            throw new NotSupportedException("Unsupported GitReader.Fetch clone.");
        var selector = identity[1];
        if (selector != "*")
            GitPaths.CheckRef(selector);

        using var repository = await factory.OpenPrimitiveAsync(path, ct);
        if (repository.references is not FileReferenceStore ||
            !repository.RemoteUrls.TryGetValue("origin", out var url) || identity[2] != url)
            throw new NotSupportedException("The original files repository and origin URL are required.");

        var initial = await SnapshotAsync(repository, ct);
        var client = new UploadPack(new Uri(url), options);
        var remote = await client.DiscoverAsync(ct);
        if (repository.ObjectFormat != remote.ObjectFormat)
            throw new InvalidDataException("Remote object format has changed.");
        var branches = remote.Branches.Where(b => selector == "*" || selector == b.Name).ToArray();
        GitPaths.CheckNames(initial.Keys.Union(branches.Select(b => b.Name)), true);
        var updates = branches.Where(b => !initial.TryGetValue(b.Name, out var id) || !id.Equals(b.Hash)).ToArray();
        if (updates.Length == 0)
            return;

        var wants = new List<Hash>();
        foreach (var branch in updates)
            if (await repository.objectAccessor.GetObjectTypeAsync(branch.Hash, ct) == null)
                wants.Add(branch.Hash);

        // Keep incoming indexes outside objects/pack, even during cancellation.
        using var stage = new NewDirectory(Path.Combine(git, "objects/incoming"));
        using var keep = wants.Count == 0 ? null :
            await ReceiveAsync(client, stage.Root, git, wants, initial.Values, repository.shallowCommits, ct);

        // Reopen after installing the index so object lookups see both sets of packs.
        using var current = await factory.OpenPrimitiveAsync(path, ct);
        await ObjectGraph.CheckAsync(current, updates, Array.Empty<RemoteReference>(), ct);
        foreach (var branch in updates)
        {
            if (!options.AllowNonFastForward && initial.TryGetValue(branch.Name, out var previous) &&
                !await ContainsAsync(current, branch.Hash, previous, ct))
                throw new IOException($"Non-fast-forward update of origin/{branch.Name}.");
        }
        await PublishAsync(current, initial, updates, ct);
    }

    private static async Task<bool> ContainsAsync(Repository repository, Hash tip, Hash expected, CancellationToken ct)
    {
        var seen = new HashSet<Hash>();
        var pending = new Stack<Hash>();
        pending.Push(tip);
        while (pending.Count != 0)
        {
            var id = pending.Pop();
            if (id.Equals(expected))
                return true;
            if (!seen.Add(id))
                continue;
            var commit = await RepositoryAccessor.ReadCommitAsync(repository, id, ct) ??
                throw new InvalidDataException($"Missing commit {id}.");
            foreach (var parent in commit.Parents)
                pending.Push(parent);
        }
        return false;
    }

    private static async Task<LockFile> ReceiveAsync(UploadPack client, string stage, string git,
        List<Hash> wants, IEnumerable<Hash> haves, HashSet<Hash>? shallow, CancellationToken ct)
    {
        var (name, _) = await client.DownloadAsync(stage, wants, haves, ct, shallow: shallow);
        var source = Path.Combine(stage, name);
        var target = Path.Combine(git, "objects/pack", name);
        var keep = new LockFile(target + ".keep");
        try
        {
            foreach (var extension in new[] { ".pack", ".idx" })
            {
                RejectLink(target + extension);
                if (File.Exists(target + extension))
                    CheckExisting(source + extension, target + extension, ct);
                else
                    File.Move(source + extension, target + extension);
            }
            return keep;
        }
        catch
        {
            keep.Dispose();
            throw;
        }
    }

    // An earlier fetch can leave a complete but unreferenced pack. Never pair
    // a new index with an unrelated or truncated file of the same name.
    private static void CheckExisting(string source, string target, CancellationToken ct)
    {
        using var expected = File.OpenRead(source);
        using var existing = File.OpenRead(target);
        var buffer = new byte[65536];
        if (existing.Length != expected.Length ||
            !GitBinary.Digest(existing, existing.Length, ObjectFormat.Sha256, buffer, ct).Equals(
                GitBinary.Digest(expected, expected.Length, ObjectFormat.Sha256, buffer, ct)))
            throw new InvalidDataException("Conflicting pack or index file.");
    }

    private static void RejectLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Refusing to update a linked Git path.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    // FETCH_HEAD can supply display-only fallbacks in the reader. For an update
    // compare only actual packed refs and loose files, with the latter winning.
    private static async Task<Dictionary<string, Hash>> SnapshotAsync(Repository repository, CancellationToken ct)
    {
        var result = new Dictionary<string, Hash>();
        foreach (var pair in await FileReferenceStore.ReadPackedRefsAsync(repository, ct))
            if (pair.Key.StartsWith(Prefix, StringComparison.Ordinal) && pair.Key != Prefix + "HEAD")
                result.Add(pair.Key.Substring(Prefix.Length), pair.Value.Hash);

        var root = Path.Combine(repository.GitPath, Prefix);
        RejectLink(root.TrimEnd('/'));
        var pending = new Stack<string>();
        if (Directory.Exists(root))
            pending.Push(root);
        while (pending.Count != 0)
        {
            foreach (var item in Directory.EnumerateFileSystemEntries(pending.Pop()))
            {
                ct.ThrowIfCancellationRequested();
                RejectLink(item);
                if (Directory.Exists(item))
                {
                    pending.Push(item);
                    continue;
                }
                var name = item.Substring(root.Length).Replace('\\', '/');
                if (name == "HEAD" || name.EndsWith(".lock", StringComparison.Ordinal))
                    continue;
                result[name] = repository.ObjectFormat.ReadHash(File.ReadAllText(item).Trim());
            }
        }
        return result;
    }

    private static async Task PublishAsync(Repository repository, Dictionary<string, Hash> initial,
        RemoteReference[] updates, CancellationToken ct)
    {
        var locks = new List<LockFile>();
        try
        {
            foreach (var update in updates)
            {
                var path = Path.Combine(repository.GitPath, Prefix + update.Name);
                var parent = repository.GitPath;
                var parts = (Prefix + update.Name).Split('/');
                for (var i = 0; i < parts.Length - 1; i++)
                {
                    parent = Path.Combine(parent, parts[i]);
                    RejectLink(parent);
                    Directory.CreateDirectory(parent);
                }
                var file = new LockFile(path + ".lock");
                locks.Add(file);
                file.Write(update.Hash);
            }
            var actual = await SnapshotAsync(repository, ct);
            GitPaths.CheckNames(actual.Keys.Union(updates.Select(b => b.Name)), true);
            foreach (var update in updates)
                if (actual.TryGetValue(update.Name, out var now) != initial.TryGetValue(update.Name, out var old) ||
                    !old.Equals(now))
                    throw new IOException($"Concurrent update of origin/{update.Name}.");

            // No cancellation between individual atomic replacements.
            ct.ThrowIfCancellationRequested();
            foreach (var file in locks)
                file.Commit();
        }
        finally
        {
            foreach (var file in locks)
                file.Dispose();
        }
    }

    private sealed class LockFile : IDisposable
    {
        private readonly string path;
        private readonly FileStream stream;
        private bool committed;

        internal LockFile(string path)
        {
            this.path = path;
            stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }

        internal void Write(Hash id)
        {
            GitBinary.WriteBytes(stream, Packets.Utf8.GetBytes(id + "\n"));
            stream.Flush();
        }

        internal void Commit()
        {
            stream.Dispose();
            var target = path.Substring(0, path.Length - ".lock".Length);
            if (File.Exists(target))
                File.Replace(path, target, null);
            else
                File.Move(path, target);
            committed = true;
        }

        public void Dispose()
        {
            stream.Dispose();
            if (!committed)
                File.Delete(path);
        }
    }
}
