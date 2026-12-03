// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using RetroForge.Compiler.Text;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;
using static System.FormattableString;

namespace RetroForge.App.ViewModels;

/// <summary>
/// The dialog of one event command. Editors work on their own fields and
/// build a new command on OK; block commands keep their nested command lists.
/// </summary>
public abstract class CommandEditorViewModel(EventEditorContext context, string title) : ViewModelBase
{
    public EventEditorContext Context => context;
    public string Title => title;

    /// <summary>Why OK is not possible, or null.</summary>
    public virtual string? Problem => null;

    /// <summary>Something to know before pressing OK (e.g. commands that will be removed), or null.</summary>
    public virtual string? Warning => null;

    public bool IsValid => Problem is null;
    public bool HasWarning => Warning is not null;

    public abstract EventCommand Build();

    protected void Validate()
    {
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(IsValid));
        OnPropertyChanged(nameof(Warning));
        OnPropertyChanged(nameof(HasWarning));
    }

    protected static Choice<T>? Find<T>(IEnumerable<Choice<T>> choices, T value) =>
        choices.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value));
}

public static class CommandEditors
{
    /// <summary>The dialog for a command, or null for commands without parameters.</summary>
    public static CommandEditorViewModel? For(EventCommand command, EventEditorContext context) => command switch
    {
        ShowText c => new TextEditorViewModel(context, c),
        ShowChoices c => new ChoicesEditorViewModel(context, c),
        IfCommand c => new IfEditorViewModel(context, c),
        WaitCommand c => new WaitEditorViewModel(context, c),
        SetSwitch c => new SwitchEditorViewModel(context, c),
        SetVariable c => new VariableEditorViewModel(context, c),
        SetSelfSwitch c => new SelfSwitchEditorViewModel(context, c),
        Teleport c => new TeleportEditorViewModel(context, c),
        MoveRoute c => new MoveRouteEditorViewModel(context, c.Steps, c),
        SetEventPosition c => new EventPositionEditorViewModel(context, c),
        FadeScreen c => new FadeEditorViewModel(context, c),
        PlayMusic c => new PlayMusicEditorViewModel(context, c),
        FadeOutMusic c => new FadeMusicEditorViewModel(context, c),
        PlaySound c => new PlaySoundEditorViewModel(context, c),
        Comment c => new CommentEditorViewModel(context, c),
        _ => null,
    };

    public static IReadOnlyList<Choice<bool>> OnOff { get; } = [new(true, "ON"), new(false, "OFF")];

    public static IReadOnlyList<Choice<string>> SelfSwitches { get; } =
        [.. SystemData.SelfSwitches.Select(s => new Choice<string>(s, s))];

    public static IReadOnlyList<Choice<Facing>> Facings { get; } =
        [new(Facing.Down, "Down"), new(Facing.Left, "Left"), new(Facing.Right, "Right"), new(Facing.Up, "Up")];
}

// --- Show text -------------------------------------------------------------------------------

public sealed class TextEditorViewModel : CommandEditorViewModel
{
    private string _text;
    private string? _problem;
    private string _previewInfo = string.Empty;

    public TextEditorViewModel(EventEditorContext context, ShowText command) : base(context, "Show text")
    {
        _text = CommandDescriber.ToEditorText(command.Text);
        UpdatePreview();
    }

    public string Text
    {
        get => _text;
        set
        {
            if (SetField(ref _text, value))
            {
                UpdatePreview();
            }
        }
    }

    public ObservableCollection<WriteableBitmap> Pages { get; } = [];
    public double PreviewWidth => TextPreview.PageWidth * 2;
    public double PreviewHeight => TextPreview.PageHeight * 2;

    public string PreviewInfo
    {
        get => _previewInfo;
        private set => SetField(ref _previewInfo, value);
    }

    public override string? Problem => _problem;

    public override EventCommand Build() => new ShowText { Text = CommandDescriber.FromEditorText(_text) };

    private void UpdatePreview()
    {
        foreach (var page in Pages)
        {
            page.Dispose();
        }
        Pages.Clear();
        var text = CommandDescriber.FromEditorText(_text);
        _problem = text.Trim().Length == 0 ? "Write the message." : null;
        if (Context.Text is { } preview)
        {
            var errors = new List<string>();
            if (preview.Encode(text, errors) is { } message)
            {
                foreach (var page in preview.Render(message))
                {
                    Pages.Add(page);
                }
            }
            _problem ??= errors.FirstOrDefault();
        }
        PreviewInfo = Pages.Count switch
        {
            0 => "No preview (the font or window skin cannot be loaded).",
            1 => "1 page – exactly as the game shows it.",
            _ => Invariant($"{Pages.Count} pages – exactly as the game shows them; the player presses A between pages."),
        };
        Validate();
    }
}

// --- Show choices ----------------------------------------------------------------------------

public sealed class ChoicesEditorViewModel : CommandEditorViewModel
{
    private readonly ShowChoices _original;
    private readonly string[] _options = new string[ShowChoices.MaxOptions];
    private int _cancel;

    public ChoicesEditorViewModel(EventEditorContext context, ShowChoices command) : base(context, "Show choices")
    {
        _original = command;
        for (var i = 0; i < _options.Length; i++)
        {
            _options[i] = i < command.Options.Count ? command.Options[i].Text : string.Empty;
        }
        _cancel = command.Cancel;
        CancelChoices =
        [
            new(-1, "B does nothing"),
            .. Enumerable.Range(0, ShowChoices.MaxOptions).Select(i => new Choice<int>(i, Invariant($"B chooses option {i + 1}"))),
        ];
    }

    public string Option1 { get => _options[0]; set => SetOption(0, value); }
    public string Option2 { get => _options[1]; set => SetOption(1, value); }
    public string Option3 { get => _options[2]; set => SetOption(2, value); }
    public string Option4 { get => _options[3]; set => SetOption(3, value); }

    public IReadOnlyList<Choice<int>> CancelChoices { get; }

    public Choice<int>? Cancel
    {
        get => Find(CancelChoices, _cancel);
        set
        {
            if (value is not null && value.Value != _cancel)
            {
                _cancel = value.Value;
                OnPropertyChanged();
                Validate();
            }
        }
    }

    public override string? Problem
    {
        get
        {
            var filled = _options.Count(o => o.Trim().Length > 0);
            if (filled < 2)
            {
                return "Fill in at least two options.";
            }
            if (_cancel >= 0 && _options[_cancel].Trim().Length == 0)
            {
                return Invariant($"Option {_cancel + 1} is empty; B cannot choose it.");
            }
            if (Context.Text is { } preview)
            {
                const int CursorWidth = 12;
                var limit = TextLayout.LineWidth - CursorWidth;
                for (var i = 0; i < _options.Length; i++)
                {
                    var width = preview.Width(_options[i].Trim());
                    if (width > limit)
                    {
                        return Invariant($"Option {i + 1} is {width} pixels wide; an option can be at most {limit}.");
                    }
                }
            }
            return null;
        }
    }

    public override string? Warning
    {
        get
        {
            var lost = Enumerable.Range(0, _original.Options.Count)
                .Where(i => _options[i].Trim().Length == 0 && _original.Options[i].Commands.Count > 0)
                .Select(i => Invariant($"{i + 1}"))
                .ToList();
            return lost.Count == 0 ? null : $"The commands of option {string.Join(", ", lost)} will be removed.";
        }
    }

    public override EventCommand Build()
    {
        var result = new ShowChoices();
        for (var i = 0; i < _options.Length; i++)
        {
            var text = _options[i].Trim();
            if (text.Length == 0)
            {
                continue;
            }
            if (i == _cancel)
            {
                result.Cancel = result.Options.Count;
            }
            result.Options.Add(new ChoiceOption
            {
                Text = text,
                Commands = i < _original.Options.Count ? _original.Options[i].Commands : [],
            });
        }
        return result;
    }

    private void SetOption(int index, string value)
    {
        if (_options[index] != value)
        {
            _options[index] = value;
            OnPropertyChanged(Invariant($"Option{index + 1}"));
            Validate();
        }
    }
}

// --- Values used by several dialogs ------------------------------------------------------------

/// <summary>A constant, a variable, a random number or a game value.</summary>
public sealed class OperandEditor : ViewModelBase
{
    private readonly Action _changed;
    private OperandKind _kind;
    private decimal _value;
    private int _variable;
    private decimal _min;
    private decimal _max;

    public OperandEditor(EventEditorContext context, Operand operand, Action changed)
    {
        _changed = changed;
        _kind = operand.Kind;
        _value = operand.Kind == OperandKind.Constant ? operand.Value : 0;
        _variable = operand.Kind == OperandKind.Variable ? Math.Max(1, operand.Value) : 1;
        _min = operand.Kind == OperandKind.Random ? operand.Value : 1;
        _max = operand.Kind == OperandKind.Random ? operand.Max : 6;
        Variables = context.Variables(_variable);
    }

    public static IReadOnlyList<Choice<OperandKind>> Kinds { get; } =
    [
        new(OperandKind.Constant, "Number"),
        new(OperandKind.Variable, "Variable"),
        new(OperandKind.Random, "Random number"),
        new(OperandKind.PlayerX, "Player X"),
        new(OperandKind.PlayerY, "Player Y"),
        new(OperandKind.PlayerFacing, "Player facing (0 down, 1 left, 2 right, 3 up)"),
        new(OperandKind.MapIndex, "Map index"),
    ];

    public IReadOnlyList<Choice<OperandKind>> KindChoices => Kinds;
    public IReadOnlyList<Choice<int>> Variables { get; }

    public Choice<OperandKind>? Kind
    {
        get => Kinds.FirstOrDefault(k => k.Value == _kind);
        set
        {
            if (value is not null && value.Value != _kind)
            {
                _kind = value.Value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsConstant));
                OnPropertyChanged(nameof(IsVariable));
                OnPropertyChanged(nameof(IsRandom));
                _changed();
            }
        }
    }

    public bool IsConstant => _kind == OperandKind.Constant;
    public bool IsVariable => _kind == OperandKind.Variable;
    public bool IsRandom => _kind == OperandKind.Random;

    public decimal Value { get => _value; set => Set(ref _value, value); }
    public decimal Min { get => _min; set => Set(ref _min, value); }
    public decimal Max { get => _max; set => Set(ref _max, value); }

    public Choice<int>? Variable
    {
        get => Variables.FirstOrDefault(v => v.Value == _variable);
        set
        {
            if (value is not null && value.Value != _variable)
            {
                _variable = value.Value;
                OnPropertyChanged();
                _changed();
            }
        }
    }

    public bool IsConstantZero => _kind == OperandKind.Constant && _value == 0;

    public string? Problem => _kind == OperandKind.Random && _min > _max
        ? "The random number's minimum is larger than its maximum."
        : null;

    public Operand Build() => _kind switch
    {
        OperandKind.Constant => new Operand { Kind = _kind, Value = (int)_value },
        OperandKind.Variable => new Operand { Kind = _kind, Value = _variable },
        OperandKind.Random => new Operand { Kind = _kind, Value = (int)_min, Max = (int)_max },
        _ => new Operand { Kind = _kind },
    };

    private void Set(ref decimal field, decimal value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (SetField(ref field, value, name))
        {
            _changed();
        }
    }
}

// --- Conditional branch ------------------------------------------------------------------------

public enum ConditionKind
{
    Switch,
    Variable,
    SelfSwitch,
    Facing,
}

public sealed class IfEditorViewModel : CommandEditorViewModel
{
    private readonly IfCommand _original;
    private ConditionKind _kind;
    private int _switch = 1;
    private bool _switchOn = true;
    private int _variable = 1;
    private Comparison _compare = Comparison.Equal;
    private string _self = "A";
    private bool _selfOn = true;
    private Facing _facing;                     // down
    private bool _hasElse;

    public IfEditorViewModel(EventEditorContext context, IfCommand command) : base(context, "Conditional branch")
    {
        _original = command;
        var operand = new Operand();
        switch (command.Condition)
        {
            case SwitchCondition s:
                (_kind, _switch, _switchOn) = (ConditionKind.Switch, s.Id, s.On);
                break;
            case VariableCondition v:
                (_kind, _variable, _compare, operand) = (ConditionKind.Variable, v.Id, v.Compare, v.Operand);
                break;
            case SelfSwitchCondition s:
                (_kind, _self, _selfOn) = (ConditionKind.SelfSwitch, s.Name, s.On);
                break;
            case FacingCondition f:
                (_kind, _facing) = (ConditionKind.Facing, f.Facing);
                break;
        }
        _hasElse = command.Else is not null;
        Switches = context.Switches(_switch);
        Variables = context.Variables(_variable);
        Operand = new OperandEditor(context, operand, Validate);
    }

    public IReadOnlyList<Choice<int>> Switches { get; }
    public IReadOnlyList<Choice<int>> Variables { get; }
    public OperandEditor Operand { get; }
    public IReadOnlyList<Choice<bool>> OnOff => CommandEditors.OnOff;
    public IReadOnlyList<Choice<string>> SelfSwitches => CommandEditors.SelfSwitches;
    public IReadOnlyList<Choice<Facing>> Facings => CommandEditors.Facings;

    public static IReadOnlyList<Choice<Comparison>> Comparisons { get; } =
        [.. Enum.GetValues<Comparison>().Select(c => new Choice<Comparison>(c, CommandDescriber.ComparisonSymbol(c)))];

    public IReadOnlyList<Choice<Comparison>> ComparisonChoices => Comparisons;

    public bool IsSwitch { get => _kind == ConditionKind.Switch; set => SetKind(ConditionKind.Switch, value); }
    public bool IsVariable { get => _kind == ConditionKind.Variable; set => SetKind(ConditionKind.Variable, value); }
    public bool IsSelfSwitch { get => _kind == ConditionKind.SelfSwitch; set => SetKind(ConditionKind.SelfSwitch, value); }
    public bool IsFacing { get => _kind == ConditionKind.Facing; set => SetKind(ConditionKind.Facing, value); }

    public Choice<int>? Switch { get => Find(Switches, _switch); set => Set(ref _switch, value); }
    public Choice<bool>? SwitchOn { get => Find(OnOff, _switchOn); set => Set(ref _switchOn, value); }
    public Choice<int>? Variable { get => Find(Variables, _variable); set => Set(ref _variable, value); }
    public Choice<Comparison>? Compare { get => Find(Comparisons, _compare); set => Set(ref _compare, value); }
    public Choice<string>? SelfSwitch { get => Find(SelfSwitches, _self); set => Set(ref _self!, value); }
    public Choice<bool>? SelfOn { get => Find(OnOff, _selfOn); set => Set(ref _selfOn, value); }
    public Choice<Facing>? Facing { get => Find(Facings, _facing); set => Set(ref _facing, value); }

    public bool HasElse
    {
        get => _hasElse;
        set
        {
            if (SetField(ref _hasElse, value))
            {
                Validate();
            }
        }
    }

    public override string? Problem => IsVariable ? Operand.Problem : null;

    public override string? Warning => !_hasElse && _original.Else is { Count: > 0 } removed
        ? Invariant($"The else branch and its {removed.Count} command(s) will be removed.")
        : null;

    public override EventCommand Build() => new IfCommand
    {
        Condition = _kind switch
        {
            ConditionKind.Switch => new SwitchCondition { Id = _switch, On = _switchOn },
            ConditionKind.Variable => new VariableCondition { Id = _variable, Compare = _compare, Operand = Operand.Build() },
            ConditionKind.SelfSwitch => new SelfSwitchCondition { Name = _self, On = _selfOn },
            _ => new FacingCondition { Facing = _facing },
        },
        Then = _original.Then,
        Else = _hasElse ? _original.Else ?? [] : null,
    };

    private void SetKind(ConditionKind kind, bool on)
    {
        if (on && _kind != kind)
        {
            _kind = kind;
            OnPropertyChanged(nameof(IsSwitch));
            OnPropertyChanged(nameof(IsVariable));
            OnPropertyChanged(nameof(IsSelfSwitch));
            OnPropertyChanged(nameof(IsFacing));
            Validate();
        }
    }

    private void Set<T>(ref T field, Choice<T>? choice, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (choice is not null && SetField(ref field, choice.Value, name))
        {
            Validate();
        }
    }
}

// --- Simple commands -----------------------------------------------------------------------------

public sealed class WaitEditorViewModel(EventEditorContext context, WaitCommand command) : CommandEditorViewModel(context, "Wait")
{
    private decimal _frames = command.Frames;

    public decimal Frames
    {
        get => _frames;
        set
        {
            if (SetField(ref _frames, value))
            {
                OnPropertyChanged(nameof(Seconds));
            }
        }
    }

    public string Seconds => Invariant($"= {_frames / 60m:0.##} seconds (60 frames per second; 50 on PAL consoles)");

    public override EventCommand Build() => new WaitCommand { Frames = (int)_frames };
}

public sealed class SwitchEditorViewModel : CommandEditorViewModel
{
    private int _id;
    private SwitchValue _value;

    public SwitchEditorViewModel(EventEditorContext context, SetSwitch command) : base(context, "Control switch")
    {
        (_id, _value) = (command.Id, command.Value);
        Switches = context.Switches(_id);
    }

    public IReadOnlyList<Choice<int>> Switches { get; }

    public static IReadOnlyList<Choice<SwitchValue>> Values { get; } =
        [new(SwitchValue.On, "ON"), new(SwitchValue.Off, "OFF"), new(SwitchValue.Toggle, "Toggle (ON ↔ OFF)")];

    public IReadOnlyList<Choice<SwitchValue>> ValueChoices => Values;

    public Choice<int>? Switch
    {
        get => Find(Switches, _id);
        set => _id = value?.Value ?? _id;
    }

    public Choice<SwitchValue>? Value
    {
        get => Find(Values, _value);
        set => _value = value?.Value ?? _value;
    }

    public override EventCommand Build() => new SetSwitch { Id = _id, Value = _value };
}

public sealed class VariableEditorViewModel : CommandEditorViewModel
{
    private int _id;
    private VariableOperation _operation;

    public VariableEditorViewModel(EventEditorContext context, SetVariable command) : base(context, "Control variable")
    {
        (_id, _operation) = (command.Id, command.Operation);
        Variables = context.Variables(_id);
        Operand = new OperandEditor(context, command.Operand, Validate);
    }

    public IReadOnlyList<Choice<int>> Variables { get; }
    public OperandEditor Operand { get; }

    public static IReadOnlyList<Choice<VariableOperation>> Operations { get; } =
    [
        new(VariableOperation.Set, "= Set to"),
        new(VariableOperation.Add, "+= Add"),
        new(VariableOperation.Subtract, "-= Subtract"),
        new(VariableOperation.Multiply, "*= Multiply by"),
        new(VariableOperation.Divide, "/= Divide by"),
        new(VariableOperation.Modulo, "%= Remainder of division by"),
    ];

    public IReadOnlyList<Choice<VariableOperation>> OperationChoices => Operations;

    public Choice<int>? Variable
    {
        get => Find(Variables, _id);
        set => _id = value?.Value ?? _id;
    }

    public Choice<VariableOperation>? Operation
    {
        get => Find(Operations, _operation);
        set
        {
            if (value is not null && value.Value != _operation)
            {
                _operation = value.Value;
                Validate();
            }
        }
    }

    public override string? Problem =>
        _operation is VariableOperation.Divide or VariableOperation.Modulo && Operand.IsConstantZero
            ? "Division by zero."
            : Operand.Problem;

    public override EventCommand Build() => new SetVariable { Id = _id, Operation = _operation, Operand = Operand.Build() };
}

public sealed class SelfSwitchEditorViewModel(EventEditorContext context, SetSelfSwitch command)
    : CommandEditorViewModel(context, "Control self switch")
{
    private string _name = command.Name;
    private bool _on = command.On;

    public IReadOnlyList<Choice<string>> Names => CommandEditors.SelfSwitches;
    public IReadOnlyList<Choice<bool>> OnOff => CommandEditors.OnOff;

    public Choice<string>? Name
    {
        get => Find(Names, _name);
        set => _name = value?.Value ?? _name;
    }

    public Choice<bool>? On
    {
        get => Find(OnOff, _on);
        set => _on = value?.Value ?? _on;
    }

    public override EventCommand Build() => new SetSelfSwitch { Name = _name, On = _on };
}

public sealed class TeleportEditorViewModel : CommandEditorViewModel
{
    private string _map;
    private decimal _x;
    private decimal _y;
    private Facing? _facing;

    public TeleportEditorViewModel(EventEditorContext context, Teleport command) : base(context, "Teleport")
    {
        (_map, _x, _y, _facing) = (command.Map, command.X, command.Y, command.Facing);
        Maps = context.Maps();
    }

    public IReadOnlyList<Choice<string>> Maps { get; }

    public static IReadOnlyList<Choice<Facing?>> FacingChoices { get; } =
        [new(null, "Keep the facing"), .. CommandEditors.Facings.Select(f => new Choice<Facing?>(f.Value, f.Label))];

    public IReadOnlyList<Choice<Facing?>> Facings => FacingChoices;

    public Choice<string>? Map
    {
        get => Find(Maps, _map);
        set
        {
            if (value is not null && value.Value != _map)
            {
                _map = value.Value;
                OnPropertyChanged(nameof(MaxX));
                OnPropertyChanged(nameof(MaxY));
                Validate();
            }
        }
    }

    public decimal X { get => _x; set { if (SetField(ref _x, value)) Validate(); } }
    public decimal Y { get => _y; set { if (SetField(ref _y, value)) Validate(); } }
    public decimal MaxX => (Target?.Width ?? GameMap.MaxSide) - 1;
    public decimal MaxY => (Target?.Height ?? GameMap.MaxSide) - 1;

    public Choice<Facing?>? Facing
    {
        get => Find(FacingChoices, _facing);
        set => _facing = value is null ? _facing : value.Value;
    }

    public override string? Problem => Target switch
    {
        null => "Choose a map.",
        { } map when !map.Contains((int)_x, (int)_y) => Invariant($"({_x}, {_y}) is outside the map ({map.Width}×{map.Height})."),
        _ => null,
    };

    public override EventCommand Build() => new Teleport { Map = _map, X = (int)_x, Y = (int)_y, Facing = _facing };

    private GameMap? Target => Context.Folder.Maps.GetValueOrDefault(_map);
}

public sealed class EventPositionEditorViewModel : CommandEditorViewModel
{
    private int _target;
    private decimal _x;
    private decimal _y;

    public EventPositionEditorViewModel(EventEditorContext context, SetEventPosition command) : base(context, "Set event position")
    {
        (_target, _x, _y) = (command.Target, command.X, command.Y);
        Targets = context.Targets(allowPlayer: false);
    }

    public IReadOnlyList<Choice<int>> Targets { get; }

    public Choice<int>? Target
    {
        get => Find(Targets, _target);
        set => _target = value?.Value ?? _target;
    }

    public decimal X { get => _x; set { if (SetField(ref _x, value)) Validate(); } }
    public decimal Y { get => _y; set { if (SetField(ref _y, value)) Validate(); } }
    public decimal MaxX => Context.Map.Width - 1;
    public decimal MaxY => Context.Map.Height - 1;

    public override string? Problem => Context.Map.Contains((int)_x, (int)_y)
        ? null
        : Invariant($"({_x}, {_y}) is outside the map ({Context.Map.Width}×{Context.Map.Height}).");

    public override EventCommand Build() => new SetEventPosition { Target = _target, X = (int)_x, Y = (int)_y };
}

public sealed class FadeEditorViewModel(EventEditorContext context, FadeScreen command) : CommandEditorViewModel(context, "Fade screen")
{
    private bool _out = command.Out;

    public bool IsOut { get => _out; set { if (value) _out = true; } }
    public bool IsIn { get => !_out; set { if (value) _out = false; } }
    public decimal Frames { get; set; } = command.Frames;

    public override EventCommand Build() => new FadeScreen { Out = _out, Frames = (int)Frames };
}

// --- Sound ---------------------------------------------------------------------------------------

public sealed class PlayMusicEditorViewModel : CommandEditorViewModel
{
    private string? _song;

    public PlayMusicEditorViewModel(EventEditorContext context, PlayMusic command) : base(context, "Play music")
    {
        _song = command.Song;
        Songs = [new Choice<string?>(null, "(stop the music)"), .. context.Folder.Songs.Keys.Select(k => new Choice<string?>(k, k))];
    }

    public IReadOnlyList<Choice<string?>> Songs { get; }

    public Choice<string?>? Song
    {
        get => Find(Songs, _song);
        set
        {
            if (value is not null)
            {
                _song = value.Value;
                Validate();
            }
        }
    }

    public override string? Problem => _song is not null && !Context.Folder.Songs.ContainsKey(_song)
        ? $"The song '{_song}' does not exist (data/songs)."
        : null;

    public override EventCommand Build() => new PlayMusic { Song = _song };
}

public sealed class FadeMusicEditorViewModel(EventEditorContext context, FadeOutMusic command) : CommandEditorViewModel(context, "Fade out music")
{
    public decimal Seconds { get; set; } = (decimal)Math.Clamp(command.Seconds, FadeOutMusic.MinSeconds, FadeOutMusic.MaxSeconds);

    public decimal MinSeconds => (decimal)FadeOutMusic.MinSeconds;
    public decimal MaxSeconds => (decimal)FadeOutMusic.MaxSeconds;

    public override EventCommand Build() => new FadeOutMusic { Seconds = (double)Seconds };
}

public sealed class PlaySoundEditorViewModel : CommandEditorViewModel
{
    private string _sound;

    public PlaySoundEditorViewModel(EventEditorContext context, PlaySound command) : base(context, "Play sound effect")
    {
        _sound = command.Sound;
        Sounds = [.. context.Folder.SoundEffects.Keys.Select(k => new Choice<string>(k, k))];
    }

    public IReadOnlyList<Choice<string>> Sounds { get; }

    public Choice<string>? Sound
    {
        get => Find(Sounds, _sound);
        set
        {
            if (value is not null)
            {
                _sound = value.Value;
                Validate();
            }
        }
    }

    public override string? Problem => Sounds.Count == 0
        ? "The project has no sound effects yet (data/sfx)."
        : Context.Folder.SoundEffects.ContainsKey(_sound) ? null : "Choose a sound effect.";

    public override EventCommand Build() => new PlaySound { Sound = _sound };
}

public sealed class CommentEditorViewModel(EventEditorContext context, Comment command) : CommandEditorViewModel(context, "Comment")
{
    public string Text { get; set; } = command.Text;

    public override EventCommand Build() => new Comment { Text = Text.Replace("\r\n", "\n", StringComparison.Ordinal) };
}

// --- Move route ---------------------------------------------------------------------------------

/// <summary>A step in the route list (a class, so equal steps can be selected one by one).</summary>
public sealed class RouteStepItem(MoveStep step)
{
    public MoveStep Step => step;

    public override string ToString() => CommandDescriber.Step(step);
}

public sealed record StepButton(string Label, RelayCommand Command);

/// <summary>
/// Move route command, or (without a command) the repeated route of an event page.
/// </summary>
public sealed class MoveRouteEditorViewModel : CommandEditorViewModel
{
    private readonly bool _isCommand;
    private int _target;
    private int _selected = -1;
    private bool _repeat;
    private bool _skippable;
    private bool _wait;

    public MoveRouteEditorViewModel(EventEditorContext context, IEnumerable<MoveStep> steps, MoveRoute? command)
        : base(context, command is null ? "Page route (repeats while the page is active)" : "Move route")
    {
        _isCommand = command is not null;
        _target = command?.Target ?? EventTarget.This;
        (_repeat, _skippable, _wait) = command is null ? (false, false, false) : (command.Repeat, command.Skippable, command.Wait);
        foreach (var step in steps)
        {
            Steps.Add(new RouteStepItem(step));
        }
        Targets = context.Targets(allowPlayer: true);
        StepButtons =
        [
            Button("↑ Up", MoveStep.Up), Button("↓ Down", MoveStep.Down), Button("← Left", MoveStep.Left), Button("→ Right", MoveStep.Right),
            Button("Turn ↑", MoveStep.TurnUp), Button("Turn ↓", MoveStep.TurnDown), Button("Turn ←", MoveStep.TurnLeft), Button("Turn →", MoveStep.TurnRight),
            Button("Face player", MoveStep.FacePlayer), Button("Wait 8 frames", MoveStep.Wait),
        ];
        RemoveCommand = new RelayCommand(Remove, () => _selected >= 0 && _selected < Steps.Count);
        ClearCommand = new RelayCommand(() =>
        {
            Steps.Clear();
            SelectedIndex = -1;
            Validate();
        });
    }

    public bool IsCommand => _isCommand;
    public IReadOnlyList<Choice<int>> Targets { get; }
    public ObservableCollection<RouteStepItem> Steps { get; } = [];
    public IReadOnlyList<StepButton> StepButtons { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand ClearCommand { get; }

    public Choice<int>? Target
    {
        get => Find(Targets, _target);
        set => _target = value?.Value ?? _target;
    }

    public int SelectedIndex
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
            {
                RemoveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool Repeat { get => _repeat; set { if (SetField(ref _repeat, value)) Validate(); } }
    public bool Skippable { get => _skippable; set => SetField(ref _skippable, value); }
    public bool Wait { get => _wait; set { if (SetField(ref _wait, value)) Validate(); } }

    public List<MoveStep> StepList => [.. Steps.Select(s => s.Step)];

    public override string? Problem
    {
        get
        {
            if (Steps.Count is < 1 or > 255)
            {
                return Invariant($"A route needs 1-255 steps, not {Steps.Count}.");
            }
            if (_isCommand && _repeat && _wait)
            {
                return "A repeating route never ends, so the event cannot wait for it.";
            }
            return null;
        }
    }

    public override EventCommand Build() => new MoveRoute
    {
        Target = _target,
        Steps = StepList,
        Repeat = _repeat,
        Skippable = _skippable,
        Wait = _wait,
    };

    private StepButton Button(string label, MoveStep step) => new(label, new RelayCommand(() =>
    {
        // after the selected step, or at the end
        var index = _selected >= 0 && _selected < Steps.Count ? _selected + 1 : Steps.Count;
        Steps.Insert(index, new RouteStepItem(step));
        SelectedIndex = index;
        Validate();
    }));

    private void Remove()
    {
        if (_selected < 0 || _selected >= Steps.Count)
        {
            return;
        }
        var index = _selected;
        Steps.RemoveAt(index);
        SelectedIndex = Math.Min(index, Steps.Count - 1);
        Validate();
    }
}
