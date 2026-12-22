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
using System.Text;

namespace GitReader.Internal;

/// <summary>Checks reftable checksums over the used portions of pooled buffers.</summary>
public sealed class ReftableChecksumTests
{
    /// <summary>Check published checksum vectors and ignore bytes after the payload.</summary>
    [Test]
    public void KnownChecksums()
    {
        Assert.That(ReftableReader.Crc32([], 0), Is.EqualTo(0U));
        Assert.That(ReftableReader.Adler32([], 0, 0), Is.EqualTo(1U));
        var buffer = Encoding.ASCII.GetBytes("123456789_Wikipedia!");
        Assert.That(ReftableReader.Crc32(buffer, 9), Is.EqualTo(0xcbf43926U));
        Assert.That(ReftableReader.Adler32(buffer, 10, 19), Is.EqualTo(0x11e60398U));
    }

    /// <summary>Compare the checksum with bitwise CRC32 for both footer sizes.</summary>
    /// <param name="count">Number of bytes covered by the checksum.</param>
    [TestCase(64)]
    [TestCase(68)]
    [TestCase(256)]
    public void FooterChecksum(int count)
    {
        var buffer = new byte[256];
        uint crc = uint.MaxValue;
        for (var i = 0; i < count; i++)
        {
            buffer[i] = (byte)(255 - i);
            crc ^= buffer[i];
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0U : 0xedb88320U);
        }
        Assert.That(ReftableReader.Crc32(buffer, count), Is.EqualTo(~crc));
    }

    /// <summary>Compare worst-case sums with per-byte reduction across block boundaries.</summary>
    /// <param name="count">Number of bytes starting after the block header.</param>
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(7)]
    [TestCase(8)]
    [TestCase(5551)]
    [TestCase(5552)]
    [TestCase(5553)]
    [TestCase(11104)]
    [TestCase(65535)]
    public void LogChecksum(int count)
    {
        const int offset = 5;
        var end = offset + count;
        var buffer = new byte[end + 1];
        uint a = 1, b = 0;
        for (var i = offset; i < end; i++)
        {
            buffer[i] = 255;
            a = (a + buffer[i]) % 65521;
            b = (b + a) % 65521;
        }
        Assert.That(ReftableReader.Adler32(buffer, offset, end), Is.EqualTo((b << 16) | a));
    }

    /// <summary>Reject invalid footer lengths before accessing memory.</summary>
    /// <param name="count">Invalid byte count.</param>
    [TestCase(-1)]
    [TestCase(5)]
    public void InvalidFooterLength(int count) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ReftableReader.Crc32(new byte[4], count));

    /// <summary>Reject invalid log ranges before accessing memory.</summary>
    /// <param name="offset">Start of the payload.</param>
    /// <param name="end">Exclusive end of the payload.</param>
    [TestCase(-1, 1)]
    [TestCase(4, 3)]
    [TestCase(5, 5)]
    [TestCase(1, 5)]
    public void InvalidLogRange(int offset, int end) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ReftableReader.Adler32(new byte[4], offset, end));
}
