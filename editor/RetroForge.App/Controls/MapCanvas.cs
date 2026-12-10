// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.VisualTree;
using RetroForge.App.ViewModels;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.App.Controls;

/// <summary>
/// The map: both layers (the upper one faded while the lower one is edited), grid,
/// passability overlay, start position and tool previews. Place it directly in a ScrollViewer.
/// </summary>
public sealed class MapCanvas : Control
{
    public static readonly StyledProperty<MapEditorViewModel?> EditorProperty =
        AvaloniaProperty.Register<MapCanvas, MapEditorViewModel?>(nameof(Editor));

    private static readonly IBrush Backdrop = new ImmutableSolidColorBrush(Color.FromRgb(0x20, 0x20, 0x28));
    private static readonly IPen GridPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), 1);
    private static readonly IPen HoverPen = new ImmutablePen(new ImmutableSolidColorBrush(Colors.White), 2);
    private static readonly IPen PreviewPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x4A)), 2);
    private static readonly IPen StartPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0x4A, 0xE0, 0xFF)), 2);
    private static readonly IPen WallPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0x40, 0x40)), 3);
    private static readonly IBrush FullWallBrush = new ImmutableSolidColorBrush(Color.FromArgb(0x60, 0xFF, 0x30, 0x30));
    private static readonly IPen EventPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)), 1);
    private static readonly IBrush EventFill = new ImmutableSolidColorBrush(Color.FromArgb(0x50, 0x30, 0x60, 0xC0));
    private static readonly IPen SelectedEventPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x4A)), 3);
    private static readonly IPen CellPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x4A)), 1,
        new ImmutableDashStyle([3, 3], 0));
    private static readonly Typeface LabelFace = new("Inter", FontStyle.Normal, FontWeight.SemiBold);

    private ScrollViewer? _scrollViewer;
    private MapEditorViewModel? _editor;

    public MapCanvas()
    {
        RenderOptions.SetBitmapInterpolationMode(this, Avalonia.Media.Imaging.BitmapInterpolationMode.None);
        ClipToBounds = true;
        Focusable = true;
    }

    public MapEditorViewModel? Editor
    {
        get => GetValue(EditorProperty);
        set => SetValue(EditorProperty, value);
    }

    private double CellSize => MapEditorViewModel.Cell * (_editor?.Zoom ?? 1);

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

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scrollViewer = this.FindAncestorOfType<ScrollViewer>();
        if (_scrollViewer is not null)
        {
            _scrollViewer.ScrollChanged += OnScrollChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_scrollViewer is not null)
        {
            _scrollViewer.ScrollChanged -= OnScrollChanged;
            _scrollViewer = null;
        }
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        _editor?.Map is { } map ? new Size(map.Width * CellSize, map.Height * CellSize) : default;

    public override void Render(DrawingContext context)
    {
        if (_editor?.Map is not { } map)
        {
            return;
        }
        var cell = CellSize;
        var bounds = new Rect(0, 0, map.Width * cell, map.Height * cell);
        context.DrawRectangle(Backdrop, null, bounds);

        if (_editor.Renderer is { } renderer)
        {
            var source = new Rect(0, 0, map.Width * MapEditorViewModel.Cell, map.Height * MapEditorViewModel.Cell);
            context.DrawImage(renderer.Layers[0], source, bounds);
            using (context.PushOpacity(_editor.Mode == EditMode.Lower ? 0.45 : 1.0))
            {
                context.DrawImage(renderer.Layers[1], source, bounds);
            }
        }

        // visible cells only (large maps have thousands of overlay lines)
        var view = _scrollViewer is { } sv
            ? new Rect(sv.Offset.X, sv.Offset.Y, sv.Viewport.Width, sv.Viewport.Height).Intersect(bounds)
            : bounds;
        var x0 = Math.Max(0, (int)(view.X / cell));
        var y0 = Math.Max(0, (int)(view.Y / cell));
        var x1 = Math.Min(map.Width - 1, (int)(view.Right / cell));
        var y1 = Math.Min(map.Height - 1, (int)(view.Bottom / cell));

        if (_editor.ShowGrid && cell >= 16)
        {
            for (var x = x0; x <= x1 + 1; x++)
            {
                context.DrawLine(GridPen, new Point(x * cell, y0 * cell), new Point(x * cell, (y1 + 1) * cell));
            }
            for (var y = y0; y <= y1 + 1; y++)
            {
                context.DrawLine(GridPen, new Point(x0 * cell, y * cell), new Point((x1 + 1) * cell, y * cell));
            }
        }

        if (_editor.PassabilityVisible)
        {
            DrawPassability(context, _editor.PassabilityMap(), map, cell, x0, y0, x1, y1);
        }

        if (_editor.ShowSpriteLoad)
        {
            DrawSpriteLoad(context, _editor.SpriteLoadMap(), map, cell, x0, y0, x1, y1);
        }

        if (_editor.IsEventsMode)
        {
            DrawEvents(context, map, cell);
        }

        if (_editor.StartIsOnThisMap)
        {
            var start = _editor.Start;
            if (_editor.StartSprite is { } sprite)
            {
                context.DrawImage(sprite, new Rect(0, 0, 16, 32),
                    new Rect(start.X * cell, (start.Y - 1) * cell, cell, cell * 2));
            }
            context.DrawRectangle(null, StartPen, new Rect(start.X * cell, start.Y * cell, cell, cell));
        }

        if (_editor.RectanglePreview is { } r)
        {
            context.DrawRectangle(null, PreviewPen, new Rect(
                Math.Min(r.X0, r.X1) * cell, Math.Min(r.Y0, r.Y1) * cell,
                (Math.Abs(r.X1 - r.X0) + 1) * cell, (Math.Abs(r.Y1 - r.Y0) + 1) * cell));
        }
        else if (_editor.Hover is { } h && !(_editor.IsEventsMode && _editor.DragPreview is not null))
        {
            var size = _editor.IsDrawingMode && _editor.Tool == MapTool.Pencil
                ? (W: _editor.Brush.Width, H: _editor.Brush.Height)
                : (W: 1, H: 1);
            context.DrawRectangle(null, HoverPen, new Rect(h.X * cell, h.Y * cell, size.W * cell, size.H * cell));
        }
    }

    private void DrawEvents(DrawingContext context, GameMap map, double cell)
    {
        var editor = _editor!;
        var selected = editor.SelectedEvent;
        var drag = editor.DragPreview;
        foreach (var e in map.Events)
        {
            var (x, y) = drag is { } d && ReferenceEquals(d.Event, e) ? (d.X, d.Y) : (e.X, e.Y);
            var r = new Rect(x * cell, y * cell, cell, cell);
            if (editor.EventSprite(e) is { } sprite)
            {
                using (context.PushOpacity(drag is { } dr && ReferenceEquals(dr.Event, e) ? 0.6 : 1.0))
                {
                    context.DrawImage(sprite, new Rect(0, 0, 16, 32), new Rect(r.X, r.Y - cell, cell, cell * 2));
                }
                context.DrawRectangle(null, EventPen, r.Deflate(0.5));
            }
            else
            {
                // an invisible event: a box with the start of its name
                context.DrawRectangle(EventFill, EventPen, r.Deflate(1), 3, 3);
                if (cell >= 24)
                {
                    var label = new FormattedText(e.Name.Length > 3 ? e.Name[..3] : e.Name, System.Globalization.CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight, LabelFace, Math.Max(8, cell / 3.2), Brushes.White);
                    context.DrawText(label, new Point(r.X + (cell - label.Width) / 2, r.Y + (cell - label.Height) / 2));
                }
            }
            if (ReferenceEquals(e, selected))
            {
                context.DrawRectangle(null, SelectedEventPen, r.Deflate(1.5));
            }
        }
        if (selected is null && editor.SelectedCell is { } c)
        {
            context.DrawRectangle(null, CellPen, new Rect(c.X * cell, c.Y * cell, cell, cell).Deflate(1));
        }
    }

    /// <summary>Heatmap: green up to half of the characters a line can show (17, fewer with weather), then yellow, orange, red above the limit.</summary>
    private static void DrawSpriteLoad(DrawingContext context, int[] load, GameMap map, double cell, int x0, int y0, int x1, int y1)
    {
        if (load.Length != map.Width * map.Height)
        {
            return;
        }
        var limit = SpriteLoad.MaxCharacters(map);
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var brush = HeatBrush(load[y * map.Width + x], limit);
                if (brush is not null)
                {
                    context.DrawRectangle(brush, null, new Rect(x * cell, y * cell, cell, cell));
                }
            }
        }
    }

    private static readonly IBrush[] HeatBrushes =
    [
        new ImmutableSolidColorBrush(Color.FromArgb(0x50, 0x40, 0xD0, 0x60)),
        new ImmutableSolidColorBrush(Color.FromArgb(0x60, 0xF0, 0xE0, 0x40)),
        new ImmutableSolidColorBrush(Color.FromArgb(0x70, 0xF8, 0x90, 0x30)),
        new ImmutableSolidColorBrush(Color.FromArgb(0x90, 0xF8, 0x30, 0x30)),
    ];

    private static IBrush? HeatBrush(int characters, int limit) =>
        characters <= 1 ? null                                          // the player alone
        : characters <= limit / 2 ? HeatBrushes[0]
        : characters <= limit * 3 / 4 ? HeatBrushes[1]
        : characters <= limit ? HeatBrushes[2]
        : HeatBrushes[3];

    internal static void DrawWalls(DrawingContext context, Walls walls, Rect r, IPen pen, IBrush fullBrush)
    {
        if (walls == Walls.All)
        {
            context.DrawRectangle(fullBrush, null, r);
        }
        var inset = pen.Thickness / 2;
        if (walls.HasFlag(Walls.Up))
        {
            context.DrawLine(pen, new Point(r.Left, r.Top + inset), new Point(r.Right, r.Top + inset));
        }
        if (walls.HasFlag(Walls.Down))
        {
            context.DrawLine(pen, new Point(r.Left, r.Bottom - inset), new Point(r.Right, r.Bottom - inset));
        }
        if (walls.HasFlag(Walls.Left))
        {
            context.DrawLine(pen, new Point(r.Left + inset, r.Top), new Point(r.Left + inset, r.Bottom));
        }
        if (walls.HasFlag(Walls.Right))
        {
            context.DrawLine(pen, new Point(r.Right - inset, r.Top), new Point(r.Right - inset, r.Bottom));
        }
    }

    private static void DrawPassability(DrawingContext context, Walls[] passability, GameMap map, double cell,
        int x0, int y0, int x1, int y1)
    {
        if (passability.Length != map.Width * map.Height)
        {
            return;
        }
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var walls = passability[y * map.Width + x];
                if (walls != Walls.None)
                {
                    DrawWalls(context, walls, new Rect(x * cell, y * cell, cell, cell), WallPen, FullWallBrush);
                }
            }
        }
    }

    // --- Input -------------------------------------------------------------------------------

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_editor is null)
        {
            return;
        }
        var point = e.GetCurrentPoint(this);
        var (x, y) = CellAt(point.Position);
        Focus();
        e.Pointer.Capture(this);
        _editor.PointerMoved(x, y, leftButton: false);
        _editor.PointerPressed(x, y, point.Properties.IsRightButtonPressed, e.ClickCount);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_editor is null)
        {
            return;
        }
        var point = e.GetCurrentPoint(this);
        var (x, y) = CellAt(point.Position);
        _editor.PointerMoved(x, y, point.Properties.IsLeftButtonPressed);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _editor?.PointerReleased();
        e.Pointer.Capture(null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _editor?.PointerExited();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_editor is { IsEventsMode: true } editor)
        {
            var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            var command = e.Key switch
            {
                Key.Delete => editor.DeleteEventCommand,
                Key.Enter => editor.SelectedEvent is null ? editor.NewEventCommand : editor.EditEventCommand,
                Key.C when ctrl => editor.CopyEventCommand,
                Key.V when ctrl => editor.PasteEventCommand,
                _ => null,
            };
            if (command is not null)
            {
                command.Execute(null);
                e.Handled = true;
                return;
            }
        }
        base.OnKeyDown(e);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (_editor is not null && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (e.Delta.Y > 0)
            {
                _editor.ZoomIn();
            }
            else if (e.Delta.Y < 0)
            {
                _editor.ZoomOut();
            }
            e.Handled = true;
            return;
        }
        base.OnPointerWheelChanged(e);
    }

    private (int X, int Y) CellAt(Point position) =>
        ((int)Math.Floor(position.X / CellSize), (int)Math.Floor(position.Y / CellSize));

    private void OnInvalidated(object? sender, EventArgs e) => InvalidateVisual();

    private void OnLayoutChanged(object? sender, EventArgs e) => InvalidateMeasure();

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e) => InvalidateVisual();
}
