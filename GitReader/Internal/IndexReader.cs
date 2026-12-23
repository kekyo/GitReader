////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.IO;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Internal;

// Keep the sorted v2 tables in file order. Decode only the matching offset.
internal sealed class PackIndex
{
    // Keep each ID contiguous, even when the entire ID table exceeds 2 GiB.
    internal const int IdsPerBlock = 65536;

    private readonly ObjectFormat format;
    private readonly int[] bounds;
    private readonly byte[][] ids;
    private readonly byte[] offsets;
    private readonly byte[] largeOffsets;

    internal PackIndex(
        ObjectFormat format, int[] bounds, byte[][] ids, byte[] offsets, byte[] largeOffsets)
    {
        this.format = format;
        this.bounds = bounds;
        this.ids = ids;
        this.offsets = offsets;
        this.largeOffsets = largeOffsets;
    }

    internal bool TryGetValue(Hash hash, out ulong offset)
    {
        if (hash.Format != format)
            throw new ArgumentException("Object ID format does not match the index.", nameof(hash));

        // Hash compares directly to on-disk bytes without allocating a HashCode array per lookup.
        var prefix = hash.GetPrefix(bounds.Length != 257);
        var lo = bounds[prefix];
        var hi = bounds[prefix + 1];
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            var block = ids[mid / IdsPerBlock];
            var start = mid % IdsPerBlock * hash.ByteLength;
            var diff = hash.CompareTo(block, start);
            if (diff < 0)
                hi = mid;
            else if (diff > 0)
                lo = mid + 1;
            else
            {
                var raw = IndexReader.UInt32(offsets, mid * 4);
                offset = raw;
                if ((raw & 0x80000000U) != 0)
                {
                    var pos = (int)(raw & 0x7fffffffU) * 8;
                    offset = ((ulong)IndexReader.UInt32(largeOffsets, pos) << 32) |
                        IndexReader.UInt32(largeOffsets, pos + 4);
                }
                return true;
            }
        }

        offset = default;
        return false;
    }
}

internal static class IndexReader
{
    private const int twoBytePrefixCount = 1 << 16;

    // For large packs, narrow the binary search to the first two bytes.
    // The extra 256 KiB is independent of the number of objects.
    private static unsafe int[]? ExpandFanout(byte[][] ids, int[] bounds, int width, CancellationToken ct)
    {
        var result = new int[twoBytePrefixCount + 1];
        var prefix = 0;
        var index = 0;
        foreach (var block in ids)
        {
            ct.ThrowIfCancellationRequested();
            // Each block contains whole IDs, including the final block.
            fixed (byte* start = block)
            {
                var end = start + block.Length;
                for (var p = start; p < end; p += width)
                {
                    var next = (p[0] << 8) | p[1];
                    if (next < prefix)
                        return null;
                    while (prefix < next)
                        result[++prefix] = index;
                    index++;
                }
            }
        }
        while (prefix < twoBytePrefixCount)
            result[++prefix] = index;

        // Every 256th boundary must agree with the on-disk fanout.
        for (var i = 1; i <= 256; i++)
        {
            if (result[i << 8] != bounds[i])
                return null;
        }
        return result;
    }

    internal static uint UInt32(byte[] bytes, int offset) =>
        ((uint)bytes[offset] << 24) | ((uint)bytes[offset + 1] << 16) |
        ((uint)bytes[offset + 2] << 8) | bytes[offset + 3];

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public static async ValueTask<PackIndex> ReadIndexAsync(
#else
    public static async Task<PackIndex> ReadIndexAsync(
#endif
        string indexPath, IFileSystem fileSystem, BufferPool pool, ObjectFormat format, CancellationToken ct)
    {
        var width = format.ByteLength();
        void Throw(int step) =>
            throw new InvalidDataException(
                $"Broken index file: File={indexPath}, Step={step}");

        using var fs = await fileSystem.OpenAsync(indexPath, false, ct);

        async Task ReadFullyAsync(byte[] bytes, int length, int step)
        {
            for (var offset = 0; offset < length;)
            {
                ct.ThrowIfCancellationRequested();
                var read = await fs.ReadAsync(bytes, offset, length - offset, ct);
                if (read == 0)
                    Throw(step);
                offset += read;
            }
        }

        using var header = pool.Take(8);
        await ReadFullyAsync(header, header.Length, 1);
        if (!(header[0] == 0xff &&   // signature
            header[1] == 0x74 &&
            header[2] == 0x4f &&
            header[3] == 0x63))
        {
            Throw(2);
        }

        if (UInt32(header, 4) != 2)
            Throw(3);

        // The fanout table gives exclusive upper bounds. Prepend zero so
        // that even the first bucket has an explicit lower bound.
        using var fanout = pool.Take(256 * 4);
        await ReadFullyAsync(fanout, fanout.Length, 4);
        var bounds = new int[257];
        for (var i = 0; i < 256; i++)
        {
            var end = UInt32(fanout, i * 4);
            if (end < bounds[i] || end > int.MaxValue / 4)
                Throw(5);
            bounds[i + 1] = (int)end;
        }

        // Take object count from last fanout entry.
        var count = bounds[256];
        if (fs.CanSeek && fs.Length - fs.Position < (long)count * (width + 8) + 2 * width)
            Throw(5);

        // Read hash table. These blocks belong to the immutable index, not
        // the scratch buffer pool. No per-ID copy or conversion is needed.
        var ids = new byte[(count + PackIndex.IdsPerBlock - 1) / PackIndex.IdsPerBlock][];
        for (var i = 0; i < ids.Length; i++)
        {
            var n = Math.Min(PackIndex.IdsPerBlock, count - i * PackIndex.IdsPerBlock);
            var block = new byte[n * width];
            await ReadFullyAsync(block, block.Length, 6);
            ids[i] = block;
        }

        // Only expand if there is at least one object per prefix on average.
        if (count >= twoBytePrefixCount)
        {
            if (ExpandFanout(ids, bounds, width, ct) is { } expanded)
                bounds = expanded;
            else
                Throw(6);
        }
        else
        {
            byte Prefix(int index) =>
                ids[index / PackIndex.IdsPerBlock][index % PackIndex.IdsPerBlock * width];

            for (var i = 0; i < 256; i++)
            {
                if (bounds[i] != bounds[i + 1] &&
                    (Prefix(bounds[i]) != i || Prefix(bounds[i + 1] - 1) != i))
                    Throw(6);
            }
        }

        // Pack lookup needs no CRC32 values. A sequential file system must
        // still consume this table, but can reuse a bounded scratch buffer.
        var crcBytes = count * 4;
        if (fs.CanSeek)
        {
            fs.Seek(crcBytes, SeekOrigin.Current);
        }
        else if (crcBytes != 0)
        {
            using var scratch = pool.Take(Math.Min(crcBytes, 65536));
            while (crcBytes > 0)
            {
                var size = Math.Min(scratch.Length, crcBytes);
                await ReadFullyAsync(scratch, size, 7);
                crcBytes -= size;
            }
        }

        // Read offset table.
        var offsets = new byte[count * 4];
        await ReadFullyAsync(offsets, offsets.Length, 8);

        // Read large offset table. The high bit marks a table index, not
        // necessarily the next position in the order of the object IDs.
        var largeCount = 0;
        uint largest = 0;
        for (var i = 0; i < offsets.Length; i += 4)
        {
            if (offsets[i] >= 0x80)
            {
                largeCount++;
                largest = Math.Max(largest, UInt32(offsets, i) & 0x7fffffffU);
            }
        }
        if (largeCount > int.MaxValue / 8 ||
            (fs.CanSeek && fs.Length - fs.Position < (long)largeCount * 8 + 2 * width))
            Throw(9);
        if (largeCount != 0 && largest >= largeCount)
            Throw(10);
        var largeOffsets = new byte[largeCount * 8];
        await ReadFullyAsync(largeOffsets, largeOffsets.Length, 9);
        return new PackIndex(format, bounds, ids, offsets, largeOffsets);
    }
}
