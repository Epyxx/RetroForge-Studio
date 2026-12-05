// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Text;

namespace RetroForge.Compiler.Saves;

/// <summary>
/// The summary a file shows on the save screen: the leader's name (as text: strip numbers change
/// from build to build), level, the place and the play time.
/// </summary>
public sealed record SaveSummary(string Name, int Level, int Map, uint Frames);

/// <summary>
/// One copy of a save in SRAM, as engine/logic/save.s writes it (little endian):
/// <list type="bullet">
/// <item>$00 magic "RFS2", $04 layout hash, $08 sequence number (newest = highest, wrapping),
/// $0A data length</item>
/// <item>$0C summary: leader's name (16 bytes, $00-padded), $1C level, $1E map index, $20 play
/// time in frames</item>
/// <item>$24 data: core block (map index, x and y as words, the facing as a byte, then the player's speed in quarter pixels per frame: 0 = the project's start speed), then the layout's ranges</item>
/// <item>then a CRC-16/CCITT (init $FFFF, polynomial $1021) of everything before it</item>
/// </list>
/// Every file has two copies, A then B, at SRAM offset (file × 2 + copy) × copy size; a save
/// writes A completely, then B, so a copy with the newest or the previous save always stays valid.
/// </summary>
public static class SaveFormat
{
    public const string Magic = "RFS2";
    /// <summary>Save files a game can have (MenuSettings.SaveFiles: 1-8, 3 by default).</summary>
    public const int MaxFiles = 8, DefaultFiles = 3;
    public const int HeaderSize = 0x24;
    public const int CoreSize = 8;
    public const int ChecksumSize = 2;
    /// <summary>The engine's WRAM buffer for one copy.</summary>
    public const int MaxCopySize = 8192;

    public const int HashOffset = 4, SequenceOffset = 8, LengthOffset = 10;
    public const int NameOffset = 12, NameBytes = 16, LevelOffset = 0x1C, MapOffset = 0x1E, TimeOffset = 0x20;

    public static ushort Crc16(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b << 8;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1;
            }
        }
        return (ushort)crc;
    }

    /// <summary>The bytes of one copy.</summary>
    public static byte[] Copy(SaveLayout layout, int sequence, SaveSummary summary, ReadOnlySpan<byte> data)
    {
        if (data.Length != layout.DataSize)
        {
            throw new ArgumentException($"A save holds {layout.DataSize} bytes of data, not {data.Length}.", nameof(data));
        }
        var copy = new byte[layout.CopySize];
        Encoding.ASCII.GetBytes(Magic).CopyTo(copy, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(HashOffset), layout.Hash);
        BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(SequenceOffset), (ushort)sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(LengthOffset), (ushort)layout.DataSize);
        Encoding.Latin1.GetBytes(summary.Name).AsSpan(0, Math.Min(NameBytes, summary.Name.Length)).CopyTo(copy.AsSpan(NameOffset));
        BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(LevelOffset), (ushort)summary.Level);
        BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(MapOffset), (ushort)summary.Map);
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(TimeOffset), summary.Frames);
        data.CopyTo(copy.AsSpan(HeaderSize));
        var end = HeaderSize + layout.DataSize;
        BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(end), Crc16(copy.AsSpan(0, end)));
        return copy;
    }

    /// <summary>True if the copy has the magic, this layout's hash and length and a correct checksum.</summary>
    public static bool IsValid(ReadOnlySpan<byte> copy, SaveLayout layout)
    {
        var end = HeaderSize + layout.DataSize;
        return copy.Length >= end + ChecksumSize &&
               copy[..4].SequenceEqual(Encoding.ASCII.GetBytes(Magic)) &&
               BinaryPrimitives.ReadUInt32LittleEndian(copy[HashOffset..]) == layout.Hash &&
               BinaryPrimitives.ReadUInt16LittleEndian(copy[LengthOffset..]) == layout.DataSize &&
               BinaryPrimitives.ReadUInt16LittleEndian(copy[end..]) == Crc16(copy[..end]);
    }

    /// <summary>SRAM offset of a file's copy (0 = A, 1 = B).</summary>
    public static int Offset(SaveLayout layout, int file, int copy) => (file * 2 + copy) * layout.CopySize;

    /// <summary>The summary of a copy.</summary>
    public static SaveSummary Summary(ReadOnlySpan<byte> copy) => new(
        Encoding.Latin1.GetString(copy.Slice(NameOffset, NameBytes)).Split((char)0)[0],
        BinaryPrimitives.ReadUInt16LittleEndian(copy[LevelOffset..]),
        BinaryPrimitives.ReadUInt16LittleEndian(copy[MapOffset..]),
        BinaryPrimitives.ReadUInt32LittleEndian(copy[TimeOffset..]));

    public static int Sequence(ReadOnlySpan<byte> copy) => BinaryPrimitives.ReadUInt16LittleEndian(copy[SequenceOffset..]);

    /// <summary>Play time as the save screen shows it: hours and minutes, at most 99:59.</summary>
    public static (int Hours, int Minutes) Time(uint frames, int framesPerSecond)
    {
        var minutes = frames / (uint)(framesPerSecond * 60);
        return minutes >= 100 * 60 ? (99, 59) : ((int)(minutes / 60), (int)(minutes % 60));
    }
}
