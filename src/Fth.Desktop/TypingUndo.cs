using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;
using AvaloniaEdit.Document;

// External input methods add diacritics by sending backspaces followed by replacement text.
// Without grouping, undo and redo replay those deletions one key at a time.
namespace Fth.Desktop;

internal sealed class TypingUndo
{
    private const long PauseMilliseconds = 1000;

    private readonly TextEditor editor;
    private ITextSourceVersion? lastVersion;
    private int lastCaret;
    private long lastEditTime;
    private bool endedWithSpace;
    private bool isGroupOpen;

    private TypingUndo(TextEditor editor)
    {
        this.editor = editor;
    }

    public static void Attach(TextEditor editor)
    {
        var undo = new TypingUndo(editor);
        var area = editor.TextArea;
        area.AddHandler(InputElement.TextInputEvent, (_, input) => undo.Begin(StartsWithWord(input.Text)), RoutingStrategies.Tunnel);
        area.AddHandler(InputElement.TextInputEvent, (_, input) => undo.End(EndsWithSpace(input.Text)), RoutingStrategies.Bubble, true);
        area.AddHandler(InputElement.KeyDownEvent, (_, key) =>
        {
            if (IsPlainBackspace(key))
                undo.Begin(false);
        }, RoutingStrategies.Tunnel);
        area.AddHandler(InputElement.KeyDownEvent, (_, key) =>
        {
            if (IsPlainBackspace(key))
                undo.End(false);
        }, RoutingStrategies.Bubble, true);
    }

    private void Begin(bool startsWord)
    {
        if (isGroupOpen)
            return;
        if (ContinuesLastEdit() && !(endedWithSpace && startsWord))
            editor.Document.UndoStack.StartContinuedUndoGroup();
        else
            editor.Document.UndoStack.StartUndoGroup();
        isGroupOpen = true;
    }

    private void End(bool endsWithSpace)
    {
        if (!isGroupOpen)
            return;
        isGroupOpen = false;
        editor.Document.UndoStack.EndUndoGroup();
        lastVersion = editor.Document.Version;
        lastCaret = editor.CaretOffset;
        lastEditTime = Environment.TickCount64;
        endedWithSpace = endsWithSpace;
    }

    // Any other change, including undo, redo and paste, advances the version and starts a new group.
    private bool ContinuesLastEdit() => lastVersion is not null && editor.Document.Version.BelongsToSameDocumentAs(lastVersion)
        && editor.Document.Version.CompareAge(lastVersion) == 0 && editor.CaretOffset == lastCaret && editor.SelectionLength == 0
        && Environment.TickCount64 - lastEditTime < PauseMilliseconds;

    private static bool StartsWithWord(string? text) => !string.IsNullOrEmpty(text) && !char.IsWhiteSpace(text[0]);

    private static bool EndsWithSpace(string? text) => !string.IsNullOrEmpty(text) && char.IsWhiteSpace(text[^1]);

    private static bool IsPlainBackspace(KeyEventArgs key) => key.Key == Key.Back && key.KeyModifiers == KeyModifiers.None;
}
