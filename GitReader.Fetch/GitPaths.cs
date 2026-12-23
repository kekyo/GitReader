////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace GitReader.Fetch;

internal static class GitPaths
{
    // Apply the same portable name restrictions when cloning on any OS.
    internal static void CheckComponent(string name)
    {
        var device = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if (name.Length == 0 || name == "." || name == ".." ||
            name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal) ||
            name.Any(c => char.IsControl(c) || "<>:\"/\\|?*\ufffd".IndexOf(c) >= 0 ||
                char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) ||
            name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("git~1", StringComparison.OrdinalIgnoreCase) ||
            device is "AUX" or "NUL" or "CON" or "PRN" or "CONIN$" or "CONOUT$" ||
            (device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) ||
                device.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".IndexOf(device[3]) >= 0))
            throw new InvalidDataException("Unsafe Git path component.");
    }

    internal static void CheckRef(string name)
    {
        if (name.Contains("..") || name.Contains("@{") || name.Any(c => " ~^[".IndexOf(c) >= 0))
            throw new InvalidDataException("Invalid Git reference name.");
        foreach (var part in name.Split('/'))
        {
            CheckComponent(part);
            if (part[0] == '.' || part.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid Git reference component.");
        }
    }

    internal static void CheckNames(IEnumerable<string> names, bool branches)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (branches)
            files.Add("HEAD");
        foreach (var name in names)
        {
            CheckRef(name);
            var path = name.Normalize();
            if (!files.Add(path) || directories.Contains(path))
                throw new InvalidDataException("Conflicting Git reference names.");
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
            {
                var parent = path.Substring(0, slash);
                if (files.Contains(parent))
                    throw new InvalidDataException("Conflicting Git reference paths.");
                directories.Add(parent);
            }
        }
    }

    internal static void Write(string directory, string relative, string content)
    {
        var path = Path.Combine(directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        GitBinary.WriteBytes(file, Packets.Utf8.GetBytes(content));
    }
}

// Keep incomplete results on the destination volume and publish once.
internal sealed class NewDirectory : IDisposable
{
    private readonly string? destination;
    internal readonly string Root;
    private bool published;

    internal NewDirectory(string path) : this(path, false)
    {
    }

    internal static NewDirectory Temporary(string parent) => new(parent, true);

    private NewDirectory(string path, bool temporary)
    {
        var parent = Path.GetFullPath(path);
        if (!temporary)
        {
            destination = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            // A path ending in .git is interpreted as the metadata root by
            // RepositoryFactory. Never nest a new clone or export inside it.
            if (destination.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(part => part.TrimEnd(' ', '.').Equals(".git", StringComparison.OrdinalIgnoreCase)))
                throw new IOException("The destination cannot be inside Git metadata.");
            parent = Path.GetDirectoryName(destination);
            if (string.IsNullOrEmpty(parent) || File.Exists(destination) || Directory.Exists(destination))
                throw new IOException("The destination must be a new directory.");
        }
        Root = Path.Combine(parent!, ".gitreader-" + Guid.NewGuid().ToString("N"));
        if (File.Exists(Root) || Directory.Exists(Root))
            throw new IOException("Temporary directory already exists.");
        Directory.CreateDirectory(Root);
    }

    internal void Publish(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Directory.Move(Root, destination ?? throw new InvalidOperationException());
        published = true;
    }

    public void Dispose()
    {
        if (!published)
            Directory.Delete(Root, true);
    }
}
