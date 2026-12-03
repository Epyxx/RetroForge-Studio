// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Text;

namespace RetroForge.Compiler.Audio;

/// <summary>A loop in sample frames: <see cref="Start"/> inclusive, <see cref="End"/> exclusive.</summary>
public readonly record struct SampleLoop(int Start, int End)
{
    public int Length => End - Start;

    public override string ToString() => $"{Start}..{End}";
}

/// <summary>Audio from a WAV file, one array of samples (-1 .. 1) per channel.</summary>
public sealed class WavAudio
{
    public required int SampleRate { get; init; }

    public required int BitsPerSample { get; init; }

    public required bool IsFloat { get; init; }

    public required IReadOnlyList<float[]> Channels { get; init; }

    /// <summary>The first loop of the "smpl" chunk, if the file has one.</summary>
    public SampleLoop? Loop { get; init; }

    /// <summary>MIDI note of the original pitch from the "smpl" chunk.</summary>
    public int? UnityNote { get; init; }

    public int FrameCount => Channels.Count == 0 ? 0 : Channels[0].Length;

    /// <summary>All channels mixed to one (average).</summary>
    public float[] Mono()
    {
        if (Channels.Count == 1)
        {
            return [.. Channels[0]];
        }
        var mono = new float[FrameCount];
        foreach (var channel in Channels)
        {
            for (var i = 0; i < mono.Length; i++)
            {
                mono[i] += channel[i];
            }
        }
        for (var i = 0; i < mono.Length; i++)
        {
            mono[i] /= Channels.Count;
        }
        return mono;
    }
}

/// <summary>
/// Reads and writes RIFF WAVE files: integer PCM with 8, 16, 24 or 32 bits,
/// 32/64-bit float, any number of channels and any sample rate, also in the
/// WAVE_FORMAT_EXTENSIBLE header. The "smpl" chunk supplies a loop and the original note.
/// </summary>
public static class WavFile
{
    private const int FormatPcm = 1;
    private const int FormatFloat = 3;
    private const int FormatExtensible = 0xFFFE;

    public static WavAudio Read(string path) => Read(File.ReadAllBytes(path));

    /// <exception cref="InvalidDataException">The data is not a WAV file this reader supports.</exception>
    public static WavAudio Read(ReadOnlySpan<byte> file)
    {
        if (file.Length < 12 || !Tag(file, 0, "RIFF") || !Tag(file, 8, "WAVE"))
        {
            throw new InvalidDataException("This is not a WAV file (RIFF/WAVE header missing).");
        }
        int? format = null;
        int channels = 0, rate = 0, bits = 0, blockAlign = 0;
        ReadOnlySpan<byte> data = default;
        var hasData = false;
        SampleLoop? loop = null;
        int? unityNote = null;

        var position = 12;
        while (position + 8 <= file.Length)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(file[(position + 4)..]);
            var bodyStart = position + 8;
            var body = file[bodyStart..(int)Math.Min(file.Length, bodyStart + (long)size)];   // a truncated last chunk is cut
            if (Tag(file, position, "fmt "))
            {
                if (body.Length < 16)
                {
                    throw new InvalidDataException("The WAV format chunk is too short.");
                }
                format = BinaryPrimitives.ReadUInt16LittleEndian(body);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(body[12..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(body[14..]);
                if (format == FormatExtensible && body.Length >= 26)
                {
                    format = BinaryPrimitives.ReadUInt16LittleEndian(body[24..]);   // first bytes of the sub-format GUID
                }
            }
            else if (Tag(file, position, "data"))
            {
                data = body;
                hasData = true;
            }
            else if (Tag(file, position, "smpl") && body.Length >= 36)
            {
                var note = BinaryPrimitives.ReadInt32LittleEndian(body[12..]);
                unityNote = note is >= 0 and <= 127 ? note : null;
                var loops = BinaryPrimitives.ReadInt32LittleEndian(body[28..]);
                if (loops > 0 && body.Length >= 36 + 24)
                {
                    var start = BinaryPrimitives.ReadInt32LittleEndian(body[44..]);
                    var end = BinaryPrimitives.ReadInt32LittleEndian(body[48..]);   // inclusive
                    if (start >= 0 && end >= start)
                    {
                        loop = new SampleLoop(start, end + 1);
                    }
                }
            }
            position = bodyStart + (int)Math.Min(size + (size & 1), int.MaxValue - bodyStart);   // chunks are padded to even sizes
        }

        if (format is null)
        {
            throw new InvalidDataException("The WAV file has no format chunk.");
        }
        if (!hasData)
        {
            throw new InvalidDataException("The WAV file has no sample data.");
        }
        var isFloat = format == FormatFloat;
        if (format != FormatPcm && !isFloat)
        {
            throw new InvalidDataException($"WAV format {format} is compressed and not supported; save the file as PCM (8, 16 or 24 bits) or float.");
        }
        if (isFloat ? bits is not (32 or 64) : bits is not (8 or 16 or 24 or 32))
        {
            throw new InvalidDataException($"{bits}-bit {(isFloat ? "float" : "PCM")} WAV files are not supported.");
        }
        if (channels < 1 || rate < 1 || blockAlign != channels * (bits / 8))
        {
            throw new InvalidDataException($"The WAV format chunk is inconsistent ({channels} channels, {rate} Hz, {bits} bits, block size {blockAlign}).");
        }

        var frames = data.Length / blockAlign;
        var result = new float[channels][];
        for (var c = 0; c < channels; c++)
        {
            result[c] = new float[frames];
        }
        var bytes = bits / 8;
        for (var f = 0; f < frames; f++)
        {
            for (var c = 0; c < channels; c++)
            {
                var s = data.Slice(f * blockAlign + c * bytes, bytes);
                result[c][f] = (bits, isFloat) switch
                {
                    (8, false) => (s[0] - 128) / 128f,
                    (16, false) => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
                    (24, false) => ((s[0] | s[1] << 8 | s[2] << 16) << 8 >> 8) / 8388608f,
                    (32, false) => (float)(BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648.0),
                    (32, true) => BinaryPrimitives.ReadSingleLittleEndian(s),
                    _ => (float)BinaryPrimitives.ReadDoubleLittleEndian(s),
                };
            }
        }
        if (loop is { } l && (l.End > frames || l.Length < 1))
        {
            loop = null;
        }
        return new WavAudio
        {
            SampleRate = rate,
            BitsPerSample = bits,
            IsFloat = isFloat,
            Channels = result,
            Loop = loop,
            UnityNote = unityNote,
        };
    }

    /// <summary>A WAV file with integer PCM (8, 16, 24 or 32 bits) and an optional "smpl" chunk.</summary>
    public static byte[] Write(IReadOnlyList<float[]> channels, int sampleRate, int bitsPerSample = 16, SampleLoop? loop = null, int? unityNote = null)
    {
        if (bitsPerSample is not (8 or 16 or 24 or 32))
        {
            throw new ArgumentOutOfRangeException(nameof(bitsPerSample), "8, 16, 24 or 32 bits");
        }
        var frames = channels.Count == 0 ? 0 : channels[0].Length;
        var bytes = bitsPerSample / 8;
        var blockAlign = channels.Count * bytes;
        var data = new byte[frames * blockAlign];
        for (var f = 0; f < frames; f++)
        {
            for (var c = 0; c < channels.Count; c++)
            {
                var span = data.AsSpan(f * blockAlign + c * bytes, bytes);
                var x = Math.Clamp((double)channels[c][f], -1.0, 1.0);
                switch (bitsPerSample)
                {
                    case 8:
                        span[0] = (byte)(Math.Clamp(Math.Round(x * 128), -128, 127) + 128);
                        break;
                    case 16:
                        BinaryPrimitives.WriteInt16LittleEndian(span, (short)Math.Clamp(Math.Round(x * 32768), -32768, 32767));
                        break;
                    case 24:
                        var v = (int)Math.Clamp(Math.Round(x * 8388608), -8388608, 8388607);
                        span[0] = (byte)v;
                        span[1] = (byte)(v >> 8);
                        span[2] = (byte)(v >> 16);
                        break;
                    default:
                        BinaryPrimitives.WriteInt32LittleEndian(span, (int)Math.Clamp(Math.Round(x * 2147483648.0), int.MinValue, int.MaxValue));
                        break;
                }
            }
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII);
        writer.Write("RIFF"u8);
        writer.Write(0);                                    // size, patched below
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((ushort)FormatPcm);
        writer.Write((ushort)channels.Count);
        writer.Write(sampleRate);
        writer.Write(sampleRate * blockAlign);
        writer.Write((ushort)blockAlign);
        writer.Write((ushort)bitsPerSample);
        if (loop is not null || unityNote is not null)
        {
            writer.Write("smpl"u8);
            writer.Write(36 + (loop is null ? 0 : 24));
            writer.Write(0);                                // manufacturer
            writer.Write(0);                                // product
            writer.Write((int)(1_000_000_000L / sampleRate));   // sample period in ns
            writer.Write(unityNote ?? 60);
            writer.Write(0);                                // pitch fraction
            writer.Write(0);                                // SMPTE format
            writer.Write(0);                                // SMPTE offset
            writer.Write(loop is null ? 0 : 1);
            writer.Write(0);                                // sampler data
            if (loop is { } l)
            {
                writer.Write(0);                            // cue point id
                writer.Write(0);                            // forward loop
                writer.Write(l.Start);
                writer.Write(l.End - 1);                    // inclusive
                writer.Write(0);                            // fraction
                writer.Write(0);                            // play count: endless
            }
        }
        writer.Write("data"u8);
        writer.Write(data.Length);
        writer.Write(data);
        if ((data.Length & 1) != 0)
        {
            writer.Write((byte)0);
        }
        writer.Flush();
        var result = stream.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), result.Length - 8);
        return result;
    }

    private static bool Tag(ReadOnlySpan<byte> file, int offset, string tag) =>
        offset + 4 <= file.Length && file[offset] == tag[0] && file[offset + 1] == tag[1] && file[offset + 2] == tag[2] && file[offset + 3] == tag[3];
}
