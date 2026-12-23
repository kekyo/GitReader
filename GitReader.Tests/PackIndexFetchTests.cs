////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Fetch;
using GitReader.Internal;
using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace GitReader.Tests;

/// <summary>Verify object reconstruction independently of the HTTP transport.</summary>
[TestFixture]
public sealed class PackIndexFetchTests
{
    private static byte[] Entry(byte type, byte[] reference, params byte[] body)
    {
        // A single uncompressed DEFLATE block makes the entry boundaries deterministic.
        var adler = ReftableReader.Adler32(body, 0, body.Length);
        return new[] { (byte)(type << 4 | body.Length) }.Concat(reference).Concat(new byte[]
        {
            0x78, 1, 1, (byte)body.Length, 0, (byte)~body.Length, 0xff
        }).Concat(body).Concat(new[]
        {
            (byte)(adler >> 24), (byte)(adler >> 16), (byte)(adler >> 8), (byte)adler
        }).ToArray();
    }

    private static byte[] Pack(params byte[][] entries)
    {
        var data = Encoding.ASCII.GetBytes("PACK\0\0\0\x02\0\0\0").Concat(new[] { (byte)entries.Length })
            .Concat(entries.SelectMany(e => e)).ToArray();
        using var sha = SHA1.Create();
        return data.Concat(sha.ComputeHash(data)).ToArray();
    }

    private static byte[] Index(byte[] pack, long limit = 4096)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try
        {
            var input = Path.Combine(path, "test.pack");
            var output = Path.Combine(path, "test.idx");
            File.WriteAllBytes(input, pack);
            PackIndexer.Build(input, output, ObjectFormat.Sha1,
                new FetchOptions { MaxExpandedBytes = limit }, CancellationToken.None);
            return File.ReadAllBytes(output);
        }
        finally
        {
            Directory.Delete(path, true);
        }
    }

    /// <summary>Index a chain whose base appears last.</summary>
    [Test]
    public void ResolvesForwardReferenceAndOffsetDelta()
    {
        using var sha = SHA1.Create();
        var id = sha.ComputeHash(Encoding.ASCII.GetBytes("blob 1\0a"));
        var expected = sha.ComputeHash(Encoding.ASCII.GetBytes("blob 3\0abc"));
        var first = Entry(7, id, 1, 2, 0x90, 1, 1, 98);
        var index = Index(Pack(first, Entry(6, new[] { (byte)first.Length }, 2, 3, 0x90, 2, 1, 99),
            Entry(3, Array.Empty<byte>(), 97)));
        Assert.That(Enumerable.Range(0, 3).Any(i =>
            index.Skip(1032 + 20 * i).Take(20).SequenceEqual(expected)), Is.True);
    }

    /// <summary>Reject broken framing, checksums, bases and excess output.</summary>
    [Test]
    public void RejectsInvalidPacks()
    {
        var blob = Entry(3, Array.Empty<byte>(), 97);
        var broken = Pack(blob);
        broken[broken.Length - 1] ^= 1;
        Assert.Throws<InvalidDataException>(() => Index(broken));
        Assert.Throws<InvalidDataException>(() => Index(broken.Take(10).ToArray()));
        Assert.Throws<InvalidDataException>(() => Index(Pack(Entry(7, new byte[20], 0, 1, 1, 97))));
        Assert.Throws<InvalidDataException>(() => Index(Pack(blob), 0));
        Assert.Throws<InvalidDataException>(() => Index(Pack(blob, Entry(6,
            new[] { (byte)blob.Length }, 1, 2, 0x90, 2))));
        blob[blob.Length - 1] ^= 1;
        Assert.Throws<InvalidDataException>(() => Index(Pack(blob)));
    }
}
