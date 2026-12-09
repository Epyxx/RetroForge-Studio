// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Compiler.Battle;

/// <summary>A member of a battle test's party: an actor at a level.</summary>
public sealed record BattleTestMember(int Actor, int Level);

/// <summary>
/// A battle test: the troop, the map whose battle background it uses (null = the start map's),
/// the party with their levels, and whether the party carries 9 of every medicine.
/// </summary>
public sealed record BattleTestSetup(int Troop, string? Map, IReadOnlyList<BattleTestMember> Party, bool Medicine = true);

/// <summary>
/// Turns a copy of a project into a battle test: the game starts on its start map without a
/// title screen, with the chosen party at their levels, and an autorun event fights the troop
/// again and again (full recovery before each battle, escape allowed, a defeat does not end the
/// game). The start map's own events and encounters are left out.
/// </summary>
public static class BattleTest
{
    /// <summary>Why the setup cannot be built, or null.</summary>
    public static string? Problem(ProjectFolder folder, BattleTestSetup setup)
    {
        var db = folder.Database;
        if (db.Troop(setup.Troop) is null)
        {
            return FormattableString.Invariant($"Troop {setup.Troop} does not exist.");
        }
        if (setup.Party.Count is 0 or > DatabaseData.MaxPartySize)
        {
            return FormattableString.Invariant($"The party needs 1-{DatabaseData.MaxPartySize} members.");
        }
        if (setup.Party.Select(m => m.Actor).Distinct().Count() != setup.Party.Count)
        {
            return "An actor can be in the party only once.";
        }
        foreach (var member in setup.Party)
        {
            if (db.Actor(member.Actor) is not { } actor)
            {
                return FormattableString.Invariant($"Actor {member.Actor} does not exist.");
            }
            if (member.Level < 1 || member.Level > Math.Clamp(actor.MaxLevel, 1, Actor.LevelLimit))
            {
                return FormattableString.Invariant($"{actor.Name} can be level 1-{actor.MaxLevel}, not {member.Level}.");
            }
        }
        if (setup.Map is { } map && !folder.Maps.ContainsKey(map))
        {
            return $"Map '{map}' does not exist.";
        }
        if (folder.Project.Start.Map is not { } startMap || !folder.Maps.ContainsKey(startMap))
        {
            return "The project has no start map.";
        }
        return null;
    }

    /// <summary>Changes <paramref name="folder"/> (a copy) into the battle test.</summary>
    public static void Apply(ProjectFolder folder, BattleTestSetup setup)
    {
        if (Problem(folder, setup) is { } problem)
        {
            throw new ArgumentException(problem, nameof(setup));
        }
        var db = folder.Database;
        folder.Project.TitleScreen.Skip = true;
        db.StartParty = [.. setup.Party.Select(m => m.Actor)];
        foreach (var member in setup.Party)
        {
            db.Actors[member.Actor - 1].InitialLevel = member.Level;
        }

        var start = folder.Maps[folder.Project.Start.Map!];
        var background = setup.Map is { } key ? folder.Maps[key].Battle.Background : start.Battle.Background;
        start.Battle = new MapBattle { Background = background };
        List<EventCommand> commands = [];
        if (setup.Medicine)
        {
            for (var id = 1; id <= db.Items.Count; id++)
            {
                if (db.Items[id - 1].Kind == ItemKind.Medicine)
                {
                    commands.Add(new ChangeItems { Item = id, Amount = new Operand { Value = 9 } });
                }
            }
        }
        commands.Add(new LoopCommand
        {
            Body =
            [
                new RecoverAll { Actor = PartyTarget.WholeParty },
                new StartBattle { Troop = setup.Troop, CanEscape = true, Victory = [], Escaped = [], Defeated = [] },
                new WaitCommand { Frames = 30 },
            ],
        });
        start.Events =
        [
            new MapEvent
            {
                Id = 1, Name = "Battle test", X = 0, Y = 0,
                Pages = [new EventPage { Trigger = EventTrigger.Autorun, Commands = commands }],
            },
        ];
    }
}
