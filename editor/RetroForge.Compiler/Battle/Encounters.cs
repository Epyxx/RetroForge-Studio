// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Battle;

/// <summary>
/// The engine's random encounters (logic/encounter.s, fight.s Battle_Run): the wait drawn when a
/// map is entered and after each encounter, and the troop an encounter brings.
/// </summary>
public static class Encounters
{
    /// <summary>r = a random number modulo this: the wait is 75-125 % of the map's steps.</summary>
    public const int Range = 51;

    /// <summary>steps − steps / 4 + steps × r / 100, at least 1.</summary>
    public static int Wait(int steps, EngineRandom random)
    {
        var r = random.Next() % Range;
        return Math.Max(1, steps - steps / 4 + steps * r / 100);
    }

    /// <summary>One of the map's troops, drawn when the battle starts.</summary>
    public static int Troop(IReadOnlyList<int> troops, IBattleRandom random) => troops[random.Below(troops.Count)];
}
