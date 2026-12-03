// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Core.Editing;

/// <summary>
/// Replaces the event list of a map: add, edit, move and delete events.
/// The editor never changes a <see cref="MapEvent"/> in place; it builds a new list with
/// edited copies, so unchanged events can be shared between the old and the new list.
/// </summary>
public sealed class SetEventsEdit(GameMap map, List<MapEvent> events, string description) : IEdit
{
    private readonly List<MapEvent> _old = map.Events;

    public GameMap Map => map;
    public string Description => description;

    public void Undo() => map.Events = _old;

    public void Redo() => map.Events = events;
}

/// <summary>Replaces the switch and variable names.</summary>
public sealed class SystemDataEdit(ProjectFolder folder, SystemData data) : IEdit
{
    private readonly SystemData _old = folder.System;

    public string Description => "switch and variable names";

    public void Undo() => folder.System = _old;

    public void Redo() => folder.System = data;
}

/// <summary>Helpers for placing and copying events.</summary>
public static class EventTools
{
    /// <summary>Id for a new event: one more than the largest id on the map.</summary>
    public static int NextId(GameMap map) => map.Events.Count == 0 ? 1 : map.Events.Max(e => e.Id) + 1;

    /// <summary>The event on a cell (the last one if several share it).</summary>
    public static MapEvent? At(GameMap map, int x, int y) => map.Events.LastOrDefault(e => e.X == x && e.Y == y);

    public static MapEvent Create(GameMap map, int x, int y)
    {
        var id = NextId(map);
        return new MapEvent { Id = id, Name = $"EV{id:D4}", X = x, Y = y };
    }

    /// <summary>Copy of an event for another place on <paramref name="map"/> (with a new id).</summary>
    public static MapEvent CopyTo(MapEvent source, GameMap map, int x, int y)
    {
        var copy = ProjectJson.Clone(source);
        copy.Id = NextId(map);
        copy.X = x;
        copy.Y = y;
        return copy;
    }

    /// <summary>A new list with <paramref name="old"/> replaced by <paramref name="updated"/> (or added).</summary>
    public static List<MapEvent> Replace(List<MapEvent> events, MapEvent? old, MapEvent updated)
    {
        var result = new List<MapEvent>(events);
        var index = old is null ? -1 : result.IndexOf(old);
        if (index >= 0)
        {
            result[index] = updated;
        }
        else
        {
            result.Add(updated);
        }
        return result;
    }

    public static List<MapEvent> Remove(List<MapEvent> events, MapEvent removed) =>
        events.Where(e => !ReferenceEquals(e, removed)).ToList();
}

/// <summary>Switch and variable name lists as the editor shows them.</summary>
public static class NameLists
{
    /// <summary>Unnamed entries shown at least, so a new project has switches to choose from.</summary>
    public const int MinimumShown = 50;

    /// <summary>Number of entries to offer (all named ones, at least <see cref="MinimumShown"/>, and <paramref name="include"/>).</summary>
    public static int ShownCount(IReadOnlyList<string> names, int max, int include = 0) =>
        Math.Clamp(Math.Max(Math.Max(names.Count, MinimumShown), include), 1, max);

    /// <summary>"0012: Door open" or "0012" for an unnamed entry.</summary>
    public static string Label(IReadOnlyList<string> names, int id) =>
        id >= 1 && id <= names.Count && names[id - 1].Length > 0 ? $"{id:D4}: {names[id - 1]}" : $"{id:D4}";

    /// <summary>Names without trailing empty entries (what data/system.json stores).</summary>
    public static List<string> Trimmed(IEnumerable<string> names)
    {
        var list = names.Select(n => n.Trim()).ToList();
        while (list.Count > 0 && list[^1].Length == 0)
        {
            list.RemoveAt(list.Count - 1);
        }
        return list;
    }
}
