// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia.Controls;
using Avalonia.Interactivity;
using RetroForge.App.ViewModels;

namespace RetroForge.App.Views;

/// <summary>A page of the Database tab (DataContext: the database view model).</summary>
public partial class TroopsPage : UserControl
{
    public TroopsPage() => InitializeComponent();

    private async void OnBattleTest(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DatabaseViewModel database && database.BattleTest() is { } model && TopLevel.GetTopLevel(this) is Window owner &&
            await new BattleTestWindow { DataContext = model }.ShowDialog<bool>(owner))
        {
            await database.StartBattleTestAsync(model);
        }
    }

    private async void OnEditEvents(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DatabaseViewModel database && database.TroopEvents() is { } model && TopLevel.GetTopLevel(this) is Window owner &&
            await new TroopEventsWindow { DataContext = model }.ShowDialog<bool>(owner))
        {
            database.ApplyTroopEvents(model);
        }
    }
}
