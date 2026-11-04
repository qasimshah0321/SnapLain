using SnapLain.Editor.Model;

namespace SnapLain.Editor;

/// <summary>Snapshot-based undo: each entry is the full document state before a change.</summary>
public sealed class UndoStack
{
    readonly Stack<DocumentState> _undo = new();
    readonly Stack<DocumentState> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Push(DocumentState before)
    {
        _undo.Push(before);
        _redo.Clear();
    }

    public DocumentState? Undo(DocumentState current)
    {
        if (!CanUndo)
            return null;
        _redo.Push(current);
        return _undo.Pop();
    }

    public DocumentState? Redo(DocumentState current)
    {
        if (!CanRedo)
            return null;
        _undo.Push(current);
        return _redo.Pop();
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}
