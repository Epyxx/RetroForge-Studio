// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Core.Editing;

/// <summary>One undoable change to the project.</summary>
public interface IEdit
{
    string Description { get; }

    void Undo();

    void Redo();
}

/// <summary>
/// Linear undo history with a save point: <see cref="IsDirty"/> is false exactly when
/// the project matches the state of the last <see cref="MarkSaved"/>.
/// </summary>
public sealed class UndoStack
{
    private readonly List<IEdit> _edits = [];
    private int _position;           // number of applied edits
    private int _savedPosition;      // -1 = the saved state is no longer reachable

    public event EventHandler? Changed;

    public bool CanUndo => _position > 0;
    public bool CanRedo => _position < _edits.Count;
    public bool IsDirty => _position != _savedPosition;
    public string? UndoDescription => CanUndo ? _edits[_position - 1].Description : null;
    public string? RedoDescription => CanRedo ? _edits[_position].Description : null;

    /// <summary>The edit that Undo would revert (edits may update themselves while they are on top).</summary>
    public IEdit? Top => CanUndo ? _edits[_position - 1] : null;

    /// <summary>Records an edit that has already been applied.</summary>
    public void Push(IEdit edit)
    {
        if (_edits.Count > _position)
        {
            _edits.RemoveRange(_position, _edits.Count - _position);
            if (_savedPosition > _position)
            {
                _savedPosition = -1;
            }
        }
        _edits.Add(edit);
        _position++;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Applies and records an edit.</summary>
    public void Do(IEdit edit)
    {
        edit.Redo();
        Push(edit);
    }

    public IEdit? Undo()
    {
        if (!CanUndo)
        {
            return null;
        }
        var edit = _edits[--_position];
        edit.Undo();
        Changed?.Invoke(this, EventArgs.Empty);
        return edit;
    }

    public IEdit? Redo()
    {
        if (!CanRedo)
        {
            return null;
        }
        var edit = _edits[_position++];
        edit.Redo();
        Changed?.Invoke(this, EventArgs.Empty);
        return edit;
    }

    public void MarkSaved()
    {
        _savedPosition = _position;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _edits.Clear();
        _position = 0;
        _savedPosition = 0;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
