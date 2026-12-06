// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.App.ViewModels;

/// <summary>
/// A list of event commands as rows (an event page's or a battle event page's): insert with the
/// command picker, edit with the command dialogs, delete, move, copy and paste.
/// </summary>
public sealed class CommandListEditor : ViewModelBase
{
    private readonly EventEditorContext _context;
    private readonly List<EventCommand> _commands;
    private readonly Func<IEventEditorDialogs?> _dialogs;
    private int _selectedRow = -1;

    public CommandListEditor(EventEditorContext context, List<EventCommand> commands, Func<IEventEditorDialogs?> dialogs)
    {
        (_context, _commands, _dialogs) = (context, commands, dialogs);
        InsertCommand = new RelayCommand(InsertAsync);
        EditCommand = new RelayCommand(EditAsync, () => SelectedRow?.Row.Command is { } c && CommandList.HasParameters(c));
        DeleteCommand = new RelayCommand(Delete, () => SelectedRow?.Row.Command is not null);
        MoveUpCommand = new RelayCommand(() => Move(-1), () => SelectedRow?.Row is { Owner: not null, OwnerIndex: > 0 });
        MoveDownCommand = new RelayCommand(() => Move(1),
            () => SelectedRow?.Row is { Owner: { } list } row && row.OwnerIndex < list.Count - 1);
        CopyCommand = new RelayCommand(Copy, () => SelectedRow?.Row.Command is not null);
        PasteCommand = new RelayCommand(Paste, () => EventClipboard.Command is not null && SelectedRow is not null);
        RefreshRows(null);
    }

    public ObservableCollection<CommandRowViewModel> Rows { get; } = [];

    public RelayCommand InsertCommand { get; }
    public RelayCommand EditCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand MoveUpCommand { get; }
    public RelayCommand MoveDownCommand { get; }
    public RelayCommand CopyCommand { get; }
    public RelayCommand PasteCommand { get; }

    public int SelectedRowIndex
    {
        get => _selectedRow;
        set
        {
            if (SetField(ref _selectedRow, value))
            {
                foreach (var command in new[] { EditCommand, DeleteCommand, MoveUpCommand, MoveDownCommand, CopyCommand, PasteCommand })
                {
                    command.RaiseCanExecuteChanged();
                }
            }
        }
    }

    public CommandRowViewModel? SelectedRow =>
        _selectedRow >= 0 && _selectedRow < Rows.Count ? Rows[_selectedRow] : null;

    /// <summary>Double-click or Enter: edit the command, or insert one on an empty line.</summary>
    public Task ActivateAsync() =>
        SelectedRow?.Row.Command is { } command && CommandList.HasParameters(command) ? EditAsync() : InsertAsync();

    /// <summary>Adds a command at the selected line without a dialog (tests and the smoke test).</summary>
    public void InsertDirect(EventCommand command)
    {
        var at = SelectedRow?.Row ?? Rows[^1].Row;
        CommandList.Insert(at, [command]);
        RefreshRows(at);
    }

    private async Task InsertAsync()
    {
        if (_dialogs() is not { } dialogs || await dialogs.PickCommandAsync() is not { } kind)
        {
            return;
        }
        var command = CommandCatalog.Create(kind, _context);
        if (CommandEditors.For(command, _context) is { } editor)
        {
            if (!await dialogs.EditCommandAsync(editor))
            {
                return;
            }
            command = editor.Build();
        }
        InsertDirect(command);
    }

    private async Task EditAsync()
    {
        if (_dialogs() is not { } dialogs || SelectedRow?.Row is not { Command: { } command } row ||
            CommandEditors.For(command, _context) is not { } editor || !await dialogs.EditCommandAsync(editor))
        {
            return;
        }
        var updated = editor.Build();
        CommandList.Replace(row, updated);
        RefreshRows(row with { Command = updated });
    }

    private void Delete()
    {
        if (SelectedRow?.Row is { Owner: { } list } row && CommandList.Delete(row))
        {
            // select what follows the deleted command (or the empty line of its list)
            var next = row.OwnerIndex < list.Count ? list[row.OwnerIndex] : null;
            RefreshRows(new CommandRow(0, string.Empty, next is null ? CommandRowKind.Insert : CommandRowKind.Command,
                next, list, row.OwnerIndex, list, row.OwnerIndex));
        }
    }

    private void Move(int delta)
    {
        if (SelectedRow?.Row is { } row && CommandList.Move(row, delta))
        {
            RefreshRows(row with { Kind = CommandRowKind.Command });
        }
    }

    private void Copy()
    {
        if (SelectedRow?.Row.Command is { } command)
        {
            EventClipboard.Command = ProjectJson.Clone(command);
            PasteCommand.RaiseCanExecuteChanged();
        }
    }

    private void Paste()
    {
        if (EventClipboard.Command is { } command)
        {
            InsertDirect(ProjectJson.Clone(command));
        }
    }

    /// <summary>
    /// Rebuilds the rows and selects the row that matches <paramref name="keep"/> (same kind,
    /// command and list), so repeated inserts keep their order.
    /// </summary>
    private void RefreshRows(CommandRow? keep)
    {
        var rows = CommandList.Rows(_commands, _context.Describer);
        Rows.Clear();
        foreach (var row in rows)
        {
            Rows.Add(new CommandRowViewModel(row));
        }
        var index = keep is null ? -1 : rows.FindIndex(r =>
            r.Kind == keep.Kind && ReferenceEquals(r.Command, keep.Command) &&
            (keep.Command is not null || ReferenceEquals(r.InsertList, keep.InsertList)));
        if (index < 0 && keep?.Command is not null)
        {
            index = rows.FindIndex(r => ReferenceEquals(r.Command, keep.Command));
        }
        _selectedRow = -2;                              // force the change notification
        SelectedRowIndex = index >= 0 ? index : Math.Max(0, rows.Count - 1);
    }
}
