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
using System.IO;
using System.Threading;

namespace GitReader.Fetch;

// DeflateStream can read past the end of a stream. Limit its input to one byte,
// but read the file and update the entry CRC in large blocks.
internal sealed class PackInput : Stream
{
    private readonly Stream file;
    private readonly CancellationToken ct;
    private readonly byte[] block = new byte[65536];
    private int start, cursor, length;
    private uint crc;

    internal PackInput(Stream file, CancellationToken ct)
    {
        this.file = file;
        this.ct = ct;
    }

    internal uint FinishEntry()
    {
        var result = ReftableReader.Crc32(block, cursor - start, start, crc);
        start = cursor;
        crc = 0;
        return result;
    }

    internal byte Next()
    {
        if (cursor == length)
        {
            ct.ThrowIfCancellationRequested();
            crc = FinishEntry();
            length = file.Read(block, 0, block.Length);
            cursor = start = 0;
            if (length == 0)
                throw new InvalidDataException("Truncated pack.");
        }
        return block[cursor++];
    }

    internal uint UInt32() => (uint)(Next() << 24 | Next() << 16 | Next() << 8 | Next());

    internal Hash ReadId(ObjectFormat format)
    {
        var bytes = new byte[format.ByteLength()];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = Next();
        return new Hash(bytes);
    }

    internal long Size(byte header)
    {
        long value = header & 15;
        for (var shift = 4; (header & 128) != 0; shift += 7)
        {
            header = Next();
            if (shift >= 63 || (shift == 60 && header > 7))
                throw new InvalidDataException("Invalid object size.");
            value |= (long)(header & 127) << shift;
        }
        return value;
    }

    internal long BaseOffset(long offset)
    {
        var b = Next();
        long distance = b & 127;
        while ((b & 128) != 0)
        {
            b = Next();
            if (distance >= (long.MaxValue >> 7))
                throw new InvalidDataException("Invalid delta offset.");
            distance = ((distance + 1) << 7) | (uint)(b & 127);
        }
        if (distance == 0 || distance > offset - 12)
            throw new InvalidDataException("Missing delta base.");
        return offset - distance;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (count == 0)
            return 0;
        buffer[offset] = Next();
        return 1;
    }

    public override long Position
    {
        get => file.Position - length + cursor;
        set => throw new NotSupportedException();
    }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => file.Length;
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
