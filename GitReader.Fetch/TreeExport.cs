////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Internal;
using GitReader.Primitive;
using GitReader.Structures;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Fetch;

/// <summary>Exports a complete commit without updating any Git references.</summary>
public static class TreeExport
{
#if NET8_0_OR_GREATER
    internal static bool CanSetMode => !OperatingSystem.IsWindows();
#else
    internal static bool CanSetMode => false;
#endif

    /// <summary>Exports raw blob contents to a new directory. Submodules become empty directories.</summary>
    /// <param name="commit">Commit in an open repository.</param>
    /// <param name="path">New destination directory.</param>
    /// <param name="ct">Token used to cancel before publication.</param>
    /// <returns>A task that completes when the export is visible.</returns>
    /// <exception cref="NotSupportedException">The tree contains a symbolic link or unsupported mode.</exception>
    /// <exception cref="IOException">The destination already exists or cannot be created.</exception>
    public static Task ExportAsync(this Commit commit, string path, CancellationToken ct = default) =>
        commit.ExportAsync(path, new FetchOptions().MaxExpandedBytes, ct);

    /// <summary>Exports a complete commit with a total output size limit.</summary>
    /// <param name="commit">Commit in an open repository.</param>
    /// <param name="path">New destination directory.</param>
    /// <param name="maxBytes">Maximum total bytes to write, counting repeated blobs separately.</param>
    /// <param name="ct">Token used to cancel before publication.</param>
    /// <returns>A task that completes when the export is visible.</returns>
    /// <exception cref="InvalidDataException">A path is unsafe or the output exceeds the limit.</exception>
    public static async Task ExportAsync(this Commit commit, string path, long maxBytes, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (repository, root) = commit.TreeSource;
        var target = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if ((target + Path.DirectorySeparatorChar).StartsWith(repository.GitPath + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase))
            throw new IOException("Cannot export into Git metadata.");
        using var stage = new NewDirectory(path);
        await WriteAsync(repository, root, stage.Root, maxBytes, ct);
        stage.Publish(ct);
    }

    // Inspect every tree before writing any files. In particular never follow
    // an entry that a previous tree component could have created as a link.
    internal static async Task WriteAsync(Repository repository, Hash root, string destination,
        long remaining, CancellationToken ct, CheckoutIndex? checkout = null)
    {
        var pending = new Stack<(Hash Tree, string Prefix)>();
        pending.Push((root, ""));
        var entries = new List<(string Name, PrimitiveTreeEntry Entry)>();
        while (pending.Count != 0)
        {
            var (tree, prefix) = pending.Pop();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var children = await RepositoryAccessor.ReadTreeAsync(repository, tree, ct);
            foreach (var child in children.Children)
            {
                ct.ThrowIfCancellationRequested();
                GitPaths.CheckComponent(child.Name);
                if (!names.Add(child.Name.Normalize()))
                    throw new InvalidDataException("Conflicting names in Git tree.");
                var name = prefix + child.Name;
                if (name.Length > 4096 || entries.Count >= 4_000_000)
                    throw new InvalidDataException("Tree exceeds path or entry limits.");
                switch ((int)child.Modes)
                {
                    case 0x4000: // 040000
                        pending.Push((child.Hash, name + "/"));
                        break;
                    case 0x81a4: // 100644
                    case 0x81ed: // 100755
                    case 0xe000 when checkout == null: // 160000
                        break;
                    default:
                        throw new NotSupportedException($"Cannot export mode {Convert.ToString((int)child.Modes, 8)}.");
                }
                if (checkout != null && child.Name.Equals(".gitattributes", StringComparison.OrdinalIgnoreCase))
                    await CheckoutIndex.CheckAttributesAsync(repository, child.Hash, ct);
                entries.Add((name, child));
            }
        }

        var buffer = new byte[65536];
        foreach (var (name, entry) in entries)
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.Combine(destination, name);
            if (entry.SpecialModes != PrimitiveSpecialModes.Blob)
            {
                Directory.CreateDirectory(path);
                continue;
            }

            using var input = await RepositoryAccessor.OpenBlobAsync(repository, entry.Hash, ct);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
            int read;
            while ((read = await input.ReadAsync(buffer, 0, buffer.Length, ct)) != 0)
            {
                if (remaining < read)
                    throw new InvalidDataException("Export exceeds the configured size limit.");
                remaining -= read;
                await file.WriteAsync(buffer, 0, read, ct);
            }
            checkout?.Add(name, entry, file.Length);
#if NET8_0_OR_GREATER
            if (CanSetMode && (entry.Modes & PrimitiveModeFlags.OwnerExecute) != 0)
            {
                var mode = File.GetUnixFileMode(path);
                File.SetUnixFileMode(path, mode | (UnixFileMode)(((int)mode & 0x124) >> 2));
            }
#endif
        }
    }
}
