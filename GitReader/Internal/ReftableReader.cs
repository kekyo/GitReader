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
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Internal;

// Read one immutable table in file order. A full snapshot doesn't need the
// optional lookup indexes, so only decode reference and log records.
internal static class ReftableReader
{
    private static readonly uint[] crcTable = CreateCrcTable();

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (var i = 0; i < table.Length; i++)
        {
            var crc = (uint)i;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0U : 0xedb88320U);
            }
            table[i] = crc;
        }
        return table;
    }

    internal static uint Crc32(byte[] buffer, int count, int offset = 0, uint previous = 0)
    {
        if ((uint)offset > (uint)buffer.Length || (uint)count > (uint)(buffer.Length - offset))
            throw new ArgumentOutOfRangeException(nameof(count));

        var crc = ~previous;
        unsafe
        {
            fixed (byte* start = buffer)
            fixed (uint* table = crcTable)
            {
                var p = start + offset;
                for (var i = 0; i < count; i++)
                    crc = (crc >> 8) ^ table[(crc ^ *p++) & 0xff];
            }
        }
        return ~crc;
    }

    private static async Task ReadFullyAsync(
        Stream stream, byte[] buffer, int offset, int count, CancellationToken ct)
    {
        while (count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var read = await stream.ReadAsync(buffer, offset, count, ct);
            if (read == 0)
            {
                throw new InvalidDataException("Unexpected end of reftable.");
            }
            offset += read;
            count -= read;
        }
    }

    // DeflateStream does not report the number of compressed bytes consumed
    // on all targets. Only let it read ahead within the current deflate byte.
    // All file I/O still uses pooled buffers and asynchronous reads.
    private sealed class LogInput : MemoryStream
    {
        public LogInput(byte[] bytes, int count) :
            base(bytes, 0, count, false)
        {
            Position = 2;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            base.Read(buffer, offset, Math.Min(count, 1));
    }

    internal static uint Adler32(byte[] buffer, int offset, int end, uint previous = 1)
    {
        // The block length includes the header. Only [offset, end) was inflated.
        if ((uint)offset > (uint)buffer.Length)
            throw new ArgumentOutOfRangeException(nameof(offset));
        if (end < offset || end > buffer.Length)
            throw new ArgumentOutOfRangeException(nameof(end));

        uint a = previous & 0xffff;
        uint b = previous >> 16;
        unsafe
        {
            fixed (byte* start = buffer)
            {
                var p = start + offset;
                var remaining = end - offset;
                while (remaining > 0)
                {
                    // Largest n for which 65520*(n+1) + 255*n*(n+1)/2 fits in uint.
                    var count = Math.Min(remaining, 5552);
                    remaining -= count;
                    for (var i = 0; i < count; i++)
                    {
                        a += *p++;
                        b += a;
                    }
                    a %= 65521;
                    b %= 65521;
                }
            }
        }
        return (b << 16) | a;
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    private static async ValueTask<int> ReadLogAsync(
#else
    private static async Task<int> ReadLogAsync(
#endif
        Stream stream, BufferPool pool, ReftableStack stack,
        ReftableBlock.Section section, int start, int length, long end, CancellationToken ct)
    {
        var position = stream.Position - start;
        // block_len describes the uncompressed block. Reserve room for zlib
        // overhead when the input is incompressible.
        var count = (int)Math.Min(end - stream.Position, length + (length >> 3) + 64);
        if (length < start + 6 || count < 6)
        {
            throw new InvalidDataException("Truncated reftable log block.");
        }
        using var input = pool.Take(count);
        await ReadFullyAsync(stream, input, 0, count, ct);
        if ((input[0] & 15) != 8 || input[0] > 0x78 || (input[1] & 32) != 0 ||
            ((input[0] << 8) | input[1]) % 31 != 0)
        {
            throw new InvalidDataException("Invalid reftable zlib header.");
        }

        using var output = pool.Take(length);
        using var source = new LogInput(input, count);
        using (var inflater = new DeflateStream(source, CompressionMode.Decompress, true))
        {
            var offset = start;
            while (offset < length)
            {
                ct.ThrowIfCancellationRequested();
                var read = inflater.Read(output, offset, length - offset);
                if (read == 0)
                {
                    throw new InvalidDataException("Truncated reftable log data.");
                }
                offset += read;
            }
            if (inflater.Read(output, 0, 1) != 0)
            {
                throw new InvalidDataException("Invalid reftable log length.");
            }
        }

        var consumed = (int)source.Position;
        if (consumed > count - 4)
        {
            throw new InvalidDataException("Missing reftable log checksum.");
        }
        Utilities.MakeBigEndian(input, consumed, 4);
        if (BitConverter.ToUInt32(input, consumed) != Adler32(output, start, length))
        {
            throw new InvalidDataException("Invalid reftable log checksum.");
        }
        var block = new ReftableBlock(output, start, length, section.Previous);
        block.ReadLogs(stack, ct);
        section.Add(position, block);
        return consumed + 4;
    }

    public static async Task ReadAsync(
        Stream stream, BufferPool pool, ReftableStack stack, CancellationToken ct)
    {
        using var header = pool.Take(28);
        await ReadFullyAsync(stream, header, 0, 24, ct);
        if (header[0] != 'R' || header[1] != 'E' || header[2] != 'F' || header[3] != 'T')
        {
            throw new InvalidDataException("Invalid reftable signature.");
        }
        var headerSize = header[4] switch
        {
            1 => 24,
            2 => 28,
            _ => throw new InvalidDataException($"Invalid reftable version: {header[4]}"),
        };
        // Version 1 implies SHA-1. Each v2 table declares its own four-byte
        // identifier, even when the only record is a symbolic HEAD.
        var tableFormat = ObjectFormat.Sha1;
        if (headerSize == 28)
        {
            await ReadFullyAsync(stream, header, 24, 4, ct);
            tableFormat = System.Text.Encoding.ASCII.GetString(header, 24, 4) switch
            {
                "sha1" => ObjectFormat.Sha1,
                "s256" => ObjectFormat.Sha256,
                _ => throw new InvalidDataException("Unknown reftable hash format.")
            };
        }
        if (tableFormat != stack.Format)
            throw new InvalidDataException($"Reftable hash format does not match {stack.Format}.");

        var blockSize = ReftableBlock.UInt24(header, 5);
        var min = ReftableBlock.UInt64(header, 8);
        var max = ReftableBlock.UInt64(header, 16);
        var footerSize = headerSize + 44;
        var end = stream.Length - footerSize;
        if (max < min || end < headerSize)
        {
            throw new InvalidDataException("Invalid reftable header.");
        }

        using var footer = pool.Take(footerSize);
        stream.Position = end;
        await ReadFullyAsync(stream, footer, 0, footerSize, ct);
        for (var i = 0; i < headerSize; i++)
        {
            if (header[i] != footer[i])
            {
                throw new InvalidDataException("Reftable headers disagree.");
            }
        }
        var checksum = Crc32(footer, footerSize - 4);
        Utilities.MakeBigEndian(footer, footerSize - 4, 4);
        if (BitConverter.ToUInt32(footer, footerSize - 4) != checksum)
        {
            throw new InvalidDataException("Invalid reftable footer checksum.");
        }

        long Position(int field)
        {
            var offset = ReftableBlock.UInt64(footer, headerSize + field * 8);
            if (field == 1)
            {
                // The low five bits describe the abbreviated object ID length.
                offset >>= 5;
            }
            if (offset != 0 && (offset < (ulong)headerSize || offset >= (ulong)end))
            {
                throw new InvalidDataException("Invalid reftable section position.");
            }
            return (long)offset;
        }

        var refIndex = Position(0);
        var objects = Position(1);
        var objectIndex = Position(2);
        var logs = Position(3);
        var logIndex = Position(4);
        var abbreviation = footer[headerSize + 15] & 31;
        if (objects != 0 && (abbreviation < 2 || abbreviation > stack.Format.ByteLength()))
        {
            throw new InvalidDataException("Invalid reftable object ID length.");
        }
        // Empty tables have a header and footer but no first block.
        if (end == headerSize)
        {
            return;
        }
        using var blockHeader = pool.Take(4);
        var position = 0L;
        var inObjects = false;
        var inLogs = false;
        var inIndex = false;
        var foundRefIndex = false;
        var foundObjectIndex = false;
        var foundLogIndex = false;
        var section = new ReftableBlock.Section();
        var referenceBlocks = objects == 0 ? null : new HashSet<ulong>();
        while (position < end)
        {
            var prefix = position == 0 ? headerSize : 0;
            if (end - position < prefix + 4)
            {
                throw new InvalidDataException("Truncated reftable block header.");
            }
            stream.Position = position + prefix;
            await ReadFullyAsync(stream, blockHeader, 0, 4, ct);
            var type = blockHeader[0];
            var length = ReftableBlock.UInt24(blockHeader, 1);
            if (type == 'g')
            {
                if (inLogs ? inIndex : position != logs)
                {
                    throw new InvalidDataException("Invalid reftable log position.");
                }
                if (!inLogs) section = new();
                inLogs = true;
                inIndex = false;
                var limit = logIndex == 0 ? end : logIndex;
                position += prefix + 4 + await ReadLogAsync(
                    stream, pool, stack, section, prefix + 4, length, limit, ct);
                continue;
            }
            // A single-level index may exceed the file's block size.
            if (length < prefix + 6 || length > end - position ||
                (type != 'i' && blockSize != 0 && length > blockSize) ||
                (type != 'r' && type != 'i' && type != 'o') ||
                (position == 0 && type != 'r') ||
                (inLogs && type != 'i') ||
                (!inLogs && logs != 0 && position + length > logs))
            {
                throw new InvalidDataException("Invalid reftable block.");
            }

            if (type == 'i')
            {
                // The footer points to the highest index level. Unlike the
                // compressed logs, each index block can be padded. Match
                // offsets only at block boundaries in the correct section.
                var index = inLogs ? logIndex : inObjects ? objectIndex : refIndex;
                if (index == 0)
                {
                    throw new InvalidDataException("Unexpected reftable index.");
                }
                inIndex = true;
                if (position == index)
                {
                    if (inLogs) foundLogIndex = true;
                    else if (inObjects) foundObjectIndex = true;
                    else foundRefIndex = true;
                }
            }
            else if (type == 'o')
            {
                if (inObjects ? inIndex : position != objects)
                {
                    throw new InvalidDataException("Invalid reftable object position.");
                }
                if (!inObjects) section = new();
                inObjects = true;
                inIndex = false;
            }
            else if (inObjects || inIndex)
            {
                throw new InvalidDataException("Unexpected reftable reference block.");
            }

            using var buffer = pool.Take(length);
            var start = prefix + 4;
            await ReadFullyAsync(stream, buffer, start, length - start, ct);
            // Index levels restart their key range, unlike consecutive data blocks.
            var block = new ReftableBlock(buffer, start, length, inIndex ? null : section.Previous);
            if (inIndex)
            {
                block.ReadIndex(section, ct);
            }
            else if (inObjects)
            {
                block.ReadObjects(abbreviation, referenceBlocks!, ct);
            }
            else
            {
                referenceBlocks?.Add((ulong)position);
                block.ReadReferences(stack, max - min, ct);
            }
            section.Add(position, block);

            // The last block can omit padding even in an aligned file.
            var next = position + length;
            if (blockSize > length && next < end && next != logs)
            {
                stream.Position = next;
                await ReadFullyAsync(stream, blockHeader, 0, 1, ct);
                if (blockHeader[0] == 0)
                {
                    next = position + blockSize;
                }
            }
            if (next > end || (!inLogs && logs != 0 && next > logs))
            {
                throw new InvalidDataException("Invalid reftable padding.");
            }
            position = next;
        }
        if ((refIndex != 0 && !foundRefIndex) || (objects != 0 && !inObjects) ||
            (objectIndex != 0 && !foundObjectIndex) || (logs != 0 && !inLogs) ||
            (logIndex != 0 && !foundLogIndex))
        {
            throw new InvalidDataException("Missing reftable section.");
        }
    }
}
