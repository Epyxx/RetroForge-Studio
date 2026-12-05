// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Battle;

/// <summary>
/// Random decisions of a battle. A number is drawn only when the outcome is open: a range of one
/// value and chances of 0 % or 100 % draw nothing (the engine skips the call too).
/// </summary>
public interface IBattleRandom
{
    /// <summary>A number from 0 to <paramref name="count"/> − 1.</summary>
    int Below(int count);

    /// <summary>True with <paramref name="percent"/> % chance.</summary>
    bool Chance(int percent);
}

/// <summary>
/// The engine's random numbers (logic/events.s, Random): a 16-bit xorshift with the shifts 7, 9
/// and 8, seeded with $ACE1 at reset. <see cref="Below"/> is the number modulo the count (an
/// unsigned 16-bit division), <see cref="Chance"/> compares the number modulo 100.
/// </summary>
public sealed class EngineRandom(ushort state = EngineRandom.Seed) : IBattleRandom
{
    public const ushort Seed = 0xACE1;

    public ushort State { get; set; } = state;

    /// <summary>Numbers drawn so far.</summary>
    public int Draws { get; private set; }

    public ushort Next()
    {
        var x = State;
        x ^= (ushort)(x << 7);
        x ^= (ushort)(x >> 9);
        x ^= (ushort)(x << 8);
        State = x;
        Draws++;
        return x;
    }

    public int Below(int count) => count <= 1 ? 0 : Next() % count;

    public bool Chance(int percent) => percent >= 100 || (percent > 0 && Next() % 100 < percent);
}
