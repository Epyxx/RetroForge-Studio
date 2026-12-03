// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using RetroForge.App.ViewModels;
using RetroForge.Core.Project;

namespace RetroForge.App.Controls;

/// <summary>
/// The tileset at 2× zoom. Drawing modes: drag to select a brush. Walls mode: click an
/// edge or the center of a metatile. Above mode: click to toggle the flag.
/// </summary>
public sealed class TilesetPalette : Control
{
    public static readonly StyledProperty<MapEditorViewModel?> EditorProperty =
        AvaloniaProperty.Register<TilesetPalette, MapEditorViewModel?>(nameof(Editor));

    private const double Scale = 2;
    private const double CellSize = MapEditorViewModel.Cell * Scale;

    private static readonly IBrush Backdrop = new ImmutableSolidColorBrush(Color.FromRgb(0x20, 0x20, 0x28));
    private static readonly IBrush Unused = new ImmutableSolidColorBrush(Color.FromArgb(0xB0, 0x10, 0x10, 0x14));
    private static readonly IPen GridPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0x50, 0, 0, 0)), 1);
    private static readonly IPen SelectionPen = new ImmutablePen(new ImmutableSolidColorBrush(Colors.White), 2);
    private static readonly IPen SelectionShadow = new ImmutablePen(new ImmutableSolidColorBrush(Colors.Black), 4);
    private static readonly IPen WallPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0x40, 0x40)), 4);
    private static readonly IBrush FullWallBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x70, 0xFF, 0x30, 0x30));
    private static readonly IBrush AboveBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x70, 0x30, 0x90, 0xFF));
    private static readonly IBrush AboveMark = new ImmutableSolidColorBrush(Color.FromRgb(0x9F, 0xD8, 0xFF));

    private MapEditorViewModel? _editor;
    private (int Column, int Row)? _dragStart;
    private (int Column, int Row) _dragEnd;

    public TilesetPalette()
    {
        RenderOptions.SetBitmapInterpolationMode(this, Avalonia.Media.Imaging.BitmapInterpolationMode.None);
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public MapEditorViewModel? Editor
    {
        get => GetValue(EditorProperty);
        set => SetValue(EditorProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == EditorProperty)
        {
            if (_editor is not null)
            {
                _editor.Invalidated -= OnInvalidated;
                _editor.LayoutChanged -= OnLayoutChanged;
            }
            _editor = change.GetNewValue<MapEditorViewModel?>();
            if (_editor is not null)
            {
                _editor.Invalidated += OnInvalidated;
                _editor.LayoutChanged += OnLayoutChanged;
            }
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    protected override Size MeasureOverride(Size availableSize) =>
        _editor?.TilesetView is { } view ? new Size(view.Columns * CellSize, view.Rows * CellSize) : default;

    public override void Render(DrawingContext context)
    {
        if (_editor?.TilesetView is not { } view || _editor.Tileset is not { } tileset)
        {
            return;
        }
        var bounds = new Rect(0, 0, view.Columns * CellSize, view.Rows * CellSize);
        context.DrawRectangle(Backdrop, null, bounds);
        context.DrawImage(view.Bitmap, new Rect(0, 0, view.Columns * MapEditorViewModel.Cell, view.Rows * MapEditorViewModel.Cell), bounds);

        for (var index = 0; index < view.Columns * view.Rows; index++)
        {
            var r = CellRect(index % view.Columns, index / view.Columns);
            if (index >= view.MetatileCount)
            {
                context.DrawRectangle(Unused, null, r);
                continue;
            }
            context.DrawRectangle(null, GridPen, r);
            if (_editor.Mode == EditMode.Walls)
            {
                if (tileset.Above[index])
                {
                    context.DrawRectangle(AboveBrush, null, r);   // above tiles never block
                }
                else
                {
                    MapCanvas.DrawWalls(context, tileset.Walls[index], r, WallPen, FullWallBrush);
                }
            }
            else if (_editor.Mode == EditMode.Above && tileset.Above[index])
            {
                context.DrawRectangle(AboveBrush, null, r);
                context.DrawEllipse(AboveMark, null, r.Center, 5, 5);
            }
        }

        if (_editor.IsDrawingMode)
        {
            var selection = _dragStart is { } s
                ? new PaletteSelection(Math.Min(s.Column, _dragEnd.Column), Math.Min(s.Row, _dragEnd.Row),
                    Math.Abs(_dragEnd.Column - s.Column) + 1, Math.Abs(_dragEnd.Row - s.Row) + 1)
                : _editor.Tool == MapTool.Eraser ? (PaletteSelection?)null : _editor.Selection;
            if (selection is { } sel)
            {
                var r = new Rect(sel.Column * CellSize, sel.Row * CellSize, sel.Width * CellSize, sel.Height * CellSize);
                context.DrawRectangle(null, SelectionShadow, r);
                context.DrawRectangle(null, SelectionPen, r);
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_editor?.TilesetView is not { } view)
        {
            return;
        }
        var position = e.GetPosition(this);
        var column = Math.Clamp((int)(position.X / CellSize), 0, view.Columns - 1);
        var row = Math.Clamp((int)(position.Y / CellSize), 0, view.Rows - 1);
        if (_editor.IsDrawingMode)
        {
            _dragStart = (column, row);
            _dragEnd = (column, row);
            e.Pointer.Capture(this);
            InvalidateVisual();
        }
        else
        {
            var local = new Point(position.X - column * CellSize, position.Y - row * CellSize);
            _editor.EditMetatile(row * view.Columns + column, EdgeAt(local));
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragStart is null || _editor?.TilesetView is not { } view)
        {
            return;
        }
        var position = e.GetPosition(this);
        var end = (Math.Clamp((int)(position.X / CellSize), 0, view.Columns - 1),
            Math.Clamp((int)(position.Y / CellSize), 0, view.Rows - 1));
        if (end != _dragEnd)
        {
            _dragEnd = end;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragStart is { } s && _editor is not null)
        {
            _dragStart = null;
            _editor.SelectPalette(s.Column, s.Row, _dragEnd.Column, _dragEnd.Row);
        }
        e.Pointer.Capture(null);
    }

    /// <summary>Edge under a point inside a metatile: the nearest edge, or All in the center.</summary>
    private static Walls EdgeAt(Point p)
    {
        var distances = new[]
        {
            (Edge: Walls.Up, Distance: p.Y),
            (Edge: Walls.Down, Distance: CellSize - p.Y),
            (Edge: Walls.Left, Distance: p.X),
            (Edge: Walls.Right, Distance: CellSize - p.X),
        };
        var nearest = distances.MinBy(d => d.Distance);
        return nearest.Distance < CellSize * 0.3 ? nearest.Edge : Walls.All;
    }

    private static Rect CellRect(int column, int row) => new(column * CellSize, row * CellSize, CellSize, CellSize);

    private void OnInvalidated(object? sender, EventArgs e) => InvalidateVisual();

    private void OnLayoutChanged(object? sender, EventArgs e)
    {
        InvalidateMeasure();
        InvalidateVisual();
    }
}
