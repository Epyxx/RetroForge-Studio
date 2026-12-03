// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Compression;

/// <summary>
/// RFLZ, the engine's LZ format, decoded by <c>Core_Decompress</c>:
/// <list type="bullet">
/// <item>2 bytes: decoded length, little endian (1-65535)</item>
/// <item>token <c>c &lt; $80</c>: <c>c + 1</c> literal bytes follow</item>
/// <item>token <c>c ≥ $80</c>: copy <c>(c &amp; $7F) + 3</c> bytes from <c>distance</c> bytes back in the
/// output; a 16-bit little-endian distance ≥ 1 follows. Source and destination may overlap.</item>
/// </list>
/// </summary>
public static class Rflz
{
    public const int MaxLiteralRun = 128;
    public const int MinMatch = 3;
    public const int MaxMatch = 130;
    public const int MaxDistance = 0xFFFF;
    public const int MaxDecodedLength = 0xFFFF;

    private const int HashBits = 14;
    private const int MaxChainSteps = 256;
    /// <summary>Shorter matches are not worth a 3-byte token.</summary>
    private const int UsefulMatch = 4;

    public static byte[] Compress(ReadOnlySpan<byte> data)
    {
        if (data.Length is 0 or > MaxDecodedLength)
        {
            throw new ArgumentException($"RFLZ encodes 1-{MaxDecodedLength} bytes, got {data.Length}.", nameof(data));
        }
        var output = new List<byte>(data.Length / 2 + 16) { (byte)data.Length, (byte)(data.Length >> 8) };
        var head = new int[1 << HashBits];
        Array.Fill(head, -1);
        var previous = new int[data.Length];
        var literalStart = 0;
        var position = 0;

        while (position < data.Length)
        {
            var (length, distance) = FindMatch(data, position, head, previous);
            if (length >= UsefulMatch && position + 1 < data.Length)
            {
                // lazy step: take a literal if the next position has a clearly longer match
                Insert(data, position, head, previous);
                var (nextLength, _) = FindMatch(data, position + 1, head, previous);
                if (nextLength > length + 1)
                {
                    position++;
                    continue;
                }
            }
            else
            {
                Insert(data, position, head, previous);
            }

            if (length < UsefulMatch)
            {
                position++;
                continue;
            }
            FlushLiterals(output, data, literalStart, position);
            output.Add((byte)(0x80 | (length - MinMatch)));
            output.Add((byte)distance);
            output.Add((byte)(distance >> 8));
            for (var i = 1; i < length; i++)
            {
                Insert(data, position + i, head, previous);
            }
            position += length;
            literalStart = position;
        }
        FlushLiterals(output, data, literalStart, data.Length);
        return [.. output];
    }

    public static byte[] Decompress(ReadOnlySpan<byte> packed)
    {
        if (packed.Length < 2)
        {
            throw new InvalidDataException("RFLZ data is shorter than its header.");
        }
        var length = packed[0] | packed[1] << 8;
        var output = new byte[length];
        var source = 2;
        var target = 0;
        while (target < length)
        {
            if (source >= packed.Length)
            {
                throw new InvalidDataException("RFLZ data ends early.");
            }
            var token = packed[source++];
            if (token < 0x80)
            {
                var count = token + 1;
                if (source + count > packed.Length || target + count > length)
                {
                    throw new InvalidDataException("RFLZ literal run out of range.");
                }
                packed.Slice(source, count).CopyTo(output.AsSpan(target));
                source += count;
                target += count;
            }
            else
            {
                if (source + 2 > packed.Length)
                {
                    throw new InvalidDataException("RFLZ match without distance.");
                }
                var count = (token & 0x7F) + MinMatch;
                var distance = packed[source] | packed[source + 1] << 8;
                source += 2;
                if (distance == 0 || distance > target || target + count > length)
                {
                    throw new InvalidDataException("RFLZ match out of range.");
                }
                for (var i = 0; i < count; i++, target++)
                {
                    output[target] = output[target - distance];
                }
            }
        }
        return output;
    }

    private static (int Length, int Distance) FindMatch(ReadOnlySpan<byte> data, int position, int[] head, int[] previous)
    {
        if (position + MinMatch > data.Length)
        {
            return (0, 0);
        }
        var best = 0;
        var bestDistance = 0;
        var limit = Math.Min(MaxMatch, data.Length - position);
        var candidate = head[Hash(data, position)];
        for (var steps = 0; candidate >= 0 && steps < MaxChainSteps; steps++, candidate = previous[candidate])
        {
            var distance = position - candidate;
            if (distance > MaxDistance)
            {
                break;
            }
            if (distance <= 0 || data[candidate + best] != data[position + best])
            {
                continue;
            }
            var length = 0;
            while (length < limit && data[candidate + length] == data[position + length])
            {
                length++;
            }
            if (length > best)
            {
                best = length;
                bestDistance = distance;
                if (length == limit)
                {
                    break;
                }
            }
        }
        // runs: a distance-1 overlap is often better than any chain candidate
        if (position > 0 && best < limit)
        {
            var run = 0;
            while (run < limit && data[position + run] == data[position - 1])
            {
                run++;
            }
            if (run > best)
            {
                best = run;
                bestDistance = 1;
            }
        }
        return (best, bestDistance);
    }

    private static void Insert(ReadOnlySpan<byte> data, int position, int[] head, int[] previous)
    {
        if (position + MinMatch > data.Length)
        {
            return;
        }
        var hash = Hash(data, position);
        previous[position] = head[hash];
        head[hash] = position;
    }

    private static int Hash(ReadOnlySpan<byte> data, int position) =>
        ((data[position] << 10) ^ (data[position + 1] << 5) ^ data[position + 2]) & ((1 << HashBits) - 1);

    private static void FlushLiterals(List<byte> output, ReadOnlySpan<byte> data, int start, int end)
    {
        while (start < end)
        {
            var count = Math.Min(MaxLiteralRun, end - start);
            output.Add((byte)(count - 1));
            for (var i = 0; i < count; i++)
            {
                output.Add(data[start + i]);
            }
            start += count;
        }
    }
}
