// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using static System.FormattableString;

namespace RetroForge.Core.Project;

/// <summary>A problem in the database; errors stop the build, warnings do not.</summary>
public sealed record DatabaseProblem(string Message, bool IsWarning = false)
{
    public override string ToString() => Message;
}

/// <summary>
/// Checks the database. Every message names the entry ("Database, item 3 (Potion): ...").
/// Lengths are counted in characters here; the menus check pixel widths when they are built.
/// </summary>
public static class DatabaseValidator
{
    public const int MaxNameLength = 16;
    public const int MaxDescriptionLength = 48;
    public const int MaxTermLength = 16;

    public static List<DatabaseProblem> Validate(ProjectFolder folder) =>
        Validate(folder.Database, path => File.Exists(folder.Resolve(path)));

    public static List<DatabaseProblem> Validate(DatabaseData db, Func<string, bool>? fileExists = null)
    {
        var problems = new List<DatabaseProblem>();
        void Error(string message) => problems.Add(new DatabaseProblem(message));

        if (db.Actors.Count > DatabaseData.MaxActors)
        {
            Error(Invariant($"Database: there are {db.Actors.Count} actors; at most {DatabaseData.MaxActors} are supported."));
        }
        if (db.Items.Count > DatabaseData.MaxItems)
        {
            Error(Invariant($"Database: there are {db.Items.Count} items; at most {DatabaseData.MaxItems} are supported."));
        }
        for (var i = 0; i < db.Actors.Count; i++)
        {
            CheckActor(db, i + 1, db.Actors[i], fileExists, problems);
        }
        for (var i = 0; i < db.Items.Count; i++)
        {
            CheckItem(db, i + 1, db.Items[i], problems);
        }

        if (db.StartParty.Count > DatabaseData.MaxPartySize)
        {
            Error(Invariant($"Database, start party: {db.StartParty.Count} members; a party has at most {DatabaseData.MaxPartySize}."));
        }
        foreach (var id in db.StartParty)
        {
            if (db.Actor(id) is null)
            {
                Error(Invariant($"Database, start party: actor {id} does not exist."));
            }
        }
        if (db.StartParty.Distinct().Count() != db.StartParty.Count)
        {
            Error("Database, start party: an actor is listed twice.");
        }
        if (db.StartGold is < 0 or > DatabaseData.MaxGold)
        {
            Error(Invariant($"Database: start gold {db.StartGold} is outside 0-{DatabaseData.MaxGold:N0}."));
        }

        foreach (var term in Terms.Catalog)
        {
            var text = term.Get(db.Terms) ?? string.Empty;
            if (text.Trim().Length == 0)
            {
                Error($"Database, terms: \"{term.Label}\" is empty.");
            }
            else if (text.Length > MaxTermLength)
            {
                Error(Invariant($"Database, terms: \"{term.Label}\" has {text.Length} characters; at most {MaxTermLength} fit into the menus."));
            }
        }
        return problems;
    }

    private static void CheckActor(DatabaseData db, int id, Actor actor, Func<string, bool>? fileExists, List<DatabaseProblem> problems)
    {
        var where = Invariant($"Database, actor {id} ({actor.Name})");
        void Error(string message) => problems.Add(new DatabaseProblem($"{where}: {message}."));

        CheckName(actor.Name, Error);
        if (actor.Charset is { Length: > 0 } charset && fileExists is not null && !fileExists(charset))
        {
            Error($"charset image not found: {charset}");
        }
        if (actor.MaxLevel is < 1 or > Actor.LevelLimit)
        {
            Error(Invariant($"the maximum level {actor.MaxLevel} is outside 1-{Actor.LevelLimit}"));
        }
        if (actor.InitialLevel < 1 || actor.InitialLevel > Math.Max(1, actor.MaxLevel))
        {
            Error(Invariant($"the initial level {actor.InitialLevel} is outside 1-{actor.MaxLevel} (the maximum level)"));
        }
        if (actor.Exp.Base is < 1 or > ExpCurve.MaxValue || actor.Exp.Increase is < 0 or > ExpCurve.MaxValue)
        {
            Error(Invariant($"the EXP curve ({actor.Exp.Base}, +{actor.Exp.Increase} per level) is outside base 1-{ExpCurve.MaxValue}, increase 0-{ExpCurve.MaxValue}"));
        }
        foreach (var parameter in Enum.GetValues<Parameter>())
        {
            var curve = actor.Parameters[parameter];
            var (low, high) = (ActorParameters.Minimum(parameter), ActorParameters.Limit(parameter));
            var name = db.Terms[parameter];
            if (curve.Start < low || curve.Start > high || curve.End < low || curve.End > high)
            {
                Error(Invariant($"{name} goes from {curve.Start} to {curve.End}; both must be within {low}-{high}"));
            }
            if (Math.Abs(curve.Growth) > ParameterCurve.MaxGrowth)
            {
                Error(Invariant($"the growth of {name} is {curve.Growth}; it must be within -{ParameterCurve.MaxGrowth}..{ParameterCurve.MaxGrowth}"));
            }
        }
        foreach (var slot in Enum.GetValues<EquipSlot>())
        {
            var itemId = actor.Equipment[slot];
            if (itemId == 0)
            {
                continue;
            }
            var what = $"initial {db.Terms[slot].ToLowerInvariant()}";
            if (db.Item(itemId) is not { } item)
            {
                Error(Invariant($"{what}: item {itemId} does not exist"));
            }
            else if (item.Slot != slot)
            {
                Error($"{what}: {item.Name} does not fit the {db.Terms[slot]} slot");
            }
            else if (item.EquippableBy?.Contains(id) != true)
            {
                Error($"{what}: {actor.Name} cannot equip {item.Name} (see the item's \"equippable by\" list)");
            }
        }
    }

    private static void CheckItem(DatabaseData db, int id, Item item, List<DatabaseProblem> problems)
    {
        var where = Invariant($"Database, item {id} ({item.Name})");
        void Error(string message) => problems.Add(new DatabaseProblem($"{where}: {message}."));
        void Warning(string message) => problems.Add(new DatabaseProblem($"{where}: {message}.", IsWarning: true));

        CheckName(item.Name, Error);
        if (item.Description.Length > MaxDescriptionLength)
        {
            Error(Invariant($"the description has {item.Description.Length} characters; at most {MaxDescriptionLength} fit on one line"));
        }
        if (item.Description.Contains('\n'))
        {
            Error("the description must be one line");
        }
        if (item.Price is < 0 or > Item.MaxPrice)
        {
            Error(Invariant($"the price {item.Price} is outside 0-{Item.MaxPrice:N0}"));
        }
        switch (item.Kind)
        {
            case ItemKind.Medicine:
                if (item.Hp is < 0 or > 9999 || item.Mp is < 0 or > 999 || item.HpPercent is < 0 or > 100 || item.MpPercent is < 0 or > 100)
                {
                    Error(Invariant($"recovery {item.Hp} HP + {item.HpPercent} %, {item.Mp} MP + {item.MpPercent} % is outside 0-9999 HP, 0-999 MP, 0-100 %"));
                }
                else if (item.Hp == 0 && item.HpPercent == 0 && item.Mp == 0 && item.MpPercent == 0)
                {
                    Warning("the medicine restores nothing");
                }
                break;
            case ItemKind.Switch:
                if (item.Switch is < 1 or > SystemData.MaxSwitches)
                {
                    Error(Invariant($"a switch item needs a switch (1-{SystemData.MaxSwitches})"));
                }
                break;
        }
        if (item.IsEquipment)
        {
            foreach (var parameter in new[] { Parameter.Attack, Parameter.Defense, Parameter.Mind, Parameter.Agility })
            {
                if (Math.Abs(item.Bonus(parameter)) > Item.MaxBonus)
                {
                    Error(Invariant($"the {db.Terms[parameter]} bonus {item.Bonus(parameter)} is outside -{Item.MaxBonus}..{Item.MaxBonus}"));
                }
            }
            var actors = item.EquippableBy ?? [];
            foreach (var actorId in actors.Where(a => db.Actor(a) is null))
            {
                Error(Invariant($"\"equippable by\" names actor {actorId}, which does not exist"));
            }
            if (actors.Count == 0)
            {
                Warning("nobody can equip it");
            }
        }
    }

    private static void CheckName(string name, Action<string> error)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            error("the name is empty");
        }
        else if (name.Length > MaxNameLength)
        {
            error(Invariant($"the name has {name.Length} characters; at most {MaxNameLength} fit into the menus"));
        }
    }
}
