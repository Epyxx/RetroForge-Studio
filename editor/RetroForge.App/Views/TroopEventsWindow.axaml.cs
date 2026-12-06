// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RetroForge.App.ViewModels;

namespace RetroForge.App.Views;

/// <summary>The battle events of a troop: pages with conditions and their commands.</summary>
public sealed partial class TroopEventsWindow : Window, IEventEditorDialogs
{
    public TroopEventsWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is TroopEventsViewModel vm)
            {
                vm.Dialogs = this;
            }
        };
    }

    private CommandListEditor? List => (DataContext as TroopEventsViewModel)?.Page?.List;

    public async Task<CommandKind?> PickCommandAsync() =>
        await new CommandPickerWindow(CommandCatalog.BattleGroups).ShowDialog<CommandKind?>(this);

    public async Task<bool> EditCommandAsync(CommandEditorViewModel editor) =>
        await new CommandEditorWindow { DataContext = editor }.ShowDialog<bool>(this);

    public Task<string?> PickPngAsync(string title) => Task.FromResult<string?>(null);

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e) => _ = List?.ActivateAsync();

    private void OnRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (List is not { } list)
        {
            return;
        }
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        switch (e.Key)
        {
            case Key.Enter:
            case Key.Space:
                _ = list.ActivateAsync();
                break;
            case Key.Insert:
                list.InsertCommand.Execute(null);
                break;
            case Key.Delete:
                list.DeleteCommand.Execute(null);
                break;
            case Key.C when ctrl:
                list.CopyCommand.Execute(null);
                break;
            case Key.V when ctrl:
                list.PasteCommand.Execute(null);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
