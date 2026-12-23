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
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Threading;
using static GitReader.Fetch.GitBinary;

namespace GitReader.Fetch;

// The pack is immutable. A private scratch file holds uncompressed data so
// a forward REF_DELTA or a long chain need not fit in memory.
internal sealed class PackIndexer
{
    private sealed class Entry
    {
        internal long Offset, Start, Size;
        internal uint Crc;
        internal int Type;
        internal byte[] Key = null!;
        internal Hash Id;
        internal List<Entry>? Children;
    }

    private readonly ObjectFormat format;
    private readonly CancellationToken ct;
    private readonly Stream data;
    private readonly byte[] buffer = new byte[65536];
    private readonly List<Entry> entries = new();
    private readonly Queue<Entry> resolved = new();
    private readonly Dictionary<Hash, List<Entry>> references = new();
    private long remaining;

    private PackIndexer(ObjectFormat format, Stream data, long limit, CancellationToken ct)
    {
        this.format = format;
        this.data = data;
        remaining = limit;
        this.ct = ct;
    }

    internal static Hash Build(string pack, string index, ObjectFormat format, FetchOptions options, CancellationToken ct)
    {
        using var file = File.OpenRead(pack);
        if (file.Length < 12 + format.ByteLength())
            throw new InvalidDataException("Truncated pack header.");
        using var scratch = new FileStream(index + ".tmp", FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 65536, FileOptions.DeleteOnClose);
        var builder = new PackIndexer(format, scratch, options.MaxExpandedBytes, ct);
        var digest = Digest(file, file.Length - format.ByteLength(), format, builder.buffer, ct);
        file.Position = 0;
        using var input = new PackInput(file, ct);
        builder.Scan(input, options.MaxObjects);
        if (input.Position != input.Length - format.ByteLength() || !digest.Equals(input.ReadId(format)))
            throw new InvalidDataException("Incorrect pack length or checksum.");
        builder.Resolve();
        builder.WriteIndex(index, digest);
        return digest;
    }

    private void Scan(PackInput input, int maxObjects)
    {
        if (input.UInt32() != 0x5041434b || input.UInt32() is not (2 or 3))
            throw new InvalidDataException("Unsupported pack signature or version.");
        var count = input.UInt32();
        if (count > maxObjects)
            throw new InvalidDataException("Too many objects in pack.");
        input.FinishEntry();
        var offsets = new Dictionary<long, Entry>();
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var entry = new Entry { Offset = input.Position, Start = data.Length };
            var header = input.Next();
            entry.Type = (header >> 4) & 7;
            entry.Size = input.Size(header);
            Reserve(entry.Size);
            switch (entry.Type)
            {
                case 6:
                    if (!offsets.TryGetValue(input.BaseOffset(entry.Offset), out var parent))
                        throw new InvalidDataException("Delta base does not start at an entry.");
                    (parent.Children ??= new()).Add(entry);
                    break;
                case 7:
                    var id = input.ReadId(format);
                    if (!references.TryGetValue(id, out var children))
                        references.Add(id, children = new());
                    children.Add(entry);
                    break;
                case < 1 or > 4:
                    throw new InvalidDataException("Unsupported pack object type.");
            }
            Inflate(input, entry.Size);
            entry.Crc = input.FinishEntry();
            offsets.Add(entry.Offset, entry);
            entries.Add(entry);
            if (entry.Type <= 4)
                Identify(entry);
        }
    }

    private void Reserve(long size)
    {
        if (size < 0 || size > remaining)
            throw new InvalidDataException("Pack exceeds the configured expansion limit.");
        remaining -= size;
    }

    private void Inflate(PackInput input, long size)
    {
        int cmf = input.Next(), flags = input.Next();
        if ((cmf & 15) != 8 || cmf > 0x78 || (flags & 32) != 0 || (cmf * 256 + flags) % 31 != 0)
            throw new InvalidDataException("Invalid zlib header.");
        using var inflater = new DeflateStream(input, CompressionMode.Decompress, true);
        uint adler = 1;
        int read;
        while ((read = inflater.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            if ((size -= read) < 0)
                throw new InvalidDataException("Excess inflated data.");
            adler = ReftableReader.Adler32(buffer, 0, read, adler);
            data.Write(buffer, 0, read);
        }
        if (size != 0 || input.UInt32() != adler)
            throw new InvalidDataException("Invalid zlib length or checksum.");
    }

    private void Identify(Entry entry)
    {
        var type = ((ObjectTypes)entry.Type).ToString().ToLowerInvariant();
        var header = Packets.Utf8.GetBytes(type + " " + entry.Size.ToString(CultureInfo.InvariantCulture) + "\0");
        data.Position = entry.Start;
        entry.Id = Digest(data, entry.Size, format, buffer, ct, header);
        entry.Key = entry.Id.HashCode;
        resolved.Enqueue(entry);
    }

    private void Resolve()
    {
        var count = 0;
        while (resolved.Count > 0)
        {
            var parent = resolved.Dequeue();
            count++;
            if (parent.Children != null)
                foreach (var child in parent.Children)
                    Apply(parent, child);
            if (references.TryGetValue(parent.Id, out var children))
            {
                references.Remove(parent.Id);
                foreach (var child in children)
                    Apply(parent, child);
            }
        }
        if (count != entries.Count)
            throw new InvalidDataException("Unresolved delta base. A self-contained pack is required.");
    }

    private void Apply(Entry parent, Entry child)
    {
        long cursor = child.Start, end = cursor + child.Size;
        int Next()
        {
            if (cursor >= end)
                throw new InvalidDataException("Truncated delta instruction.");
            if (data.Position != cursor)
                data.Position = cursor;
            cursor++;
            return data.ReadByte();
        }

        long Size()
        {
            long value = 0;
            for (var shift = 0; shift < 63; shift += 7)
            {
                var b = Next();
                value |= (long)(b & 127) << shift;
                if (b < 128)
                    return value;
            }
            throw new InvalidDataException("Invalid delta size.");
        }

        if (Size() != parent.Size)
            throw new InvalidDataException("Delta base size mismatch.");
        child.Type = parent.Type;
        child.Start = data.Length;
        child.Size = Size();
        Reserve(child.Size);
        var left = child.Size;
        while (cursor < end)
        {
            ct.ThrowIfCancellationRequested();
            var code = Next();
            long source;
            int count;
            if ((code & 0x80) != 0)
            {
                // Copy offsets and lengths contain only the bytes selected by the opcode.
                long offset = 0;
                count = 0;
                for (var bit = 0; bit < 4; bit++)
                    if ((code & (1 << bit)) != 0)
                        offset |= (long)Next() << (8 * bit);
                for (var bit = 0; bit < 3; bit++)
                    if ((code & (16 << bit)) != 0)
                        count |= Next() << (8 * bit);
                if (count == 0)
                    count = 65536;
                if (offset + count > parent.Size)
                    throw new InvalidDataException("Delta copy exceeds its base.");
                source = parent.Start + offset;
            }
            else
            {
                if (code == 0 || code > end - cursor)
                    throw new InvalidDataException("Invalid delta literal.");
                source = cursor;
                count = code;
                cursor += count;
            }
            if ((left -= count) < 0)
                throw new InvalidDataException("Oversized delta result.");
            while (count > 0)
            {
                data.Position = source;
                var read = data.Read(buffer, 0, Math.Min(count, buffer.Length));
                if (read == 0)
                    throw new InvalidDataException("Missing delta data.");
                data.Position = data.Length;
                data.Write(buffer, 0, read);
                source += read;
                count -= read;
            }
        }
        if (left != 0)
            throw new InvalidDataException("Incomplete delta result.");
        Identify(child);
    }

    private void WriteIndex(string path, Hash digest)
    {
        entries.Sort((a, b) => a.Id.CompareTo(b.Key, 0));
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite);
        WriteUInt32(output, 0xff744f63);
        WriteUInt32(output, 2);
        var position = 0;
        for (var prefix = 0; prefix < 256; prefix++)
        {
            while (position < entries.Count && entries[position].Key[0] == prefix)
                position++;
            WriteUInt32(output, (uint)position);
        }
        Hash previous = default;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (previous.Equals(entry.Id))
                throw new InvalidDataException("Duplicate object in pack.");
            WriteBytes(output, entry.Key);
            previous = entry.Id;
        }
        foreach (var entry in entries)
            WriteUInt32(output, entry.Crc);
        uint large = 0;
        foreach (var entry in entries)
            WriteUInt32(output, entry.Offset <= int.MaxValue ? (uint)entry.Offset : 0x80000000 | large++);
        foreach (var entry in entries)
        {
            if (entry.Offset > int.MaxValue)
            {
                WriteUInt32(output, (uint)(entry.Offset >> 32));
                WriteUInt32(output, (uint)entry.Offset);
            }
        }
        WriteBytes(output, digest.HashCode);
        AppendChecksum(output, format, ct);
    }
}
