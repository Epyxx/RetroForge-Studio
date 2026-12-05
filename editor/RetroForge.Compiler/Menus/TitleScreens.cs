// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Text;
using L = RetroForge.Compiler.Menus.MenuLayouts;

namespace RetroForge.Compiler.Menus;

/// <summary>
/// The title screen's canvas (the command window over the picture) and the game over screen,
/// drawn the way engine/logic/title.s draws them: the reference for the Mesen test.
/// </summary>
public sealed class TitleScreens(CompiledMenu menu, WindowSkin skin)
{
    private MenuList _list = null!;
    private bool _hasSave;

    public MenuCanvas Canvas { get; } = new(menu, skin) { OnTop = true };

    /// <summary>The title opens; with a save the cursor starts on Continue.</summary>
    public void Open(bool hasSave)
    {
        _hasSave = hasSave;
        Draw(hasSave ? 1 : 0);
    }

    public void Down() => _list.Down();

    public void Up() => _list.Up();

    /// <summary>B on the load screen: the title again, the cursor on Continue.</summary>
    public void BackFromLoading() => Draw(1);

    /// <summary>The game over screen.</summary>
    public void GameOver()
    {
        Canvas.OnTop = false;
        Canvas.Reset();
        Canvas.Run(menu.Layouts[8]);
    }

    private int Palette(int command) => command == 1 && !_hasSave ? MenuCanvas.DisabledPalette : MenuCanvas.WindowPalette;

    private void Draw(int cursor)
    {
        Canvas.Reset();
        Canvas.Run(menu.Layouts[6]);
        Canvas.Palette(L.TitleCommandX - 1, L.TitleCommandY + 2, L.TitleHighlightW, 2, Palette(1));
        _list = new MenuList(Canvas, L.TitleCommandX, L.TitleCommandY, L.TitleHighlightW, 2, 2, (_, _, _) => { }, 2, Palette) { Cursor = cursor };
        _list.ShowCursor();
    }
}
