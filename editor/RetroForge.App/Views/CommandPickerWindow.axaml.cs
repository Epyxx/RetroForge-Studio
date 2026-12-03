// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia.Controls;
using Avalonia.Interactivity;
using RetroForge.App.ViewModels;

namespace RetroForge.App.Views;

/// <summary>Lists the event commands by group; closes with the chosen <see cref="CommandKind"/>.</summary>
public sealed partial class CommandPickerWindow : Window
{
    public CommandPickerWindow()
    {
        InitializeComponent();
        GroupList.ItemsSource = CommandCatalog.Groups;
    }

    private void OnPick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: CommandEntry entry })
        {
            Close((CommandKind?)entry.Kind);
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
