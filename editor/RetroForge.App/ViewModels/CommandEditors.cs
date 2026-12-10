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
        ChangeGold c => new GoldEditorViewModel(context, c),
        ChangeItems c => new ItemsEditorViewModel(context, c),
        ChangeParty c => new PartyEditorViewModel(context, c),
        ActorAmountCommand c => new ActorAmountEditorViewModel(context, c),
        RecoverAll c => new RecoverEditorViewModel(context, c),
        ChangeEquipment c => new EquipmentEditorViewModel(context, c),
        ChangeState c => new StateEditorViewModel(context, c),
        ChangeSkills c => new SkillsEditorViewModel(context, c),
        ChangeName c => new NameEditorViewModel(context, c),
        MenuAccess c => new MenuAccessEditorViewModel(context, c),
        ShowHud c => new HudEditorViewModel(context, c),
        Shop c => new ShopEditorViewModel(context, c),
        Inn c => new InnEditorViewModel(context, c),
        SaveAccess c => new SaveAccessEditorViewModel(context, c),
        ChangePlayerSpeed c => new PlayerSpeedEditorViewModel(context, c),
        StartBattle c => new BattleEditorViewModel(context, c),
        TintScreen c => new TintEditorViewModel(context, c),
        FlashScreen c => new FlashEditorViewModel(context, c),
        ShakeScreen c => new ShakeEditorViewModel(context, c),
        SetMosaic c => new MosaicEditorViewModel(context, c),
        ScreenTransition c => new TransitionEditorViewModel(context, c),
        SetWeather c => new WeatherEditorViewModel(context, c),
        ChangeBattlerHp c => new BattlerHpEditorViewModel(context, c),
        ChangeBattlerState c => new BattlerStateEditorViewModel(context, c),
        Comment c => new CommentEditorViewModel(context, c),
        _ => null,
    };

    public static IReadOnlyList<Choice<bool>> OnOff { get; } = [new(true, "ON"), new(false, "OFF")];

    public static IReadOnlyList<Choice<string>> SelfSwitches { get; } =
        [.. SystemData.SelfSwitches.Select(s => new Choice<string>(s, s))];

    public static IReadOnlyList<Choice<Facing>> Facings { get; } =
        [new(Facing.Down, "Down"), new(Facing.Left, "Left"), new(Facing.Right, "Right"), new(Facing.Up, "Up")];

    public static IReadOnlyList<Choice<ChangeOperation>> Operations { get; } =
        [new(ChangeOperation.Add, "Increase"), new(ChangeOperation.Remove, "Decrease")];
}

// --- Show text -------------------------------------------------------------------------------

public sealed class TextEditorViewModel : CommandEditorViewModel
{
    private string _text;
    private string? _problem;
    private string _previewInfo = string.Empty;

    private WindowPosition _position;
    private string? _faceSet;
    private int _faceIndex;
    private bool _faceRight;
    private bool _loading = true;

    public TextEditorViewModel(EventEditorContext context, ShowText command) : base(context, "Show text")
    {
        _text = CommandDescriber.ToEditorText(command.Text);
        _position = command.Position;
        (_faceSet, _faceIndex, _faceRight) = command.Face is { } face ? (face.Set, face.Index, face.Right) : (null, 0, false);
        var sets = context.Text?.FaceSets().ToList() ?? [];
        if (_faceSet is { } current && !sets.Contains(current))
        {
            sets.Add(current);
        }
        FaceSetChoices = [new Choice<string?>(null, "(no face)"), .. sets.Select(s => new Choice<string?>(s, s))];
        LoadFaces();
        _loading = false;
        UpdatePreview();
    }

    /// <summary>"(no face)" and the PNGs in assets/faces.</summary>
    public IReadOnlyList<Choice<string?>> FaceSetChoices { get; }

    public Choice<string?>? FaceSetChoice
    {
        get => FaceSetChoices.FirstOrDefault(c => c.Value == _faceSet);
        set
        {
            if (value is not null && value.Value != _faceSet)
            {
                _faceSet = value.Value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasFace));
                LoadFaces();
                UpdatePreview();
            }
        }
    }

    public bool HasFace => _faceSet is not null;

    /// <summary>The face set's 8 faces.</summary>
    public ObservableCollection<FaceThumbnail> Faces { get; } = [];

    public FaceThumbnail? SelectedFace
    {
        get => Faces.FirstOrDefault(f => f.Index == _faceIndex);
        set
        {
            if (value is not null && value.Index != _faceIndex)
            {
                _faceIndex = value.Index;
                OnPropertyChanged();
                UpdatePreview();
            }
        }
    }

    /// <summary>The face on the right of the window (the text then starts at the left edge).</summary>
    public bool FaceRight
    {
        get => _faceRight;
        set
        {
            if (SetField(ref _faceRight, value))
            {
                UpdatePreview();
            }
        }
    }

    public static string FaceHint =>
        "Face sets are PNGs of 4 × 2 faces of 48 × 48 pixels in assets/faces (up to 15 colors per face together with the " +
        "window's background, which shows where a face is transparent). Lines beside a face are 52 pixels shorter. A map " +
        "whose messages have faces keeps one sprite palette for them and shows one character fewer per scanline.";

    private void LoadFaces()
    {
        foreach (var face in Faces)
        {
            face.Image?.Dispose();
        }
        Faces.Clear();
        if (_faceSet is { } set && Context.Text is { } preview)
        {
            var images = preview.FaceThumbnails(set);
            for (var i = 0; i < images.Count; i++)
            {
                Faces.Add(new FaceThumbnail(i, images[i], Invariant($"{i + 1}")));
            }
        }
        OnPropertyChanged(nameof(SelectedFace));
    }

    public IReadOnlyList<Choice<WindowPosition>> PositionChoices => SettingChoices.Positions;

    /// <summary>Where the message window opens.</summary>
    public Choice<WindowPosition>? Position { get => Find(SettingChoices.Positions, _position); set => _position = value?.Value ?? _position; }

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

    public override EventCommand Build() => new ShowText
    {
        Text = CommandDescriber.FromEditorText(_text), Position = _position,
        Face = _faceSet is { } set ? new MessageFace { Set = set, Index = _faceIndex, Right = _faceRight } : null,
    };

    private void UpdatePreview()
    {
        foreach (var page in Pages)
        {
            page.Dispose();
        }
        Pages.Clear();
        if (_loading)
        {
            return;
        }
        var text = CommandDescriber.FromEditorText(_text);
        _problem = text.Trim().Length == 0 ? "Write the message." : null;
        if (Context.Text is { } preview)
        {
            var errors = new List<string>();
            var face = _faceSet is { } set ? preview.Face(set, _faceIndex, errors) : null;
            if (preview.Encode(text, errors, face: _faceSet is not null) is { } message)
            {
                foreach (var page in preview.Render(message, face, _faceRight))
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

/// <summary>One face of a face set in the text dialog.</summary>
public sealed record FaceThumbnail(int Index, WriteableBitmap? Image, string Label);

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
        _position = command.Position;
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

    private WindowPosition _position;

    public IReadOnlyList<Choice<WindowPosition>> PositionChoices => SettingChoices.Positions;

    /// <summary>Where the choice window opens.</summary>
    public Choice<WindowPosition>? Position { get => Find(SettingChoices.Positions, _position); set => _position = value?.Value ?? _position; }

    public override EventCommand Build()
    {
        var result = new ShowChoices { Position = _position };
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
    private readonly IReadOnlyList<Choice<OperandKind>> _kinds;
    private OperandKind _kind;
    private decimal _value;
    private int _variable;
    private decimal _min;
    private decimal _max;
    private int _item;
    private int _actor;

    /// <summary>
    /// A value for variables and conditions, or with <paramref name="amountMax"/> above 0 an
    /// amount of a party command: a number from 0 to that maximum or a variable.
    /// </summary>
    public OperandEditor(EventEditorContext context, Operand operand, Action changed, int amountMax = 0)
    {
        _changed = changed;
        _kinds = amountMax > 0 ? [Kinds[0], Kinds[1]] : context.Troop is not null ? [Kinds[0], Kinds[1], Kinds[2]] : Kinds;
        _kind = _kinds.Any(k => k.Value == operand.Kind) ? operand.Kind : OperandKind.Constant;
        _value = operand.Kind == OperandKind.Constant ? operand.Value : 0;
        _variable = operand.Kind == OperandKind.Variable ? Math.Max(1, operand.Value) : 1;
        _min = operand.Kind == OperandKind.Random ? operand.Value : 1;
        _max = operand.Kind == OperandKind.Random ? operand.Max : 6;
        _item = operand.Kind == OperandKind.ItemCount ? operand.Value : 1;
        _actor = operand.Kind is OperandKind.ActorLevel or OperandKind.ActorHp ? operand.Value : 1;
        (ValueMinimum, ValueMaximum) = amountMax > 0 ? (0, amountMax) : (short.MinValue, short.MaxValue);
        Variables = context.Variables(_variable);
        Items = context.Items(_item);
        Actors = context.Actors(_actor, wholeParty: false);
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
        new(OperandKind.Gold, "Gold (at most 32767)"),
        new(OperandKind.ItemCount, "Number of an item carried"),
        new(OperandKind.PartySize, "Party size"),
        new(OperandKind.ActorLevel, "Level of an actor"),
        new(OperandKind.ActorHp, "HP of an actor"),
    ];

    public IReadOnlyList<Choice<OperandKind>> KindChoices => _kinds;
    public IReadOnlyList<Choice<int>> Variables { get; }
    public IReadOnlyList<Choice<int>> Items { get; }
    public IReadOnlyList<Choice<int>> Actors { get; }
    public decimal ValueMinimum { get; }
    public decimal ValueMaximum { get; }

    public Choice<OperandKind>? Kind
    {
        get => _kinds.FirstOrDefault(k => k.Value == _kind);
        set
        {
            if (value is not null && value.Value != _kind)
            {
                _kind = value.Value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsConstant));
                OnPropertyChanged(nameof(IsVariable));
                OnPropertyChanged(nameof(IsRandom));
                OnPropertyChanged(nameof(IsItem));
                OnPropertyChanged(nameof(IsActor));
                _changed();
            }
        }
    }

    public bool IsConstant => _kind == OperandKind.Constant;
    public bool IsVariable => _kind == OperandKind.Variable;
    public bool IsRandom => _kind == OperandKind.Random;
    public bool IsItem => _kind == OperandKind.ItemCount;
    public bool IsActor => _kind is OperandKind.ActorLevel or OperandKind.ActorHp;

    public Choice<int>? Item
    {
        get => Items.FirstOrDefault(i => i.Value == _item);
        set
        {
            if (value is not null && value.Value != _item)
            {
                _item = value.Value;
                OnPropertyChanged();
                _changed();
            }
        }
    }

    public Choice<int>? Actor
    {
        get => Actors.FirstOrDefault(a => a.Value == _actor);
        set
        {
            if (value is not null && value.Value != _actor)
            {
                _actor = value.Value;
                OnPropertyChanged();
                _changed();
            }
        }
    }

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

    public string? Problem => _kind switch
    {
        OperandKind.Random when _min > _max => "The random number's minimum is larger than its maximum.",
        OperandKind.ItemCount when Items.Count == 0 => "The database has no items.",
        OperandKind.ActorLevel or OperandKind.ActorHp when Actors.Count == 0 => "The database has no actors.",
        _ => null,
    };

    public Operand Build() => _kind switch
    {
        OperandKind.Constant => new Operand { Kind = _kind, Value = (int)_value },
        OperandKind.Variable => new Operand { Kind = _kind, Value = _variable },
        OperandKind.Random => new Operand { Kind = _kind, Value = (int)_min, Max = (int)_max },
        OperandKind.ItemCount => new Operand { Kind = _kind, Value = _item },
        OperandKind.ActorLevel or OperandKind.ActorHp => new Operand { Kind = _kind, Value = _actor },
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
    Gold,
    Item,
    Actor,
    State,
    Skill,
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
    private bool _goldAtLeast = true;
    private decimal _gold;
    private int _item = 1;
    private bool _held = true;
    private int _actor = 1;
    private bool _inParty = true;
    private int _stateActor = 1;
    private int _state = 1;
    private bool _hasState = true;
    private int _skillActor = 1;
    private int _skill = 1;
    private bool _knows = true;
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
            case GoldCondition g:
                (_kind, _goldAtLeast, _gold) = (ConditionKind.Gold, g.AtLeast, g.Amount);
                break;
            case ItemCondition i:
                (_kind, _item, _held) = (ConditionKind.Item, i.Item, i.Held);
                break;
            case ActorCondition a:
                (_kind, _actor, _inParty) = (ConditionKind.Actor, a.Actor, a.InParty);
                break;
            case StateCondition st:
                (_kind, _stateActor, _state, _hasState) = (ConditionKind.State, st.Actor, st.State, st.Has);
                break;
            case SkillCondition sk:
                (_kind, _skillActor, _skill, _knows) = (ConditionKind.Skill, sk.Actor, sk.Skill, sk.Knows);
                break;
        }
        _hasElse = command.Else is not null;
        Switches = context.Switches(_switch);
        Variables = context.Variables(_variable);
        Items = context.Items(_item);
        Actors = context.Actors(_actor, wholeParty: false);
        StateActors = context.Actors(_stateActor, wholeParty: false);
        SkillActors = context.Actors(_skillActor, wholeParty: false);
        States = context.States(_state);
        Skills = context.Skills(_skill);
        Operand = new OperandEditor(context, operand, Validate);
    }

    public IReadOnlyList<Choice<int>> StateActors { get; }
    public IReadOnlyList<Choice<int>> SkillActors { get; }
    public IReadOnlyList<Choice<int>> States { get; }
    public IReadOnlyList<Choice<int>> Skills { get; }

    public static IReadOnlyList<Choice<bool>> HasChoices { get; } = [new(true, "has"), new(false, "does not have")];
    public static IReadOnlyList<Choice<bool>> KnowsChoices { get; } = [new(true, "knows"), new(false, "does not know")];
    public IReadOnlyList<Choice<bool>> HasList => HasChoices;
    public IReadOnlyList<Choice<bool>> KnowsList => KnowsChoices;

    public bool IsState { get => _kind == ConditionKind.State; set => SetKind(ConditionKind.State, value); }
    public bool IsSkill { get => _kind == ConditionKind.Skill; set => SetKind(ConditionKind.Skill, value); }
    public Choice<int>? StateActor { get => Find(StateActors, _stateActor); set => Set(ref _stateActor, value); }
    public Choice<int>? State { get => Find(States, _state); set => Set(ref _state, value); }
    public Choice<bool>? HasState { get => Find(HasChoices, _hasState); set => Set(ref _hasState, value); }
    public Choice<int>? SkillActor { get => Find(SkillActors, _skillActor); set => Set(ref _skillActor, value); }
    public Choice<int>? Skill { get => Find(Skills, _skill); set => Set(ref _skill, value); }
    public Choice<bool>? Knows { get => Find(KnowsChoices, _knows); set => Set(ref _knows, value); }

    public IReadOnlyList<Choice<int>> Items { get; }
    public IReadOnlyList<Choice<int>> Actors { get; }

    public static IReadOnlyList<Choice<bool>> AtLeastChoices { get; } = [new(true, "at least"), new(false, "at most")];
    public static IReadOnlyList<Choice<bool>> HeldChoices { get; } = [new(true, "is carried"), new(false, "is not carried")];
    public static IReadOnlyList<Choice<bool>> InPartyChoices { get; } = [new(true, "is in the party"), new(false, "is not in the party")];

    public IReadOnlyList<Choice<bool>> AtLeastList => AtLeastChoices;
    public IReadOnlyList<Choice<bool>> HeldList => HeldChoices;
    public IReadOnlyList<Choice<bool>> InPartyList => InPartyChoices;

    public bool IsGold { get => _kind == ConditionKind.Gold; set => SetKind(ConditionKind.Gold, value); }
    public bool IsItem { get => _kind == ConditionKind.Item; set => SetKind(ConditionKind.Item, value); }
    public bool IsActor { get => _kind == ConditionKind.Actor; set => SetKind(ConditionKind.Actor, value); }

    public Choice<bool>? GoldAtLeast { get => Find(AtLeastChoices, _goldAtLeast); set => Set(ref _goldAtLeast, value); }
    public decimal Gold { get => _gold; set => SetField(ref _gold, value); }
    public Choice<int>? Item { get => Find(Items, _item); set => Set(ref _item, value); }
    public Choice<bool>? Held { get => Find(HeldChoices, _held); set => Set(ref _held, value); }
    public Choice<int>? Actor { get => Find(Actors, _actor); set => Set(ref _actor, value); }
    public Choice<bool>? InParty { get => Find(InPartyChoices, _inParty); set => Set(ref _inParty, value); }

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

    public override string? Problem => _kind switch
    {
        ConditionKind.Variable => Operand.Problem,
        ConditionKind.Item when Items.Count == 0 => "The database has no items.",
        ConditionKind.Actor when Actors.Count == 0 => "The database has no actors.",
        ConditionKind.State when StateActors.Count == 0 || States.Count == 0 => "The database has no actors or no states.",
        ConditionKind.Skill when SkillActors.Count == 0 || Skills.Count == 0 => "The database has no actors or no skills.",
        _ => null,
    };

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
            ConditionKind.Gold => new GoldCondition { AtLeast = _goldAtLeast, Amount = (int)_gold },
            ConditionKind.Item => new ItemCondition { Item = _item, Held = _held },
            ConditionKind.Actor => new ActorCondition { Actor = _actor, InParty = _inParty },
            ConditionKind.State => new StateCondition { Actor = _stateActor, State = _state, Has = _hasState },
            ConditionKind.Skill => new SkillCondition { Actor = _skillActor, Skill = _skill, Knows = _knows },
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
            OnPropertyChanged(nameof(IsGold));
            OnPropertyChanged(nameof(IsItem));
            OnPropertyChanged(nameof(IsActor));
            OnPropertyChanged(nameof(IsState));
            OnPropertyChanged(nameof(IsSkill));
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

    /// <summary>A battle event can set, add and subtract.</summary>
    public IReadOnlyList<Choice<VariableOperation>> OperationChoices => Context.Troop is null ? Operations : [.. Operations.Take(3)];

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
        Init(command);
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

    private TransitionShape? _transition;
    private decimal _transitionFrames = 20;

    /// <summary>The fade (null) or a shape that hides the screen before and shows it after the map change.</summary>
    public static IReadOnlyList<Choice<TransitionShape?>> TransitionChoices { get; } =
        [new(null, "Fade"), .. TransitionEditorViewModel.Shapes.Select(s => new Choice<TransitionShape?>(s.Value, s.Label))];

    public IReadOnlyList<Choice<TransitionShape?>> Transitions => TransitionChoices;

    public Choice<TransitionShape?>? Transition
    {
        get => Find(TransitionChoices, _transition);
        set
        {
            if (value is not null && SetField(ref _transition, value.Value))
            {
                OnPropertyChanged(nameof(HasShape));
            }
        }
    }

    public bool HasShape => _transition is not null;
    public decimal TransitionFrames { get => _transitionFrames; set => SetField(ref _transitionFrames, value); }

    public override EventCommand Build() => new Teleport
    {
        Map = _map, X = (int)_x, Y = (int)_y, Facing = _facing,
        Transition = _transition is { } shape ? new TeleportTransition { Shape = shape, Frames = (int)_transitionFrames } : null,
    };

    /// <summary>Sets the transition fields from the command (called by the constructor).</summary>
    private void Init(Teleport command)
    {
        _transition = command.Transition?.Shape;
        _transitionFrames = command.Transition?.Frames ?? 20;
    }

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
        _speed = command?.Speed;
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

    private MoveSpeed? _speed;

    public IReadOnlyList<Choice<MoveSpeed?>> SpeedChoices => SettingChoices.RouteSpeeds;

    /// <summary>Speed of the route's steps (null: the target's own speed).</summary>
    public Choice<MoveSpeed?>? Speed { get => Find(SettingChoices.RouteSpeeds, _speed); set => _speed = value is null ? _speed : value.Value; }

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
        Speed = _speed,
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

// --- Party and actors ----------------------------------------------------------------------------

public sealed class GoldEditorViewModel : CommandEditorViewModel
{
    private ChangeOperation _operation;

    public GoldEditorViewModel(EventEditorContext context, ChangeGold command) : base(context, "Change gold")
    {
        _operation = command.Operation;
        Amount = new OperandEditor(context, command.Amount, Validate, DatabaseData.MaxGold);
    }

    public IReadOnlyList<Choice<ChangeOperation>> Operations => CommandEditors.Operations;
    public Choice<ChangeOperation>? Operation { get => Find(Operations, _operation); set => _operation = value?.Value ?? _operation; }
    public OperandEditor Amount { get; }
    public string Currency => Context.Folder.Database.Terms.Currency;
    public string Hint => Invariant($"Gold stays within 0 and {DatabaseData.MaxGold:N0}.");

    public override string? Problem => Amount.Problem;

    public override EventCommand Build() => new ChangeGold { Operation = _operation, Amount = Amount.Build() };
}

public sealed class ItemsEditorViewModel : CommandEditorViewModel
{
    private int _item;
    private ChangeOperation _operation;

    public ItemsEditorViewModel(EventEditorContext context, ChangeItems command) : base(context, "Change items")
    {
        (_item, _operation) = (command.Item, command.Operation);
        Items = context.Items(_item);
        Amount = new OperandEditor(context, command.Amount, Validate, Core.Project.Item.MaxCount);
    }

    public IReadOnlyList<Choice<int>> Items { get; }
    public Choice<int>? Item { get => Find(Items, _item); set => _item = value?.Value ?? _item; }
    public IReadOnlyList<Choice<ChangeOperation>> Operations => CommandEditors.Operations;
    public Choice<ChangeOperation>? Operation { get => Find(Operations, _operation); set => _operation = value?.Value ?? _operation; }
    public OperandEditor Amount { get; }
    public string Hint => Invariant($"The party carries at most {Core.Project.Item.MaxCount} of each item.");

    public override string? Problem => Items.Count == 0 ? "The database has no items (Database tab)." : Amount.Problem;

    public override EventCommand Build() => new ChangeItems { Item = _item, Operation = _operation, Amount = Amount.Build() };
}

public sealed class PartyEditorViewModel : CommandEditorViewModel
{
    private int _actor;
    private ChangeOperation _operation;

    public PartyEditorViewModel(EventEditorContext context, ChangeParty command) : base(context, "Change party")
    {
        (_actor, _operation) = (command.Actor, command.Operation);
        Actors = context.Actors(_actor, wholeParty: false);
    }

    public IReadOnlyList<Choice<int>> Actors { get; }
    public Choice<int>? Actor { get => Find(Actors, _actor); set => _actor = value?.Value ?? _actor; }

    public static IReadOnlyList<Choice<ChangeOperation>> JoinLeave { get; } =
        [new(ChangeOperation.Add, "joins the party"), new(ChangeOperation.Remove, "leaves the party")];

    public IReadOnlyList<Choice<ChangeOperation>> Operations => JoinLeave;
    public Choice<ChangeOperation>? Operation { get => Find(JoinLeave, _operation); set => _operation = value?.Value ?? _operation; }
    public string Hint => Invariant($"A party has at most {DatabaseData.MaxPartySize} members; a full party takes nobody in.");

    public override string? Problem => Actors.Count == 0 ? "The database has no actors (Database tab)." : null;

    public override EventCommand Build() => new ChangeParty { Actor = _actor, Operation = _operation };
}

/// <summary>Change EXP, level, HP or MP of one actor or the whole party.</summary>
public sealed class ActorAmountEditorViewModel : CommandEditorViewModel
{
    private readonly ActorAmountCommand _command;
    private int _actor;
    private ChangeOperation _operation;

    public ActorAmountEditorViewModel(EventEditorContext context, ActorAmountCommand command) : base(context, Name(command))
    {
        _command = command;
        (_actor, _operation) = (command.Actor, command.Operation);
        Targets = context.Actors(_actor, wholeParty: true);
        Amount = new OperandEditor(context, command.Amount, Validate, Maximum(command));
    }

    public IReadOnlyList<Choice<int>> Targets { get; }
    public Choice<int>? Target { get => Find(Targets, _actor); set => _actor = value?.Value ?? _actor; }
    public IReadOnlyList<Choice<ChangeOperation>> Operations => CommandEditors.Operations;
    public Choice<ChangeOperation>? Operation { get => Find(Operations, _operation); set => _operation = value?.Value ?? _operation; }
    public OperandEditor Amount { get; }

    public string Hint => _command switch
    {
        ChangeExp => "The level follows the EXP (up to the actor's maximum level); HP and MP change with their maximum.",
        ChangeLevel => "EXP become the total of the new level; HP and MP change with their maximum.",
        ChangeHp => "HP stay within 1 and Max HP.",
        _ => "MP stay within 0 and Max MP.",
    };

    public override string? Problem => Targets.Count <= 1 ? "The database has no actors (Database tab)." : Amount.Problem;

    public override EventCommand Build()
    {
        ActorAmountCommand result = _command switch
        {
            ChangeExp => new ChangeExp(),
            ChangeLevel => new ChangeLevel(),
            ChangeHp => new ChangeHp(),
            _ => new ChangeMp(),
        };
        (result.Actor, result.Operation, result.Amount) = (_actor, _operation, Amount.Build());
        return result;
    }

    private static string Name(ActorAmountCommand command) => command switch
    {
        ChangeExp => "Change EXP",
        ChangeLevel => "Change level",
        ChangeHp => "Change HP",
        _ => "Change MP",
    };

    private static int Maximum(ActorAmountCommand command) => command switch
    {
        ChangeExp => ExpCurve.MaxTotal,
        ChangeLevel => Core.Project.Actor.LevelLimit - 1,
        ChangeHp => ActorParameters.Limit(Parameter.MaxHp),
        _ => ActorParameters.Limit(Parameter.MaxMp),
    };
}

public sealed class RecoverEditorViewModel : CommandEditorViewModel
{
    private int _actor;

    public RecoverEditorViewModel(EventEditorContext context, RecoverAll command) : base(context, "Full recovery")
    {
        _actor = command.Actor;
        Targets = context.Actors(_actor, wholeParty: true);
    }

    public IReadOnlyList<Choice<int>> Targets { get; }
    public Choice<int>? Target { get => Find(Targets, _actor); set => _actor = value?.Value ?? _actor; }

    public override EventCommand Build() => new RecoverAll { Actor = _actor };
}

/// <summary>Change state: an actor or the whole party gets or loses a state.</summary>
public sealed class StateEditorViewModel : CommandEditorViewModel
{
    private int _actor;
    private int _state;
    private ChangeOperation _operation;

    public StateEditorViewModel(EventEditorContext context, ChangeState command) : base(context, "Change state")
    {
        (_actor, _state, _operation) = (command.Actor, command.State, command.Operation);
        Targets = context.Actors(_actor, wholeParty: true);
        States = context.States(_state);
    }

    public IReadOnlyList<Choice<int>> Targets { get; }
    public Choice<int>? Target { get => Find(Targets, _actor); set => _actor = value?.Value ?? _actor; }
    public IReadOnlyList<Choice<int>> States { get; }
    public Choice<int>? State { get => Find(States, _state); set => _state = value?.Value ?? _state; }

    public static IReadOnlyList<Choice<ChangeOperation>> GetsLoses { get; } =
        [new(ChangeOperation.Add, "gets the state"), new(ChangeOperation.Remove, "loses the state")];

    public IReadOnlyList<Choice<ChangeOperation>> Operations => GetsLoses;
    public Choice<ChangeOperation>? Operation { get => Find(GetsLoses, _operation); set => _operation = value?.Value ?? _operation; }

    public override string? Problem => States.Count == 0 ? "The database has no states (Database tab)." : null;

    public override EventCommand Build() => new ChangeState { Actor = _actor, State = _state, Operation = _operation };
}

/// <summary>Change skills: an actor learns or forgets a skill.</summary>
public sealed class SkillsEditorViewModel : CommandEditorViewModel
{
    private int _actor;
    private int _skill;
    private ChangeOperation _operation;

    public SkillsEditorViewModel(EventEditorContext context, ChangeSkills command) : base(context, "Change skills")
    {
        (_actor, _skill, _operation) = (command.Actor, command.Skill, command.Operation);
        Actors = context.Actors(_actor, wholeParty: false);
        Skills = context.Skills(_skill);
    }

    public IReadOnlyList<Choice<int>> Actors { get; }
    public Choice<int>? Actor { get => Find(Actors, _actor); set => _actor = value?.Value ?? _actor; }
    public IReadOnlyList<Choice<int>> Skills { get; }
    public Choice<int>? Skill { get => Find(Skills, _skill); set => _skill = value?.Value ?? _skill; }

    public static IReadOnlyList<Choice<ChangeOperation>> LearnsForgets { get; } =
        [new(ChangeOperation.Add, "learns the skill"), new(ChangeOperation.Remove, "forgets the skill")];

    public IReadOnlyList<Choice<ChangeOperation>> Operations => LearnsForgets;
    public Choice<ChangeOperation>? Operation { get => Find(LearnsForgets, _operation); set => _operation = value?.Value ?? _operation; }
    public string Hint => Invariant($"An actor knows at most {Compiler.Menus.GameState.MaxKnownSkills} skills; more are not learned.");

    public override string? Problem => Actors.Count == 0 ? "The database has no actors (Database tab)."
        : Skills.Count == 0 ? "The database has no skills (Database tab)." : null;

    public override EventCommand Build() => new ChangeSkills { Actor = _actor, Skill = _skill, Operation = _operation };
}

public sealed class EquipmentEditorViewModel : CommandEditorViewModel
{
    private int _actor;
    private EquipSlot _slot;
    private int _item;

    public EquipmentEditorViewModel(EventEditorContext context, ChangeEquipment command) : base(context, "Change equipment")
    {
        (_actor, _slot, _item) = (command.Actor, command.Slot, command.Item);
        Actors = context.Actors(_actor, wholeParty: false);
        Slots = [.. Enum.GetValues<EquipSlot>().Select(s => new Choice<EquipSlot>(s, context.Folder.Database.Terms[s]))];
        ItemChoices = Fitting();
    }

    public IReadOnlyList<Choice<int>> Actors { get; }
    public IReadOnlyList<Choice<EquipSlot>> Slots { get; }
    public IReadOnlyList<Choice<int>> ItemChoices { get; private set; }

    public Choice<int>? Actor
    {
        get => Find(Actors, _actor);
        set
        {
            if (value is not null && value.Value != _actor)
            {
                _actor = value.Value;
                Refit();
            }
        }
    }

    public Choice<EquipSlot>? Slot
    {
        get => Find(Slots, _slot);
        set
        {
            if (value is not null && value.Value != _slot)
            {
                _slot = value.Value;
                Refit();
            }
        }
    }

    public Choice<int>? Item
    {
        get => Find(ItemChoices, _item);
        set
        {
            if (value is not null)
            {
                _item = value.Value;
            }
        }
    }

    public string Hint => "Only items of the slot that the actor can equip are offered. The item comes out of the " +
                          "inventory if it is there; the item taken off goes into it.";

    public override string? Problem => Actors.Count == 0 ? "The database has no actors (Database tab)." : null;

    public override EventCommand Build() => new ChangeEquipment { Actor = _actor, Slot = _slot, Item = _item };

    /// <summary>"(nothing)" and the items of the slot the actor can equip.</summary>
    private List<Choice<int>> Fitting()
    {
        var db = Context.Folder.Database;
        return
        [
            new Choice<int>(0, "(nothing – take it off)"),
            .. db.Items.Select((item, n) => (item, id: n + 1))
                .Where(e => e.item.Slot == _slot && e.item.EquippableBy?.Contains(_actor) == true)
                .Select(e => new Choice<int>(e.id, Invariant($"{e.id:D3}: {e.item.Name}"))),
        ];
    }

    private void Refit()
    {
        ItemChoices = Fitting();
        if (ItemChoices.All(c => c.Value != _item))
        {
            _item = 0;
        }
        OnPropertyChanged(nameof(ItemChoices));
        OnPropertyChanged(nameof(Item));
    }
}

public sealed class NameEditorViewModel : CommandEditorViewModel
{
    private int _actor;
    private string _name;

    public NameEditorViewModel(EventEditorContext context, ChangeName command) : base(context, "Change name")
    {
        (_actor, _name) = (command.Actor, command.Name);
        Actors = context.Actors(_actor, wholeParty: false);
    }

    public IReadOnlyList<Choice<int>> Actors { get; }
    public Choice<int>? Actor { get => Find(Actors, _actor); set => _actor = value?.Value ?? _actor; }

    public string NewName
    {
        get => _name;
        set
        {
            if (SetField(ref _name, value))
            {
                Validate();
            }
        }
    }

    public override string? Problem
    {
        get
        {
            if (Actors.Count == 0)
            {
                return "The database has no actors (Database tab).";
            }
            if (_name.Trim().Length == 0)
            {
                return "Enter the new name.";
            }
            var missing = _name.FirstOrDefault(c => c is < ' ' or > (char)0xFF || Context.Text?.Has(c) == false);
            return missing != default ? $"The font has no glyph for '{missing}'." : null;
        }
    }

    public override EventCommand Build() => new ChangeName { Actor = _actor, Name = _name };
}

public sealed class ShopEditorViewModel : CommandEditorViewModel
{
    public static IReadOnlyList<Choice<ShopKind>> Kinds { get; } =
        [new(ShopKind.BuyAndSell, "Buy and sell"), new(ShopKind.BuyOnly, "Buy only"), new(ShopKind.SellOnly, "Sell only")];

    private ShopKind _kind;
    private int _selected = -1;
    private int _toAdd;

    public ShopEditorViewModel(EventEditorContext context, Shop command) : base(context, "Shop")
    {
        _kind = command.Kind;
        Items = context.Items(0);
        _toAdd = Items.Count > 0 ? Items[0].Value : 0;
        foreach (var id in command.Goods)
        {
            Goods.Add(context.Items(id).FirstOrDefault(c => c.Value == id) ?? new Choice<int>(id, context.Describer.Item(id)));
        }
        AddCommand = new RelayCommand(Add, () => Items.Count > 0 && Goods.Count < Shop.MaxGoods);
        RemoveCommand = new RelayCommand(Remove, () => _selected >= 0 && _selected < Goods.Count);
        UpCommand = new RelayCommand(() => Move(-1), () => _selected > 0 && _selected < Goods.Count);
        DownCommand = new RelayCommand(() => Move(1), () => _selected >= 0 && _selected < Goods.Count - 1);
    }

    public IReadOnlyList<Choice<ShopKind>> KindChoices => Kinds;

    public Choice<ShopKind>? Kind
    {
        get => Find(Kinds, _kind);
        set
        {
            _kind = value?.Value ?? _kind;
            OnPropertyChanged(nameof(HasGoods));
            Validate();
        }
    }

    public bool HasGoods => _kind != ShopKind.SellOnly;
    public List<Choice<int>> Items { get; }
    public Choice<int>? ItemToAdd { get => Find(Items, _toAdd); set => _toAdd = value?.Value ?? _toAdd; }
    public ObservableCollection<Choice<int>> Goods { get; } = [];
    public RelayCommand AddCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand UpCommand { get; }
    public RelayCommand DownCommand { get; }

    public int SelectedIndex
    {
        get => _selected;
        set
        {
            if (SetField(ref _selected, value))
            {
                Refresh();
            }
        }
    }

    public string Hint => Invariant($"Up to {Shop.MaxGoods} goods. Everything the party carries with a price can be sold for half of it.");

    public override string? Problem
    {
        get
        {
            if (Items.Count == 0)
            {
                return "The database has no items (Database tab).";
            }
            if (_kind != ShopKind.SellOnly && Goods.Count == 0)
            {
                return "Add the goods the shop sells.";
            }
            return Goods.GroupBy(g => g.Value).FirstOrDefault(g => g.Count() > 1) is { } twice
                ? $"{twice.First().Label} is listed twice."
                : null;
        }
    }

    public override EventCommand Build() => new Shop
    {
        Kind = _kind,
        Goods = _kind == ShopKind.SellOnly ? [] : [.. Goods.Select(g => g.Value)],
    };

    private void Add()
    {
        if (Find(Items, _toAdd) is not { } item || Goods.Count >= Shop.MaxGoods)
        {
            return;
        }
        var index = _selected >= 0 && _selected < Goods.Count ? _selected + 1 : Goods.Count;
        Goods.Insert(index, item);
        SelectedIndex = index;
        Refresh();
    }

    private void Remove()
    {
        if (_selected < 0 || _selected >= Goods.Count)
        {
            return;
        }
        var index = _selected;
        Goods.RemoveAt(index);
        SelectedIndex = Math.Min(index, Goods.Count - 1);
        Refresh();
    }

    private void Move(int delta)
    {
        var target = _selected + delta;
        if (_selected < 0 || target < 0 || target >= Goods.Count)
        {
            return;
        }
        Goods.Move(_selected, target);
        SelectedIndex = target;
        Refresh();
    }

    private void Refresh()
    {
        AddCommand.RaiseCanExecuteChanged();
        RemoveCommand.RaiseCanExecuteChanged();
        UpCommand.RaiseCanExecuteChanged();
        DownCommand.RaiseCanExecuteChanged();
        Validate();
    }
}

public sealed class InnEditorViewModel(EventEditorContext context, Inn command) : CommandEditorViewModel(context, "Inn")
{
    private int _price = command.Price;
    private bool _branches = command.Stayed is not null;

    public int Price { get => _price; set { if (SetField(ref _price, value)) Validate(); } }
    public static int MaxPrice => DatabaseData.MaxGold;
    public bool Branches { get => _branches; set => SetField(ref _branches, value); }
    public string Currency => Context.Folder.Database.Terms.Currency;

    public string Hint =>
        "The inn's message and choices are terms of the database (Terms page, Inn). Staying pays, fades out, " +
        "fully recovers the party and fades in; without enough gold the party cannot stay.";

    public override string? Problem => _price is < 0 or > DatabaseData.MaxGold
        ? Invariant($"The price must be 0-{DatabaseData.MaxGold:N0}.")
        : null;

    public override EventCommand Build() => new Inn
    {
        Price = _price,
        Stayed = _branches ? command.Stayed ?? [] : null,
        NotStayed = _branches ? command.NotStayed ?? [] : null,
    };
}

public sealed class SaveAccessEditorViewModel(EventEditorContext context, SaveAccess command) : CommandEditorViewModel(context, "Save access")
{
    public static IReadOnlyList<Choice<bool>> Choices { get; } =
        [new(true, "Allowed: the main menu can save"), new(false, "Forbidden: the save command is dimmed")];

    private bool _allowed = command.Allowed;

    public IReadOnlyList<Choice<bool>> AccessChoices => Choices;

    public Choice<bool>? Access { get => Find(Choices, _allowed); set => _allowed = value?.Value ?? _allowed; }

    public override EventCommand Build() => new SaveAccess { Allowed = _allowed };
}

public sealed class MenuAccessEditorViewModel(EventEditorContext context, MenuAccess command) : CommandEditorViewModel(context, "Menu access")
{
    public static IReadOnlyList<Choice<bool>> Choices { get; } =
        [new(true, "Allowed: X opens the main menu"), new(false, "Forbidden: X does nothing")];

    private bool _allowed = command.Allowed;

    public IReadOnlyList<Choice<bool>> AccessChoices => Choices;

    public Choice<bool>? Access { get => Find(Choices, _allowed); set => _allowed = value?.Value ?? _allowed; }

    public override EventCommand Build() => new MenuAccess { Allowed = _allowed };
}

public sealed class HudEditorViewModel(EventEditorContext context, ShowHud command) : CommandEditorViewModel(context, "Show / hide HUD")
{
    public static IReadOnlyList<Choice<bool>> Choices { get; } =
        [new(true, "Show the HUD"), new(false, "Hide the HUD")];

    private bool _visible = command.Visible;

    public IReadOnlyList<Choice<bool>> VisibleChoices => Choices;

    public Choice<bool>? Visible { get => Find(Choices, _visible); set => _visible = value?.Value ?? _visible; }

    public override EventCommand Build() => new ShowHud { Visible = _visible };
}

public sealed class PlayerSpeedEditorViewModel(EventEditorContext context, ChangePlayerSpeed command) : CommandEditorViewModel(context, "Change player speed")
{
    private MoveSpeed _speed = command.Speed;

    public IReadOnlyList<Choice<MoveSpeed>> SpeedChoices => SettingChoices.Speeds;

    public Choice<MoveSpeed>? Speed { get => Find(SettingChoices.Speeds, _speed); set => _speed = value?.Value ?? _speed; }

    public override EventCommand Build() => new ChangePlayerSpeed { Speed = _speed };
}

// --- Battle ----------------------------------------------------------------------------------

/// <summary>Start battle: a troop or one of the map's encounter troops, escape allowed, branches for the outcomes.</summary>
public sealed class BattleEditorViewModel : CommandEditorViewModel
{
    private readonly StartBattle _command;
    private int _troop;
    private bool _canEscape;
    private bool _branches;

    public BattleEditorViewModel(EventEditorContext context, StartBattle command) : base(context, "Start battle")
    {
        (_command, _troop, _canEscape, _branches) = (command, command.Troop, command.CanEscape, command.HasBranches);
        Troops = context.Troops(_troop);
    }

    public IReadOnlyList<Choice<int>> Troops { get; }

    public Choice<int>? Troop
    {
        get => Find(Troops, _troop);
        set
        {
            if (value is not null && value.Value != _troop)
            {
                _troop = value.Value;
                Validate();
            }
        }
    }

    public bool CanEscape { get => _canEscape; set => SetField(ref _canEscape, value); }

    public bool Branches { get => _branches; set => SetField(ref _branches, value); }

    public string Hint =>
        "The battle uses the map's battle background. Without branches a defeat ends the game (game over); " +
        "with them the event goes on in the branch of the outcome (members that fell have 1 HP). " +
        "\"End battle\" in a battle event counts as an escape.";

    public override string? Problem =>
        _troop == 0 && Context.Map.Battle.Troops.Count == 0 && Context.MapKey.Length > 0
            ? $"Map {Context.MapKey} has no encounter troops (map properties)."
            : _troop > Context.Folder.Database.Troops.Count ? "The troop does not exist." : null;

    public override EventCommand Build() => new StartBattle
    {
        Troop = _troop,
        CanEscape = _canEscape,
        Victory = _branches ? _command.Victory ?? [] : null,
        Escaped = _branches ? _command.Escaped ?? [] : null,
        Defeated = _branches ? _command.Defeated ?? [] : null,
    };
}

/// <summary>Change battler HP: members or enemies of the battle recover or lose HP.</summary>
public sealed class BattlerHpEditorViewModel : CommandEditorViewModel
{
    private BattlerRef _battler;
    private ChangeOperation _operation;
    private decimal _amount;

    public BattlerHpEditorViewModel(EventEditorContext context, ChangeBattlerHp command) : base(context, "Change battler HP")
    {
        (_battler, _operation, _amount) = (new BattlerRef(command.Side, command.Slot), command.Operation, command.Amount);
        Battlers = context.Battlers(_battler);
    }

    public IReadOnlyList<Choice<BattlerRef>> Battlers { get; }
    public Choice<BattlerRef>? Battler { get => Find(Battlers, _battler); set => _battler = value?.Value ?? _battler; }

    public static IReadOnlyList<Choice<ChangeOperation>> RestoreTake { get; } =
        [new(ChangeOperation.Add, "recovers"), new(ChangeOperation.Remove, "loses")];

    public IReadOnlyList<Choice<ChangeOperation>> Operations => RestoreTake;
    public Choice<ChangeOperation>? Operation { get => Find(RestoreTake, _operation); set => _operation = value?.Value ?? _operation; }
    public decimal Amount { get => _amount; set { if (SetField(ref _amount, value)) Validate(); } }
    public static int MaxAmount => ChangeBattlerHp.MaxAmount;

    public string Hint => "Like an action: the number and the message show; a battler at 0 HP falls (enemies vanish). " +
                          "Battlers that fell or ran away are left out.";

    public override string? Problem => _amount is < 1 or > ChangeBattlerHp.MaxAmount
        ? Invariant($"The amount must be 1-{ChangeBattlerHp.MaxAmount}.")
        : null;

    public override EventCommand Build() =>
        new ChangeBattlerHp { Side = _battler.Side, Slot = _battler.Slot, Operation = _operation, Amount = (int)_amount };
}

/// <summary>Change battler state: members or enemies of the battle get or lose a state.</summary>
public sealed class BattlerStateEditorViewModel : CommandEditorViewModel
{
    private BattlerRef _battler;
    private ChangeOperation _operation;
    private int _state;

    public BattlerStateEditorViewModel(EventEditorContext context, ChangeBattlerState command) : base(context, "Change battler state")
    {
        (_battler, _operation, _state) = (new BattlerRef(command.Side, command.Slot), command.Operation, command.State);
        Battlers = context.Battlers(_battler);
        States = context.States(_state);
    }

    public IReadOnlyList<Choice<BattlerRef>> Battlers { get; }
    public Choice<BattlerRef>? Battler { get => Find(Battlers, _battler); set => _battler = value?.Value ?? _battler; }
    public IReadOnlyList<Choice<int>> States { get; }
    public Choice<int>? State { get => Find(States, _state); set => _state = value?.Value ?? _state; }
    public IReadOnlyList<Choice<ChangeOperation>> Operations => StateEditorViewModel.GetsLoses;
    public Choice<ChangeOperation>? Operation { get => Find(StateEditorViewModel.GetsLoses, _operation); set => _operation = value?.Value ?? _operation; }

    public override string? Problem => States.Count == 0 ? "The database has no states (Database tab)." : null;

    public override EventCommand Build() =>
        new ChangeBattlerState { Side = _battler.Side, Slot = _battler.Slot, Operation = _operation, State = _state };
}

// --- Screen effects -------------------------------------------------------------------------

/// <summary>A color swatch of three channel amounts for the effect dialogs: a mid gray with the amounts added.</summary>
public static class EffectSwatch
{
    public static Avalonia.Media.IBrush Brush(int red, int green, int blue)
    {
        static byte Channel(int amount) => (byte)(Math.Clamp(16 + amount, 0, 31) * 255 / 31);
        return new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(Channel(red), Channel(green), Channel(blue)));
    }
}

/// <summary>Tint screen: red, green and blue (−31..31) over 0-255 frames.</summary>
public sealed class TintEditorViewModel(EventEditorContext context, TintScreen command) : CommandEditorViewModel(context, "Tint screen")
{
    private decimal _red = command.Red, _green = command.Green, _blue = command.Blue, _frames = command.Frames;
    private bool _wait = command.Wait;

    public decimal Red { get => _red; set { if (SetField(ref _red, value)) OnPropertyChanged(nameof(Swatch)); } }
    public decimal Green { get => _green; set { if (SetField(ref _green, value)) OnPropertyChanged(nameof(Swatch)); } }
    public decimal Blue { get => _blue; set { if (SetField(ref _blue, value)) OnPropertyChanged(nameof(Swatch)); } }
    public decimal Frames { get => _frames; set => SetField(ref _frames, value); }
    public bool Wait { get => _wait; set => SetField(ref _wait, value); }
    public static int Max => ScreenTint.Max;
    public static int MaxFrames => TintScreen.MaxFrames;
    public Avalonia.Media.IBrush Swatch => EffectSwatch.Brush((int)_red, (int)_green, (int)_blue);

    public string Hint => "Every color of the map (tiles and characters, not the windows) gets these amounts, clamped to 0-31. " +
                          "0, 0, 0 is the palettes' own colors; a map can have a tint of its own (map properties), set when it is entered.";

    public override EventCommand Build() => new TintScreen { Red = (int)_red, Green = (int)_green, Blue = (int)_blue, Frames = (int)_frames, Wait = _wait };
}

/// <summary>Flash screen: a color (0-31 each) added and faded out over 1-255 frames.</summary>
public sealed class FlashEditorViewModel(EventEditorContext context, FlashScreen command) : CommandEditorViewModel(context, "Flash screen")
{
    private decimal _red = command.Red, _green = command.Green, _blue = command.Blue, _frames = command.Frames;
    private bool _wait = command.Wait;

    public decimal Red { get => _red; set { if (SetField(ref _red, value)) OnPropertyChanged(nameof(Swatch)); } }
    public decimal Green { get => _green; set { if (SetField(ref _green, value)) OnPropertyChanged(nameof(Swatch)); } }
    public decimal Blue { get => _blue; set { if (SetField(ref _blue, value)) OnPropertyChanged(nameof(Swatch)); } }
    public decimal Frames { get => _frames; set => SetField(ref _frames, value); }
    public bool Wait { get => _wait; set => SetField(ref _wait, value); }
    public static int Max => ScreenTint.Max;
    public static int MaxFrames => FlashScreen.MaxFrames;
    public Avalonia.Media.IBrush Swatch => EffectSwatch.Brush((int)_red, (int)_green, (int)_blue);

    public override EventCommand Build() => new FlashScreen { Red = (int)_red, Green = (int)_green, Blue = (int)_blue, Frames = (int)_frames, Wait = _wait };
}

/// <summary>Shake screen: strength and speed 1-9 for 1-9999 frames.</summary>
public sealed class ShakeEditorViewModel(EventEditorContext context, ShakeScreen command) : CommandEditorViewModel(context, "Shake screen")
{
    private decimal _strength = command.Strength, _speed = command.Speed, _frames = command.Frames;
    private bool _wait = command.Wait;

    public decimal Strength { get => _strength; set => SetField(ref _strength, value); }
    public decimal Speed { get => _speed; set => SetField(ref _speed, value); }
    public decimal Frames { get => _frames; set => SetField(ref _frames, value); }
    public bool Wait { get => _wait; set => SetField(ref _wait, value); }
    public static int MaxLevel => ShakeScreen.MaxLevel;
    public static int MaxFrames => ShakeScreen.MaxFrames;
    public string Hint => "The map and its characters move by the speed in pixels a frame, up to twice the strength to each side; the windows stay still.";

    public override EventCommand Build() => new ShakeScreen { Strength = (int)_strength, Speed = (int)_speed, Frames = (int)_frames, Wait = _wait };
}

/// <summary>Mosaic: size 0-15 over 0-255 frames.</summary>
public sealed class MosaicEditorViewModel(EventEditorContext context, SetMosaic command) : CommandEditorViewModel(context, "Mosaic")
{
    private decimal _size = command.Size, _frames = command.Frames;
    private bool _wait = command.Wait;

    public decimal Size { get => _size; set => SetField(ref _size, value); }
    public decimal Frames { get => _frames; set => SetField(ref _frames, value); }
    public bool Wait { get => _wait; set => SetField(ref _wait, value); }
    public static int MaxSize => SetMosaic.MaxSize;
    public static int MaxFrames => SetMosaic.MaxFrames;
    public string Hint => "Size n shows the map's layers as blocks of n + 1 pixels (0 = sharp); characters and windows stay sharp. Entering a map ends it.";

    public override EventCommand Build() => new SetMosaic { Size = (int)_size, Frames = (int)_frames, Wait = _wait };
}

/// <summary>Hide / show screen: a shape over 1-255 frames, with a preview of any moment.</summary>
public sealed class TransitionEditorViewModel(EventEditorContext context, ScreenTransition command) : CommandEditorViewModel(context, "Hide / show screen")
{
    private TransitionShape _shape = command.Shape;
    private bool _show = command.Show;
    private bool _center = command.OnScreenCenter;
    private decimal _frames = command.Frames;
    private double _moment = 50;

    public static IReadOnlyList<Choice<TransitionShape>> Shapes { get; } =
        [.. Enum.GetValues<TransitionShape>().Select(s => new Choice<TransitionShape>(s, char.ToUpperInvariant(CommandDescriber.ShapeName(s)[0]) + CommandDescriber.ShapeName(s)[1..]))];

    public static IReadOnlyList<Choice<bool>> Directions { get; } = [new(false, "Hide the screen"), new(true, "Show the screen")];

    public IReadOnlyList<Choice<TransitionShape>> ShapeChoices => Shapes;
    public IReadOnlyList<Choice<bool>> DirectionChoices => Directions;

    public Choice<TransitionShape>? Shape
    {
        get => Find(Shapes, _shape);
        set { if (value is not null && SetField(ref _shape, value.Value)) Changed(); }
    }

    public Choice<bool>? Direction
    {
        get => Find(Directions, _show);
        set { if (value is not null && SetField(ref _show, value.Value)) Changed(); }
    }

    public bool OnScreenCenter { get => _center; set { if (SetField(ref _center, value)) Changed(); } }
    public bool IsIris => _shape == TransitionShape.Iris;
    public decimal Frames { get => _frames; set { if (SetField(ref _frames, value)) Changed(); } }
    public static int MaxFrames => ScreenTransition.MaxFrames;

    /// <summary>The moment the preview shows, 0-100 % of the frames.</summary>
    public double Moment { get => _moment; set { if (SetField(ref _moment, value)) Changed(); } }

    /// <summary>The screen at that moment: the picture (gray) where it shows, black elsewhere; the player's cell marked.</summary>
    public WriteableBitmap Preview
    {
        get
        {
            const int w = Compiler.Effects.Transitions.Width, h = Compiler.Effects.Transitions.Height;
            var n = Math.Max(1, (int)_frames);
            var t = Math.Clamp((int)Math.Round(_moment / 100 * n), 0, n);
            var (cx, cy) = _center ? (128, 112) : (128, 120);
            var lines = t >= n
                ? [.. Enumerable.Repeat(_show ? (0, 255) : (255, 0), h)]
                : Compiler.Effects.Transitions.Lines(_shape, _show, t, n, cx, cy);
            var pixels = new int[w * h];
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var shown = x >= lines[y].Left && x <= lines[y].Right;
                    var checker = (x / 16 + y / 16) % 2 == 0;
                    pixels[y * w + x] = !shown ? unchecked((int)0xFF000000) : checker ? unchecked((int)0xFF5A7A5A) : unchecked((int)0xFF4A6A4A);
                }
            }
            if (!_center)
            {
                for (var y = 112; y < 128; y++)
                {
                    for (var x = 120; x < 136; x++)
                    {
                        if (x >= lines[y].Left && x <= lines[y].Right)
                        {
                            pixels[y * w + x] = unchecked((int)0xFFE8C060);
                        }
                    }
                }
            }
            return RetroForge.App.Rendering.PixelImages.ToBitmap(pixels, w, h);
        }
    }

    public string Hint => "The event waits until the shape is done. A hidden screen stays black (also after menus and map changes) " +
                          "until it is shown again; the iris closes on the player (the yellow cell) or on the middle of the screen.";

    private void Changed()
    {
        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(IsIris));
    }

    public override EventCommand Build() =>
        new ScreenTransition { Shape = _shape, Show = _show, Frames = (int)_frames, OnScreenCenter = _shape == TransitionShape.Iris && _center };
}

/// <summary>Set weather: a kind and a strength (1-3) until the next map change.</summary>
public sealed class WeatherEditorViewModel(EventEditorContext context, SetWeather command) : CommandEditorViewModel(context, "Set weather")
{
    private WeatherKind _kind = command.Kind;
    private decimal _strength = command.Strength;

    public IReadOnlyList<Choice<WeatherKind>> Kinds => MapPropertiesViewModel.WeatherKinds;

    public Choice<WeatherKind>? Kind
    {
        get => Kinds.FirstOrDefault(c => c.Value == _kind);
        set
        {
            if (value is not null && SetField(ref _kind, value.Value))
            {
                OnPropertyChanged(nameof(HasWeather));
            }
        }
    }

    public bool HasWeather => _kind != WeatherKind.None;
    public decimal Strength { get => _strength; set => SetField(ref _strength, value); }
    public static int MaxStrength => MapWeather.MaxStrength;

    public string Hint => "Particles in front of the map until the next map change (then that map's own weather). " +
                          "Each strength takes two sprite tiles per scanline: the map then shows fewer characters per line " +
                          "(see the sprite heatmap). The weather's colors use sprite palette 7.";

    public override EventCommand Build() => new SetWeather { Kind = _kind, Strength = _kind == WeatherKind.None ? 2 : (int)_strength };
}

