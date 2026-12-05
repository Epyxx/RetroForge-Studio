// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Saves;
using RetroForge.Compiler.Text;
using RetroForge.Core.Project;
using L = RetroForge.Compiler.Menus.MenuLayouts;

namespace RetroForge.Compiler.Menus;

/// <summary>
/// The save screen drawn the way engine/logic/save.s draws it: the reference for the Mesen
/// test. <see cref="Files"/> holds what each file shows (null = empty). At most
/// <see cref="VisibleFiles"/> files are shown at once; the list scrolls through more.
/// </summary>
public sealed class SaveScreens(CompiledMenu menu, WindowSkin skin, int framesPerSecond = 60, bool loading = false,
    int files = SaveFormat.DefaultFiles)
{
    /// <summary>Files the screen shows at once.</summary>
    public const int VisibleFiles = 3;

    private MenuList _list = null!;

    public MenuCanvas Canvas { get; } = new(menu, skin);

    /// <summary>The summary of each file's newest valid copy, or null.</summary>
    public SaveSummary?[] Files { get; } = new SaveSummary?[files];

    public int Cursor => _list.Cursor;

    private static int Term(string label) => Terms.Catalog.ToList().FindIndex(t => t.Label == label);

    private int TermStrip(string label) => menu.TermStrips[Term(label)];

    /// <summary>The screen opens with the cursor on a file.</summary>
    public void Open(int cursor = 0)
    {
        Canvas.Reset();
        Canvas.Run(menu.Layouts[5]);
        Help(TermStrip(loading ? "Load which file" : "Save which file"));
        _list = new MenuList(Canvas, L.FileX, L.FileY, L.FileHighlightW, Math.Min(files, VisibleFiles), files, FileRow, L.FileStep);
        _list.Select(cursor);
        _list.Draw();
    }

    public void Down() => _list.Down();

    public void Up() => _list.Up();

    /// <summary>A: the file under the cursor now holds <paramref name="saved"/>.</summary>
    public void Save(SaveSummary saved)
    {
        Files[_list.Cursor] = saved;
        _list.Draw();
        Help(TermStrip("Saved"));
    }

    private void Help(int strip)
    {
        Canvas.Clear(L.ShopHelpX, L.ShopHelpY, L.ShopHelpCells, 2);
        Strip(strip, L.ShopHelpX, L.ShopHelpY);
    }

    private void FileRow(int index, int x, int y)
    {
        y++;
        Strip(TermStrip("File"), L.FileX, y);
        Canvas.Digit((char)('1' + index), L.FileX + menu.Strips[TermStrip("File")].Cells + 1, y);
        if (Files[index] is not { } file)
        {
            Strip(TermStrip("Empty file"), L.FileNameX, y);
            return;
        }
        var name = menu.StripIndex(file.Name);
        Strip(name < 0 ? CompiledMenu.NoStrip : name, L.FileNameX, y);
        Strip(TermStrip("Level"), L.FileLevelTermX, y);
        Canvas.Number(file.Level, L.FileLevelRight, y, 2);
        y += 2;
        Strip(file.Map < menu.MapNameStrips.Count ? menu.MapNameStrips[file.Map] : CompiledMenu.NoStrip, L.FileNameX, y);
        var (hours, minutes) = SaveFormat.Time(file.Frames, framesPerSecond);
        Canvas.Number(hours, L.FileTimeRight - 3, y, 2);
        Canvas.Digit(':', L.FileTimeRight - 2, y);
        Canvas.Digit((char)('0' + minutes / 10), L.FileTimeRight - 1, y);
        Canvas.Digit((char)('0' + minutes % 10), L.FileTimeRight, y);
    }

    private void Strip(int index, int x, int y)
    {
        if (index != CompiledMenu.NoStrip)
        {
            Canvas.Strip(index, x, y);
        }
    }
}
