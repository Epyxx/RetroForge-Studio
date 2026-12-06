// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using RetroForge.App.Rendering;
using RetroForge.Compiler.Battle;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;
using static System.FormattableString;

namespace RetroForge.App.ViewModels;

/// <summary>The Animations page of the database: sheets, frames of cells, timings and a preview that plays.</summary>
public sealed partial class DatabaseViewModel
{
    private int _frame;
    private int _previewFrame = -1;                 // the frame the preview shows while it plays (-1: the selected one)
    private DispatcherTimer? _player;
    private List<Choice<string?>> _sheetChoices = [];

    public EntryList AnimationList { get; private set; } = null!;

    /// <summary>"(none)" and "001: Slash" for every animation (skills and items choose from them).</summary>
    public IReadOnlyList<Choice<int>> AnimationChoices { get; private set; } = [];

    internal BattleAnimation? CurrentAnimation => Db.Animation(AnimationList.Id);

    public bool HasAnimation => CurrentAnimation is not null;

    public RelayCommand AddFrameCommand { get; private set; } = null!;
    public RelayCommand CopyFrameCommand { get; private set; } = null!;
    public RelayCommand RemoveFrameCommand { get; private set; } = null!;
    public RelayCommand AddCellCommand { get; private set; } = null!;
    public RelayCommand AddTimingCommand { get; private set; } = null!;
    public RelayCommand PlayCommand { get; private set; } = null!;

    private void InitAnimationPage()
    {
        AnimationList = new EntryList(this, "animation", DatabaseData.MaxAnimations, () => Db.Animations.Count,
            () => DatabaseEditing.AddAnimation(_folder), id => DatabaseEditing.CopyAnimation(_folder, id),
            id => DatabaseEditing.RemoveAnimation(_folder, id), (from, to) => DatabaseEditing.MoveAnimation(_folder, from, to), ShowAnimation);
        AddFrameCommand = new RelayCommand(() => EditFrames("new frame", a => a.Frames.Insert(_frame + 1, new AnimationFrame()), _frame + 1),
            () => CurrentAnimation is { } a && a.Frames.Count < BattleAnimation.MaxFrames);
        CopyFrameCommand = new RelayCommand(() => EditFrames("copy frame", a => a.Frames.Insert(_frame + 1, ProjectJson.Clone(a.Frames[_frame])), _frame + 1),
            () => CurrentFrame is not null && CurrentAnimation!.Frames.Count < BattleAnimation.MaxFrames);
        RemoveFrameCommand = new RelayCommand(() => EditFrames("remove frame", a => a.Frames.RemoveAt(_frame), Math.Max(0, _frame - 1)),
            () => CurrentAnimation is { Frames.Count: > 1 });
        AddCellCommand = new RelayCommand(() =>
        {
            EditAnimation("cells", a => a.Frames[_frame].Cells.Add(new AnimationCell()));
            ShowFrame();
        }, () => CurrentFrame is { Cells.Count: < BattleAnimation.MaxCellsPerFrame });
        AddTimingCommand = new RelayCommand(() =>
        {
            EditAnimation("timings", a => a.Timings.Add(new AnimationTiming { Frame = _frame }));
            ShowTimings();
        }, () => CurrentAnimation is { Timings.Count: < BattleAnimation.MaxTimings });
        PlayCommand = new RelayCommand(Play, () => CurrentAnimation is not null);
    }

    private void RefreshAnimationPage()
    {
        AnimationList.Clamp();
        List<Choice<string?>> sheets = [new Choice<string?>(null, "(none)"), .. _folder.FindImages((w, h) =>
            w % BattleAnimation.CellSize == 0 && h % BattleAnimation.CellSize == 0 && w > 0 && h > 0 &&
            w / BattleAnimation.CellSize * (h / BattleAnimation.CellSize) <= BattleAnimation.MaxCells).Select(p => new Choice<string?>(p, p))];
        if (!sheets.SequenceEqual(_sheetChoices))
        {
            _sheetChoices = sheets;
            OnPropertyChanged(nameof(SheetChoices));
        }
    }

    private void UpdateAnimationLabels()
    {
        Replace(AnimationList.Labels, Db.Animations.Select((a, n) => Invariant($"{n + 1:D3}: {a.Name}")));
        AnimationChoices = [new Choice<int>(0, "(none)"), .. Db.Animations.Select((a, n) => new Choice<int>(n + 1, Invariant($"{n + 1:D3}: {a.Name}")))];
        Notify(nameof(AnimationChoices), nameof(SkillAnimationChoice), nameof(ItemAnimationChoice));
        AnimationList.Raise();
    }

    private void EditAnimation(string what, Action<BattleAnimation> change)
    {
        if (CurrentAnimation is { } animation)
        {
            Change(Invariant($"{what} of animation {AnimationList.Id}"), () => change(animation));
        }
    }

    private void EditFrames(string what, Action<BattleAnimation> change, int select)
    {
        EditAnimation(what, change);
        _frame = Math.Clamp(select, 0, (CurrentAnimation?.Frames.Count ?? 1) - 1);
        ShowFrames();
    }

    private void ShowAnimation()
    {
        StopPlaying();
        _frame = Math.Clamp(_frame, 0, Math.Max(0, (CurrentAnimation?.Frames.Count ?? 1) - 1));
        Notify(nameof(HasAnimation), nameof(AnimationName), nameof(SheetChoice), nameof(AnimationSpeed), nameof(PositionChoice),
            nameof(SheetInfo));
        ShowFrames();
        ShowTimings();
        AnimationList.Raise();
        PlayCommand.RaiseCanExecuteChanged();
        AddTimingCommand.RaiseCanExecuteChanged();
    }

    public string AnimationName
    {
        get => CurrentAnimation?.Name ?? string.Empty;
        set
        {
            EditAnimation("name", a => a.Name = value);
            UpdateAnimationLabels();
        }
    }

    public IReadOnlyList<Choice<string?>> SheetChoices => _sheetChoices;

    public Choice<string?>? SheetChoice
    {
        get => _sheetChoices.FirstOrDefault(c => c.Value == CurrentAnimation?.Sheet);
        set
        {
            if (value is not null && CurrentAnimation is { } a && a.Sheet != value.Value)
            {
                EditAnimation("sheet", x => x.Sheet = value.Value);
                Notify(nameof(SheetInfo));
                ShowFrame();
            }
        }
    }

    public string SheetInfo => Picture(CurrentAnimation?.Sheet) is { } sheet
        ? Invariant($"{sheet.Width / BattleAnimation.CellSize * (sheet.Height / BattleAnimation.CellSize)} cells of {BattleAnimation.CellSize}×{BattleAnimation.CellSize}, numbered from 0 left to right, top to bottom.")
        : Invariant($"A PNG with up to {BattleAnimation.MaxCells} cells of {BattleAnimation.CellSize}×{BattleAnimation.CellSize} pixels in 15 colors and transparency.");

    public decimal AnimationSpeed
    {
        get => CurrentAnimation?.Speed ?? 4;
        set => EditAnimation("speed", a => a.Speed = (int)value);
    }

    private static readonly IReadOnlyList<Choice<AnimationPosition>> PositionList =
        [new(AnimationPosition.Target, "On the target (the side's middle for all)"), new(AnimationPosition.Screen, "In the enemies' middle")];

    public IReadOnlyList<Choice<AnimationPosition>> Positions => PositionList;

    public Choice<AnimationPosition>? PositionChoice
    {
        get => PositionList.FirstOrDefault(p => p.Value == CurrentAnimation?.Position);
        set
        {
            if (value is not null)
            {
                EditAnimation("position", a => a.Position = value.Value);
            }
        }
    }

    // --- frames ---

    public ObservableCollection<string> FrameLabels { get; } = [];

    private AnimationFrame? CurrentFrame => CurrentAnimation?.Frames is { } frames && _frame < frames.Count ? frames[_frame] : null;

    public int SelectedFrame
    {
        get => _frame;
        set
        {
            if (!Loading && value >= 0 && value < (CurrentAnimation?.Frames.Count ?? 0) && value != _frame)
            {
                _frame = value;
                ResetMerge();
                ShowFrame();
            }
        }
    }

    private void ShowFrames()
    {
        var labels = CurrentAnimation?.Frames.Select((f, n) => Invariant($"Frame {n + 1}: {f.Cells.Count} cell(s)")).ToList() ?? [];
        Replace(FrameLabels, labels);
        OnPropertyChanged(nameof(SelectedFrame));
        ShowFrame();
        foreach (var command in new[] { AddFrameCommand, CopyFrameCommand, RemoveFrameCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }

    public IReadOnlyList<AnimationCellRow> CellRows { get; private set; } = [];

    private void ShowFrame()
    {
        CellRows = CurrentFrame is { } frame ? [.. Enumerable.Range(0, frame.Cells.Count).Select(i => new AnimationCellRow(this, i))] : [];
        Notify(nameof(CellRows), nameof(FrameInfo), nameof(Preview));
        AddCellCommand.RaiseCanExecuteChanged();
        if (CurrentAnimation is { } animation && _frame < FrameLabels.Count)
        {
            FrameLabels[_frame] = Invariant($"Frame {_frame + 1}: {animation.Frames[_frame].Cells.Count} cell(s)");
            OnPropertyChanged(nameof(SelectedFrame));
        }
    }

    internal AnimationCell? Cell(int index) => CurrentFrame?.Cells is { } cells && index < cells.Count ? cells[index] : null;

    internal void EditCell(int index, string what, Action<AnimationCell> change)
    {
        var frame = _frame;
        EditAnimation(Invariant($"frame {frame + 1} cell {index + 1} {what}"), a => change(a.Frames[frame].Cells[index]));
        Notify(nameof(FrameInfo), nameof(Preview));
    }

    internal void RemoveCell(int index)
    {
        var frame = _frame;
        EditAnimation("cells", a => a.Frames[frame].Cells.RemoveAt(index));
        ShowFrame();
    }

    /// <summary>How many cells cross the busiest line (the PPU shows at most 8 there).</summary>
    public string FrameInfo
    {
        get
        {
            if (CurrentFrame is not { Cells.Count: > 0 } frame)
            {
                return "An empty frame shows nothing.";
            }
            var (line, count) = BattleAnimation.BusiestLine(frame);
            return count > BattleAnimation.MaxCellsPerLine
                ? Invariant($"⚠ {count} cells cross the line {line} px from the middle; the PPU shows at most {BattleAnimation.MaxCellsPerLine} (34 sprite tiles per line).")
                : Invariant($"At most {count} of {BattleAnimation.MaxCellsPerLine} cells cross a line.");
        }
    }

    /// <summary>The selected frame (or the one being played) over the battle area.</summary>
    public WriteableBitmap? Preview
    {
        get
        {
            if (CurrentAnimation is not { } animation)
            {
                return null;
            }
            var index = _previewFrame >= 0 ? _previewFrame : _frame;
            var frame = index < animation.Frames.Count ? animation.Frames[index] : new AnimationFrame();
            var image = AnimationPreview.Render(Picture(animation.Sheet), frame);
            return PixelImages.ToBitmap(PixelImages.ToSnesPixels(image), image.Width, image.Height);
        }
    }

    /// <summary>Plays the animation in the preview once, at its speed (60 frames per second).</summary>
    private void Play()
    {
        StopPlaying();
        if (CurrentAnimation is not { } animation)
        {
            return;
        }
        _previewFrame = 0;
        _player = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(1, animation.Speed) / 60.0) };
        _player.Tick += (_, _) =>
        {
            if (++_previewFrame >= (CurrentAnimation?.Frames.Count ?? 0))
            {
                StopPlaying();
            }
            OnPropertyChanged(nameof(Preview));
        };
        _player.Start();
        OnPropertyChanged(nameof(Preview));
    }

    private void StopPlaying()
    {
        _player?.Stop();
        _player = null;
        _previewFrame = -1;
    }

    // --- timings ---

    public IReadOnlyList<AnimationTimingRow> TimingRows { get; private set; } = [];

    internal IReadOnlyList<Choice<string?>> SoundChoices => [new Choice<string?>(null, "(no sound)"), .. _folder.SoundEffects.Keys.Select(k => new Choice<string?>(k, k))];

    private void ShowTimings()
    {
        TimingRows = CurrentAnimation is { } a ? [.. Enumerable.Range(0, a.Timings.Count).Select(i => new AnimationTimingRow(this, i))] : [];
        OnPropertyChanged(nameof(TimingRows));
        AddTimingCommand.RaiseCanExecuteChanged();
    }

    internal AnimationTiming? Timing(int index) => CurrentAnimation?.Timings is { } list && index < list.Count ? list[index] : null;

    internal int FrameCount => CurrentAnimation?.Frames.Count ?? 1;

    internal void EditTiming(int index, string what, Action<AnimationTiming> change) =>
        EditAnimation(Invariant($"timing {index + 1} {what}"), a => change(a.Timings[index]));

    internal void RemoveTiming(int index)
    {
        EditAnimation("timings", a => a.Timings.RemoveAt(index));
        ShowTimings();
    }

    // --- skills and items use them ---

    public Choice<int>? SkillAnimationChoice
    {
        get => AnimationChoices.FirstOrDefault(c => c.Value == CurrentSkill?.Animation);
        set
        {
            if (value is not null && CurrentSkill is { } skill && skill.Animation != value.Value)
            {
                EditSkill("animation", s => s.Animation = value.Value);
            }
        }
    }

    public Choice<int>? ItemAnimationChoice
    {
        get => AnimationChoices.FirstOrDefault(c => c.Value == CurrentItem?.Animation);
        set
        {
            if (value is not null && CurrentItem is { } item && item.Animation != value.Value)
            {
                EditItem("animation", i => i.Animation = value.Value);
            }
        }
    }

    public bool HasItemAnimation => CurrentItem?.Kind is ItemKind.Medicine or ItemKind.Weapon;
}

/// <summary>A cell of the selected frame: which cell of the sheet, its offset and flips.</summary>
public sealed class AnimationCellRow(DatabaseViewModel owner, int index) : ViewModelBase
{
    public string Label => Invariant($"{index + 1}.");

    private AnimationCell Cell => owner.Cell(index) ?? new AnimationCell();

    public decimal CellNumber { get => Cell.Cell; set => owner.EditCell(index, "cell", c => c.Cell = (int)value); }

    public decimal X { get => Cell.X; set => owner.EditCell(index, "x", c => c.X = (int)value); }

    public decimal Y { get => Cell.Y; set => owner.EditCell(index, "y", c => c.Y = (int)value); }

    public bool FlipX { get => Cell.FlipX; set => owner.EditCell(index, "flip", c => c.FlipX = value); }

    public bool FlipY { get => Cell.FlipY; set => owner.EditCell(index, "flip", c => c.FlipY = value); }

    public RelayCommand RemoveCommand => new(() => owner.RemoveCell(index));
}

/// <summary>A timing: a sound effect and a flash when a frame begins.</summary>
public sealed class AnimationTimingRow(DatabaseViewModel owner, int index) : ViewModelBase
{
    private AnimationTiming Timing => owner.Timing(index) ?? new AnimationTiming();

    public decimal Frame { get => Timing.Frame + 1; set => owner.EditTiming(index, "frame", t => t.Frame = (int)value - 1); }

    public decimal MaxFrame => owner.FrameCount;

    public IReadOnlyList<Choice<string?>> Sounds => owner.SoundChoices;

    public Choice<string?>? SoundChoice
    {
        get => Sounds.FirstOrDefault(s => s.Value == Timing.Sound);
        set
        {
            if (value is not null && value.Value != Timing.Sound)
            {
                owner.EditTiming(index, "sound", t => t.Sound = value.Value);
            }
        }
    }

    public static IReadOnlyList<Choice<AnimationFlash>> Flashes { get; } =
        [new(AnimationFlash.None, "No flash"), new(AnimationFlash.Target, "Target blinks"), new(AnimationFlash.Screen, "Screen flash")];

    public Choice<AnimationFlash>? FlashChoice
    {
        get => Flashes.FirstOrDefault(f => f.Value == Timing.Flash);
        set
        {
            if (value is not null && value.Value != Timing.Flash)
            {
                owner.EditTiming(index, "flash", t => t.Flash = value.Value);
                OnPropertyChanged(nameof(IsScreen));
            }
        }
    }

    public bool IsScreen => Timing.Flash == AnimationFlash.Screen;

    public decimal Red { get => Timing.Red; set => owner.EditTiming(index, "red", t => t.Red = (int)value); }

    public decimal Green { get => Timing.Green; set => owner.EditTiming(index, "green", t => t.Green = (int)value); }

    public decimal Blue { get => Timing.Blue; set => owner.EditTiming(index, "blue", t => t.Blue = (int)value); }

    public decimal Duration { get => Timing.Duration; set => owner.EditTiming(index, "duration", t => t.Duration = (int)value); }

    public RelayCommand RemoveCommand => new(() => owner.RemoveTiming(index));
}
