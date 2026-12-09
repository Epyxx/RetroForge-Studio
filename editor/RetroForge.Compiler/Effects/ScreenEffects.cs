// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Compiler.Effects;

/// <summary>
/// The map screen's effects as the engine runs them (logic/effects.s), frame by frame: the tint
/// (red, green and blue added to every map color, −31..31), a flash (a color added on top that
/// fades out), the sideways shake and the mosaic size. Transitions step once a frame, after the
/// events of that frame: value = start + (target − start) × t / frames, truncated toward zero.
/// </summary>
public sealed class ScreenEffects
{
    private readonly int[] _from = new int[3], _to = new int[3], _flash = new int[3];
    private int _t, _n, _flashLeft, _flashFrames;
    private int _shakeStrength, _shakeSpeed, _shakeDirection = 1, _shakeLeft;
    private int _mosaicFrom, _mosaicTo, _mosaicT, _mosaicN;

    /// <summary>The tint now (red, green, blue).</summary>
    public int[] Tint { get; } = new int[3];

    /// <summary>Pixels the picture is moved to the right (negative: to the left).</summary>
    public int Shake { get; private set; }

    /// <summary>Mosaic size 0-15 (blocks of size + 1 pixels).</summary>
    public int Mosaic { get; private set; }

    /// <summary>MOSAIC: the size in bits 4-7, BG1 and BG2 on (0 when sharp).</summary>
    public int MosaicRegister => Mosaic == 0 ? 0 : Mosaic << 4 | 3;

    /// <summary>A map is entered: its tint at once; flash, shake and mosaic end.</summary>
    public void EnterMap(ScreenTint? tint)
    {
        int[] values = [tint?.Red ?? 0, tint?.Green ?? 0, tint?.Blue ?? 0];
        for (var c = 0; c < 3; c++)
        {
            Tint[c] = _from[c] = _to[c] = values[c];
        }
        (_t, _n, _flashLeft, _flashFrames) = (0, 0, 0, 0);
        (Shake, _shakeLeft, _shakeDirection) = (0, 0, 1);
        (Mosaic, _mosaicT, _mosaicN) = (0, 0, 0);
    }

    public void SetTint(int red, int green, int blue, int frames)
    {
        int[] to = [red, green, blue];
        for (var c = 0; c < 3; c++)
        {
            (_from[c], _to[c]) = (Tint[c], to[c]);
            if (frames == 0)
            {
                Tint[c] = to[c];
            }
        }
        (_t, _n) = (0, frames);
    }

    public void Flash(int red, int green, int blue, int frames)
    {
        (_flash[0], _flash[1], _flash[2]) = (red, green, blue);
        (_flashLeft, _flashFrames) = (frames, frames);
    }

    public void StartShake(int strength, int speed, int frames)
    {
        (_shakeStrength, _shakeSpeed, _shakeLeft, _shakeDirection) = (strength, speed, frames, 1);
    }

    public void SetMosaic(int size, int frames)
    {
        (_mosaicFrom, _mosaicTo, _mosaicT, _mosaicN) = (Mosaic, size, 0, frames);
        if (frames == 0)
        {
            Mosaic = size;
        }
    }

    /// <summary>One frame: every transition takes a step.</summary>
    public void Frame()
    {
        if (_t < _n)
        {
            _t++;
            for (var c = 0; c < 3; c++)
            {
                Tint[c] = _from[c] + Step(_to[c] - _from[c], _t, _n);
            }
        }
        if (_flashLeft > 0)
        {
            _flashLeft--;
        }
        if (_shakeLeft > 0)
        {
            _shakeLeft--;
            Shake += _shakeDirection * _shakeSpeed;
            var limit = 2 * _shakeStrength;
            if (Shake >= limit)
            {
                (Shake, _shakeDirection) = (limit, -1);
            }
            else if (Shake <= -limit)
            {
                (Shake, _shakeDirection) = (-limit, 1);
            }
            if (_shakeLeft == 0)
            {
                Shake = 0;
            }
        }
        if (_mosaicT < _mosaicN)
        {
            _mosaicT++;
            Mosaic = _mosaicFrom + Step(_mosaicTo - _mosaicFrom, _mosaicT, _mosaicN);
        }
    }

    /// <summary>d × t / n, truncated toward zero.</summary>
    public static int Step(int d, int t, int n) => d >= 0 ? d * t / n : -(-d * t / n);

    /// <summary>What channel c (0 red, 1 green, 2 blue) gets now: the tint plus the flash × frames left / frames.</summary>
    public int Amount(int c) => Tint[c] + (_flashFrames == 0 ? 0 : _flash[c] * _flashLeft / _flashFrames);

    /// <summary>True while the colors differ from the palettes' own.</summary>
    public bool Colored => Amount(0) != 0 || Amount(1) != 0 || Amount(2) != 0;

    /// <summary>A BGR555 color with the amounts added to its channels (each clamped to 0-31).</summary>
    public static ushort Apply(ushort color, int red, int green, int blue)
    {
        static int Channel(int value, int amount) => Math.Clamp(value + amount, 0, 31);
        return (ushort)(Channel(color & 31, red) | Channel(color >> 5 & 31, green) << 5 | Channel(color >> 10 & 31, blue) << 10);
    }

    public ushort Apply(ushort color) => Apply(color, Amount(0), Amount(1), Amount(2));
}
