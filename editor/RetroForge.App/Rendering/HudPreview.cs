// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia.Media.Imaging;
using RetroForge.Compiler.Graphics;
using RetroForge.Compiler.Menus;
using RetroForge.Compiler.Text;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.App.Rendering;

/// <summary>
/// The HUD as the game shows it on a 256×224 screen (sample values: 1234 gold, HP 45/52,
/// MP 12/20), drawn with the same layout the build sends to the engine.
/// </summary>
public static class HudPreview
{
    public const int Width = 256;
    public const int Height = 224;

    private const uint Backdrop = 0xFF2F4A35;           // a dark meadow green behind the window

    /// <summary>The picture, or null with the problems in <paramref name="errors"/> (or without lines).</summary>
    public static WriteableBitmap? Render(ProjectFolder folder, ICollection<string> errors)
    {
        CompiledFont? font;
        WindowSkin? skin;
        try
        {
            font = CompiledFont.Convert(Png.Load(folder.Resolve(folder.Project.Text.Font)), errors);
            skin = WindowSkin.Convert(Png.Load(folder.Resolve(folder.Project.Text.Window)), errors);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            errors.Add(ex.Message);
            return null;
        }
        if (font is null || skin is null || MenuCompiler.Compile(folder, font, skin, errors) is not { } menu ||
            HudLayout.Build(folder.Project.Hud, menu, errors) is not { } hud)
        {
            return null;
        }
        var rows = (ushort[])hud.Rows.Clone();
        foreach (var (value, _) in hud.Lines)
        {
            var (amount, max) = value switch
            {
                HudValue.Gold => (1234, 0),
                HudValue.Hp => (45, 52),
                _ => (12, 20),
            };
            hud.Show(rows, value, amount, max);
        }
        var indices = HudLayout.Pixels(rows, number => hud.Tile(number, skin, menu));
        var colors = skin.Palette.Select(c => SnesColor.ToArgb(c) | 0xFF000000u).ToArray();
        var pixels = new int[Width * Height];
        Array.Fill(pixels, unchecked((int)Backdrop));
        var top = hud.Y * 8;
        for (var i = 0; i < indices.Length; i++)
        {
            var y = top + i / Width;
            if (indices[i] != 0 && y < Height)
            {
                pixels[y * Width + i % Width] = unchecked((int)colors[indices[i]]);
            }
        }
        return PixelImages.ToBitmap(pixels, Width, Height);
    }
}
