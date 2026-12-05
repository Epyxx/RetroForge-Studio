// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Graphics;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Assets;

/// <summary>
/// The title screen from the build: the picture as BG1 tiles (palettes 1-7; palette 0 belongs to
/// the menu canvas on BG3) and the song number.
/// </summary>
public sealed record CompiledTitle(BgGraphics? Picture, int Song, bool Skip = false)
{
    public const int Width = 256, Height = 224;
    /// <summary>Tiles of VRAM $0000-$1FFF (the map's tile area, free at the title).</summary>
    public const int MaxTiles = 512;
    public const int FirstPalette = 1, MaxPalettes = 7;

    /// <summary>The BG1 tilemap (32 × 32 words; rows below the picture are 0).</summary>
    public byte[] MapBytes()
    {
        var map = new byte[32 * 32 * 2];
        if (Picture is null)
        {
            return map;
        }
        for (var i = 0; i < Picture.Cells.Length; i++)
        {
            var word = Picture.Cells[i].Encode();
            map[i * 2] = (byte)word;
            map[i * 2 + 1] = (byte)(word >> 8);
        }
        return map;
    }

    /// <summary>CGRAM 16-127: the picture's palettes (missing ones black).</summary>
    public byte[] PaletteBytes()
    {
        var bytes = new byte[MaxPalettes * 32];
        for (var p = 0; p < (Picture?.Palettes.Count ?? 0); p++)
        {
            for (var c = 0; c < 16; c++)
            {
                var color = Picture!.Palettes[p][c];
                bytes[p * 32 + c * 2] = (byte)color;
                bytes[p * 32 + c * 2 + 1] = (byte)(color >> 8);
            }
        }
        return bytes;
    }
}

public static class TitleCompiler
{
    public static CompiledTitle Compile(ProjectFolder folder, ICollection<string> errors)
    {
        var settings = folder.Project.TitleScreen;
        var song = AssetCompiler.NoSound;
        if (settings.Music is { Length: > 0 } music)
        {
            song = AssetCompiler.SongNumber(folder, music);
            if (song < 0)
            {
                errors.Add($"Title screen: the song '{music}' does not exist.");
                song = AssetCompiler.NoSound;
            }
        }
        if (settings.Skip)
        {
            return new CompiledTitle(null, song, Skip: true);
        }
        if (settings.Picture is not { Length: > 0 } path)
        {
            return new CompiledTitle(null, song);
        }
        var file = folder.Resolve(path);
        if (!File.Exists(file))
        {
            errors.Add($"Title screen: the picture {path} was not found.");
            return new CompiledTitle(null, song);
        }
        RgbaImage image;
        try
        {
            image = Png.Load(file);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            errors.Add($"Title screen: the picture {path} cannot be read: {ex.Message}");
            return new CompiledTitle(null, song);
        }
        if (image.Width != CompiledTitle.Width || image.Height != CompiledTitle.Height)
        {
            errors.Add($"Title screen: the picture is {image.Width}×{image.Height} pixels; it must be {CompiledTitle.Width}×{CompiledTitle.Height}.");
            return new CompiledTitle(null, song);
        }
        var problems = new List<string>();
        var picture = BgTileConverter.Convert(image, CompiledTitle.FirstPalette, CompiledTitle.MaxPalettes, CompiledTitle.MaxTiles, problems);
        foreach (var problem in problems)
        {
            errors.Add($"Title screen picture: {problem}");
        }
        return new CompiledTitle(picture, song);
    }
}
