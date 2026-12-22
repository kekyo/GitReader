////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

using GitReader.Primitive;
using System;
using System.IO;
using System.Text;
using System.Threading;

namespace GitReader.Internal;

// A block's offsets include the file header when this is the first block.
// Always use the declared length, as the rented array can be larger.
internal sealed class ReftableBlock
{
    private readonly byte[] buffer;
    private readonly int end;
    private readonly int restartEnd;
    private int restart;
    private int position;
    private byte[] key = Utilities.Empty<byte>();
    private int keyLength;

    public ReftableBlock(byte[] buffer, int start, int length)
    {
        this.buffer = buffer;
        position = start;
        restartEnd = length - 2;
        if (restartEnd < start)
        {
            throw new InvalidDataException("Truncated reftable block.");
        }
        var count = (buffer[restartEnd] << 8) | buffer[restartEnd + 1];
        end = restart = restartEnd - count * 3;
        if (count == 0 || end <= start || UInt24(buffer, restart) != start)
        {
            throw new InvalidDataException("Invalid reftable restart table.");
        }
    }

    internal static int UInt24(byte[] bytes, int offset) =>
        (bytes[offset] << 16) | (bytes[offset + 1] << 8) | bytes[offset + 2];

    internal static ulong UInt64(byte[] bytes, int offset)
    {
        ulong value = 0;
        for (var n = 0; n < 8; n++)
        {
            value = (value << 8) | bytes[offset + n];
        }
        return value;
    }

    private int Take(int count)
    {
        if (count < 0 || count > end - position)
        {
            throw new InvalidDataException("Truncated reftable record.");
        }
        var offset = position;
        position += count;
        return offset;
    }

    private ulong ReadVarint()
    {
        // Git uses the same biased base-128 encoding as OFS_DELTA.
        var b = buffer[Take(1)];
        ulong value = (uint)b & 127;
        while ((b & 128) != 0)
        {
            if (value >= (ulong.MaxValue >> 7))
            {
                throw new InvalidDataException("Reftable integer overflow.");
            }
            b = buffer[Take(1)];
            value = ((value + 1) << 7) | ((uint)b & 127);
        }
        return value;
    }

    private int ReadKey()
    {
        var offset = position;
        var prefix = ReadVarint();
        var descriptor = ReadVarint();
        var suffix = descriptor >> 3;
        if (prefix > (ulong)keyLength || suffix > (ulong)(end - position))
        {
            throw new InvalidDataException("Invalid reftable key length.");
        }

        if (restart < restartEnd)
        {
            var next = UInt24(buffer, restart);
            if (next < offset || (next == offset && prefix != 0))
            {
                throw new InvalidDataException("Invalid reftable restart offset.");
            }
            if (next == offset)
            {
                restart += 3;
            }
        }

        keyLength = (int)(prefix + suffix);
        if (keyLength > key.Length)
        {
            Array.Resize(ref key, keyLength);
        }
        Array.Copy(buffer, Take((int)suffix), key, (int)prefix, (int)suffix);
        return (int)(descriptor & 7);
    }

    private string ReadString()
    {
        var size = ReadVarint();
        if (size > (ulong)(end - position))
        {
            throw new InvalidDataException("Invalid reftable string length.");
        }
        return Encoding.UTF8.GetString(buffer, Take((int)size), (int)size);
    }

    private Hash ReadHash() =>
        new(buffer, Take(Hash.Size));

    private bool HasRecord()
    {
        if (position < end)
        {
            return true;
        }
        if (restart != restartEnd)
        {
            throw new InvalidDataException("Missing reftable restart record.");
        }
        return false;
    }

    public void ReadLogs(ReftableStack stack, CancellationToken ct)
    {
        while (HasRecord())
        {
            ct.ThrowIfCancellationRequested();
            var type = ReadKey();
            if (keyLength <= 9 || key[keyLength - 9] != 0 || type > 1 ||
                Array.IndexOf(key, (byte)0, 0, keyLength - 9) >= 0)
            {
                throw new InvalidDataException("Invalid reftable log key.");
            }
            var name = Encoding.UTF8.GetString(key, 0, keyLength - 9);
            var update = ~UInt64(key, keyLength - 8);
            if (type == 0)
            {
                stack.AddLog(name, update, null);
                continue;
            }

            var old = ReadHash();
            var current = ReadHash();
            var author = ReadString();
            var email = ReadString();
            var seconds = ReadVarint();
            var offset = Take(2);
            int minutes = unchecked((short)((buffer[offset] << 8) | buffer[offset + 1]));
            var message = ReadString().TrimEnd('\n', '\r');
            // Git preserves empty reflogs with an existence marker.
            if (old.Equals(default(Hash)) && current.Equals(default(Hash)))
            {
                stack.AddLog(name, update, null);
                continue;
            }
            // Git 2.50.1 wrote signed HHMM instead of minutes. Only convert
            // unambiguous legacy values (e.g. 900 for +09:00).
            if (Math.Abs(minutes) > 840 && Math.Abs(minutes % 100) < 60)
            {
                minutes = minutes / 100 * 60 + minutes % 100;
            }
            if (seconds > 253402300799UL || minutes < -840 || minutes > 840)
            {
                throw new InvalidDataException("Invalid reftable log timestamp.");
            }
            try
            {
                var date = Utilities.FromUnixTimeSeconds((long)seconds, TimeSpan.FromMinutes(minutes));
                stack.AddLog(name, update, new PrimitiveReflogEntry(
                    old, current, new Signature(author, email, date), message));
            }
            catch (ArgumentOutOfRangeException ex)
            {
                throw new InvalidDataException("Invalid reftable log timestamp.", ex);
            }
        }
    }

    public void ReadReferences(ReftableStack stack, ulong updateRange, CancellationToken ct)
    {
        while (HasRecord())
        {
            ct.ThrowIfCancellationRequested();
            var type = ReadKey();
            var name = Encoding.UTF8.GetString(key, 0, keyLength);
            if (name.Length == 0 || name.IndexOf('\0') >= 0 || ReadVarint() > updateRange)
            {
                throw new InvalidDataException("Invalid reftable reference.");
            }
            ReferenceValue? value = type switch
            {
                0 => null,
                1 => new ReferenceValue(ReadHash()),
                2 => new ReferenceValue(ReadHash(), ReadHash()),
                3 => new ReferenceValue(ReadString()),
                _ => throw new InvalidDataException("Unknown reftable reference type."),
            };
            stack.AddReference(name, value);
        }
    }
}
