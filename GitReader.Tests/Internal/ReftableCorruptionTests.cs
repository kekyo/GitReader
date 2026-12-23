////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.IO;
using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using System.Text;
using static GitReader.Internal.ReftableFile;

namespace GitReader.Internal;

/// <summary>Exercises individual format checks without invalidating unrelated checksums.</summary>
[TestFixture(ObjectFormat.Sha1)]
[TestFixture(ObjectFormat.Sha256)]
public sealed class ReftableCorruptionTests(ObjectFormat format)
{
    private void Reject(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ReftableReader.ReadAsync(stream, new BufferPool(), new ReftableStack(format), default));
    }

    /// <summary>Keep the footer checksum valid while violating a record or block boundary.</summary>
    [TestCase("duplicate")]
    [TestCase("reverse")]
    [TestCase("reverse-blocks")]
    [TestCase("log-order")]
    [TestCase("log-blocks")]
    [TestCase("index-interior")]
    [TestCase("index-cut")]
    [TestCase("index-type")]
    [TestCase("index-order")]
    [TestCase("index-key")]
    [TestCase("object-cut")]
    [TestCase("object-interior")]
    [TestCase("object-length")]
    [TestCase("object-too-long")]
    [TestCase("reference-cut")]
    public void InvalidRecordSequence(string error)
    {
        var file = new ReftableFile(format) { Max = 2 };
        var a = file.Reference("refs/heads/a", 1);
        var b = file.Reference("refs/heads/b", 2);
        var name = Encoding.ASCII.GetBytes("refs/heads/a");
        switch (error)
        {
            case "duplicate": file.AddBlock('r', a, a); break;
            case "reverse": file.AddBlock('r', b, a); break;
            case "reverse-blocks": file.AddBlock('r', b); file.AddBlock('r', a); break;
            case "log-order":
                file.AddBlock('g', file.Log("HEAD", 1, 0, 1, "first"), file.Log("HEAD", 2, 1, 2, "second"));
                break;
            case "log-blocks":
                file.AddBlock('g', file.Log("HEAD", 1, 0, 1, "first"));
                file.AddBlock('g', file.Log("HEAD", 2, 1, 2, "second"));
                break;
            case "reference-cut":
                file.AddBlock('r', a.Take(a.Length - 1).ToArray());
                file.AddBlock('r', b);
                break;
            case "index-order":
                file.AddBlock('r', a);
                var second = file.AddBlock('r', b);
                file.Sections[0] = file.AddBlock('i',
                    [.. Key(Encoding.ASCII.GetBytes("refs/heads/b"), 0), .. Varint(second)],
                    [.. Key(name, 0), 0]);
                break;
            case "index-key":
                file.AddBlock('r', b);
                file.Sections[0] = file.AddBlock('i', [.. Key(name, 0), 0]);
                break;
            case "index-interior":
            case "index-cut":
            case "index-type":
                file.AddBlock('r', a);
                file.Sections[0] = file.AddBlock('i', [.. Key(name, error == "index-type" ? 1 : 0),
                    (byte)(error == "index-cut" ? 128 : error == "index-interior" ? 28 : 0)]);
                break;
            default:
                file.AddBlock('r', a);
                var start = file.AddBlock('o', [.. Key([1, 1], error == "object-cut" ? 2 : 1),
                    (byte)(error == "object-interior" ? 1 : 0)]);
                file.Sections[1] = start << 5 | (error == "object-length" ? 3UL : error == "object-too-long" ? 21UL : 2UL);
                break;
        }
        Reject(file.Build());
    }

    /// <summary>Checks invalid header limits, block lengths and restart tables.</summary>
    /// <param name="error">The single field to corrupt.</param>
    [TestCase("header-copy")]
    [TestCase("inverted-range")]
    [TestCase("short-block")]
    [TestCase("oversized-block")]
    [TestCase("exceeds-alignment")]
    [TestCase("restart-count-zero")]
    [TestCase("restart-count-large")]
    [TestCase("restart-interior")]
    [TestCase("restart-duplicate")]
    [TestCase("restart-past-end")]
    [TestCase("footer-checksum")]
    public void InvalidBlock(string error)
    {
        var file = new ReftableFile(format);
        file.AddBlock('r', file.Reference("refs/heads/a", 1), file.Reference("refs/heads/b", 2));
        if (error == "inverted-range") file.Min = 2;
        if (error == "exceeds-alignment") file.BlockSize = 64;
        var data = file.Build();
        // The footer repeats the header and follows two 3-byte restarts and a count.
        var end = data.Length - file.HeaderSize - 44;
        switch (error)
        {
            case "footer-checksum": data[data.Length - 1] ^= 1; break;
            case "header-copy": data[15] = 0; break;
            case "short-block": data[file.HeaderSize + 3] = (byte)(file.HeaderSize + 5); break;
            case "oversized-block": data[file.HeaderSize + 3]++; break;
            case "restart-count-zero": data[end - 1] = 0; break;
            case "restart-count-large": data[end - 2] = 255; break;
            case "restart-interior": data[end - 3]--; break;
            case "restart-duplicate": data[end - 3] = (byte)(file.HeaderSize + 4); break;
            case "restart-past-end": data[end - 3] = 255; break;
        }
        Reject(data);
    }

    /// <summary>Checks section positions against actual block boundaries and types.</summary>
    /// <param name="error">The invalid footer field or section ordering.</param>
    [TestCase("outside")]
    [TestCase("inside-header")]
    [TestCase("inside-reference")]
    [TestCase("inside-object")]
    [TestCase("object-index-without-objects")]
    [TestCase("invalid-abbreviation")]
    [TestCase("swapped-indexes")]
    [TestCase("wrong-log-offset")]
    [TestCase("log-index-before-log")]
    [TestCase("log-index-without-logs")]
    [TestCase("ref-after-index")]
    public void InvalidSections(string error)
    {
        var file = new ReftableFile(format);
        file.AddBlock('r', file.Reference("HEAD", 1));
        var index = file.AddBlock('i', [.. Key(Encoding.ASCII.GetBytes("HEAD"), 0), 0]);
        file.Sections[0] = index;
        switch (error)
        {
            case "outside": file.Sections[0] = ulong.MaxValue; break;
            case "inside-header": file.Sections[0] = 2; break;
            case "inside-reference": file.Sections[0] = 30; break;
            case "inside-object":
            case "invalid-abbreviation":
            case "swapped-indexes":
                var objects = file.AddBlock('o', [.. Key([1, 1], 1), 0]);
                file.Sections[1] = objects << 5 | 2;
                file.Sections[2] = file.AddBlock('i', [.. Key([1, 1], 0), .. Varint(objects)]);
                if (error == "inside-object") file.Sections[1] += 32;
                if (error == "invalid-abbreviation") file.Sections[1]--;
                if (error == "swapped-indexes")
                {
                    file.Sections[0] = file.Sections[2];
                    file.Sections[2] = index;
                }
                break;
            case "object-index-without-objects":
                file.Sections[0] = 0;
                file.Sections[2] = index;
                break;
            case "wrong-log-offset":
                file.Sections[3] = file.AddBlock('g', file.Log("HEAD", 1, 0, 1, "message")) + 1;
                break;
            case "log-index-before-log":
                file.Sections[3] = file.AddBlock('g', file.Log("HEAD", 1, 0, 1, "message"));
                file.Sections[4] = index;
                break;
            case "log-index-without-logs": file.Sections[4] = index; break;
            case "ref-after-index": file.AddBlock('r', file.Reference("refs/heads/b", 2)); break;
        }
        Reject(file.Build());
    }

    /// <summary>Checks invalid encoded lengths, types, keys and integer bounds.</summary>
    /// <param name="error">The malformed reference or log field.</param>
    [TestCase("prefix")]
    [TestCase("suffix")]
    [TestCase("truncated-integer")]
    [TestCase("overflow")]
    [TestCase("unknown-type")]
    [TestCase("truncated-symbolic")]
    [TestCase("short-log-key")]
    [TestCase("missing-separator")]
    [TestCase("nul-in-log-name")]
    [TestCase("unknown-log-type")]
    public void InvalidRecord(string error)
    {
        var file = new ReftableFile(format);
        var name = Encoding.ASCII.GetBytes("HEAD");
        switch (error)
        {
            case "prefix": file.AddBlock('r', file.Reference("HEAD", 1), [.. Key([1], 1, 5), 0, .. file.Oid(2)]); break;
            case "suffix": file.AddBlock('r', [0, 120, 1]); break;
            case "truncated-integer": file.AddBlock('r', [.. Key(name, 0), 128]); break;
            case "overflow": file.AddBlock('r', [.. Key(name, 0), .. Enumerable.Repeat((byte)255, 10), 0]); break;
            case "unknown-type": file.AddBlock('r', [.. Key(name, 4), 0]); break;
            case "truncated-symbolic": file.AddBlock('r', [.. Key(name, 3), 0, 8, 1]); break;
            case "short-log-key": file.AddBlock('g', Key(name, 0)); break;
            case "missing-separator": file.AddBlock('g', Key(file.Oid(1), 0)); break;
            case "nul-in-log-name": file.AddBlock('g', Key(LogKey("HE\0AD", 1), 0)); break;
            case "unknown-log-type": file.AddBlock('g', Key(LogKey("HEAD", 1), 2)); break;
        }
        Reject(file.Build());
    }

    /// <summary>Checks invalid timestamps even when the payload and checksum are complete.</summary>
    /// <param name="seconds">Seconds since the epoch.</param>
    /// <param name="offset">Signed time zone field.</param>
    [TestCase(253402300800UL, 0)]
    [TestCase(253402300799UL, 60)]
    [TestCase(ulong.MaxValue, 0)]
    [TestCase(1UL, 1460)]
    [TestCase(1UL, -1500)]
    public void InvalidDate(ulong seconds, int offset)
    {
        var file = new ReftableFile(format);
        file.AddBlock('g', file.Log("HEAD", 1, 0, 1, "message", seconds, offset));
        Reject(file.Build());
    }

    /// <summary>Checks zlib truncation, size and checksum errors with an intact footer.</summary>
    /// <param name="error">The compression error to introduce.</param>
    [TestCase("truncated")]
    [TestCase("too-long")]
    [TestCase("too-short")]
    [TestCase("checksum")]
    public void InvalidCompressedLog(string error)
    {
        var file = new ReftableFile(format);
        file.AddBlock('g', file.Log("HEAD", 1, 0, 1, "entry"));
        var data = file.Build();
        var end = data.Length - file.HeaderSize - 44;
        switch (error)
        {
            case "truncated": data = [.. data.Take(file.HeaderSize + 13), .. data.Skip(end)]; break;
            case "too-long": data[file.HeaderSize + 3]++; break;
            case "too-short": data[file.HeaderSize + 3]--; break;
            case "checksum": data[end - 1] ^= 1; break;
        }
        Reject(data);
    }

    /// <summary>Checks every possible truncation of a complete v2 table.</summary>
    [Test]
    public void TruncationAtEveryByte()
    {
        var file = new ReftableFile(format) { Version = 2 };
        file.AddBlock('r', file.Reference("HEAD", 1));
        file.Sections[3] = file.AddBlock('g', file.Log("HEAD", 1, 0, 1, "message"));
        var bytes = file.Build();
        for (var length = 0; length < bytes.Length; length++)
        {
            using var stream = new MemoryStream(bytes, 0, length, false);
            Assert.ThrowsAsync<InvalidDataException>(async () =>
                await ReftableReader.ReadAsync(stream, new BufferPool(), new ReftableStack(format), default),
                $"Truncated to {length} bytes");
        }
    }

    /// <summary>Checks missing lists and invalid filenames in an otherwise readable stack.</summary>
    /// <param name="entry">List entry, or null to remove the list itself.</param>
    [TestCase(null)]
    [TestCase(".")]
    [TestCase("..")]
    [TestCase("a\\b.ref")]
    [TestCase("a:b.ref")]
    [TestCase("a\0b.ref")]
    public void InvalidTableList(string? entry)
    {
        var path = Path.Combine(CreateRepository(new ReftableFile(format)), ".git");
        var list = Path.Combine(path, "reftable", "tables.list");
        if (entry == null)
        {
            File.Delete(list);
        }
        else
        {
            File.WriteAllText(list, entry + "\n");
        }
        Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ReftableStack.ReadAsync(path, new StandardFileSystem(4096), new BufferPool(), format, default));
    }
}
