// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace RetroForge.App.Views;

/// <summary>Hosts the dialog of one event command (a data template per command editor).</summary>
public sealed partial class CommandEditorWindow : Window
{
    public CommandEditorWindow()
    {
        InitializeComponent();
        // focus the first text field of the template, if it has one
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (this.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "FirstInput") is { } input)
            {
                input.Focus();
                (input as TextBox)?.SelectAll();
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
