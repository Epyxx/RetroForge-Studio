// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia.Media.Imaging;
using RetroForge.Compiler.Graphics;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.App.Rendering;

/// <summary>
/// Standing frames (16×32, SNES colors) of charset images for the map canvas and the event
/// editor. Each image is loaded once; unusable images give null and one log line.
/// </summary>
public sealed class CharsetCache(ProjectFolder folder, Action<string> log) : IDisposable
{
    private readonly Dictionary<string, WriteableBitmap[]?> _frames = new(StringComparer.Ordinal);

    public WriteableBitmap? Standing(string? path, Facing facing)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }
        if (!_frames.TryGetValue(path, out var frames))
        {
            frames = Load(path);
            _frames[path] = frames;
        }
        return frames?[(int)facing];
    }

    /// <summary>Forgets an image, e.g. after a file with that name was imported again.</summary>
    public void Forget(string path)
    {
        if (_frames.Remove(path, out var frames) && frames is not null)
        {
            foreach (var frame in frames)
            {
                frame.Dispose();
            }
        }
    }

    public void Dispose()
    {
        foreach (var path in _frames.Keys.ToList())
        {
            Forget(path);
        }
    }

    private WriteableBitmap[]? Load(string path)
    {
        try
        {
            var image = Png.Load(folder.Resolve(path));
            if (image.Width != CharsetConverter.ImageWidth || image.Height != CharsetConverter.ImageHeight)
            {
                log($"warning: charset {path} is {image.Width}×{image.Height} pixels, not " +
                    $"{CharsetConverter.ImageWidth}×{CharsetConverter.ImageHeight}.");
                return null;
            }
            // standing frame (column 1) of each direction row
            return [.. Enumerable.Range(0, 4).Select(facing => PixelImages.ToBitmap(image.Crop(
                CharsetConverter.FrameWidth, facing * CharsetConverter.FrameHeight,
                CharsetConverter.FrameWidth, CharsetConverter.FrameHeight)))];
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            log($"warning: charset {path}: {ex.Message}");
            return null;
        }
    }
}
