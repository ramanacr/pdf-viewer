using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Runtime;
using Android.Text;
using Android.Text.Style;
using Android.Views;
using Android.Widget;
using PdfEngine.Vector.Editing;
using PdfViewer.Editing;
using PdfViewer.Web.Engine;
using Color = Android.Graphics.Color;

namespace PdfViewer.Android;

/// <summary>
/// A paragraph of "Edit text and images" edited on the page, as in a word processor: a tap on a
/// paragraph puts the caret there and shows the keyboard (a long press selects a word). The shared
/// paragraph editor and the engine's layout (<see cref="ViewerTextEdit"/>, over the screen's drawing
/// document) place the caret, the selection and the characters; once typing pauses, the edited area
/// is drawn by the engine with the edit made, on a worker thread. The formatting bar over the
/// keyboard sets the font, size, bold, italic, colour and alignment, and adds a paragraph below.
/// The edit ends with a tap outside the paragraph, Done or Back (the first Back closes the keyboard):
/// it is then written as one edit of the screen (one Undo step). An edit that cannot be written stays
/// open, and Save, leaving the screen and closing the document write it first.
/// </summary>
public partial class MainActivity
{
    /// <summary>Typing pauses this long (ms) before the edited area is drawn by the engine.</summary>
    private const int LiveRenderDelay = 250;

    /// <summary>The most pixels a drawing of the edited area, or of the part of the page shown when zoomed, may have.</summary>
    private const int MaxOverlayPixels = 4_000_000;

    /// <summary>The formatting bar's buttons, kept to show the look at the caret.</summary>
    private sealed class FormatBar
    {
        public TextView Font = null!, Size = null!, Bold = null!, Italic = null!, Colour = null!, Align = null!, Redo = null!;
    }

    /// <summary>The system clipboard for the paragraph editor: read only when Paste is chosen; nothing is copied from a document that forbids it.</summary>
    private sealed class AndroidTextClipboard(MainActivity activity, bool canCopy) : ITextClipboard
    {
        private global::Android.Content.ClipboardManager? Manager => activity.GetSystemService(ClipboardService)?.JavaCast<global::Android.Content.ClipboardManager>();

        public string? GetText()
        {
            var clip = Manager?.PrimaryClip;
            if (clip == null || clip.ItemCount == 0) return null;
            return clip.GetItemAt(0)?.CoerceToText(activity)?.ToString();
        }

        public void SetText(string text)
        {
            if (!canCopy)
            {
                Toast.MakeText(activity, "This document does not allow copying its text.", ToastLength.Short)?.Show();
                return;
            }
            if (Manager is { } manager) manager.PrimaryClip = ClipData.NewPlainText("Text", text);
        }
    }

    // ------------------------------------------------------------------ beginning

    /// <summary>
    /// Edits paragraph <paramref name="textId"/> of the page shown: the caret at <paramref name="at"/>
    /// (page as shown, points; the end of the text when null), or the word there selected.
    /// </summary>
    private void BeginParagraphEdit(ContentEditor editor, int textId, PointF? at, bool selectWord = false)
    {
        if (!ReferenceEquals(editor, _contentEditor) || editor.Renderer is not { } renderer || editor.Items is not { } items) return;
        if (items.Texts.All(t => t.Id != textId)) return;
        EndParagraphEdit(editor);
        editor.Placing = ContentPlacing.None;
        editor.View.Placing = false;
        var edit = new ViewerTextEdit(renderer, items, textId, new AndroidTextClipboard(this, editor.Doc.CanCopy), SynchronizationContext.Current);
        editor.TextEdit = edit;
        editor.LiveVersion = -1;
        if (at == null) edit.Editor.MoveTo(edit.Editor.Text.Length);
        editor.View.Select(null);
        editor.View.BeginText(edit);
        if (Window is { } window && editor.SoftInputBefore == null)
        {
            editor.SoftInputBefore = window.Attributes?.SoftInputMode ?? SoftInput.StateUnspecified;
            // The page above the keyboard, the formatting bar on it.
            window.SetSoftInputMode(SoftInput.AdjustResize);
        }
        bool placed = false;
        edit.Changed += () =>
        {
            if (!ReferenceEquals(editor.TextEdit, edit)) return;
            if (!placed && edit.Editor.HasLayout)
            {
                // The first layout: the caret where the finger was, the page zoomed so the text can be read.
                placed = true;
                if (at is { } point)
                {
                    if (selectWord) editor.View.SelectWordAt(point);
                    else edit.Editor.MoveTo(edit.HitTest(point.X, point.Y));
                }
                ZoomForEditing(editor, edit);
            }
            ParagraphEditChanged(editor, edit);
        };
        UpdateContentChrome(editor);
    }

    /// <summary>Zooms the page in so the paragraph's lines are big enough to edit (when they are not), and brings the caret into sight.</summary>
    private void ZoomForEditing(ContentEditor editor, ViewerTextEdit edit)
    {
        var view = editor.View;
        if (edit.Caret is not { } caret || view.Width <= 0) return;
        float scale = view.PixelsPerPoint;
        double line = Math.Sqrt((caret.X2 - caret.X1) * (caret.X2 - caret.X1) + (caret.Y2 - caret.Y1) * (caret.Y2 - caret.Y1)) * scale;
        var b = edit.EditBounds;
        if (line >= 1)
        {
            // Lines 24 dp high, or less (down to 16 dp) where that keeps the paragraph's width on the screen.
            double readable = Dp(24) / line, least = Dp(16) / line, fitWidth = (view.Width - Dp(32)) / Math.Max(1, b.Width * scale);
            double factor = Math.Min(readable, Math.Max(fitWidth, least));
            if (factor >= 1.15)
            {
                float zoom = (float)Math.Clamp(view.Zoom * factor, 1, ContentEditView.MaxZoom);
                var centre = new PointF((float)(b.X + b.Width / 2), (float)((caret.Y1 + caret.Y2) / 2));
                view.ZoomTo(zoom, centre, view.Width / 2f, view.Height * 0.35f);
            }
        }
        view.RevealCaret();
    }

    // ------------------------------------------------------------------ while editing

    /// <summary>The edit changed: the bar shows the look at the caret, and the edited area is drawn again once typing pauses.</summary>
    private void ParagraphEditChanged(ContentEditor editor, ViewerTextEdit edit)
    {
        UpdateFormatBar(editor, edit);
        // Drawn again for a new version of the edit, and when its layout came and the area grew or shrank.
        if (edit.Editor.Version == editor.LiveVersion && edit.EditBounds == editor.LiveBounds) return;
        editor.LiveVersion = edit.Editor.Version;
        editor.LiveBounds = edit.EditBounds;
        editor.LiveRender?.Cancel();
        editor.LiveRender = null;
        if (editor.LiveTimer != null) editor.View.RemoveCallbacks(editor.LiveTimer);
        if (!edit.Editor.IsModified)
        {
            editor.View.SetLive(null, new RectF(), -1);
            return;
        }
        editor.LiveTimer = new Java.Lang.Runnable(() =>
        {
            editor.LiveTimer = null;
            _ = RenderParagraphEditAsync(editor, edit);
        });
        editor.View.PostDelayed(editor.LiveTimer, LiveRenderDelay);
    }

    /// <summary>The edited area drawn by the engine with the edit made (a worker thread), shown when it is still of the edit as it is.</summary>
    private async Task RenderParagraphEditAsync(ContentEditor editor, ViewerTextEdit edit)
    {
        if (!ReferenceEquals(editor.TextEdit, edit) || !edit.Editor.IsModified) return;
        var cts = new CancellationTokenSource();
        editor.LiveRender = cts;
        var b = edit.EditBounds;
        double scale = editor.View.PixelsPerPoint;
        double pixels = (b.Width + 4) * (b.Height + 4) * scale * scale;
        if (pixels > MaxOverlayPixels) scale *= Math.Sqrt(MaxOverlayPixels / pixels);
        Bitmap? bitmap = null;
        try
        {
            var live = await edit.RenderLiveAsync(Math.Max(0.05, scale), false, cts.Token);
            if (live is not { } r || cts.IsCancellationRequested) return;
            bitmap = await Task.Run(() => ToBitmap(r.Bitmap), cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(editor.TextEdit, edit) || r.Version != edit.Editor.Version) return;
            editor.View.SetLive(bitmap, new RectF((float)r.Area.X, (float)r.Area.Y, (float)(r.Area.X + r.Area.Width), (float)(r.Area.Y + r.Area.Height)), r.Version);
            bitmap = null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The characters stay drawn where the layout puts them; the edit itself is not affected.
        }
        finally
        {
            bitmap?.Recycle();
            if (ReferenceEquals(editor.LiveRender, cts)) editor.LiveRender = null;
            cts.Dispose();
        }
    }

    /// <summary>The engine's pixels (BGRA, as Android's ARGB ints) as an Android bitmap.</summary>
    private static Bitmap ToBitmap(ViewerBitmap rendered)
    {
        var colors = new int[rendered.Width * rendered.Height];
        Buffer.BlockCopy(rendered.Pixels.Array!, rendered.Pixels.Offset, colors, 0, colors.Length * 4);
        return Bitmap.CreateBitmap(colors, rendered.Width, rendered.Height, Bitmap.Config.Argb8888!)
               ?? throw new UserMessageException("The page could not be drawn.");
    }

    /// <summary>The page stopped zooming or moving: the part shown is drawn again sharp at that zoom (a worker thread).</summary>
    private async Task RenderContentDetailAsync(ContentEditor editor)
    {
        var view = editor.View;
        if (!ReferenceEquals(editor, _contentEditor)) return;
        if (view.Zoom <= 1.01f || editor.Renderer is not { } renderer)
        {
            view.SetDetail(null, new RectF());
            return;
        }
        editor.DetailRender?.Cancel();
        var cts = new CancellationTokenSource();
        editor.DetailRender = cts;
        byte[] revision = editor.Current;
        int page = editor.Page;
        var area = view.VisibleArea();
        double scale = view.PixelsPerPoint;
        double pixels = area.Width() * area.Height() * scale * scale;
        if (pixels > MaxOverlayPixels) scale *= Math.Sqrt(MaxOverlayPixels / pixels);
        Bitmap? bitmap = null;
        try
        {
            var (shown, made) = await Task.Run(async () =>
            {
                var target = renderer.Pages[page - 1];
                var (pw, ph) = PageTiles.PixelSize(target, scale);
                int x0 = Math.Clamp((int)Math.Floor(area.Left * scale), 0, pw), y0 = Math.Clamp((int)Math.Floor(area.Top * scale), 0, ph);
                int x1 = Math.Clamp((int)Math.Ceiling(area.Right * scale), 0, pw), y1 = Math.Clamp((int)Math.Ceiling(area.Bottom * scale), 0, ph);
                if (x1 <= x0 || y1 <= y0) return (new RectF(), (Bitmap?)null);
                var rendered = await renderer.RenderRegionAsync(page, scale, new PageTile(0, 0, x0, y0, x1 - x0, y1 - y0), false, cts.Token);
                var r = new RectF((float)(x0 / scale), (float)(y0 / scale), (float)(x1 / scale), (float)(y1 / scale));
                return (r, (Bitmap?)ToBitmap(rendered));
            }, cts.Token);
            bitmap = made;
            if (bitmap == null || cts.IsCancellationRequested || !ReferenceEquals(editor, _contentEditor) || editor.Page != page || !ReferenceEquals(editor.Current, revision)) return;
            view.SetDetail(bitmap, shown);
            bitmap = null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The page stays drawn at the size that fits the view.
        }
        finally
        {
            bitmap?.Recycle();
            if (ReferenceEquals(editor.DetailRender, cts)) editor.DetailRender = null;
            cts.Dispose();
        }
    }

    // ------------------------------------------------------------------ ending

    /// <summary>
    /// Writes the paragraph edit (one edit of the screen) and ends it; true when there is no edit any
    /// more. When the edit cannot be written it stays open, as typed.
    /// </summary>
    private async Task<bool> CommitParagraphEditAsync(ContentEditor editor)
    {
        if (editor.TextEdit is not { } edit) return true;
        if (editor.Committing) return false;
        if (!edit.Editor.IsModified)
        {
            EndParagraphEdit(editor);
            return true;
        }
        editor.Committing = true;
        editor.View.InputBlocked = true;
        bool written;
        try
        {
            written = await ApplyContentEditAsync(editor, edit.Editor.ToEdit(editor.Page), "Text changed.");
        }
        finally
        {
            editor.Committing = false;
        }
        if (written)
        {
            EndParagraphEdit(editor);
            return true;
        }
        if (ReferenceEquals(editor.TextEdit, edit))
        {
            // Not written: the edit stays as it was, the keyboard back.
            editor.View.ResumeInput();
            UpdateContentChrome(editor);
        }
        return false;
    }

    /// <summary>Writes the paragraph edit, then runs <paramref name="then"/> (not when the edit could not be written).</summary>
    private async Task CommitParagraphThenAsync(ContentEditor editor, Action then)
    {
        if (await CommitParagraphEditAsync(editor) && ReferenceEquals(editor, _contentEditor)) then();
    }

    /// <summary>Ends the paragraph edit without writing it (written already, or dropped with the screen).</summary>
    private void EndParagraphEdit(ContentEditor editor)
    {
        if (editor.TextEdit is not { } edit) return;
        editor.TextEdit = null;
        editor.Format = null;
        editor.LiveRender?.Cancel();
        editor.LiveRender = null;
        if (editor.LiveTimer != null) editor.View.RemoveCallbacks(editor.LiveTimer);
        editor.LiveTimer = null;
        editor.View.EndText();
        edit.Dispose();
        if (editor.SoftInputBefore is { } before)
        {
            Window?.SetSoftInputMode(before);
            editor.SoftInputBefore = null;
        }
        UpdateContentChrome(editor);
    }

    /// <summary>Back while a paragraph is edited (the keyboard closed first): the edit is written. True when Back was taken.</summary>
    private bool ParagraphEditBack()
    {
        if (_contentEditor is not { TextEdit: not null } editor || !ReferenceEquals(_toolOverlay, editor.Screen)) return false;
        if (!editor.Committing) _ = CommitParagraphEditAsync(editor);
        return true;
    }

    /// <summary>A tap while a paragraph is edited, outside it: the edit is written, then what was tapped is edited or selected.</summary>
    private void TappedWhileEditing(ContentEditor editor, ContentEditView.Box? box, PointF point, bool longPress)
    {
        if (editor.Committing) return;
        _ = CommitParagraphThenAsync(editor, () =>
        {
            // The write gave the page's items new ids: what is at the point now.
            if (box?.Kind == PdfEditTarget.Image)
            {
                var picture = editor.View.Boxes.Where(b => b.Kind == PdfEditTarget.Image && b.Shown.Contains(point.X, point.Y))
                    .OrderBy(b => b.Shown.Width() * b.Shown.Height()).FirstOrDefault();
                SelectContent(editor, picture);
                return;
            }
            if (box?.Kind != PdfEditTarget.Text || editor.Items is not { } items) return;
            if (ViewerTextEdit.ParagraphAt(items, editor.Geometry, point.X, point.Y, 8) is { } paragraph)
                BeginParagraphEdit(editor, paragraph.Id, point, longPress);
        });
    }

    /// <summary>"Move or delete": the edit is written and the paragraph selected as a box (to drag it, or delete it).</summary>
    private void SelectEditedParagraph(ContentEditor editor)
    {
        if (editor.TextEdit is not { } edit) return;
        var b = edit.EditBounds;
        var centre = new PointF((float)(b.X + b.Width / 2), (float)(b.Y + Math.Min(b.Height / 2, 6)));
        _ = CommitParagraphThenAsync(editor, () =>
        {
            if (editor.Items is not { } items) return;
            var paragraph = ViewerTextEdit.ParagraphAt(items, editor.Geometry, centre.X, centre.Y, 12);
            SelectContent(editor, paragraph == null ? null : editor.View.Boxes.FirstOrDefault(x => x.Kind == PdfEditTarget.Text && x.Id == paragraph.Id));
        });
    }

    // ------------------------------------------------------------------ the formatting bar

    /// <summary>The bar while a paragraph is edited: Done, font, size, bold, italic, colour, alignment, a new paragraph below, redo, and move or delete.</summary>
    private void BuildFormatBar(ContentEditor editor, ViewerTextEdit edit)
    {
        var bar = new FormatBar();
        AddContentAction(editor, "Done", "Finish editing the paragraph", () => _ = CommitParagraphEditAsync(editor));
        bar.Font = AddFormatButton(editor, "Font", "Font", anchor => ChooseFont(editor, edit, anchor));
        bar.Size = AddFormatButton(editor, "Size", "Font size", anchor => ChooseSize(editor, edit, anchor));
        bar.Bold = AddFormatButton(editor, "B", "Bold", _ => edit.Editor.ToggleBold());
        bar.Bold.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        bar.Italic = AddFormatButton(editor, "I", "Italic", _ => edit.Editor.ToggleItalic());
        bar.Italic.SetTypeface(Typeface.Serif, TypefaceStyle.Italic);
        bar.Colour = AddFormatButton(editor, "Colour", "Text colour", anchor => ChooseColour(editor, edit, anchor));
        bar.Align = AddFormatButton(editor, "Align", "Alignment", anchor => ChooseAlignment(editor, edit, anchor));
        AddFormatButton(editor, "¶ New", "New paragraph below", _ => edit.Editor.NewParagraphBelow());
        bar.Redo = AddFormatButton(editor, "↷", "Redo", _ => edit.Editor.Redo());
        AddFormatButton(editor, "Move…", "Finish editing and select the paragraph to move or delete it", _ => SelectEditedParagraph(editor));
        editor.Format = bar;
        UpdateFormatBar(editor, edit);
    }

    private TextView AddFormatButton(ContentEditor editor, string text, string description, Action<View> run)
    {
        TextView? button = null;
        button = ToolButton(text, description, (_, _) =>
        {
            if (editor.Committing || !ReferenceEquals(editor.TextEdit, editor.View.TextEdit)) return;
            run(button!);
        });
        button.SetTextColor(TextColor);
        editor.Actions.AddView(button);
        return button;
    }

    /// <summary>The bar as the look at the caret (or of the selection) is: the font and size named, bold and italic shown on or off.</summary>
    private void UpdateFormatBar(ContentEditor editor, ViewerTextEdit edit)
    {
        var look = edit.Editor.CurrentLook();
        if (editor.Format is { } bar)
        {
            string font = look.FontFamily is { } family ? ShortFontName(family) : "Font";
            bar.Font.Text = font + " ▾";
            bar.Font.ContentDescription = look.FontFamily is { } f ? $"Font: {ShortFontName(f)}" : "Font: mixed";
            bar.Size.Text = (look.Size is { } size ? $"{size:0.#}" : "Size") + " ▾";
            bar.Size.ContentDescription = look.Size is { } s ? $"Font size: {s:0.#} points" : "Font size: mixed";
            SetToggle(bar.Bold, "Bold", look.Bold == true);
            SetToggle(bar.Italic, "Italic", look.Italic == true);
            var colour = look.Color is { } c ? Color.Rgb((int)(c.R * 255), (int)(c.G * 255), (int)(c.B * 255)) : TextColor;
            var label = new SpannableString("■ Colour");
            label.SetSpan(new ForegroundColorSpan(colour), 0, 1, SpanTypes.ExclusiveExclusive);
            bar.Colour.TextFormatted = label;
            string align = edit.Editor.Alignment switch
            {
                PdfTextAlignment.Center => "Centre",
                PdfTextAlignment.Right => "Right",
                PdfTextAlignment.Justified => "Justify",
                _ => "Left",
            };
            bar.Align.Text = align + " ▾";
            bar.Align.ContentDescription = "Alignment: " + align;
            SetContentEnabled(bar.Redo, edit.Editor.CanRedo);
        }
        SetContentEnabled(editor.Undo, edit.Editor.CanUndo);
        editor.Hint.Text = edit.Overlapped.Count > 0
            ? "The paragraph now reaches over other content (outlined in red). Tap outside it, Done or Back to finish."
            : "Type to change the paragraph. Tap outside it, Done or Back to finish; Undo undoes typing.";
    }

    private void SetToggle(TextView button, string name, bool on)
    {
        button.Selected = on;
        button.SetBackgroundColor(on ? Color.Argb(60, AccentColor.R, AccentColor.G, AccentColor.B) : Color.Transparent);
        if (OperatingSystem.IsAndroidVersionAtLeast(30)) button.StateDescription = on ? "on" : "off";
        else button.ContentDescription = $"{name}, {(on ? "on" : "off")}";
    }

    /// <summary>A font's name without its subset tag ("ABCDEF+") or style suffix, short enough for the bar.</summary>
    private static string ShortFontName(string family)
    {
        string name = family.Length > 7 && family[6] == '+' ? family[7..] : family;
        int dash = name.IndexOf('-');
        if (dash > 0) name = name[..dash];
        return name.Length > 14 ? name[..13] + "…" : name;
    }

    private void Choose(View anchor, IReadOnlyList<string> items, int selected, Action<int> chosen)
    {
        var popup = new PopupMenu(this, anchor);
        for (int i = 0; i < items.Count; i++)
        {
            var item = popup.Menu!.Add(0, i, i, items[i]);
            if (i == selected) item?.SetCheckable(true)?.SetChecked(true);
        }
        popup.MenuItemClick += (_, e) =>
        {
            if (e.Item != null) chosen(e.Item.ItemId);
        };
        popup.Show();
    }

    private void ChooseFont(ContentEditor editor, ViewerTextEdit edit, View anchor)
    {
        // The paragraph's own font first, then the three families every device has.
        var families = new List<(string Name, string Family)>();
        string own = edit.Paragraph.FontFamily ?? edit.Paragraph.FontName;
        if (!NewTextFonts.Any(f => f.Family.Equals(own, StringComparison.OrdinalIgnoreCase))) families.Add((ShortFontName(own) + " (the paragraph's)", own));
        families.AddRange(NewTextFonts.Select(f => ($"{f.Name} ({f.Family})", f.Family)));
        string? current = edit.Editor.CurrentLook().FontFamily;
        Choose(anchor, families.Select(f => f.Name).ToList(), families.FindIndex(f => f.Family == current),
            i => edit.Editor.Format(new TextFormat(FontFamily: families[i].Family)));
    }

    private void ChooseSize(ContentEditor editor, ViewerTextEdit edit, View anchor)
    {
        double? current = edit.Editor.CurrentLook().Size;
        Choose(anchor, NewTextSizes.Select(s => $"{s} pt").ToList(), Array.FindIndex(NewTextSizes, s => current is { } c && Math.Abs(c - s) < 0.05),
            i => edit.Editor.Format(new TextFormat(Size: NewTextSizes[i])));
    }

    private void ChooseColour(ContentEditor editor, ViewerTextEdit edit, View anchor)
    {
        var current = edit.Editor.CurrentLook().Color;
        Choose(anchor, NewTextColours.Select(c => c.Name).ToList(),
            Array.FindIndex(NewTextColours, c => current is { } k && Math.Abs(k.R - c.R) < 0.01 && Math.Abs(k.G - c.G) < 0.01 && Math.Abs(k.B - c.B) < 0.01),
            i => edit.Editor.Format(new TextFormat(Color: new TextRgb(NewTextColours[i].R, NewTextColours[i].G, NewTextColours[i].B))));
    }

    private static readonly (string Name, PdfTextAlignment Alignment)[] Alignments =
    [
        ("Left", PdfTextAlignment.Left), ("Centre", PdfTextAlignment.Center), ("Right", PdfTextAlignment.Right), ("Justify", PdfTextAlignment.Justified),
    ];

    private void ChooseAlignment(ContentEditor editor, ViewerTextEdit edit, View anchor) =>
        Choose(anchor, Alignments.Select(a => a.Name).ToList(), Array.FindIndex(Alignments, a => a.Alignment == edit.Editor.Alignment),
            i => edit.Editor.SetAlignment(Alignments[i].Alignment));
}
