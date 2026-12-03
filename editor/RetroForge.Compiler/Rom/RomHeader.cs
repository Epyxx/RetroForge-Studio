// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using System.Text;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Rom;

/// <summary>
/// ROM registration data at $FFB0-$FFDF (I 1-2-14 to 1-2-21).
/// </summary>
public sealed record RomHeader
{
    public const int TitleLength = 21;
    public const byte FixedValue33 = 0x33;

    public required string MakerCode { get; init; }
    public required string GameCode { get; init; }
    public byte ExpansionRamSize { get; init; }
    public byte SpecialVersion { get; init; }
    public byte CartridgeSubNumber { get; init; }
    public required string Title { get; init; }
    public byte MapModeByte { get; init; }
    public byte CartridgeType { get; init; }
    public byte RomSizeCode { get; init; }
    public byte RamSizeCode { get; init; }
    public byte DestinationCode { get; init; }
    public byte Version { get; init; }
    public ushort Complement { get; init; } = 0xFFFF;
    public ushort Checksum { get; init; }

    /// <summary>Builds the header from project settings. Checksum fields are preset.</summary>
    public static RomHeader FromProject(RfProject project)
    {
        var cart = project.Cartridge;
        var header = project.Header;
        return new RomHeader
        {
            MakerCode = header.MakerCode,
            GameCode = header.GameCode,
            Title = header.Title,
            MapModeByte = MapModeByteFor(cart.MapMode, cart.FastRom),
            CartridgeType = CartridgeTypeFor(cart),
            RomSizeCode = SizeCode(cart.RomSizeKb),
            RamSizeCode = cart.SramSizeKb == 0 ? (byte)0 : SizeCode(cart.SramSizeKb),
            DestinationCode = (byte)header.Destination,
            Version = header.Version,
        };
    }

    /// <summary>$FFD5: map mode in the low nibble, +$10 for FastROM. SA-1 has no FastROM.</summary>
    public static byte MapModeByteFor(MapMode mapMode, bool fastRom)
    {
        byte value = mapMode switch
        {
            MapMode.LoRom => 0x20,
            MapMode.HiRom => 0x21,
            MapMode.Sa1 => 0x23,
            MapMode.ExHiRom => 0x25,
            _ => throw new ArgumentOutOfRangeException(nameof(mapMode), mapMode, null),
        };
        if (fastRom && mapMode != MapMode.Sa1)
        {
            value |= 0x10;
        }
        return value;
    }

    /// <summary>$FFD6: ROM/RAM/battery, with the coprocessor in the high nibble.</summary>
    public static byte CartridgeTypeFor(CartridgeSettings cart)
    {
        var hasRam = cart.SramSizeKb > 0;
        if (cart.MapMode == MapMode.Sa1)
        {
            // $33 ROM+SA-1, $34 +RAM, $35 +RAM+battery
            return (byte)(!hasRam ? 0x33 : cart.Battery ? 0x35 : 0x34);
        }
        return (byte)(!hasRam ? 0x00 : cart.Battery ? 0x02 : 0x01);
    }

    /// <summary>Size code = log2 of the size in KiB, rounded up ($09 = 4 Mbit ... $0D = 64 Mbit).</summary>
    public static byte SizeCode(int sizeKb)
    {
        if (sizeKb <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sizeKb), sizeKb, "Size must be positive.");
        }
        return (byte)BitOperations.Log2(BitOperations.RoundUpToPowerOf2((uint)sizeKb));
    }

    /// <summary>Validates the user-editable fields. Returns human-readable problems.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (MakerCode.Length != 2 || !MakerCode.All(IsCodeChar))
        {
            problems.Add("Maker code must be exactly 2 characters (A-Z, 0-9).");
        }
        if (GameCode.Length != 4 || !GameCode.All(c => IsCodeChar(c) || c == ' '))
        {
            problems.Add("Game code must be exactly 4 characters (A-Z, 0-9, space).");
        }
        if (Title.Length > TitleLength)
        {
            problems.Add($"Title is longer than {TitleLength} characters.");
        }
        if (!Title.All(IsTitleChar))
        {
            problems.Add("Title may only contain printable ASCII characters ($20-$7E).");
        }
        return problems;
    }

    /// <summary>Encodes the 48 bytes for $FFB0-$FFDF.</summary>
    public byte[] Encode()
    {
        var problems = Validate();
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", problems));
        }

        var bytes = new byte[RomLayout.HeaderSize];
        Encoding.ASCII.GetBytes(MakerCode, bytes.AsSpan(0x00, 2));
        Encoding.ASCII.GetBytes(GameCode, bytes.AsSpan(0x02, 4));
        // $FFB6-$FFBC fixed $00 (already zero)
        bytes[0x0D] = ExpansionRamSize;
        bytes[0x0E] = SpecialVersion;
        bytes[0x0F] = CartridgeSubNumber;
        var title = Title.PadRight(TitleLength, ' ');
        Encoding.ASCII.GetBytes(title, bytes.AsSpan(0x10, TitleLength));
        bytes[0x25] = MapModeByte;
        bytes[0x26] = CartridgeType;
        bytes[0x27] = RomSizeCode;
        bytes[0x28] = RamSizeCode;
        bytes[0x29] = DestinationCode;
        bytes[0x2A] = FixedValue33;
        bytes[0x2B] = Version;
        bytes[0x2C] = (byte)Complement;
        bytes[0x2D] = (byte)(Complement >> 8);
        bytes[0x2E] = (byte)Checksum;
        bytes[0x2F] = (byte)(Checksum >> 8);
        return bytes;
    }

    /// <summary>Decodes the 48 bytes at $FFB0-$FFDF.</summary>
    public static RomHeader Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < RomLayout.HeaderSize)
        {
            throw new ArgumentException("Header needs 48 bytes.", nameof(bytes));
        }
        return new RomHeader
        {
            MakerCode = Encoding.ASCII.GetString(bytes[..2]),
            GameCode = Encoding.ASCII.GetString(bytes.Slice(0x02, 4)),
            ExpansionRamSize = bytes[0x0D],
            SpecialVersion = bytes[0x0E],
            CartridgeSubNumber = bytes[0x0F],
            Title = Encoding.ASCII.GetString(bytes.Slice(0x10, TitleLength)).TrimEnd(' '),
            MapModeByte = bytes[0x25],
            CartridgeType = bytes[0x26],
            RomSizeCode = bytes[0x27],
            RamSizeCode = bytes[0x28],
            DestinationCode = bytes[0x29],
            Version = bytes[0x2B],
            Complement = (ushort)(bytes[0x2C] | bytes[0x2D] << 8),
            Checksum = (ushort)(bytes[0x2E] | bytes[0x2F] << 8),
        };
    }

    /// <summary>Reads the header of a ROM image for the given map mode.</summary>
    public static RomHeader Read(ReadOnlySpan<byte> rom, MapMode mapMode) =>
        Decode(rom.Slice(RomLayout.HeaderOffset(mapMode), RomLayout.HeaderSize));

    /// <summary>Writes this header into a ROM image.</summary>
    public void WriteTo(Span<byte> rom, MapMode mapMode) =>
        Encode().CopyTo(rom.Slice(RomLayout.HeaderOffset(mapMode), RomLayout.HeaderSize));

    private static bool IsCodeChar(char c) => c is >= 'A' and <= 'Z' or >= '0' and <= '9';

    private static bool IsTitleChar(char c) => c is >= ' ' and <= '~';
}
