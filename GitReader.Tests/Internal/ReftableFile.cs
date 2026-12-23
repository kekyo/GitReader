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
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace GitReader.Internal;

// Small test inputs assembled independently of the reader. Each record is
// supplied as bytes so malformed fields can be tested with a valid footer.
internal sealed class ReftableFile(ObjectFormat format)
{
    internal readonly ObjectFormat Format = format;
    internal string Identifier = format == ObjectFormat.Sha256 ? "s256" : "sha1";
    private readonly List<byte> blocks = new();
    internal ulong Min = 1;
    internal ulong Max = 1;
    internal int BlockSize;
    internal int Version = format == ObjectFormat.Sha256 ? 2 : 1;
    internal int HeaderSize => Version == 1 ? 24 : 28;
    internal readonly ulong[] Sections = new ulong[5];

    internal static byte[] BigEndian(ulong value, int width)
    {
        var result = new byte[width];
        for (var i = width - 1; i >= 0; i--)
        {
            result[i] = (byte)value;
            value >>= 8;
        }
        return result;
    }

    internal static byte[] Varint(ulong value)
    {
        var bytes = new List<byte> { (byte)(value & 127) };
        while ((value >>= 7) != 0)
        {
            value--;
            bytes.Insert(0, (byte)(128 | (value & 127)));
        }
        return bytes.ToArray();
    }

    private static byte[] Text(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        return [.. Varint((ulong)data.Length), .. data];
    }

    internal static byte[] Key(byte[] suffix, int type, int prefix = 0) =>
        [.. Varint((ulong)prefix), .. Varint((ulong)(suffix.Length * 8 + type)), .. suffix];

    internal byte[] Oid(byte value) =>
        Enumerable.Repeat(value, Format == ObjectFormat.Sha256 ? 32 : 20).ToArray();

    internal byte[] Reference(string name, byte value, ulong delta = 0) =>
        [.. Key(Encoding.UTF8.GetBytes(name), 1), .. Varint(delta), .. Oid(value)];

    internal static byte[] Symbolic(string name, string target) =>
        [.. Key(Encoding.UTF8.GetBytes(name), 3), 0, .. Text(target)];

    internal static byte[] LogKey(string name, ulong update) =>
        [.. Encoding.UTF8.GetBytes(name), 0, .. BigEndian(~update, 8)];

    internal byte[] Log(string name, ulong update, byte old, byte current,
        string message, ulong seconds = 1700000000, int offset = 0) =>
        [.. Key(LogKey(name, update), 1), .. Oid(old), .. Oid(current),
            .. Text("Git Reader"), .. Text("reader@example.com"), .. Varint(seconds),
            .. BigEndian(unchecked((ushort)offset), 2), .. Text(message)];

    private static byte[] Compress(byte[] data)
    {
        using var stream = new MemoryStream();
        using (var deflate = new DeflateStream(stream, CompressionMode.Compress, true))
        {
            deflate.Write(data, 0, data.Length);
        }
        // zlib framing for the raw deflate payload, also on .NET Framework.
        uint a = 1, b = 0;
        foreach (var value in data)
        {
            a = (a + value) % 65521;
            b = (b + a) % 65521;
        }
        return [0x78, 0x9c, .. stream.ToArray(), .. BigEndian(b << 16 | a, 4)];
    }

    internal ulong AddBlock(char type, params byte[][] records)
    {
        var position = blocks.Count == 0 ? 0 : HeaderSize + blocks.Count;
        var start = (position == 0 ? HeaderSize : 0) + 4;
        var data = new List<byte>();
        var restarts = new List<byte>();
        foreach (var record in records)
        {
            if (record[0] == 0)
            {
                restarts.AddRange(BigEndian((ulong)(start + data.Count), 3));
            }
            data.AddRange(record);
        }
        data.AddRange(restarts);
        data.AddRange(BigEndian((ulong)restarts.Count / 3, 2));
        blocks.Add((byte)type);
        blocks.AddRange(BigEndian((ulong)(start + data.Count), 3));
        blocks.AddRange(type == 'g' ? Compress(data.ToArray()) : data);
        return (ulong)position;
    }

    internal void Pad()
    {
        var remainder = (HeaderSize + blocks.Count) % BlockSize;
        if (remainder != 0)
        {
            blocks.AddRange(new byte[BlockSize - remainder]);
        }
    }

    internal byte[] Build()
    {
        byte[] header = [.. Encoding.ASCII.GetBytes("REFT"), (byte)Version,
            .. BigEndian((ulong)BlockSize, 3), .. BigEndian(Min, 8), .. BigEndian(Max, 8),
            .. Encoding.ASCII.GetBytes(Version == 1 ? "" : Identifier)];
        byte[] footer = [.. header, .. Sections.SelectMany(s => BigEndian(s, 8))];
        uint crc = uint.MaxValue;
        foreach (var value in footer)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320U;
            }
        }
        return [.. header, .. blocks, .. footer, .. BigEndian(~crc, 4)];
    }

    internal static string CreateRepository(params ReftableFile[] files)
    {
        var path = RepositoryTestsSetUp.GetBasePath(Guid.NewGuid().ToString("N"));
        var directory = Directory.CreateDirectory(Path.Combine(path, ".git", "reftable")).FullName;
        File.WriteAllText(Path.Combine(path, ".git", "config"),
            "[core]\nrepositoryformatversion=1\n[extensions]\nrefStorage=reftable\n" +
            (files.Length > 0 && files[0].Format == ObjectFormat.Sha256 ? "objectformat=sha256\n" : ""));
        var names = new List<string>();
        foreach (var file in files)
        {
            var name = $"table-{names.Count}.ref";
            File.WriteAllBytes(Path.Combine(directory, name), file.Build());
            names.Add(name);
        }
        File.WriteAllLines(Path.Combine(directory, "tables.list"), names);
        return path;
    }
}
