// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using RetroForge.App.ViewModels;
using RetroForge.Core.Project;

namespace RetroForge.App.Views;

public sealed partial class MainWindow : Window, IEditorDialogs
{
    private static readonly FilePickerFileType ProjectFileType = new("RetroForge project")
    {
        Patterns = ["*" + ProjectSerializer.FileExtension],
    };

    private static readonly FilePickerFileType PngFileType = new("PNG image")
    {
        Patterns = ["*.png"],
        MimeTypes = ["image/png"],
    };

    private bool _closeConfirmed;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachDialogs();
        Closing += OnClosing;
        LogBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                LogBox.CaretIndex = LogBox.Text?.Length ?? 0; // keep the newest line visible
            }
        };
    }

    private void AttachDialogs()
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }
        vm.PickProjectToOpen = async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open RetroForge project",
                AllowMultiple = false,
                FileTypeFilter = [ProjectFileType],
            });
            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        };
        vm.PickNewProjectLocation = async suggestedName =>
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "New project – choose a name and the parent folder (a project folder is created)",
                SuggestedFileName = suggestedName,
                DefaultExtension = ProjectSerializer.FileExtension,
                FileTypeChoices = [ProjectFileType],
            });
            return file?.TryGetLocalPath();
        };
        vm.AskSaveChanges = AskSaveChangesAsync;
        vm.Dialogs = this;
    }

    // --- IEditorDialogs ------------------------------------------------------------------

    public async Task<bool> EditMapPropertiesAsync(MapPropertiesViewModel model) =>
        await new MapPropertiesWindow { DataContext = model }.ShowDialog<bool>(this);

    public async Task<string?> PickPngAsync(string title)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [PngFileType],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickFileAsync(string title, string typeName, IReadOnlyList<string> patterns)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(typeName) { Patterns = [.. patterns] }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickSaveFileAsync(string title, string suggestedName, string typeName, string extension)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(typeName) { Patterns = ["*" + extension] }],
        });
        return file?.TryGetLocalPath();
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText) =>
        await ChoiceAsync(title, message, (confirmText, true, true), ("Cancel", null, false)) == true;

    public async Task<bool> EditEventAsync(EventEditorViewModel model) =>
        await new EventEditorWindow { DataContext = model }.ShowDialog<bool>(this);

    public async Task<bool> EditNamesAsync(NamesViewModel model) =>
        await new NamesWindow { DataContext = model }.ShowDialog<bool>(this);

    private void OnEventListDoubleTapped(object? sender, Avalonia.Input.TappedEventArgs e) =>
        (DataContext as MainWindowViewModel)?.MapEditor?.EditEventCommand.Execute(null);

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || DataContext is not MainWindowViewModel { IsDirty: true } vm)
        {
            return;
        }
        e.Cancel = true;
        if (await vm.ConfirmCloseProjectAsync())
        {
            _closeConfirmed = true;
            Close();
        }
    }

    /// <summary>Save / Don't save / Cancel. Returns true, false or null.</summary>
    private Task<bool?> AskSaveChangesAsync() =>
        ChoiceAsync("Unsaved changes", "The project has unsaved changes. Save them first?",
            ("Save", true, true), ("Don't save", false, false), ("Cancel", null, false));

    /// <summary>Small modal dialog with a message and buttons; returns the chosen value (null if closed).</summary>
    private async Task<bool?> ChoiceAsync(string title, string message, params (string Text, bool? Value, bool Accent)[] choices)
    {
        bool? result = null;
        var dialog = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        Button Choice(string text, bool? value, bool accent = false)
        {
            var button = new Button { Content = text, MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (accent)
            {
                button.Classes.Add("accent");
            }
            button.Click += (_, _) =>
            {
                result = value;
                dialog.Close();
            };
            return button;
        }
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 18,
            Children =
            {
                new TextBlock { Text = message, MaxWidth = 420, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                Buttons(),
            },
        };
        await dialog.ShowDialog(this);
        return result;

        StackPanel Buttons()
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var (text, value, accent) in choices)
            {
                panel.Children.Add(Choice(text, value, accent));
            }
            return panel;
        }
    }

    private void OnExit(object? sender, RoutedEventArgs e) => Close();
}
