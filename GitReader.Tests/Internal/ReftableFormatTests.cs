////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using static GitReader.Internal.ReftableFile;

namespace GitReader.Internal;

/// <summary>Checks independently encoded data at file, block and record boundaries.</summary>
public sealed class ReftableFormatTests
{
    private sealed class ShortReadStream(byte[] data) : MemoryStream(data)
    {
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            base.ReadAsync(buffer, offset, Math.Min(count, 3), ct);
    }

    /// <summary>Checks that bytes left in a rented buffer cannot extend a shorter block.</summary>
    [Test]
    public void ReuseOversizedBuffer()
    {
        var file = new ReftableFile();
        file.AddBlock('r', Reference("HEAD", 1));
        var data = file.Build();
        var length = data.Length - 68;
        using var rented = new BufferPool().Take(4096);
        byte[] bytes = rented;
        for (var i = length; i < bytes.Length; i++)
        {
            bytes[i] = 0xff;
        }
        Array.Copy(data, bytes, length);
        var stack = new ReftableStack();
        new ReftableBlock(bytes, 28, length).ReadReferences(stack, 0, default);
        Assert.That(stack.References.Single().Value.Hash, Is.EqualTo(new Hash(Oid(1))));
        Assert.Throws<InvalidDataException>(() =>
            new ReftableBlock(bytes, 28, length - 1).ReadReferences(new ReftableStack(), 0, default));
    }

    /// <summary>Checks aligned tables with and without trailing padding, using short reads.</summary>
    /// <param name="version">The SHA-1 file version.</param>
    /// <param name="size">The alignment in bytes.</param>
    /// <param name="padLast">Whether the last block is padded.</param>
    /// <returns>The asynchronous test.</returns>
    [TestCase(1, 80, false)]
    [TestCase(2, 80, true)]
    [TestCase(1, 4096, true)]
    [TestCase(2, 65536, false)]
    public async Task AlignedReferences(int version, int size, bool padLast)
    {
        var file = new ReftableFile { Version = version, BlockSize = size };
        file.AddBlock('r', Reference("refs/heads/a", 1));
        file.Pad();
        file.AddBlock('r', Reference("refs/heads/b", 2));
        if (padLast)
        {
            file.Pad();
        }
        using var stream = new ShortReadStream(file.Build());
        var stack = new ReftableStack();
        await ReftableReader.ReadAsync(stream, new BufferPool(), stack, default);
        Assert.That(stack.References.Keys, Is.EquivalentTo(new[] { "refs/heads/a", "refs/heads/b" }));
        Assert.That(stack.References["refs/heads/a"].Hash, Is.EqualTo(new Hash(Oid(1))));
        Assert.That(stack.References["refs/heads/b"].Hash, Is.EqualTo(new Hash(Oid(2))));
    }

    /// <summary>Checks unaligned blocks, the ref index and optional object lookup data.</summary>
    /// <param name="version">The file version.</param>
    /// <param name="objects">Whether to include the object section and its index.</param>
    /// <returns>The asynchronous test.</returns>
    [TestCase(1, false)]
    [TestCase(1, true)]
    [TestCase(2, true)]
    public async Task UnalignedSections(int version, bool objects)
    {
        var file = new ReftableFile { Version = version };
        var a = file.AddBlock('r', Reference("refs/heads/a", 1));
        var b = file.AddBlock('r', Reference("refs/heads/b", 2));
        file.Sections[0] = file.AddBlock('i',
            [.. Key(Encoding.UTF8.GetBytes("refs/heads/a"), 0), .. Varint(a)],
            [.. Key(Encoding.UTF8.GetBytes("refs/heads/b"), 0), .. Varint(b)]);
        if (objects)
        {
            var start = file.AddBlock('o', [.. Key([1, 1], 1), .. Varint(a)], [.. Key([2, 2], 1), .. Varint(b)]);
            file.Sections[1] = start << 5 | 2;
            file.Sections[2] = file.AddBlock('i', [.. Key([2, 2], 0), .. Varint(start)]);
        }
        file.Sections[3] = file.AddBlock('g', Log("HEAD", 1, 1, 2, "after indexes"));
        var stack = new ReftableStack();
        using var stream = new ShortReadStream(file.Build());
        await ReftableReader.ReadAsync(stream, new BufferPool(), stack, default);
        Assert.That(stack.References.Count, Is.EqualTo(2));
        Assert.That(stack.References["refs/heads/a"].Hash, Is.EqualTo(new Hash(Oid(1))));
        Assert.That(stack.References["refs/heads/b"].Hash, Is.EqualTo(new Hash(Oid(2))));
        Assert.That(stack.ReadReflog("HEAD").Single().Message, Is.EqualTo("after indexes"));
    }

    /// <summary>Checks a single index larger than the configured alignment.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    public async Task OversizedSingleLevelIndex()
    {
        var file = new ReftableFile { BlockSize = 80 };
        var index = new byte[6][];
        for (byte i = 0; i < index.Length; i++)
        {
            var name = $"refs/heads/{i}";
            var position = file.AddBlock('r', Reference(name, (byte)(i + 1)));
            file.Pad();
            index[i] = [.. Key(Encoding.UTF8.GetBytes(name), 0), .. Varint(position)];
        }
        file.Sections[0] = file.AddBlock('i', index);
        var stack = new ReftableStack();
        using var stream = new MemoryStream(file.Build());
        await ReftableReader.ReadAsync(stream, new BufferPool(), stack, default);
        Assert.That(stack.References.Count, Is.EqualTo(6));
        Assert.That(stack.References["refs/heads/5"].Hash, Is.EqualTo(new Hash(Oid(6))));
    }

    /// <summary>Index keys start over at each level. The footer addresses the root.</summary>
    [Test]
    public async Task MultipleIndexLevels()
    {
        var file = new ReftableFile { BlockSize = 96 };
        byte[] Index(int n, ulong target) =>
            [.. Key(Encoding.ASCII.GetBytes($"refs/heads/{n}"), 0), .. Varint(target)];
        var entries = new byte[4][];
        for (var i = 0; i < entries.Length; i++)
        {
            entries[i] = Index(i, file.AddBlock('r', Reference($"refs/heads/{i}", (byte)(i + 1))));
            file.Pad();
        }
        var left = file.AddBlock('i', entries[0], entries[1]);
        file.Pad();
        var right = file.AddBlock('i', entries[2], entries[3]);
        file.Pad();
        file.Sections[0] = file.AddBlock('i', Index(1, left), Index(3, right));
        var stack = new ReftableStack();
        using var stream = new ShortReadStream(file.Build());
        await ReftableReader.ReadAsync(stream, new BufferPool(), stack, default);
        Assert.That(stack.References.Count, Is.EqualTo(4));
        Assert.That(stack.References["refs/heads/3"].Hash, Is.EqualTo(new Hash(Oid(4))));
    }

    /// <summary>Checks biased base-128 transitions and the largest update delta.</summary>
    /// <param name="hex">Encoded bytes from the reftable integer format.</param>
    /// <param name="maximum">Largest update allowed by this header.</param>
    /// <returns>The asynchronous test.</returns>
    [TestCase("7f", 127UL)]
    [TestCase("8000", 128UL)]
    [TestCase("ff7f", 16511UL)]
    [TestCase("808000", 16512UL)]
    [TestCase("8efefeff00", 4294967296UL)]
    [TestCase("80fefefefefefefefe7f", ulong.MaxValue)]
    public async Task UpdateBoundaries(string hex, ulong maximum)
    {
        var bytes = Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16));
        var file = new ReftableFile { Min = 0, Max = maximum };
        file.AddBlock('r', [.. Key(Encoding.ASCII.GetBytes("HEAD"), 1), .. bytes, .. Oid(1)]);
        using var stream = new MemoryStream(file.Build());
        var stack = new ReftableStack();
        await ReftableReader.ReadAsync(stream, new BufferPool(), stack, default);
        Assert.That(stack.References["HEAD"].Hash, Is.EqualTo(new Hash(Oid(1))));

        // Verify the exact decoded delta, not just the number of bytes consumed.
        file.Max--;
        using var smaller = new MemoryStream(file.Build());
        Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ReftableReader.ReadAsync(smaller, new BufferPool(), new ReftableStack(), default));
    }

    /// <summary>Checks UTF-8 prefixes ending inside a character on both sides of a restart.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    public async Task RestartAfterBytePrefix()
    {
        var prefix = "refs/heads/" + new string('a', 130);
        var length = Encoding.UTF8.GetByteCount(prefix) + 3;
        var file = new ReftableFile();
        file.AddBlock('r', Reference(prefix + "😀", 1), [.. Key([0x81], 1, length), 0, .. Oid(2)],
            Reference("refs/tags/a", 3), [.. Key([(byte)'b'], 1, 10), 0, .. Oid(4)]);
        using var stream = new MemoryStream(file.Build());
        var stack = new ReftableStack();
        await ReftableReader.ReadAsync(stream, new BufferPool(), stack, default);
        Assert.That(stack.References.Keys, Is.EquivalentTo(new[]
        {
            prefix + "😀", prefix + "😁", "refs/tags/a", "refs/tags/b"
        }));
        Assert.That(stack.References[prefix + "😁"].Hash, Is.EqualTo(new Hash(Oid(2))));
        Assert.That(stack.References["refs/tags/b"].Hash, Is.EqualTo(new Hash(Oid(4))));
    }

    /// <summary>Checks adjacent log-only blocks and their index across the 32-bit update boundary.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    public async Task AdjacentCompressedLogs()
    {
        const ulong last = 1UL << 32;
        var random = new byte[12288];
        new Random(17).NextBytes(random);
        var noisy = Convert.ToBase64String(random);
        var repeated = new string('x', 16512);
        var file = new ReftableFile { Version = 2, Min = last - 1, Max = last };
        var first = file.AddBlock('g', Log("HEAD", last, 1, 2, repeated));
        var second = file.AddBlock('g', Log("HEAD", last - 1, 0, 1, noisy));
        file.Sections[4] = file.AddBlock('i',
            [.. Key(LogKey("HEAD", last), 0), .. Varint(first)],
            [.. Key(LogKey("HEAD", last - 1), 0), .. Varint(second)]);
        var stack = new ReftableStack();
        using var stream = new ShortReadStream(file.Build());
        await ReftableReader.ReadAsync(stream, new BufferPool(), stack, default);
        var log = stack.ReadReflog("HEAD");
        Assert.That(log.Select(e => e.Message), Is.EqualTo(new[] { noisy, repeated }));
        Assert.That(log[1].Old, Is.EqualTo(log[0].Current));
        Assert.That(stack.References, Is.Empty);
    }
}
