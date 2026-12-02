using System.Runtime.Versioning;
using Android.Runtime;
using Android.Text;
using Android.Views.InputMethods;
using PdfViewer.Editing;

namespace PdfViewer.Android;

/// <summary>
/// The system keyboard's connection to the paragraph edited on the page (<see cref="ContentEditView"/>):
/// each call goes to the shared <see cref="TextInputBridge"/>, which edits the paragraph, and the
/// keyboard is told the new selection and composing region when the call (or a batch of calls)
/// is done. Key events (Enter, Delete, a hardware keyboard's keys) go to the view as key events, as
/// the base class sends them. What the base class reads itself (the surrounding text, the caps mode)
/// it reads from a copy of the text kept in step with the paragraph.
/// </summary>
internal sealed class ParagraphInputConnection(ContentEditView view, TextInputBridge bridge) : BaseInputConnection(view, true)
{
    private int _batch;

    /// <summary>Within a batch of edits: the keyboard is told of them at its end.</summary>
    public bool InBatch => _batch > 0;

    public override IEditable? Editable => view.Mirror();

    /// <summary>Runs a call on the bridge; <paramref name="typing"/> when it changes the text (the selection's handles and menu go).</summary>
    private bool Edit(Action change, bool typing = true)
    {
        if (!view.AcceptsInput(bridge)) return false;
        change();
        if (typing) view.InputChanged();
        if (_batch == 0) view.InputDone();
        return true;
    }

    public override bool BeginBatchEdit()
    {
        if (!view.AcceptsInput(bridge)) return false;
        _batch++;
        return true;
    }

    public override bool EndBatchEdit()
    {
        if (_batch > 0 && --_batch == 0) view.InputDone();
        return _batch > 0;
    }

    public override bool CommitText(Java.Lang.ICharSequence? text, int newCursorPosition) =>
        Edit(() => bridge.CommitText(text?.ToString() ?? "", newCursorPosition));

    public override bool SetComposingText(Java.Lang.ICharSequence? text, int newCursorPosition) =>
        Edit(() => bridge.SetComposingText(text?.ToString() ?? "", newCursorPosition));

    public override bool SetComposingRegion(int start, int end) => Edit(() => bridge.SetComposingRegion(start, end), typing: false);

    public override bool FinishComposingText() => Edit(bridge.FinishComposingText, typing: false);

    public override bool DeleteSurroundingText(int beforeLength, int afterLength) =>
        Edit(() => bridge.DeleteSurroundingText(beforeLength, afterLength));

    public override bool DeleteSurroundingTextInCodePoints(int beforeLength, int afterLength) =>
        Edit(() => bridge.DeleteSurroundingTextInCodePoints(beforeLength, afterLength));

    public override bool SetSelection(int start, int end) => Edit(() => bridge.SetSelection(start, end), typing: false);

    public override bool CommitCompletion(CompletionInfo? text) =>
        text?.TextFormatted is { } completion && Edit(() => bridge.CommitText(completion.ToString(), 1));

    public override bool CommitCorrection(CorrectionInfo? correctionInfo) => true;

    [SupportedOSPlatform("android34.0")]
    public override bool ReplaceText(int start, int end, Java.Lang.ICharSequence text, int newCursorPosition, TextAttribute? textAttribute) =>
        Edit(() =>
        {
            // As BaseInputConnection.replaceText: start..end becomes the selection, which the text replaces.
            bridge.FinishComposingText();
            bridge.SetSelection(start, end);
            bridge.CommitText(text.ToString(), newCursorPosition);
        });

    public override Java.Lang.ICharSequence? GetTextBeforeCursorFormatted(int length, [GeneratedEnum] GetTextFlags flags) =>
        new Java.Lang.String(bridge.TextBeforeCursor(length));

    public override Java.Lang.ICharSequence? GetTextAfterCursorFormatted(int length, [GeneratedEnum] GetTextFlags flags) =>
        new Java.Lang.String(bridge.TextAfterCursor(length));

    public override Java.Lang.ICharSequence? GetSelectedTextFormatted([GeneratedEnum] GetTextFlags flags) =>
        bridge.SelectionEnd > bridge.SelectionStart ? new Java.Lang.String(bridge.SelectedText) : null;

    public override bool PerformContextMenuAction(int id) => view.AcceptsInput(bridge) && view.ContextAction(id);

    /// <summary>Enter has no action of its own here (it types a new paragraph as a key).</summary>
    public override bool PerformEditorAction([GeneratedEnum] ImeAction actionCode) => true;

    public override bool RequestCursorUpdates(int cursorUpdateMode) => false;

    public override void CloseConnection()
    {
        bridge.ClearComposing();
        _batch = 0;
        base.CloseConnection();
    }
}
