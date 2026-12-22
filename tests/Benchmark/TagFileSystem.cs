////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

#if NET10_0_OR_GREATER
using GitReader.IO;

// Instrument object access without changing the production file system.
internal sealed class TagFileSystem : IFileSystem
{
    private readonly StandardFileSystem inner = new(65536);
    internal int IndexLists, IndexOpens, PackOpens, LooseOpens, Live;
    internal long Bytes;

    public async Task<Stream> OpenAsync(string path, bool isSeekable, CancellationToken ct)
    {
        var stream = await inner.OpenAsync(path, isSeekable, ct);
        if (!inner.ToPosixPath(path).Contains("/objects/"))
            return stream;

        if (path.EndsWith(".idx", StringComparison.Ordinal))
            Interlocked.Increment(ref IndexOpens);
        else if (path.EndsWith(".pack", StringComparison.Ordinal))
            Interlocked.Increment(ref PackOpens);
        else
            Interlocked.Increment(ref LooseOpens);
        Interlocked.Increment(ref Live);
        return new CountedStream(stream, this);
    }

    private sealed class CountedStream(Stream stream, TagFileSystem owner) : Stream
    {
        private int closed;
        public override bool CanRead => stream.CanRead;
        public override bool CanSeek => stream.CanSeek;
        public override bool CanWrite => false;
        public override long Length => stream.Length;
        public override long Position { get => stream.Position; set => stream.Position = value; }
        public override long Seek(long offset, SeekOrigin origin) => stream.Seek(offset, origin);
        public override void Flush() => stream.Flush();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = stream.Read(buffer, offset, count);
            Interlocked.Add(ref owner.Bytes, n);
            return n;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            var n = await stream.ReadAsync(buffer, offset, count, ct);
            Interlocked.Add(ref owner.Bytes, n);
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref closed, 1) == 0)
            {
                stream.Dispose();
                Interlocked.Decrement(ref owner.Live);
            }
            base.Dispose(disposing);
        }
    }

    public Task<string[]> GetFilesAsync(string path, string match, CancellationToken ct)
    {
        if (match == "*.idx")
            Interlocked.Increment(ref IndexLists);
        return inner.GetFilesAsync(path, match, ct);
    }

    public Task<bool> IsFileExistsAsync(string path, CancellationToken ct) => inner.IsFileExistsAsync(path, ct);
    public string Combine(params string[] paths) => inner.Combine(paths);
    public string GetDirectoryPath(string path) => inner.GetDirectoryPath(path);
    public string GetFullPath(string path) => inner.GetFullPath(path);
    public string GetFileName(string path) => inner.GetFileName(path);
    public bool IsPathRooted(string path) => inner.IsPathRooted(path);
    public string ResolveRelativePath(string basePath, string path) => inner.ResolveRelativePath(basePath, path);
    public string GetRelativePath(string basePath, string path) => inner.GetRelativePath(basePath, path);
    public string ToPosixPath(string path) => inner.ToPosixPath(path);
    public Task<bool> IsDirectoryExistsAsync(string path, CancellationToken ct) => inner.IsDirectoryExistsAsync(path,ct);
    public Task<string[]> GetDirectoryEntriesAsync(string path, CancellationToken ct) => inner.GetDirectoryEntriesAsync(path,ct);
    public Task<TemporaryFileDescriptor> CreateTemporaryAsync(CancellationToken ct) => inner.CreateTemporaryAsync(ct);
}
#endif
