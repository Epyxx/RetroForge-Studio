// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using RetroForge.App.ViewModels;
using RetroForge.App.Views;

namespace RetroForge.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var viewModel = new MainWindowViewModel();
            var window = new MainWindow { DataContext = viewModel };
            desktop.MainWindow = window;

            // --smoke-test <project.rfproj> <screenshot.png>: open, build, render the window, exit.
            var args = desktop.Args ?? [];
            var index = Array.IndexOf(args, "--smoke-test");
            if (index >= 0 && index + 2 < args.Length)
            {
                var projectPath = args[index + 1];
                var screenshotPath = args[index + 2];
                window.Opened += async (_, _) =>
                {
                    var success = await viewModel.LoadAndBuildAsync(projectPath);
                    await Task.Delay(500);
                    var size = new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height);
                    using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
                    bitmap.Render(window);
                    bitmap.Save(screenshotPath, new PngBitmapEncoderOptions());
                    desktop.Shutdown(success ? 0 : 1);
                };
            }
            else if (Array.IndexOf(args, "--ui-screenshots") is var ui and >= 0 && ui + 2 < args.Length)
            {
                window.Opened += async (_, _) =>
                {
                    var success = await UiScreenshots.RunAsync(window, viewModel, args[ui + 1], args[ui + 2]);
                    desktop.Shutdown(success ? 0 : 1);
                };
            }
            else if (args.Length == 1 && args[0].EndsWith(".rfproj", StringComparison.OrdinalIgnoreCase))
            {
                viewModel.TryOpen(args[0]);
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
