// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Imaging;

namespace RetroForge.Compiler.Graphics;

/// <summary>SNES color: 15-bit BGR (bit 0-4 red, 5-9 green, 10-14 blue).</summary>
public static class SnesColor
{
    /// <summary>Pixels with less alpha than this are transparent (palette index 0).</summary>
    public const byte TransparencyThreshold = 128;

    public static bool IsTransparent(uint argb) => RgbaImage.Alpha(argb) < TransparencyThreshold;

    /// <summary>Nearest 5-bit value per channel.</summary>
    public static ushort FromArgb(uint argb)
    {
        static int To5(int v) => (v * 31 + 127) / 255;
        var r = To5((int)(argb >> 16) & 0xFF);
        var g = To5((int)(argb >> 8) & 0xFF);
        var b = To5((int)argb & 0xFF);
        return (ushort)(r | g << 5 | b << 10);
    }

    /// <summary>Expands to 8 bits per channel the way most emulators display it.</summary>
    public static uint ToArgb(ushort bgr)
    {
        static byte To8(int v) => (byte)(v << 3 | v >> 2);
        return RgbaImage.Argb(255, To8(bgr & 31), To8(bgr >> 5 & 31), To8(bgr >> 10 & 31));
    }
}
