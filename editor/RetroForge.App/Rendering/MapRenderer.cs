// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using RetroForge.Compiler.Graphics;
using RetroForge.Core.Editing;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.App.Rendering;

/// <summary>Pixel helpers: show images the way the SNES will (15-bit color, 1-bit transparency).</summary>
public static class PixelImages
{
    /// <summary>BGRA pixels (premultiplied; transparent = 0) with colors reduced to 15 bit.</summary>
    public static int[] ToSnesPixels(RgbaImage image)
    {
        var result = new int[image.Pixels.Length];
        for (var i = 0; i < result.Length; i++)
        {
            var argb = image.Pixels[i];
            result[i] = SnesColor.IsTransparent(argb)
                ? 0
                : unchecked((int)(SnesColor.ToArgb(SnesColor.FromArgb(argb)) | 0xFF000000u));
        }
        return result;
    }

    public static WriteableBitmap ToBitmap(int[] pixels, int width, int height)
    {
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var frame = bitmap.Lock();
        for (var y = 0; y < height; y++)
        {
            Marshal.Copy(pixels, y * width, frame.Address + y * frame.RowBytes, width);
        }
        return bitmap;
    }

    public static WriteableBitmap ToBitmap(RgbaImage image) =>
        ToBitmap(ToSnesPixels(image), image.Width, image.Height);
}

/// <summary>A tileset image prepared for the editor.</summary>
public sealed class TilesetView : IDisposable
{
    public TilesetView(RgbaImage image)
    {
        Columns = image.Width / Tileset.MetatileSize;
        Rows = image.Height / Tileset.MetatileSize;
        MetatileCount = Math.Min(Columns * Rows, Tileset.MaxMetatiles);
        Width = image.Width;
        Pixels = PixelImages.ToSnesPixels(image);
        Bitmap = PixelImages.ToBitmap(Pixels, image.Width, image.Height);
    }

    public int Columns { get; }
    public int Rows { get; }
    public int MetatileCount { get; }
    public int Width { get; }
    public int[] Pixels { get; }
    public WriteableBitmap Bitmap { get; }

    public void Dispose() => Bitmap.Dispose();
}

/// <summary>
/// Keeps one bitmap per map layer (16 px per cell) in sync with the map data.
/// Empty cells and unknown metatiles are transparent.
/// </summary>
public sealed class MapRenderer : IDisposable
{
    private const int Size = Tileset.MetatileSize;
    private static readonly int[] EmptyRow = new int[Size];
    private readonly TilesetView _tileset;

    public MapRenderer(GameMap map, TilesetView tileset)
    {
        Map = map;
        _tileset = tileset;
        Layers =
        [
            new WriteableBitmap(new PixelSize(map.Width * Size, map.Height * Size), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Premul),
            new WriteableBitmap(new PixelSize(map.Width * Size, map.Height * Size), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Premul),
        ];
        RenderAll();
    }

    public GameMap Map { get; }
    public WriteableBitmap[] Layers { get; }

    public void RenderAll()
    {
        for (var layer = 0; layer < 2; layer++)
        {
            using var frame = Layers[layer].Lock();
            for (var y = 0; y < Map.Height; y++)
            {
                for (var x = 0; x < Map.Width; x++)
                {
                    RenderCell(frame, Map.Get(layer, x, y), x, y);
                }
            }
        }
    }

    public void Render(IEnumerable<CellChange> changes)
    {
        foreach (var group in changes.GroupBy(c => c.Layer))
        {
            using var frame = Layers[group.Key].Lock();
            foreach (var change in group)
            {
                RenderCell(frame, Map.Get(change.Layer, change.X, change.Y), change.X, change.Y);
            }
        }
    }

    private void RenderCell(ILockedFramebuffer frame, byte value, int x, int y)
    {
        var index = value - 1;
        var known = index >= 0 && index < _tileset.MetatileCount;
        var source = known
            ? (index / _tileset.Columns * Size * _tileset.Width) + (index % _tileset.Columns * Size)
            : 0;
        for (var row = 0; row < Size; row++)
        {
            var target = frame.Address + ((y * Size + row) * frame.RowBytes) + (x * Size * 4);
            if (known)
            {
                Marshal.Copy(_tileset.Pixels, source + row * _tileset.Width, target, Size);
            }
            else
            {
                Marshal.Copy(EmptyRow, 0, target, Size);
            }
        }
    }

    public void Dispose()
    {
        foreach (var layer in Layers)
        {
            layer.Dispose();
        }
    }
}
