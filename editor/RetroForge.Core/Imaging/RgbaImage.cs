// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Core.Imaging;

/// <summary>Simple 32-bit image, pixels as 0xAARRGGBB, row-major.</summary>
public sealed class RgbaImage
{
    public RgbaImage(int width, int height)
        : this(width, height, new uint[checked(width * height)])
    {
    }

    public RgbaImage(int width, int height, uint[] pixels)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Image size must be positive.");
        }
        if (pixels.Length != width * height)
        {
            throw new ArgumentException("Pixel buffer does not match the image size.", nameof(pixels));
        }
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public int Width { get; }
    public int Height { get; }
    public uint[] Pixels { get; }

    public uint this[int x, int y]
    {
        get => Pixels[y * Width + x];
        set => Pixels[y * Width + x] = value;
    }

    public static byte Alpha(uint argb) => (byte)(argb >> 24);

    public static uint Argb(byte a, byte r, byte g, byte b) =>
        (uint)a << 24 | (uint)r << 16 | (uint)g << 8 | b;

    /// <summary>Copies a rectangle into a new image.</summary>
    public RgbaImage Crop(int x, int y, int width, int height)
    {
        var result = new RgbaImage(width, height);
        for (var row = 0; row < height; row++)
        {
            Array.Copy(Pixels, (y + row) * Width + x, result.Pixels, row * width, width);
        }
        return result;
    }
}
