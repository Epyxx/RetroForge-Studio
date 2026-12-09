// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Compiler.Effects;

/// <summary>
/// Screen transitions as the engine draws them (logic/transition.s): window 1 per line (HDMA),
/// black outside it. Frame t of n of a hiding or showing shape gives each of the 224 lines its
/// left and right edge (inclusive); a hidden line has left 255 and right 0.
/// <list type="bullet">
/// <item>Iris: f = 256 (n − t) / n when hiding, 256 t / n when showing; radius r = rmax × f / 256
/// (rmax = max(dx, dy) + min(dx, dy) / 2 + 1 with dx = max(cx, 256 − cx), dy = max(cy, 224 − cy):
/// at least the distance to the farthest corner); per line dy = |y − cy|, hidden if dy ≥ r, else
/// half width w = ⌊√(r² − dy²)⌋, left = cx − w (at least 0), right = cx + w − 1 (at most 255).</item>
/// <item>Wipes: k = 256 t / n (sideways) or 224 t / n (up and down); the edge moves the way the
/// shape is named.</item>
/// <item>Blinds: stripes of 16 lines, the first 16 − 16 t / n (hiding) or 16 t / n (showing) lines of
/// each are visible.</item>
/// </list>
/// </summary>
public static class Transitions
{
    public const int Width = 256, Height = 224, Stripe = 16;

    /// <summary>The largest iris radius for a center: at least the distance to every corner.</summary>
    public static int MaxRadius(int cx, int cy)
    {
        var (dx, dy) = (Math.Max(cx, Width - cx), Math.Max(cy, Height - cy));
        return Math.Max(dx, dy) + Math.Min(dx, dy) / 2 + 1;
    }

    /// <summary>⌊√v⌋ for v ≥ 0.</summary>
    public static int Isqrt(int v)
    {
        var r = (int)Math.Sqrt(v);
        while (r * r > v)
        {
            r--;
        }
        while ((r + 1) * (r + 1) <= v)
        {
            r++;
        }
        return r;
    }

    /// <summary>Left and right edge of every line at frame t of n (t below n).</summary>
    public static (int Left, int Right)[] Lines(TransitionShape shape, bool show, int t, int n, int cx = 128, int cy = 112)
    {
        var lines = new (int, int)[Height];
        const int hiddenL = 255, hiddenR = 0;
        (int, int) Span(int left, int right) => left > right ? (hiddenL, hiddenR) : (left, right);
        var k = shape is TransitionShape.WipeUp or TransitionShape.WipeDown ? Height * t / n : Width * t / n;
        var r = MaxRadius(cx, cy) * (Width * (show ? t : n - t) / n) / 256;
        var visibleRows = show ? Stripe * t / n : Stripe - Stripe * t / n;
        for (var y = 0; y < Height; y++)
        {
            lines[y] = shape switch
            {
                TransitionShape.Iris => Iris(y, cx, cy, r),
                TransitionShape.WipeLeft => show ? Span(Width - k, Width - 1) : Span(0, Width - 1 - k),
                TransitionShape.WipeRight => show ? Span(0, k - 1) : Span(k, Width - 1),
                TransitionShape.WipeUp => (show ? y >= Height - k : y < Height - k) ? (0, 255) : (hiddenL, hiddenR),
                TransitionShape.WipeDown => (show ? y < k : y >= k) ? (0, 255) : (hiddenL, hiddenR),
                _ => y % Stripe < visibleRows ? (0, 255) : (hiddenL, hiddenR),
            };
        }
        return lines;

        static (int, int) Iris(int y, int cx, int cy, int r)
        {
            var dy = Math.Abs(y - cy);
            if (dy >= r)
            {
                return (255, 0);
            }
            var w = Isqrt(r * r - dy * dy);
            return (Math.Max(0, cx - w), Math.Min(255, cx + w - 1));
        }
    }

    /// <summary>
    /// The lines the engine builds for indirect HDMA: left and right of scanline 0 (before the
    /// picture, hidden), then of lines 0-223 (450 bytes).
    /// </summary>
    public static byte[] HdmaLines((int Left, int Right)[] lines)
    {
        var data = new List<byte> { 255, 0 };
        foreach (var (left, right) in lines)
        {
            data.Add((byte)left);
            data.Add((byte)right);
        }
        return [.. data];
    }
}
