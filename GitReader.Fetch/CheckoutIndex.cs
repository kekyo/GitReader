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
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using static GitReader.Fetch.GitBinary;

namespace GitReader.Fetch;

internal sealed class CheckoutIndex
{
    private readonly List<(byte[] Name, PrimitiveTreeEntry Entry, uint Size)> entries = new();

    internal void Add(string name, PrimitiveTreeEntry entry, long size) =>
        entries.Add((Packets.Utf8.GetBytes(name), entry, (uint)size));

    // Conservatively reject conversion rules even when their pattern would not
    // match this checkout. Never execute filters or consult external helpers.
    internal static async Task CheckAttributesAsync(Repository repository, Hash id, CancellationToken ct)
    {
        using var blob = await RepositoryAccessor.OpenBlobAsync(repository, id, ct);
        var buffer = new byte[65536];
        using var data = new MemoryStream();
        int read;
        while ((read = await blob.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
        {
            if (data.Length + read > 1024 * 1024)
                throw new NotSupportedException("Cannot check large attribute files.");
            data.Write(buffer, 0, read);
        }
        foreach (var line in Packets.Utf8.GetString(data.ToArray()).Split('\n'))
        {
            if (line.TrimStart().StartsWith("#", StringComparison.Ordinal))
                continue;
            foreach (var token in line.Split(' ', '\t', '\r'))
            {
                if (token.Split('=')[0] is "filter" or "text" or "eol" or "crlf" or "ident" or "working-tree-encoding")
                    throw new NotSupportedException("Checkout with Git attribute conversions is unsupported.");
            }
        }
    }

    private static int Compare(byte[] left, byte[] right)
    {
        for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            int difference = left[i] - right[i];
            if (difference != 0)
                return difference;
        }
        return left.Length.CompareTo(right.Length);
    }

    internal void Write(string git, ObjectFormat format, CancellationToken ct)
    {
        // Index v2 sorts flat UTF-8 paths bytewise, independently of tree order.
        entries.Sort((a, b) => Compare(a.Name, b.Name));
        using var file = new FileStream(Path.Combine(git, "index"), FileMode.CreateNew, FileAccess.ReadWrite);
        WriteUInt32(file, 0x44495243);
        WriteUInt32(file, 2);
        WriteUInt32(file, (uint)entries.Count);
        foreach (var (name, entry, size) in entries)
        {
            ct.ThrowIfCancellationRequested();
            var start = file.Position;
            // Leave the stat cache timestamps, device, inode and ownership
            // unset so Git checks content on the first refresh.
            for (var i = 0; i < 6; i++)
                WriteUInt32(file, 0);
            WriteUInt32(file, (uint)entry.Modes);
            WriteUInt32(file, 0);
            WriteUInt32(file, 0);
            WriteUInt32(file, size);
            WriteBytes(file, entry.Hash.HashCode);
            var flags = Math.Min(name.Length, 0xfff);
            file.WriteByte((byte)(flags >> 8));
            file.WriteByte((byte)flags);
            WriteBytes(file, name);
            do
            {
                file.WriteByte(0);
            } while ((file.Position - start) % 8 != 0);
        }
        AppendChecksum(file, format, ct);
    }
}
