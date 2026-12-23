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
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GitReader.Fetch;

// Payloads are valid only until the next read. Band 1 contains binary pack data.
internal sealed class Packets
{
    internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private readonly Stream stream;
    private long remaining;
    internal readonly byte[] Buffer = new byte[65516];
    internal int Length { get; private set; }
    internal const int Flush = -4;
    internal const int Delimiter = -3;

    internal Packets(Stream stream, long remaining)
    {
        this.stream = stream;
        this.remaining = remaining;
    }

    internal static byte[] Command(string command, string? format, IEnumerable<string> arguments)
    {
        using var output = new MemoryStream();
        void Header(string value) => output.Write(Encoding.ASCII.GetBytes(value), 0, 4);
        void Write(string text)
        {
            var bytes = Utf8.GetBytes(text + "\n");
            if (bytes.Length > 65516)
                throw new InvalidDataException("Git command argument too long.");
            Header((bytes.Length + 4).ToString("x4"));
            output.Write(bytes, 0, bytes.Length);
        }
        Write("command=" + command);
        if (format != null)
            Write("object-format=" + format);
        Header("0001");
        foreach (var argument in arguments)
            Write(argument);
        Header("0000");
        return output.ToArray();
    }

    private async Task ReadExactlyAsync(int length, CancellationToken ct)
    {
        if (length > remaining)
            throw new InvalidDataException("Git response exceeds the configured size limit.");
        remaining -= length;
        for (var offset = 0; offset < length;)
        {
            ct.ThrowIfCancellationRequested();
            var read = await stream.ReadAsync(Buffer, offset, length - offset, ct);
            if (read == 0)
                throw new InvalidDataException("Truncated pkt-line.");
            offset += read;
        }
    }

    internal async Task<int> ReadAsync(CancellationToken ct)
    {
        await ReadExactlyAsync(4, ct);
        var size = 0;
        for (var i = 0; i < 4; i++)
        {
            var c = (char)Buffer[i];
            if (!Uri.IsHexDigit(c))
                throw new InvalidDataException("Invalid pkt-line header.");
            size = size * 16 + Uri.FromHex(c);
        }
        if (size == 3 || size > 65520)
            throw new InvalidDataException("Invalid pkt-line size.");
        Length = size - 4;
        if (Length > 0)
            await ReadExactlyAsync(Length, ct);
        return Length;
    }

    internal string Text()
    {
        if (Length <= 0)
            throw new InvalidDataException("Expected a text packet.");
        var text = Utf8.GetString(Buffer, 0, Buffer[Length - 1] == '\n' ? Length - 1 : Length);
        if (text.StartsWith("ERR ", StringComparison.Ordinal))
            throw new InvalidDataException(text);
        return text;
    }
}
