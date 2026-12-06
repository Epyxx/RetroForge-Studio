// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Saves;

/// <summary>A block of WRAM a save keeps: an engine symbol (bank $7E), a byte offset and a length.</summary>
public sealed record SaveRange(string Symbol, int Offset, int Length);

/// <summary>
/// What a save holds, from the build: the position (core block), gold, party, flags, play time,
/// items and actors of the database, and only the switches, variables and self switches the
/// project uses. The layout hash changes with every change of the layout, so the engine never
/// loads a save made by another layout. The copy format is <see cref="SaveFormat"/>.
/// </summary>
public sealed partial class SaveLayout
{
    /// <summary>Gaps of at most this many bytes between used bytes are saved too (fewer ranges).</summary>
    public const int MergeGap = 4;

    public SaveLayout(IReadOnlyList<SaveRange> ranges, int files = SaveFormat.DefaultFiles)
    {
        Files = files;
        Ranges = ranges;
        DataSize = SaveFormat.CoreSize + ranges.Sum(r => r.Length);
        Hash = ComputeHash(ranges);
    }

    public IReadOnlyList<SaveRange> Ranges { get; }

    /// <summary>Bytes after the header: the core block and the ranges.</summary>
    public int DataSize { get; }

    public int CopySize => SaveFormat.HeaderSize + DataSize + SaveFormat.ChecksumSize;

    /// <summary>Save files (1-8); each is kept twice.</summary>
    public int Files { get; }

    /// <summary>SRAM the saves need: every file twice.</summary>
    public int SramBytes => Files * 2 * CopySize;

    public uint Hash { get; }

    public static SaveLayout For(ProjectFolder folder)
    {
        var db = folder.Database;
        var ranges = new List<SaveRange>
        {
            new("game_gold", 0, 4),
            new("game_party", 0, DatabaseData.MaxPartySize),
            new("game_party_size", 0, 2),
            new("game_flags", 0, 2),
            new("game_time", 0, 4),
            new("game_steps", 0, 2),
        };
        if (db.Items.Count > 0)
        {
            ranges.Add(new SaveRange("game_items", 1, db.Items.Count));
        }
        if (db.Actors.Count > 0)
        {
            ranges.Add(new SaveRange("game_actors", 0, db.Actors.Count * ActorStateSize));
        }
        ranges.AddRange(Merge(UsedSwitches(folder).Select(id => id / 8)).Select(r => new SaveRange("game_switches", r.Offset, r.Length)));
        ranges.AddRange(Merge(UsedVariables(folder).SelectMany(id => new[] { id * 2, id * 2 + 1 })).Select(r => new SaveRange("game_vars", r.Offset, r.Length)));
        ranges.AddRange(Merge(UsedSelfSlots(folder)).Select(r => new SaveRange("game_self", r.Offset, r.Length)));
        return new SaveLayout(ranges, Math.Clamp(folder.Project.Menu.SaveFiles, 1, SaveFormat.MaxFiles));
    }

    /// <summary>Bytes of one actor's state (engine ACTOR_SIZE).</summary>
    public const int ActorStateSize = 64;

    /// <summary>Runs of byte offsets; neighbours up to <see cref="MergeGap"/> bytes apart join one run.</summary>
    public static List<(int Offset, int Length)> Merge(IEnumerable<int> offsets)
    {
        var runs = new List<(int Offset, int Length)>();
        foreach (var offset in offsets.Distinct().Order())
        {
            if (runs.Count > 0 && offset - (runs[^1].Offset + runs[^1].Length) <= MergeGap)
            {
                runs[^1] = (runs[^1].Offset, offset - runs[^1].Offset + 1);
            }
            else
            {
                runs.Add((offset, 1));
            }
        }
        return runs;
    }

    /// <summary>Switches named by commands, conditions, page conditions, switch items and skills, enemy actions and battle event pages.</summary>
    public static SortedSet<int> UsedSwitches(ProjectFolder folder)
    {
        var used = new SortedSet<int>();
        foreach (var page in Pages(folder))
        {
            Add(used, page.Conditions.Switch);
            Add(used, page.Conditions.Switch2);
        }
        foreach (var command in AudioEditing.Commands(folder))
        {
            switch (command)
            {
                case SetSwitch set:
                    used.Add(set.Id);
                    break;
                case IfCommand { Condition: SwitchCondition s }:
                    used.Add(s.Id);
                    break;
            }
        }
        var db = folder.Database;
        foreach (var item in db.Items.Where(i => i.Kind == ItemKind.Switch))
        {
            Add(used, item.Switch);
        }
        foreach (var skill in db.Skills.Where(s => s.Kind == SkillKind.Switch))
        {
            Add(used, skill.Switch);
        }
        foreach (var action in db.Enemies.SelectMany(e => e.Actions).Where(a => a.Condition == EnemyActionCondition.Switch))
        {
            Add(used, action.ConditionA);
        }
        foreach (var page in db.Troops.SelectMany(t => t.Pages ?? []).Where(p => p.Switch > 0))
        {
            Add(used, page.Switch);
        }
        used.RemoveWhere(id => id is < 1 or > SystemData.MaxSwitches);
        return used;
    }

    /// <summary>Variables named by commands, conditions, operands, page conditions and messages (\v[n]).</summary>
    public static SortedSet<int> UsedVariables(ProjectFolder folder)
    {
        var used = new SortedSet<int>();
        void Operand(Operand? operand)
        {
            if (operand is { Kind: OperandKind.Variable })
            {
                used.Add(operand.Value);
            }
        }
        foreach (var page in Pages(folder))
        {
            Add(used, page.Conditions.Variable);
        }
        foreach (var command in AudioEditing.Commands(folder))
        {
            switch (command)
            {
                case SetVariable set:
                    used.Add(set.Id);
                    Operand(set.Operand);
                    break;
                case IfCommand { Condition: VariableCondition v }:
                    used.Add(v.Id);
                    Operand(v.Operand);
                    break;
                case ChangeGold gold:
                    Operand(gold.Amount);
                    break;
                case ChangeItems items:
                    Operand(items.Amount);
                    break;
                case ActorAmountCommand change:
                    Operand(change.Amount);
                    break;
                case ShowText text:
                    foreach (Match m in VariableCodes().Matches(text.Text))
                    {
                        used.Add(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
                    }
                    break;
            }
        }
        used.RemoveWhere(id => id is < 1 or > SystemData.MaxVariables);
        return used;
    }

    /// <summary>
    /// Self switch slots (one per event of the project, in map and event order) of the events
    /// whose pages test or whose commands set a self switch.
    /// </summary>
    public static SortedSet<int> UsedSelfSlots(ProjectFolder folder)
    {
        var used = new SortedSet<int>();
        var slot = 0;
        foreach (var map in folder.Maps.Values)
        {
            foreach (var e in map.Events)
            {
                var uses = e.Pages.Any(p => p.Conditions.SelfSwitch is not null ||
                    Flatten(p.Commands).Any(c => c is SetSelfSwitch or IfCommand { Condition: SelfSwitchCondition }));
                if (uses)
                {
                    used.Add(slot);
                }
                slot++;
            }
        }
        return used;
    }

    private static IEnumerable<EventPage> Pages(ProjectFolder folder) =>
        folder.Maps.Values.SelectMany(m => m.Events).SelectMany(e => e.Pages);

    private static IEnumerable<EventCommand> Flatten(IEnumerable<EventCommand> commands) =>
        commands.SelectMany(c => new[] { c }.Concat(Flatten(CommandBlocks.Of(c).SelectMany(b => b))));

    private static void Add(SortedSet<int> set, int? id)
    {
        if (id is { } value)
        {
            set.Add(value);
        }
    }

    /// <summary>
    /// What an actor's state holds (engine ACT_*): a save from a build with another actor layout
    /// cannot be loaded, even with the same ranges.
    /// </summary>
    public const string ActorLayout = "level,exp,hp,mp,equip,name,strip,states36,skills40";

    /// <summary>FNV-1a (32 bits) of the format version, the actor layout and the ranges.</summary>
    private static uint ComputeHash(IEnumerable<SaveRange> ranges)
    {
        var text = SaveFormat.Magic + ";" + ActorLayout + ";" + string.Join(";", ranges.Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.Symbol}+{r.Offset}:{r.Length}")));
        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            hash = unchecked((hash ^ b) * 16777619u);
        }
        return hash;
    }

    [GeneratedRegex(@"\\[vV]\[(\d+)\]")]
    private static partial Regex VariableCodes();
}
