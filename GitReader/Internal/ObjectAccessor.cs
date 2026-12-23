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
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Internal;

internal sealed class ObjectAccessor : IDisposable
{
    // Four size bits followed by up to nine seven-bit groups.
    private const int MaxSizeBytes = 10;
    private const int preloadBufferSize = 65536;
    private static readonly int maxStreamCache = 16;

    private sealed class ObjectStreamCacheHolder
    {
        public readonly string Path;
        public readonly ulong Offset;
        public readonly ObjectTypes Type;
        public readonly WrappedStream Stream;
        public DateTime Limit;
#if DEBUG
        public int HitCount;
#endif
        public ObjectStreamCacheHolder(
            string path, ulong offset, ObjectTypes type,
            WrappedStream stream, DateTime limit)
        {
            this.Path = path;
            this.Offset = offset;
            this.Type = type;
            this.Stream = stream;
            this.Limit = limit;
        }
    }

    private readonly BufferPool pool;
    private readonly IConcurrentScope concurrentScope;
    private readonly IFileSystem fileSystem;
    private readonly FileStreamCache fileStreamCache;
    private readonly ObjectFormat format;
    private readonly string objectsBasePath;
    private readonly string packedBasePath;
    private readonly AsyncLock locker = new();
    private volatile IndexEntry[]? indexCache;
    private readonly LinkedList<ObjectStreamCacheHolder> streamLRUCache = new();
    private readonly Timer streamLRUCacheExhaustTimer;
#if DEBUG
    internal int hitCount;
    internal int missCount;
#endif

    public ObjectAccessor(
        BufferPool pool,
        IConcurrentScope concurrentScope,
        IFileSystem fileSystem,
        FileStreamCache fileStreamCache,
        string gitPath, ObjectFormat format)
    {
        this.format = format;
        this.pool = pool;
        this.concurrentScope = concurrentScope;
        this.fileSystem = fileSystem;
        this.fileStreamCache = fileStreamCache;
        this.objectsBasePath = fileSystem.Combine(
            gitPath,
            "objects");
        this.packedBasePath = fileSystem.Combine(
            this.objectsBasePath,
            "pack");
        this.streamLRUCacheExhaustTimer =
            new(this.ExhaustStreamCache, null,
                Utilities.Infinite, Utilities.Infinite);
    }

    private void ValidateHash(Hash hash)
    {
        if (hash.Format != format)
            throw new ArgumentException($"Expected a {format} object ID.", nameof(hash));
    }

    public void Dispose()
    {
        using var _ = this.locker.Lock();

        this.indexCache = null;

        lock (this.streamLRUCache)
        {
            this.streamLRUCacheExhaustTimer.Change(
                Utilities.Infinite, Utilities.Infinite);
            this.streamLRUCacheExhaustTimer.Dispose();

            while (this.streamLRUCache.First is { } holder)
            {
                holder.Value.Stream.Dispose();
                this.streamLRUCache.Remove(holder);
#if DEBUG
                if (holder.Value.HitCount >= 1)
                {
                    this.hitCount += holder.Value.HitCount;
                }
                else
                {
                    this.missCount++;
                }
#endif
            }
        }
    }

    //////////////////////////////////////////////////////////////////////////

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    private async ValueTask<ObjectStreamResult?> OpenFromObjectFileAsync(
        string objectPath, Hash hash, CancellationToken ct, bool headerOnly = false)
#else
    private async Task<ObjectStreamResult?> OpenFromObjectFileAsync(
        string objectPath, Hash hash, CancellationToken ct, bool headerOnly = false)
#endif
    {
        void Throw(int step) =>
            throw new InvalidDataException(
                $"Could not parse the object. Hash={hash}, Step={step}");

        var fs = await this.fileStreamCache.OpenAsync(objectPath, ct);

        try
        {
            var zlibStream = await ZLibStream.CreateAsync(fs, this.pool, ct);
            fs = zlibStream;

            using var preloadBuffer = this.pool.Take(headerOnly ? 32 : preloadBufferSize);
            var read = 0;

            var preloadIndex = 0;
            while (true)
            {
                if (preloadIndex >= read)
                {
                    var count = await zlibStream.ReadAsync(preloadBuffer, read, preloadBuffer.Length - read, ct);
                    if (count == 0)
                    {
                        Throw(1);
                    }
                    read += count;
                }

                if (preloadBuffer[preloadIndex] == 0x00)
                {
                    break;
                }

                preloadIndex++;
            }

            var headerElements = Utilities.UTF8.GetString(preloadBuffer, 0, preloadIndex).
                Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (headerElements.Length != 2)
            {
                Throw(2);
            }

            var typeString = headerElements[0];
            if (!Utilities.TryParse<ObjectTypes>(typeString, true, out var type))
            {
                Throw(3);
            }

            if (!ulong.TryParse(
                headerElements[1],
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var length))
            {
                Throw(4);
            }
            if (length > long.MaxValue)
            {
                // Couldn't seek over ceil of int64 on .NET
                Throw(5);
            }

            preloadIndex++;

            var stream = new RangedStream(
                new ConcatStream(
                    new PreloadedStream(preloadBuffer.Detach(), preloadIndex, read),
                    zlibStream),
                (long)length);

            return new(stream, type);
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    //////////////////////////////////////////////////////////////////////////

    private sealed class IndexEntry
    {
        public readonly string PackPath;
        public readonly PackIndex ObjectEntries;

        public IndexEntry(
            string packPath, PackIndex entries)
        {
            this.PackPath = packPath;
            this.ObjectEntries = entries;
        }
    }

    private async Task<IndexEntry[]> LoadIndexesAsync(
        IndexEntry[]? previous, CancellationToken ct)
    {
        using var _ = await this.locker.LockAsync(ct);
        ct.ThrowIfCancellationRequested();
        // Another reader may have refreshed the snapshot while we were waiting.
        if (this.indexCache is { } current && current != previous)
        {
            return current;
        }

        // Git can use any matching pack/index basename, not only the default pack-* prefix.
        var files = await this.fileSystem.GetFilesAsync(this.packedBasePath, "*.idx", ct);
        var entries = new IndexEntry[files.Length];
        for (var i = 0; i < files.Length; i++)
        {
            var file = files[i];
            var pack = file.Substring(0, file.Length - 4) + ".pack";
            var cached = previous == null ? null : Array.Find(previous, e => e.PackPath == pack);
            entries[i] = cached ?? new IndexEntry(pack,
                await IndexReader.ReadIndexAsync(file, this.fileSystem, this.pool, format, ct));
        }
        // Only publish a complete snapshot. A failed or canceled load can be retried.
        ct.ThrowIfCancellationRequested();
        return this.indexCache = entries;
    }

    //////////////////////////////////////////////////////////////////////////

    // https://git-scm.com/docs/pack-format

    public static bool TryGetVariableSize(
        byte[] buffer, int bufferCount, ref int index, out ulong value, int initialBits)
    {
        if (index >= bufferCount)
        {
            value = 0;
            return false;
        }

        var hb = buffer[index++];
        var mask = (byte)(~(0xff << initialBits));
        value = (uint)(hb & mask);

        var shift = initialBits;

        while ((hb & 0x80) != 0)
        {
            if (index >= bufferCount)
            {
                return false;
            }
            if (shift >= 64)
            {
                return false;
            }

            hb = buffer[index++];
            value |= ((ulong)(uint)(hb & 0x7f)) << shift;
            shift += 7;
        }

        return true;
    }

    public static bool TryGetVariableOffset(
        byte[] buffer, int bufferCount, ref int index, out ulong value)
    {
        value = ulong.MaxValue;
        var bits = 0;
        byte hb;
        do
        {
            value++;

            if (index >= bufferCount)
            {
                return false;
            }
            if (bits >= 64)
            {
                return false;
            }

            hb = buffer[index++];
            value = (value << 7) | (uint)(hb & 0x7f);
            bits += 7;
        }
        while ((hb & 0x80) != 0);

        return true;
    }

    private enum RawObjectTypes : byte
    {
        Invalid1 = 0x00,
        Commit = 0x01,         // OBJ_COMMIT
        Tree = 0x02,           // OBJ_TREE
        Blob = 0x03,           // OBJ_BLOB
        Tag = 0x04,            // OBJ_TAG
        Invalid2 = 0x05,
        OffsetDelta = 0x06,    // OBJ_OFS_DELTA
        ReferenceDelta = 0x07, // OBJ_REF_DELTA
    }

    private void ExhaustStreamCache(object? _)
    {
        var now = DateTime.Now;

        lock (this.streamLRUCache)
        {
            var holder = this.streamLRUCache.First;
            while (holder != null)
            {
                if (holder.Value.Limit <= now)
                {
                    holder.Value.Stream.Dispose();  // [1]
                    this.streamLRUCache.Remove(holder);
                }

                holder = holder.Next;
            }

            if (this.streamLRUCache.Count >= 1)
            {
                var dueTime = this.streamLRUCache.First!.Value.Limit - now;
                if (dueTime < TimeSpan.Zero)
                {
                    dueTime = TimeSpan.Zero;
                }

                this.streamLRUCacheExhaustTimer.Change(
                    dueTime, Utilities.Infinite);
            }
            else
            {
                this.streamLRUCacheExhaustTimer.Change(
                    Utilities.Infinite, Utilities.Infinite);
            }
        }
    }

    private Stream AddToCache(
        string packedFilePath, ulong offset, ObjectTypes type,
        Stream stream, bool disableCaching)
    {
        if (disableCaching || maxStreamCache <= 1)
        {
            return stream;
        }

        var heldStream = new WrappedStream(stream);
        var cachedStream = heldStream.Clone();   // [1]

        var now = DateTime.Now;
        var limit = now.Add(TimeSpan.FromSeconds(10));

        lock (this.streamLRUCache)
        {
            this.streamLRUCache.AddFirst(
                new ObjectStreamCacheHolder(packedFilePath, offset, type, heldStream, limit));

            while (this.streamLRUCache.Count > maxStreamCache)
            {
                var holder = this.streamLRUCache.Last!;
                holder.Value.Stream.Dispose();
                this.streamLRUCache.Remove(holder);
#if DEBUG
                if (holder.Value.HitCount >= 1)
                {
                    this.hitCount += holder.Value.HitCount;
                }
                else
                {
                    this.missCount++;
                }
#endif
            }

            if (this.streamLRUCache.Count >= 1)
            {
                var dueTime = this.streamLRUCache.First!.Value.Limit - now;
                if (dueTime < TimeSpan.Zero)
                {
                    dueTime = TimeSpan.Zero;
                }

                // Race condition [1]:
                // If dueTime is zero here, ExhaustStreamCache is called directly in same thread context.
                // Within ExhaustStreamCache, the heldStream will be released,
                // when it returns here, the counter of the stream may be 0.
                // Therefore, cachedStreams for return are cloned in advance so that the counter does not become 0.
                this.streamLRUCacheExhaustTimer.Change(
                    dueTime, Utilities.Infinite);
            }
        }

        return cachedStream;
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    private async ValueTask<ObjectStreamResult> OpenFromPackedFileAsync(
        string packedFilePath, ulong offset, bool disableCaching, CancellationToken ct)
#else
    private async Task<ObjectStreamResult> OpenFromPackedFileAsync(
        string packedFilePath, ulong offset, bool disableCaching, CancellationToken ct)
#endif
    {
        if (maxStreamCache >= 2)
        {
            var dueTime = TimeSpan.FromSeconds(10);
            var limit = DateTime.Now.Add(dueTime);

            lock (this.streamLRUCache)
            {
                var holder = this.streamLRUCache.First;
                while (holder != null)
                {
                    if (holder.Value.Path == packedFilePath &&
                        holder.Value.Offset == offset)
                    {
                        this.streamLRUCache.Remove(holder);
                        this.streamLRUCache.AddFirst(holder);

                        holder.Value.Limit = limit;
#if DEBUG
                        Interlocked.Increment(ref holder.Value.HitCount);
#endif
                        this.streamLRUCacheExhaustTimer.Change(
                            dueTime, Utilities.Infinite);

                        return new(holder.Value.Stream.Clone(), holder.Value.Type);
                    }

                    holder = holder.Next;
                }
            }
        }

        void Throw(int step) =>
            throw new InvalidDataException(
                $"Could not parse the object. File={packedFilePath}, Offset={offset}, Step={step}");

        var fs = await this.fileStreamCache.OpenAsync(packedFilePath, ct);

        try
        {
            fs.Seek((long)offset, SeekOrigin.Begin);

            using var preloadBuffer = this.pool.Take(preloadBufferSize);
            // A short read may split the size varint or a REF_DELTA base ID.
            var read = 0;
            while (read < MaxSizeBytes + format.ByteLength())
            {
                var part = await fs.ReadAsync(preloadBuffer, read, preloadBuffer.Length - read, ct);
                if (part == 0) break;
                read += part;
            }
            if (read == 0)
            {
                Throw(1);
            }

            var type = (RawObjectTypes)((preloadBuffer[0] & 0x70) >> 4);

            var preloadIndex = 0;
            if (!TryGetVariableSize(
                preloadBuffer, read, ref preloadIndex, out var objectSize, 4))
            {
                Throw(2);
            }
            if (objectSize > long.MaxValue)
            {
                // Couldn't seek over ceil of int64 on .NET
                Throw(3);
            }

            switch (type)
            {
                case RawObjectTypes.OffsetDelta:
                    {
                        if (!TryGetVariableOffset(
                            preloadBuffer, read, ref preloadIndex, out var referenceRelativeOffset) ||
                            referenceRelativeOffset == 0 || referenceRelativeOffset > offset ||
                            offset - referenceRelativeOffset < 12)
                        {
                            Throw(4);
                        }
                        var referenceOffset = offset - referenceRelativeOffset;
                        if (referenceOffset > long.MaxValue)
                        {
                            // Couldn't seek over ceil of int64 on .NET
                            Throw(5);
                        }

                        var stream = new ConcatStream(
                            new PreloadedStream(preloadBuffer.Detach(), preloadIndex, read),
                            fs);

                        var (zlibStream, objectEntry) = await this.concurrentScope.Join(
                            ZLibStream.CreateAsync(stream, this.pool, ct),
                            this.OpenFromPackedFileAsync(packedFilePath, referenceOffset, disableCaching, ct));

                        try
                        {
                            var deltaDecodedStream = await DeltaDecodedStream.CreateAsync(
                                objectEntry.Stream,
                                new RangedStream(zlibStream, (long)objectSize),
                                this.pool,
                                this.fileSystem,
                                ct);

                            var wrappedStream = this.AddToCache(
                                packedFilePath, offset, objectEntry.Type,
                                await MemoizedStream.CreateAsync(deltaDecodedStream, -1, this.pool, this.fileSystem, ct),
                                disableCaching);

                            return new(wrappedStream, objectEntry.Type);
                        }
                        catch
                        {
                            zlibStream.Dispose();
                            objectEntry.Stream.Dispose();
                            throw;
                        }
                    }

                case RawObjectTypes.ReferenceDelta:
                    {
                        if (read - preloadIndex < format.ByteLength())
                        {
                            Throw(6);
                        }

                        var referenceHash = new Hash(preloadBuffer, preloadIndex, format);
                        preloadIndex += referenceHash.ByteLength;

                        var stream = new ConcatStream(
                            new PreloadedStream(preloadBuffer.Detach(), preloadIndex, read),
                            fs);

                        var (zlibStream, objectEntry) = await this.concurrentScope.Join(
                            ZLibStream.CreateAsync(stream, this.pool, ct),
                            this.OpenAsync(referenceHash, disableCaching, ct));

                        try
                        {
                            if (objectEntry is not { } oe)
                            {
                                throw new InvalidDataException();
                            }

                            var deltaDecodedStream = await DeltaDecodedStream.CreateAsync(
                                oe.Stream,
                                new RangedStream(zlibStream, (long)objectSize),
                                this.pool,
                                this.fileSystem,
                                ct);

                            var wrappedStream = this.AddToCache(
                                packedFilePath, offset, oe.Type,
                                await MemoizedStream.CreateAsync(deltaDecodedStream, -1, this.pool, this.fileSystem, ct),
                                disableCaching);

                            return new(wrappedStream, oe.Type);
                        }
                        catch
                        {
                            zlibStream.Dispose();
                            objectEntry?.Stream.Dispose();
                            throw;
                        }
                    }

                case RawObjectTypes.Commit:
                case RawObjectTypes.Tree:
                case RawObjectTypes.Blob:
                case RawObjectTypes.Tag:
                    {
                        var stream = new ConcatStream(
                            new PreloadedStream(preloadBuffer.Detach(), preloadIndex, read),
                            fs);

                        var zlibStream = await ZLibStream.CreateAsync(stream, this.pool, ct);
                        var objectType = (ObjectTypes)(int)type;

                        var wrappedStream = this.AddToCache(
                            packedFilePath, offset, objectType,
                            await MemoizedStream.CreateAsync(zlibStream, (long)objectSize, this.pool, this.fileSystem, ct),
                            disableCaching);

                        return new(wrappedStream, objectType);
                    }

                default:
                    Throw(7);
                    throw new NotImplementedException();
            }
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    private readonly struct PackLocation(string path, ulong offset)
    {
        public readonly string Path = path;
        public readonly ulong Offset = offset;
    }

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    private async ValueTask<PackLocation?> FindPackedAsync(
        Hash hash, CancellationToken ct, bool refresh = false)
#else
    private async Task<PackLocation?> FindPackedAsync(
        Hash hash, CancellationToken ct, bool refresh = false)
#endif
    {
        var entries = this.indexCache;
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var reload = entries == null || attempt != 0 || refresh;
            try
            {
                if (reload)
                {
                    entries = await this.LoadIndexesAsync(entries, ct);
                }
                string? missing = null;
                foreach (var entry in entries!)
                {
                    if (!entry.ObjectEntries.TryGetValue(hash, out var offset))
                    {
                        continue;
                    }
                    if (offset > long.MaxValue)
                    {
                        throw new InvalidDataException(
                            $"Could not parse the object. Hash={hash}, File={entry.PackPath}, Step=1");
                    }
                    if (!await this.fileSystem.IsFileExistsAsync(entry.PackPath, ct))
                    {
                        missing = entry.PackPath;
                        continue;
                    }
                    return new PackLocation(entry.PackPath, offset);
                }
                if (missing == null && reload)
                {
                    return null;
                }
                if (attempt != 0)
                {
                    throw new InvalidDataException($"Missing pack: {missing} ({hash})");
                }
            }
            catch (FileNotFoundException) when (attempt == 0)
            {
                // Repack may remove an index between discovery and opening.
            }
        }
    }

    private string GetObjectPath(Hash hash) =>
        this.fileSystem.Combine(
            this.objectsBasePath,
            BitConverter.ToString(hash.HashCode, 0, 1).ToLowerInvariant(),
            BitConverter.ToString(hash.HashCode, 1).Replace("-", string.Empty).ToLowerInvariant());

    // A delta has the same type as its base. Follow headers iteratively so that
    // a deep chain needs neither the expanded contents nor a stream per level.
#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public async ValueTask<ObjectTypes?> GetObjectTypeAsync(Hash hash, CancellationToken ct)
#else
    public async Task<ObjectTypes?> GetObjectTypeAsync(Hash hash, CancellationToken ct)
#endif
    {
        ValidateHash(hash);
        HashSet<Hash>? seen = null;
        using var header = this.pool.Take(MaxSizeBytes + format.ByteLength()); // size varint plus the base ID
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var path = this.GetObjectPath(hash);
            if (await this.fileSystem.IsFileExistsAsync(path, ct))
            {
                using var loose = await this.OpenFromObjectFileAsync(path, hash, ct, true);
                return loose?.Type;
            }
            if (await this.FindPackedAsync(hash, ct) is not { } entry)
            {
                return seen == null ? null :
                    throw new InvalidDataException($"Missing delta base: {hash}");
            }

            Stream opened;
            try
            {
                opened = await this.fileStreamCache.OpenAsync(entry.Path, ct);
            }
            catch (FileNotFoundException)
            {
                // Repack replaced the file between the existence check and open.
                entry = await this.FindPackedAsync(hash, ct, true) ??
                    throw new InvalidDataException($"Missing packed object: {hash}");
                opened = await this.fileStreamCache.OpenAsync(entry.Path, ct);
            }
            using var stream = opened;
            var offset = entry.Offset;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                stream.Seek((long)offset, SeekOrigin.Begin);
                int read = 0;
                while (read < header.Length)
                {
                    var n = await stream.ReadAsync(header, read, header.Length - read, ct);
                    if (n == 0) break;
                    read += n;
                }
                var i = 0;
                if (!TryGetVariableSize(header, read, ref i, out var size, 4) || size > long.MaxValue)
                {
                    throw new InvalidDataException($"Invalid pack header: {hash}");
                }
                var type = (RawObjectTypes)((header[0] >> 4) & 7);
                if (type is >= RawObjectTypes.Commit and <= RawObjectTypes.Tag)
                {
                    return (ObjectTypes)type;
                }
                if (type == RawObjectTypes.OffsetDelta &&
                    TryGetVariableOffset(header, read, ref i, out var distance) &&
                    distance > 0 && distance <= offset && offset - distance >= 12)
                {
                    offset -= distance;
                    continue;
                }
                if (type != RawObjectTypes.ReferenceDelta || read - i < format.ByteLength())
                {
                    throw new InvalidDataException($"Invalid delta header: {hash}");
                }
                seen ??= new();
                if (!seen.Add(hash))
                {
                    throw new InvalidDataException($"Circular delta reference: {hash}");
                }
                hash = new Hash(header, i, format);
                break;
            }
        }
    }

    //////////////////////////////////////////////////////////////////////////

#if NET45_OR_GREATER || NETSTANDARD || NETCOREAPP
    public async ValueTask<ObjectStreamResult?> OpenAsync(
        Hash hash, bool disableCaching, CancellationToken ct)
#else
    public async Task<ObjectStreamResult?> OpenAsync(
        Hash hash, bool disableCaching, CancellationToken ct)
#endif
    {
        ValidateHash(hash);
        var objectPath = this.GetObjectPath(hash);

        if (await this.fileSystem.IsFileExistsAsync(objectPath, ct))
        {
            return await this.OpenFromObjectFileAsync(objectPath, hash, ct);
        }
        for (var attempt = 0; ; attempt++)
        {
            if (await this.FindPackedAsync(hash, ct, attempt != 0) is not { } entry)
            {
                return null;
            }
            try
            {
                return await this.OpenFromPackedFileAsync(entry.Path, entry.Offset, disableCaching, ct);
            }
            catch (FileNotFoundException) when (attempt == 0)
            {
                // A pack may also disappear after a successful index lookup.
            }
        }
    }
}
