// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using RetroForge.App.ViewModels;

namespace RetroForge.App.Views;

public sealed partial class EventEditorWindow : Window, IEventEditorDialogs
{
    public EventEditorWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is EventEditorViewModel vm)
            {
                vm.Dialogs = this;
            }
        };
        Opened += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    private EventPageViewModel? Page => (DataContext as EventEditorViewModel)?.Page;

    public async Task<CommandKind?> PickCommandAsync() =>
        await new CommandPickerWindow().ShowDialog<CommandKind?>(this);

    public async Task<bool> EditCommandAsync(CommandEditorViewModel editor) =>
        await new CommandEditorWindow { DataContext = editor }.ShowDialog<bool>(this);

    public async Task<string?> PickPngAsync(string title)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PNG image") { Patterns = ["*.png"], MimeTypes = ["image/png"] }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e) => _ = Page?.ActivateAsync();

    private void OnRowKeyDown(object? sender, KeyEventArgs e)
    {
        if (Page is not { } page)
        {
            return;
        }
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        switch (e.Key)
        {
            case Key.Enter:
            case Key.Space:
                _ = page.ActivateAsync();
                break;
            case Key.Insert:
                page.InsertCommand.Execute(null);
                break;
            case Key.Delete:
                page.DeleteCommand.Execute(null);
                break;
            case Key.C when ctrl:
                page.CopyCommand.Execute(null);
                break;
            case Key.V when ctrl:
                page.PasteCommand.Execute(null);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
