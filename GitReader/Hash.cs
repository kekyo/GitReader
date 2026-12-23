////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GitReader;

/// <summary>
/// Represents a Git object ID in its repository's hash format.
/// </summary>
[DebuggerDisplay("{PrettyPrint}")]
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly unsafe struct Hash : IEquatable<Hash>
{
    // Keep the ID inline in Git byte order. Unused bytes are always zero.
    private readonly long hashCode0;
    private readonly long hashCode8;
    private readonly long hashCode16;
    private readonly long hashCode24;

    /// <summary>Gets the object format, or Unspecified for a default value.</summary>
    public ObjectFormat Format { get; }

    /// <summary>Gets the number of ID bytes, or zero for a default value.</summary>
    public int ByteLength => Format == ObjectFormat.Unspecified ? 0 : Format.ByteLength();

    /// <summary>Gets whether this is an all-zero ID of a known format.</summary>
    public bool IsZero => Format != ObjectFormat.Unspecified &&
        (hashCode0 | hashCode8 | hashCode16 | hashCode24) == 0;

    private Hash(ObjectFormat format)
    {
        this = default;
        Format = format;
    }

    /// <summary>Creates the all-zero ID of the specified format.</summary>
    /// <param name="format">The repository's object format.</param>
    /// <returns>The zero ID used, for example, in a new reference's reflog.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The format is unspecified or unknown.</exception>
    public static Hash Zero(ObjectFormat format)
    {
        _ = format.ByteLength();
        return new Hash(format);
    }

    /// <summary>
    /// Initializes a new instance of the Hash struct from a byte array.
    /// </summary>
    /// <param name="hashCode">A complete 20-byte SHA-1 or 32-byte SHA-256 ID.</param>
    /// <exception cref="ArgumentException">The array does not contain one complete ID.</exception>
    public Hash(byte[] hashCode) : this(hashCode, 0, ObjectFormats.FromByteLength(hashCode.Length))
    {
    }

    /// <summary>
    /// Initializes a new instance of the Hash struct from a byte array at a specified offset.
    /// </summary>
    /// <param name="hashCode">The byte array containing the hash value.</param>
    /// <param name="offset">The offset in the array where the hash begins.</param>
    /// <param name="format">The format determining the number of bytes to read.</param>
    /// <exception cref="ArgumentException">The format or the requested byte range is invalid.</exception>
    public Hash(byte[] hashCode, int offset, ObjectFormat format) : this(format)
    {
        if (format == ObjectFormat.Unspecified || offset < 0 || hashCode.Length - offset < ByteLength)
        {
            throw new ArgumentException("Invalid hash size.", nameof(hashCode));
        }

        fixed (void* pl = &this.hashCode0)
        {
            Marshal.Copy(hashCode, offset, (nint)pl, ByteLength);
        }
    }

    /// <summary>
    /// Initializes a new instance of the Hash struct from a hexadecimal string representation.
    /// </summary>
    /// <param name="hashString">The complete 40- or 64-character hexadecimal ID.</param>
    /// <exception cref="ArgumentException">Thrown when the hash string is invalid.</exception>
    public Hash(string hashString) => this = Parse(hashString);

    /// <summary>
    /// Gets the hash value as a byte array.
    /// </summary>
    public byte[] HashCode
    {
        get
        {
            var hashCode = new byte[ByteLength];
            fixed (void* p = &this.hashCode0)
            {
                Marshal.Copy((nint)p, hashCode, 0, hashCode.Length);
            }
            return hashCode;
        }
    }

    // The pack index keeps its IDs in file order. Compare directly without
    // allocating a HashCode array or exposing this struct's memory layout.
    internal int GetPrefix(bool twoBytes)
    {
        fixed (long* start = &hashCode0)
        {
            var bytes = (byte*)start;
            return twoBytes ? (bytes[0] << 8) | bytes[1] : bytes[0];
        }
    }

    internal int CompareTo(byte[] block, int offset)
    {
        fixed (long* start = &hashCode0)
        {
            var bytes = (byte*)start;
            var length = ByteLength;
            for (var i = 0; i < length; i++)
            {
                var difference = bytes[i] - block[offset + i];
                if (difference != 0)
                    return difference;
            }
            return 0;
        }
    }

    private string PrettyPrint =>
        this.ToString();

    /// <summary>
    /// Determines whether the specified Hash is equal to the current Hash.
    /// </summary>
    /// <param name="rhs">The Hash to compare with the current Hash.</param>
    /// <returns>true if the specified Hash is equal to the current Hash; otherwise, false.</returns>
    public bool Equals(Hash rhs) =>
        this.hashCode0 == rhs.hashCode0 &&
        this.hashCode8 == rhs.hashCode8 &&
        this.hashCode16 == rhs.hashCode16 &&
        this.hashCode24 == rhs.hashCode24 &&
        this.Format == rhs.Format;

    bool IEquatable<Hash>.Equals(Hash rhs) =>
        this.Equals(rhs);

    /// <summary>
    /// Determines whether the specified object is equal to the current Hash.
    /// </summary>
    /// <param name="obj">The object to compare with the current Hash.</param>
    /// <returns>true if the specified object is equal to the current Hash; otherwise, false.</returns>
    public override bool Equals(object? obj) =>
        obj is Hash rhs && this.Equals(rhs);

    /// <summary>
    /// Returns the hash code for this instance.
    /// </summary>
    /// <returns>A 32-bit signed integer that is the hash code for this instance.</returns>
    public override int GetHashCode() =>
        (hashCode0 ^ hashCode8 ^ hashCode16 ^ hashCode24).GetHashCode() ^ (int)Format;

    /// <summary>
    /// Returns a string representation of the hash in lowercase hexadecimal format.
    /// </summary>
    /// <returns>A lowercase hexadecimal string representation of the hash.</returns>
    public override string ToString()
    {
        const string digits = "0123456789abcdef";
        var length = ByteLength;
        var chars = new char[length * 2];
        fixed (long* start = &hashCode0)
        {
            var bytes = (byte*)start;
            for (var i = 0; i < length; i++)
            {
                var value = bytes[i];
                chars[2 * i] = digits[value >> 4];
                chars[2 * i + 1] = digits[value & 15];
            }
        }
        return new string(chars);
    }

    /// <summary>
    /// Implicitly converts a byte array to a Hash.
    /// </summary>
    /// <param name="hashCode">The SHA-1 or SHA-256 value to convert.</param>
    /// <returns>A Hash instance created from the byte array.</returns>
    /// <exception cref="ArgumentException">Thrown when the array is not exactly 20 or 32 bytes.</exception>
    public static implicit operator Hash(byte[] hashCode) =>
        new(hashCode);
    
    /// <summary>
    /// Implicitly converts a hexadecimal string to a Hash.
    /// </summary>
    /// <param name="hashString">The hexadecimal string to convert.</param>
    /// <returns>A Hash instance created from the string.</returns>
    public static implicit operator Hash(string hashString) =>
        new(hashString);

    private static bool TryParse(string hashString, byte* pl)
    {
        static bool TryParseHexNumber(char ch, out byte value)
        {
            if (ch >= '0' && ch <= '9')
            {
                value = (byte)(ch - '0');
                return true;
            }
            else if(ch >= 'a' && ch <= 'f')
            {
                value = (byte)(ch - 'a' + 10);
                return true;
            }
            else if(ch >= 'A' && ch <= 'F')
            {
                value = (byte)(ch - 'A' + 10);
                return true;
            }
            else
            {
                value = default;
                return false;
            }
        }

        for (var index = 0; index < hashString.Length; index += 2)
        {
            var ch1 = hashString[index];
            if (!TryParseHexNumber(ch1, out var v1))
            {
                return false;
            }

            var ch0 = hashString[index + 1];
            if (!TryParseHexNumber(ch0, out var v0))
            {
                return false;
            }

            *pl = (byte)(v1 << 4 | v0);
            pl++;
        }

        return true;
    }

    /// <summary>
    /// Tries to parse a hexadecimal string representation to a Hash.
    /// </summary>
    /// <param name="hashString">The hexadecimal string to parse.</param>
    /// <param name="hash">When this method returns, contains the parsed Hash if the conversion succeeded, or a default Hash if the conversion failed.</param>
    /// <returns>true if the conversion succeeded; otherwise, false.</returns>
    public static bool TryParse(string hashString, out Hash hash) =>
        TryParse(hashString, ObjectFormats.FromByteLength((hashString?.Length ?? 0) / 2), out hash);

    /// <summary>Tries to parse a complete ID in the specified format.</summary>
    /// <param name="hashString">The hexadecimal object ID.</param>
    /// <param name="format">The required object format.</param>
    /// <param name="hash">The parsed ID, or the default value on failure.</param>
    /// <returns>True if both the length and the digits are valid.</returns>
    public static bool TryParse(string hashString, ObjectFormat format, out Hash hash)
    {
        if (format is ObjectFormat.Sha1 or ObjectFormat.Sha256 &&
            hashString != null && hashString.Length == format.ByteLength() * 2)
        {
            var value = new Hash(format);
            if (TryParse(hashString, (byte*)&value))
            {
                hash = value;
                return true;
            }
        }
        hash = default;
        return false;
    }

    /// <summary>Parses a complete ID in the specified format.</summary>
    /// <param name="hashString">The hexadecimal object ID.</param>
    /// <param name="format">The required object format.</param>
    /// <returns>The parsed ID.</returns>
    /// <exception cref="ArgumentException">The ID is invalid for the format.</exception>
    public static Hash Parse(string hashString, ObjectFormat format) =>
        TryParse(hashString, format, out var hash) ?
            hash : throw new ArgumentException("Invalid hash string.", nameof(hashString));

    /// <summary>
    /// Parses a hexadecimal string representation to a Hash.
    /// </summary>
    /// <param name="hashString">The hexadecimal string to parse.</param>
    /// <returns>A Hash instance parsed from the string.</returns>
    /// <exception cref="ArgumentException">Thrown when the hash string is invalid.</exception>
    public static Hash Parse(string hashString) =>
        TryParse(hashString, out var hash) ?
            hash : throw new ArgumentException("Invalid hash string.");

    /// <summary>
    /// Deconstructs a Hash into its byte array representation.
    /// </summary>
    /// <param name="hashCode">The byte array representation of the hash.</param>
    public void Deconstruct(
        out byte[] hashCode) =>
        hashCode = this.HashCode;

    /// <summary>
    /// Deconstructs a Hash into its string representation.
    /// </summary>
    /// <param name="hashString">The string representation of the hash.</param>
    public void Deconstruct(
        out string hashString) =>
        hashString = this.ToString();
}
