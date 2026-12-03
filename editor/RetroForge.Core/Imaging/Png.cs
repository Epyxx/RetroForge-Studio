// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace RetroForge.Core.Imaging;

/// <summary>
/// Minimal PNG reader/writer without external dependencies.
/// Reads non-interlaced images: grayscale (8-bit), RGB (8-bit), grayscale+alpha
/// (8-bit), RGBA (8-bit) and indexed color (1/2/4/8-bit, with tRNS).
/// Writes RGBA 8-bit.
/// </summary>
public static class Png
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static RgbaImage Load(string path) => Decode(File.ReadAllBytes(path));

    public static void Save(RgbaImage image, string path) => File.WriteAllBytes(path, Encode(image));

    /// <summary>Width and height from the IHDR chunk, or null if the file is not a PNG.</summary>
    public static (int Width, int Height)? ReadSize(string path)
    {
        Span<byte> header = stackalloc byte[24];
        using (var stream = File.OpenRead(path))
        {
            if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length)
            {
                return null;
            }
        }
        if (!header[..8].SequenceEqual(Signature) || !header[12..16].SequenceEqual("IHDR"u8))
        {
            return null;
        }
        return (BinaryPrimitives.ReadInt32BigEndian(header[16..]),
                BinaryPrimitives.ReadInt32BigEndian(header[20..]));
    }

    public static RgbaImage Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || !data[..8].SequenceEqual(Signature))
        {
            throw new InvalidDataException("Not a PNG file.");
        }

        int width = 0, height = 0, bitDepth = 0, colorType = -1;
        byte[]? palette = null;
        byte[]? transparency = null;
        using var idat = new MemoryStream();

        var position = 8;
        while (position + 8 <= data.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(data[position..]);
            var type = Encoding.ASCII.GetString(data.Slice(position + 4, 4));
            if (length < 0 || position + 12 + length > data.Length)
            {
                throw new InvalidDataException("Truncated PNG chunk.");
            }
            var body = data.Slice(position + 8, length);
            switch (type)
            {
                case "IHDR":
                    width = BinaryPrimitives.ReadInt32BigEndian(body);
                    height = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                    bitDepth = body[8];
                    colorType = body[9];
                    if (body[10] != 0 || body[11] != 0)
                    {
                        throw new InvalidDataException("Unsupported PNG compression or filter method.");
                    }
                    if (body[12] != 0)
                    {
                        throw new NotSupportedException("Interlaced PNG files are not supported; save without interlacing.");
                    }
                    break;
                case "PLTE":
                    palette = body.ToArray();
                    break;
                case "tRNS":
                    transparency = body.ToArray();
                    break;
                case "IDAT":
                    idat.Write(body);
                    break;
                case "IEND":
                    position = data.Length;
                    continue;
            }
            position += 12 + length;
        }

        if (width <= 0 || height <= 0)
        {
            throw new InvalidDataException("PNG has no valid IHDR chunk.");
        }

        var channels = colorType switch
        {
            0 => 1,
            2 => 3,
            3 => 1,
            4 => 2,
            6 => 4,
            _ => throw new NotSupportedException($"PNG color type {colorType} is not supported."),
        };
        var supported = colorType == 3 ? bitDepth is 1 or 2 or 4 or 8 : bitDepth == 8;
        if (!supported)
        {
            throw new NotSupportedException($"PNG bit depth {bitDepth} with color type {colorType} is not supported.");
        }
        if (colorType == 3 && palette is null)
        {
            throw new InvalidDataException("Indexed PNG without palette.");
        }

        var bitsPerPixel = channels * bitDepth;
        var stride = (width * bitsPerPixel + 7) / 8;
        var bytesPerPixel = Math.Max(1, bitsPerPixel / 8);

        idat.Position = 0;
        using var zlib = new ZLibStream(idat, CompressionMode.Decompress);
        var raw = new byte[(stride + 1) * height];
        zlib.ReadExactly(raw);

        var image = new RgbaImage(width, height);
        var previous = new byte[stride];
        var current = new byte[stride];
        for (var y = 0; y < height; y++)
        {
            var rowStart = y * (stride + 1);
            var filter = raw[rowStart];
            Array.Copy(raw, rowStart + 1, current, 0, stride);
            Unfilter(filter, current, previous, bytesPerPixel);
            for (var x = 0; x < width; x++)
            {
                image[x, y] = ReadPixel(current, x, colorType, bitDepth, palette, transparency);
            }
            (previous, current) = (current, previous);
        }
        return image;
    }

    public static byte[] Encode(RgbaImage image)
    {
        using var output = new MemoryStream();
        output.Write(Signature);

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, image.Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), image.Height);
        header[8] = 8;  // bit depth
        header[9] = 6;  // RGBA
        WriteChunk(output, "IHDR", header);

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            var row = new byte[1 + image.Width * 4];
            for (var y = 0; y < image.Height; y++)
            {
                row[0] = 0; // filter: none
                for (var x = 0; x < image.Width; x++)
                {
                    var p = image[x, y];
                    row[1 + x * 4] = (byte)(p >> 16);
                    row[2 + x * 4] = (byte)(p >> 8);
                    row[3 + x * 4] = (byte)p;
                    row[4 + x * 4] = (byte)(p >> 24);
                }
                zlib.Write(row);
            }
        }
        WriteChunk(output, "IDAT", compressed.ToArray());
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void Unfilter(byte filter, byte[] row, byte[] previous, int bpp)
    {
        switch (filter)
        {
            case 0:
                return;
            case 1: // Sub
                for (var i = bpp; i < row.Length; i++) row[i] += row[i - bpp];
                return;
            case 2: // Up
                for (var i = 0; i < row.Length; i++) row[i] += previous[i];
                return;
            case 3: // Average
                for (var i = 0; i < row.Length; i++)
                {
                    var left = i >= bpp ? row[i - bpp] : 0;
                    row[i] += (byte)((left + previous[i]) / 2);
                }
                return;
            case 4: // Paeth
                for (var i = 0; i < row.Length; i++)
                {
                    int a = i >= bpp ? row[i - bpp] : 0, b = previous[i], c = i >= bpp ? previous[i - bpp] : 0;
                    int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                    row[i] += (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
                }
                return;
            default:
                throw new InvalidDataException($"Unknown PNG filter type {filter}.");
        }
    }

    private static uint ReadPixel(byte[] row, int x, int colorType, int bitDepth, byte[]? palette, byte[]? trns)
    {
        switch (colorType)
        {
            case 0:
            {
                var g = row[x];
                var a = trns is { Length: >= 2 } && trns[1] == g ? (byte)0 : (byte)255;
                return RgbaImage.Argb(a, g, g, g);
            }
            case 2:
            {
                byte r = row[x * 3], g = row[x * 3 + 1], b = row[x * 3 + 2];
                var a = trns is { Length: >= 6 } && trns[1] == r && trns[3] == g && trns[5] == b ? (byte)0 : (byte)255;
                return RgbaImage.Argb(a, r, g, b);
            }
            case 3:
            {
                var perByte = 8 / bitDepth;
                var shift = 8 - bitDepth * (x % perByte + 1);
                var index = (row[x / perByte] >> shift) & ((1 << bitDepth) - 1);
                if (index * 3 + 2 >= palette!.Length)
                {
                    throw new InvalidDataException("PNG palette index out of range.");
                }
                var a = trns is not null && index < trns.Length ? trns[index] : (byte)255;
                return RgbaImage.Argb(a, palette[index * 3], palette[index * 3 + 1], palette[index * 3 + 2]);
            }
            case 4:
            {
                byte g = row[x * 2], a = row[x * 2 + 1];
                return RgbaImage.Argb(a, g, g, g);
            }
            default:
                return RgbaImage.Argb(row[x * 4 + 3], row[x * 4], row[x * 4 + 1], row[x * 4 + 2]);
        }
    }

    private static void WriteChunk(Stream output, string type, ReadOnlySpan<byte> body)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, body.Length);
        output.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(body);
        var crc = Crc32.Compute(typeBytes, body);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static class Crc32
    {
        private static readonly uint[] Table = BuildTable();

        public static uint Compute(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var b in first) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            foreach (var b in second) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }

        private static uint[] BuildTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                var c = n;
                for (var k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                }
                table[n] = c;
            }
            return table;
        }
    }
}
