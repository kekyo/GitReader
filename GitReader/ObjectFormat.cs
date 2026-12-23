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

namespace GitReader;

/// <summary>Identifies the format of a Git object ID.</summary>
public enum ObjectFormat : byte
{
    /// <summary>No object ID has been supplied.</summary>
    Unspecified,
    /// <summary>A 20-byte SHA-1 object ID.</summary>
    Sha1,
    /// <summary>A 32-byte SHA-256 object ID.</summary>
    Sha256
}

internal static class ObjectFormats
{
    internal static int ByteLength(this ObjectFormat format) => format switch
    {
        ObjectFormat.Sha1 => 20,
        ObjectFormat.Sha256 => 32,
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    internal static ObjectFormat FromByteLength(int length) => length switch
    {
        20 => ObjectFormat.Sha1,
        32 => ObjectFormat.Sha256,
        _ => ObjectFormat.Unspecified
    };

    internal static Hash ReadHash(this ObjectFormat format, string text) =>
        Hash.TryParse(text, format, out var hash) ? hash :
            throw new InvalidDataException($"Invalid {format} object ID: {text}");
}
