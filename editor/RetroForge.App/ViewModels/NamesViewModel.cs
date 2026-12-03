// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;
using static System.FormattableString;

namespace RetroForge.App.ViewModels;

/// <summary>A named switch or variable.</summary>
public sealed class NameSlot(int id, string name) : ViewModelBase
{
    private string _name = name;

    public int Id => id;
    public string IdText => Invariant($"{id:D4}");

    public string Name
    {
        get => _name;
        set => SetField(ref _name, value);
    }
}

/// <summary>One list of names (switches or variables) with an adjustable length.</summary>
public sealed class NameListViewModel : ViewModelBase
{
    private readonly int _max;

    public NameListViewModel(string title, IReadOnlyList<string> names, int max, string hint)
    {
        Title = title;
        Hint = hint;
        _max = max;
        var count = NameLists.ShownCount(names, max);
        for (var id = 1; id <= count; id++)
        {
            Slots.Add(new NameSlot(id, id <= names.Count ? names[id - 1] : string.Empty));
        }
    }

    public string Title { get; }
    public string Hint { get; }
    public decimal Maximum => _max;
    public ObservableCollection<NameSlot> Slots { get; } = [];

    /// <summary>Entries shown; removing entries keeps their names until OK.</summary>
    public decimal Count
    {
        get => Slots.Count;
        set
        {
            var count = (int)Math.Clamp(value, 1, _max);
            while (Slots.Count < count)
            {
                Slots.Add(new NameSlot(Slots.Count + 1, string.Empty));
            }
            while (Slots.Count > count)
            {
                Slots.RemoveAt(Slots.Count - 1);
            }
            OnPropertyChanged();
        }
    }

    public List<string> Build() => NameLists.Trimmed(Slots.Select(s => s.Name));
}

/// <summary>
/// Names of switches and variables. Names are only for the editor; the
/// game uses the numbers.
/// </summary>
public sealed class NamesViewModel(SystemData data)
{
    public NameListViewModel Switches { get; } = new("Switches", data.Switches, SystemData.MaxSwitches,
        Invariant($"ON/OFF flags, e.g. \"Door opened\". The game has {SystemData.MaxSwitches} switches; all start OFF."));

    public NameListViewModel Variables { get; } = new("Variables", data.Variables, SystemData.MaxVariables,
        Invariant($"Numbers from -32768 to 32767, e.g. \"Coins\". The game has {SystemData.MaxVariables} variables; all start at 0."));

    public SystemData Build() => new() { Switches = Switches.Build(), Variables = Variables.Build() };

    public bool Changed(SystemData original)
    {
        var result = Build();
        return !result.Switches.SequenceEqual(original.Switches) || !result.Variables.SequenceEqual(original.Variables);
    }
}
