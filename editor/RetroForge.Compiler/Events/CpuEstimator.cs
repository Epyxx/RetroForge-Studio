// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using RetroForge.Compiler.Text;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Events;

/// <summary>
/// Estimated logic time of a map per frame, in master clocks. The parts
/// add up to the worst frame while the player walks and to the worst frame with an open
/// message; <see cref="WorstClocks"/> is the larger one.
/// </summary>
public sealed record CpuEstimate(
    int BaseClocks,
    int WalkClocks,
    int CharacterClocks,
    int SortClocks,
    int ParallelClocks,
    int RefreshClocks,
    int MessageClocks,
    int Characters,
    int MovingCharacters,
    int ParallelEvents,
    bool Messages,
    int EffectClocks = 0,
    int HudClocks = 0)
{
    /// <summary>Player standing, all characters stepping, all parallel events busy.</summary>
    public int StandingClocks => BaseClocks + CharacterClocks + SortClocks + ParallelClocks + RefreshClocks + EffectClocks + HudClocks;

    /// <summary>Player walking (map streaming), all characters stepping, all parallel events busy.</summary>
    public int WalkingClocks => BaseClocks + WalkClocks + CharacterClocks + SortClocks + ParallelClocks + RefreshClocks + EffectClocks + HudClocks;

    /// <summary>A message opening or typing fast (the player stands still meanwhile; the HUD is hidden).</summary>
    public int MessageFrameClocks => BaseClocks + CharacterClocks + SortClocks + ParallelClocks + RefreshClocks + MessageClocks + EffectClocks;

    public int WorstClocks => Math.Max(WalkingClocks, MessageFrameClocks);

    public static double Percent(int clocks, bool pal = false) =>
        clocks * 100.0 / (pal ? VmCosts.FrameClocksPal : VmCosts.FrameClocksNtsc);

    /// <summary>One line for the editor and the build log.</summary>
    public string Summary => Messages
        ? string.Create(CultureInfo.InvariantCulture,
            $"CPU ≈ {Percent(WalkingClocks):0} % of a frame while walking, {Percent(MessageFrameClocks):0} % with a message (worst case)")
        : string.Create(CultureInfo.InvariantCulture, $"CPU ≈ {Percent(WorstClocks):0} % of a frame (worst case)");

    public IEnumerable<string> Details()
    {
        string P(int clocks) => string.Create(CultureInfo.InvariantCulture, $"{Percent(clocks),5:0.0} %");
        yield return $"engine base (player, camera)      {P(BaseClocks)}";
        yield return $"player walking (map streaming)    {P(WalkClocks)}";
        yield return string.Create(CultureInfo.InvariantCulture,
            $"{Characters} character(s), {MovingCharacters} moving     {P(CharacterClocks)}");
        yield return $"sprite sorting                    {P(SortClocks)}";
        yield return string.Create(CultureInfo.InvariantCulture,
            $"{ParallelEvents} parallel event(s)              {P(ParallelClocks)}");
        yield return $"page refresh                      {P(RefreshClocks)}";
        yield return $"screen effects, weather           {P(EffectClocks)}";
        yield return $"HUD (a line that changed)         {P(HudClocks)}";
        yield return $"message (opening or typing fast)  {P(MessageClocks)}";
    }
}

/// <summary>
/// Estimates the logic time per frame of a map from its compiled events.
/// The constants were measured with the engine's H/V-counter measurement in Mesen 2
/// (CpuBudgetTests); instruction costs come from <see cref="VmCosts"/>. Every part is a
/// worst case, so a real frame is at most as slow as the estimate.
/// </summary>
public static class CpuEstimator
{
    // Frame parts (master clocks), measured in Mesen 2.1.1 (CpuBudgetTests.Estimates_match_mesen_within_5_percent).
    public const int BaseClocks = 1434 * VmCosts.ClocksPerUnit;      // the empty map (with the battle request and Effects_Frame)
    public const int WalkClocks = 2215 * VmCosts.ClocksPerUnit;
    public const int FixedCharacterClocks = 391 * VmCosts.ClocksPerUnit;   // (with the screen shake)
    public const int MovingCharacterClocks = 732 * VmCosts.ClocksPerUnit;
    public const int SortSwapClocks = 292;
    public const int ContextClocks = 2290;           // per active parallel context and frame
    public const int RefreshEventClocks = 1617;      // per event when a script changed switches or variables
    public const int TypingClocks = 112560;
    /// <summary>A message's face: its sprites each frame, the window cells under it on the frame it comes up.</summary>
    public const int FaceFrameClocks = 14800;
    /// <summary>A frame of a changing tint or flash: the amounts, the tables and one half of the palettes (128 colors).</summary>
    public const int EffectFrameClocks = 6400 * VmCosts.ClocksPerUnit;

    /// <summary>One weather particle per frame: move, sway, write its OAM entry (falling leaves, the slowest).</summary>
    public const int WeatherParticleClocks = 102 * VmCosts.ClocksPerUnit;

    /// <summary>A frame of a running screen transition: the next line buffer (the slowest: an iris on a player at the top or bottom edge).</summary>
    public const int TransitionFrameClocks = 10470 * VmCosts.ClocksPerUnit;

    /// <summary>The HUD: a frame that writes its slowest line again (the leader's HP, "value/max").</summary>
    public const int HudLineClocks = 1220 * VmCosts.ClocksPerUnit;

    /// <summary>Compiles the events of a map and estimates it; null (with errors) if that fails.</summary>
    public static CpuEstimate? ForMap(ProjectFolder folder, string mapKey, ICollection<string> errors, CompiledFont? font = null)
    {
        if (!folder.Maps.TryGetValue(mapKey, out var map))
        {
            return null;
        }
        try
        {
            font ??= CompiledFont.Convert(Png.Load(folder.Resolve(folder.Project.Text.Font)), errors);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            errors.Add($"font {folder.Project.Text.Font}: {ex.Message}");
            return null;
        }
        if (font is null)
        {
            return null;
        }
        var indices = folder.Maps.Keys.Select((key, index) => (key, index)).ToDictionary(p => p.key, p => p.index, StringComparer.Ordinal);
        var compiled = EventCompiler.Compile(folder, mapKey, map, indices, font, 0, errors);
        return compiled is null ? null : Estimate(compiled.Blob, map.Weather is { IsNone: false } w ? w.Strength : 0, folder.Project.Hud.HasLines);
    }

    /// <param name="hud">The project's HUD has lines (gold, HP or MP).</param>
    public static CpuEstimate Estimate(byte[] blob, int mapWeatherStrength = 0, bool hud = false)
    {
        var weather = mapWeatherStrength;
        var count = Read16(blob, 0);
        var moved = MoveTargets(blob, count);
        var characters = new List<(int Y, int Class, bool Moving)>();
        var parallel = new List<int>();
        var interpreter = 0;
        var changesState = false;
        var messages = false;
        var faces = false;
        var colors = false;
        var transitions = false;
        for (var e = 0; e < count; e++)
        {
            var record = EventLayout.HeaderSize + e * EventLayout.EventSize;
            var y = blob[record + EventLayout.EventY];
            var pages = blob[record + EventLayout.EventPageCount];
            var first = Read16(blob, record + EventLayout.EventFirstPage);
            var visible = false;
            var moving = moved.Contains(e);
            var priority = 1;
            var parallelTurn = -1;
            for (var p = 0; p < pages; p++)
            {
                var page = first + p * EventLayout.PageSize;
                if (blob[page + EventLayout.PageCharset] != 0)
                {
                    visible = true;
                    priority = blob[page + EventLayout.PagePriority];
                    moving |= blob[page + EventLayout.PageMovement] != (byte)EventMovement.Fixed;
                }
                var script = Read16(blob, page + EventLayout.PageScript);
                var turn = Turn(blob, script);
                changesState |= ChangesState(blob, script);
                messages |= Reachable(blob, script).Any(pc => blob[pc] is Op.Text or Op.Choices);
                faces |= Reachable(blob, script).Any(pc => blob[pc] == Op.Text && (blob[pc + 1] & Op.TextFace) != 0);
                colors |= Reachable(blob, script).Any(pc => blob[pc] is Op.Tint or Op.Flash);
                transitions |= Reachable(blob, script).Any(pc => blob[pc] is Op.Transition);
                weather = Reachable(blob, script).Where(pc => blob[pc] == Op.Weather).Select(pc => (int)blob[pc + 2]).Append(weather).Max();
                if (blob[page + EventLayout.PageTrigger] == (byte)EventTrigger.Parallel)
                {
                    parallelTurn = Math.Max(parallelTurn, turn);
                }
                else
                {
                    interpreter = Math.Max(interpreter, turn);
                }
            }
            if (visible)
            {
                characters.Add((y, priority, moving));
            }
            if (parallelTurn >= 0)
            {
                parallel.Add(parallelTurn);
            }
        }

        var movingCount = characters.Count(c => c.Moving);
        return new CpuEstimate(
            BaseClocks,
            WalkClocks,
            (characters.Count - movingCount) * FixedCharacterClocks + movingCount * MovingCharacterClocks,
            SortSwaps(characters) * SortSwapClocks,
            parallel.Sum(turn => ContextClocks + turn),
            changesState ? count * RefreshEventClocks : 0,
            (messages ? Math.Max(TypingClocks, interpreter) : interpreter) + (faces ? FaceFrameClocks : 0),
            characters.Count,
            movingCount,
            parallel.Count,
            messages,
            (colors ? EffectFrameClocks : 0) + (transitions ? TransitionFrameClocks : 0) +
            Effects.Weather.Count(Math.Clamp(weather, 0, 3)) * WeatherParticleClocks,
            hud ? HudLineClocks : 0);
    }

    /// <summary>
    /// Worst time of one turn of the script at <paramref name="start"/>: from the start or
    /// from any point where it continues after waiting, the instructions until one waits or
    /// the budget is used up, as the engine charges them.
    /// </summary>
    public static int Turn(byte[] blob, int start)
    {
        var memo = new Dictionary<(int Pc, int Used), int>();
        return ResumePoints(blob, start).Max(pc => Worst(blob, pc, 0, memo));
    }

    /// <summary>The script start, the instructions after waiting ones and the targets of choices.</summary>
    /// <summary>Offset of the targets in a choices instruction (opcode, count, cancel, position).</summary>
    private const int ChoiceTargets = 4;

    private static List<int> ResumePoints(byte[] blob, int start)
    {
        var points = new List<int> { start };
        foreach (var pc in Reachable(blob, start))
        {
            var next = pc;
            EventDisassembler.Instruction(blob, ref next, out _);
            if (blob[pc] == Op.Choices)
            {
                points.AddRange(Enumerable.Range(0, blob[pc + 1]).Select(i => Read16(blob, pc + ChoiceTargets + i * 2)));
            }
            else if (blob[pc] != Op.End && Yields(blob, pc) && next < blob.Length)
            {
                points.Add(next);
            }
        }
        return points;
    }

    private static int Worst(byte[] blob, int pc, int used, Dictionary<(int, int), int> memo)
    {
        if (memo.TryGetValue((pc, used), out var known))
        {
            return known;
        }
        var op = blob[pc];
        var cost = VmCosts.Clocks(blob, pc);
        var next = pc;
        EventDisassembler.Instruction(blob, ref next, out _);
        var result = cost;
        if (!Yields(blob, pc))
        {
            used += VmCosts.ChargedUnits(blob, pc);
            if (used <= VmCosts.BudgetUnits)
            {
                var successors = op switch
                {
                    Op.Jump => [Read16(blob, pc + 1)],
                    Op.JumpIfNot => [next, Read16(blob, next - 2)],
                    _ => new[] { next },
                };
                result += successors.Max(s => Worst(blob, s, used, memo));
            }
        }
        memo[(pc, used)] = result;
        return result;
    }

    /// <summary>Instructions that end the context's turn (they wait or end the script).</summary>
    private static bool Yields(byte[] blob, int pc) => blob[pc] switch
    {
        Op.End or Op.Text or Op.Choices or Op.Wait or Op.Teleport or Op.WaitMoves or Op.Erase or Op.Fade or Op.Transition => true,
        Op.Move => (blob[pc + 2] & Op.MoveWait) != 0,
        _ => false,
    };

    /// <summary>True if the script sets switches, variables or self switches (pages are re-evaluated).</summary>
    private static bool ChangesState(byte[] blob, int start) =>
        Reachable(blob, start).Any(pc => blob[pc] is Op.Switch or Op.Variable or Op.SelfSwitch);

    /// <summary>Offsets of all instructions reachable from <paramref name="start"/>.</summary>
    private static HashSet<int> Reachable(byte[] blob, int start)
    {
        var seen = new HashSet<int>();
        var queue = new Queue<int>([start]);
        while (queue.Count > 0)
        {
            var pc = queue.Dequeue();
            if (pc >= blob.Length || !seen.Add(pc))
            {
                continue;
            }
            var op = blob[pc];
            if (op == Op.End)
            {
                continue;
            }
            var next = pc;
            EventDisassembler.Instruction(blob, ref next, out _);
            switch (op)
            {
                case Op.Jump:
                    queue.Enqueue(Read16(blob, pc + 1));
                    continue;
                case Op.JumpIfNot:
                    queue.Enqueue(Read16(blob, next - 2));
                    break;
                case Op.Choices:
                    for (var i = 0; i < blob[pc + 1]; i++)
                    {
                        queue.Enqueue(Read16(blob, pc + ChoiceTargets + i * 2));
                    }
                    continue;
            }
            queue.Enqueue(next);
        }
        return seen;
    }

    /// <summary>
    /// Insertion-sort swaps of the draw list (player first, then events in index order; key:
    /// class, then lower on screen first), with the player higher on screen than every
    /// "same" event as the worst case.
    /// </summary>
    private static int SortSwaps(List<(int Y, int Class, bool Moving)> characters)
    {
        var keys = new List<int> { 1 * 512 + 511 };      // the player: class "same", top of the screen
        keys.AddRange(characters.Select(c => c.Class switch
        {
            2 => 0,                                      // above: class 0
            1 => 1,                                      // same
            _ => 2,                                      // below
        } * 512 + (511 - (c.Y * 16 + 16) % 512)));
        var swaps = 0;
        for (var i = 1; i < keys.Count; i++)
        {
            for (var j = 0; j < i; j++)
            {
                if (keys[j] > keys[i])
                {
                    swaps++;
                }
            }
        }
        return swaps;
    }

    /// <summary>Indices of events that move routes of any script move (they walk at times).</summary>
    private static HashSet<int> MoveTargets(byte[] blob, int count)
    {
        var targets = new HashSet<int>();
        for (var e = 0; e < count; e++)
        {
            var record = EventLayout.HeaderSize + e * EventLayout.EventSize;
            var first = Read16(blob, record + EventLayout.EventFirstPage);
            for (var p = 0; p < blob[record + EventLayout.EventPageCount]; p++)
            {
                var pc = Read16(blob, first + p * EventLayout.PageSize + EventLayout.PageScript);
                while (pc < blob.Length && blob[pc] != Op.End)
                {
                    if (blob[pc] == Op.Move && blob[pc + 1] != Op.TargetPlayer)
                    {
                        targets.Add(blob[pc + 1] == Op.TargetThis ? e : blob[pc + 1]);
                    }
                    EventDisassembler.Instruction(blob, ref pc, out _);
                }
            }
        }
        return targets;
    }

    private static int Read16(byte[] blob, int offset) => blob[offset] | blob[offset + 1] << 8;
}
