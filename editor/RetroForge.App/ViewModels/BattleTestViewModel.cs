// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Battle;
using RetroForge.Core.Project;
using static System.FormattableString;

namespace RetroForge.App.ViewModels;

/// <summary>A party slot of the battle test: an actor (0 = empty) and its level.</summary>
public sealed class BattleTestMemberRow : ViewModelBase
{
    private readonly DatabaseData _db;
    private readonly Action _changed;
    private int _actor;
    private decimal _level;

    public BattleTestMemberRow(DatabaseData db, int slot, int actor, int level, Action changed)
    {
        (_db, _changed, _actor, _level) = (db, changed, actor, level);
        Label = Invariant($"{slot}.");
        Actors = [new Choice<int>(0, "(empty)"), .. db.Actors.Select((a, n) => new Choice<int>(n + 1, Invariant($"{n + 1:D3}: {a.Name}")))];
    }

    public string Label { get; }

    public IReadOnlyList<Choice<int>> Actors { get; }

    public Choice<int>? Actor
    {
        get => Actors.FirstOrDefault(c => c.Value == _actor);
        set
        {
            if (value is not null && value.Value != _actor)
            {
                _actor = value.Value;
                Level = _db.Actor(_actor)?.InitialLevel ?? 1;
                OnPropertyChanged(nameof(MaxLevel));
                OnPropertyChanged(nameof(HasActor));
                _changed();
            }
        }
    }

    public bool HasActor => _actor > 0;

    public decimal Level
    {
        get => _level;
        set
        {
            if (SetField(ref _level, value))
            {
                _changed();
            }
        }
    }

    public int MaxLevel => Math.Clamp(_db.Actor(_actor)?.MaxLevel ?? Core.Project.Actor.LevelLimit, 1, Core.Project.Actor.LevelLimit);

    public BattleTestMember? Member => _actor > 0 ? new BattleTestMember(_actor, (int)_level) : null;
}

/// <summary>The battle test dialog: the party with its levels, the map whose background the battle uses, medicine.</summary>
public sealed class BattleTestViewModel : ViewModelBase
{
    private const string StartMap = "(the start map)";
    private readonly ProjectFolder _folder;
    private readonly int _troop;
    private string _map;
    private bool _medicine;

    public BattleTestViewModel(ProjectFolder folder, int troopId, Troop troop, BattleTestSetup? last)
    {
        (_folder, _troop) = (folder, troopId);
        var db = folder.Database;
        DialogTitle = Invariant($"Battle test – troop {troopId:D3} '{troop.Name}'");
        IReadOnlyList<BattleTestMember> party = last?.Party ??
            [.. db.StartParty.Where(id => db.Actor(id) is not null).Take(DatabaseData.MaxPartySize).Select(id => new BattleTestMember(id, db.Actor(id)!.InitialLevel))];
        Members = [.. Enumerable.Range(0, DatabaseData.MaxPartySize).Select(i => i < party.Count
            ? new BattleTestMemberRow(db, i + 1, party[i].Actor, party[i].Level, Validate)
            : new BattleTestMemberRow(db, i + 1, 0, 1, Validate))];
        Maps = [StartMap, .. folder.Maps.Select(m => $"{m.Key} · {m.Value.Name}")];
        _map = last?.Map is { } key && folder.Maps.ContainsKey(key) ? Maps.First(m => m.StartsWith(key + " ", StringComparison.Ordinal)) : StartMap;
        _medicine = last?.Medicine ?? true;
    }

    public string DialogTitle { get; }

    public IReadOnlyList<BattleTestMemberRow> Members { get; }

    public IReadOnlyList<string> Maps { get; }

    public string Map { get => _map; set => SetField(ref _map, value ?? StartMap); }

    public bool Medicine { get => _medicine; set => SetField(ref _medicine, value); }

    public string Hint =>
        "Builds a copy of the game that starts on the start map in a battle against this troop, again and again: " +
        "full recovery before each battle, escape allowed, a defeat does not end the game. The battle uses the chosen map's " +
        "background; the start map's events and encounters are left out. The project itself does not change.";

    public BattleTestSetup Setup => new(_troop, _map == StartMap ? null : _map.Split(' ')[0],
        [.. Members.Select(m => m.Member).OfType<BattleTestMember>()], _medicine);

    public string? Problem => BattleTest.Problem(_folder, Setup);

    public bool IsValid => Problem is null;

    private void Validate()
    {
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(IsValid));
    }
}
