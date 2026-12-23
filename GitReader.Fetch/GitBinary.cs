////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace GitReader.Fetch;

internal static class GitBinary
{
    internal static void WriteUInt32(Stream stream, uint value)
    {
        stream.WriteByte((byte)(value >> 24));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    internal static void WriteBytes(Stream stream, byte[] bytes) =>
        stream.Write(bytes, 0, bytes.Length);

    internal static Hash Digest(Stream stream, long length, ObjectFormat format, byte[] buffer,
        CancellationToken ct, byte[]? header = null)
    {
        using HashAlgorithm algorithm = format == ObjectFormat.Sha256 ? SHA256.Create() : SHA1.Create();
        if (header != null)
            algorithm.TransformBlock(header, 0, header.Length, null, 0);
        while (length > 0)
        {
            ct.ThrowIfCancellationRequested();
            var read = stream.Read(buffer, 0, (int)Math.Min(length, buffer.Length));
            if (read == 0)
                throw new InvalidDataException("Unexpected end of Git data.");
            algorithm.TransformBlock(buffer, 0, read, null, 0);
            length -= read;
        }
        algorithm.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return new Hash(algorithm.Hash!);
    }

    internal static void AppendChecksum(Stream output, ObjectFormat format, CancellationToken ct)
    {
        output.Position = 0;
        WriteBytes(output, Digest(output, output.Length, format, new byte[65536], ct).HashCode);
    }
}
