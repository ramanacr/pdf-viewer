using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PdfEngine.Vector.Editing;
using PdfViewer.Themes;
using PdfViewer.ViewModels;

namespace PdfViewer.Views;

/// <summary>
/// The page's paragraphs and images while text and images are edited: outlined, selectable,
/// movable by dragging, images resizable by their corners, paragraphs edited on the page itself (a
/// <see cref="ParagraphEditorSurface"/> with its <see cref="TextFormatBar"/>). New text is typed into
/// a text box where it starts. Laid out in unrotated page space like every overlay; the page's
/// rotation turns it with the page.
/// </summary>
public sealed class ContentEditLayer : Canvas
{
    public static readonly DependencyProperty PageProperty = DependencyProperty.Register(
        nameof(Page), typeof(PageViewModel), typeof(ContentEditLayer),
        new PropertyMetadata(null, (d, e) => ((ContentEditLayer)d).OnPageChanged(e)));

    public PageViewModel? Page
    {
        get => (PageViewModel?)GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    private static readonly Brush Accent = Freeze(new SolidColorBrush(Color.FromRgb(0x1A, 0x73, 0xE8)));
    private static readonly Brush Faint = Freeze(new SolidColorBrush(Color.FromArgb(0x90, 0x70, 0x70, 0x70)));
    private static readonly Brush HoverFill = Freeze(new SolidColorBrush(Color.FromArgb(0x18, 0x1A, 0x73, 0xE8)));
    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    private MainViewModel? _owner;
    private TextBox? _editor; // new text only
    private ParagraphEditorSurface? _surface;
    private TextFormatBar? _bar;
    private ContentEditItem? _editing;
    private Point? _addAt;

    // Dragging: the item, where the mouse went down, and whether it is a move or a corner resize.
    private ContentEditItem? _dragItem;
    private Point _dragStart;
    private int _dragCorner = -1; // -1 move, 0..3 top-left, top-right, bottom-right, bottom-left
    private Rectangle? _ghost;
    private bool _dragged;

    public ContentEditLayer()
    {
        IsHitTestVisible = false;
        Focusable = true;
        MouseLeftButtonDown += OnBackgroundDown;
    }

    private void OnPageChanged(DependencyPropertyChangedEventArgs e)
    {
        if (_surface != null)
        {
            // The layer shows another page now (it is reused as pages scroll): the edit is kept, as by a click elsewhere.
            CommitEditor();
        }
        Unwatch();
        if (e.OldValue is PageViewModel old)
        {
            old.EditItems.CollectionChanged -= OnItemsChanged;
            old.PropertyChanged -= OnPagePropertyChanged;
        }
        if (_owner != null) _owner.PropertyChanged -= OnOwnerChanged;
        _owner = null;
        if (e.NewValue is PageViewModel page)
        {
            page.EditItems.CollectionChanged += OnItemsChanged;
            page.PropertyChanged += OnPagePropertyChanged;
            _owner = page.Owner;
            if (_owner != null) _owner.PropertyChanged += OnOwnerChanged;
        }
        UpdateMode();
        Rebuild();
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset || e.OldItems != null) Unwatch();
        Rebuild();
    }

    private void OnPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PageViewModel.UnrotatedDisplayWidth) or nameof(PageViewModel.UnrotatedDisplayHeight) or nameof(PageViewModel.DisplayScale))
        {
            if (_surface != null)
            {
                // The paragraph's edit goes on at the new size; its live drawing is made again at it.
                _surface.Width = W;
                _surface.Height = H;
                PlaceBar();
                _surface.Session.Redraw();
            }
            else CancelEditor();
            Rebuild();
        }
    }

    private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsEditingContent) or nameof(MainViewModel.IsAddingText))
        {
            UpdateMode();
            if (_owner is { IsEditingContent: false }) CancelEditor();
        }
        else if (e.PropertyName == nameof(MainViewModel.SelectedEditItem)) Rebuild();
        else if (e.PropertyName == nameof(MainViewModel.ActiveTextEdit)) OnActiveTextEditChanged();
    }

    /// <summary>
    /// Follows the view model's paragraph edit: closes the surface when the edit ended elsewhere (a
    /// new revision, the edit mode turned off), and opens one when an edit of this page comes back
    /// (its write was declined or failed) while this layer is shown.
    /// </summary>
    private void OnActiveTextEditChanged()
    {
        var active = _owner?.ActiveTextEdit;
        if (_surface != null && !ReferenceEquals(active, _surface.Session))
        {
            CloseSurface();
            Rebuild();
        }
        if (active != null && _surface == null && IsVisible && Page is { } page && page.PageNumber == active.Item.PageNumber && page.EditItems.Contains(active.Item))
            OpenSurface(active);
    }

    private void UpdateMode()
    {
        bool editing = _owner?.IsEditingContent == true;
        IsHitTestVisible = editing;
        // Clicks between items fall through to the page, except when placing new text, or while a
        // paragraph is edited (a click elsewhere on the page keeps the edit).
        Background = editing && (_owner!.IsAddingText || _surface != null) ? Brushes.Transparent : null;
        Cursor = editing && _owner!.IsAddingText ? Cursors.IBeam : null;
    }

    private double W => Page?.UnrotatedDisplayWidth ?? 0;
    private double H => Page?.UnrotatedDisplayHeight ?? 0;
    private Rect ToScreen(Rect n) => new(n.X * W, n.Y * H, Math.Max(2, n.Width * W), Math.Max(2, n.Height * H));

    // Items whose changes (overlapped or not) are followed, and how many paragraphs the edit covered at the last rebuild.
    private readonly HashSet<ContentEditItem> _watched = new();
    private int _covered;

    private void Watch(ContentEditItem item)
    {
        if (_watched.Add(item)) item.PropertyChanged += OnItemPropertyChanged;
    }

    private void Unwatch()
    {
        foreach (var item in _watched) item.PropertyChanged -= OnItemPropertyChanged;
        _watched.Clear();
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ContentEditItem.IsOverlapped)) return;
        if (Dispatcher.CheckAccess()) Rebuild();
        else Dispatcher.BeginInvoke(Rebuild);
    }

    /// <summary>A join changes which paragraphs the edit covers: their outlines go (or come back).</summary>
    private void OnSessionGeometryChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnSessionGeometryChanged(sender, e));
            return;
        }
        if (_surface != null && _surface.Session.Paragraphs.Count != _covered) Rebuild();
    }

    private void Rebuild()
    {
        foreach (var child in Children.OfType<FrameworkElement>().Where(c => !ReferenceEquals(c, _editor) && !ReferenceEquals(c, _surface) && !ReferenceEquals(c, _bar)).ToList())
            Children.Remove(child);
        if (Page is not { } page) return;
        _covered = _surface?.Session.Paragraphs.Count ?? 0;
        foreach (var item in page.EditItems)
        {
            Watch(item);
            // The paragraphs being edited are drawn by the edit itself.
            if (ReferenceEquals(item, _editing) || _surface?.Session.Covers(item) == true) continue;
            var r = ToScreen(item.Bounds);
            bool selected = item.IsSelected;
            var box = new Rectangle
            {
                Width = r.Width + 4, Height = r.Height + 4,
                Stroke = selected ? Accent : Faint,
                StrokeThickness = selected ? 1.5 : 0.75,
                StrokeDashArray = selected ? null : new DoubleCollection { 3, 2 },
                Fill = Brushes.Transparent,
                Cursor = Cursors.SizeAll,
                Tag = item,
                ToolTip = item.Kind == ContentEditKind.Text ? "Double-click to edit the text; drag to move" : "Drag to move; drag a corner to resize",
                ContextMenu = MenuFor(item),
            };
            if (item.IsOverlapped)
            {
                // An edited paragraph now reaches over it: outlined in the warning colour, so one of them can be moved.
                box.SetResourceReference(Shape.StrokeProperty, "WarningBrush");
                box.StrokeThickness = 2;
                box.StrokeDashArray = null;
                box.ToolTip = "The edited paragraph now reaches over this. Drag one of them to move it.";
            }
            AutomationProperties.SetName(box, item.IsOverlapped ? item.AccessibleName + " (overlapped by the edited paragraph)" : item.AccessibleName);
            box.MouseEnter += (_, _) => { if (!item.IsSelected) box.Fill = HoverFill; };
            box.MouseLeave += (_, _) => box.Fill = Brushes.Transparent;
            box.MouseLeftButtonDown += (s, e) => OnItemDown(item, e, -1);
            box.MouseMove += OnDragMove;
            box.MouseLeftButtonUp += OnDragUp;
            SetLeft(box, r.X - 2);
            SetTop(box, r.Y - 2);
            Children.Add(box);

            if (selected && item.Kind == ContentEditKind.Image)
            {
                var corners = new[] { new Point(r.Left, r.Top), new Point(r.Right, r.Top), new Point(r.Right, r.Bottom), new Point(r.Left, r.Bottom) };
                for (int c = 0; c < 4; c++)
                {
                    int corner = c;
                    var handle = new Rectangle
                    {
                        Width = 9, Height = 9, Fill = Brushes.White, Stroke = Accent, StrokeThickness = 1.5,
                        Cursor = c % 2 == 0 ? Cursors.SizeNWSE : Cursors.SizeNESW,
                        ToolTip = "Drag to resize (Shift: without keeping the proportions)",
                    };
                    AutomationProperties.SetName(handle, "Resize handle");
                    handle.MouseLeftButtonDown += (s, e) => OnItemDown(item, e, corner);
                    handle.MouseMove += OnDragMove;
                    handle.MouseLeftButtonUp += OnDragUp;
                    SetLeft(handle, corners[c].X - 4.5);
                    SetTop(handle, corners[c].Y - 4.5);
                    Children.Add(handle);
                }
            }
        }
    }

    private ContextMenu MenuFor(ContentEditItem item)
    {
        var menu = new ContextMenu();
        void Add(string header, string glyph, Action action, bool mirrored = false)
        {
            var mi = new MenuItem { Header = header, Icon = IconGlyphs.CreateMenuIcon(glyph, mirrored) };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }
        if (item.Kind == ContentEditKind.Text)
        {
            Add("_Edit Text", IconGlyphs.EditContent, () => BeginEdit(item));
            Add("New _Paragraph Below", IconGlyphs.AddText, () => _ = ObserveAsync(NewParagraphBelowAsync(item)));
        }
        else
        {
            Add("_Replace Image...", IconGlyphs.AddImage, () => _ = _owner?.ReplaceImageAsync(item));
            Add("Rotate _Clockwise", IconGlyphs.Rotate, () => _ = _owner?.RotateEditItemAsync(item, 90));
            Add("Rotate C_ounterclockwise", IconGlyphs.Rotate, () => _ = _owner?.RotateEditItemAsync(item, -90), mirrored: true);
        }
        menu.Items.Add(new Separator());
        Add("_Delete", IconGlyphs.Delete, () => _ = _owner?.DeleteEditItemAsync(item));
        menu.Opened += (_, _) => { if (_owner != null) _owner.SelectedEditItem = item; };
        return menu;
    }

    // ------------------------------------------------------------------ selecting, moving, resizing

    private void OnItemDown(ContentEditItem item, MouseButtonEventArgs e, int corner)
    {
        if (_owner == null) return;
        e.Handled = true;
        CommitEditor();
        if (_owner.IsAddingText) _owner.IsAddingText = false;
        _owner.SelectedEditItem = item;
        Focus();
        if (e.ClickCount == 2 && item.Kind == ContentEditKind.Text && corner < 0)
        {
            BeginEdit(item);
            return;
        }
        if (_owner.IsWritingTextEdit) return; // the items are read again when it lands: no drag on the old ones
        _dragItem = item;
        _dragCorner = corner;
        _dragStart = e.GetPosition(this);
        _dragged = false;
        ((UIElement)e.Source).CaptureMouse();
    }

    private void OnDragMove(object sender, MouseEventArgs e)
    {
        if (_dragItem == null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(this);
        var d = p - _dragStart;
        if (!_dragged && Math.Abs(d.X) < 3 && Math.Abs(d.Y) < 3) return;
        _dragged = true;
        var r = ToScreen(_dragItem.Bounds);
        var ghost = GhostRect(r, d, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        if (_ghost == null)
        {
            _ghost = new Rectangle { Stroke = Accent, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 2 }, Fill = HoverFill, IsHitTestVisible = false };
            Children.Add(_ghost);
        }
        _ghost.Width = ghost.Width;
        _ghost.Height = ghost.Height;
        SetLeft(_ghost, ghost.X);
        SetTop(_ghost, ghost.Y);
    }

    /// <summary>Where the item would go: moved by <paramref name="d"/>, or with the dragged corner moved (proportionally unless <paramref name="free"/>).</summary>
    private Rect GhostRect(Rect r, Vector d, bool free)
    {
        if (_dragCorner < 0) return new Rect(r.X + d.X, r.Y + d.Y, r.Width, r.Height);
        // The corner opposite the dragged one stays put.
        var fixedCorner = _dragCorner switch { 0 => r.BottomRight, 1 => r.BottomLeft, 2 => r.TopLeft, _ => r.TopRight };
        var moving = _dragCorner switch { 0 => r.TopLeft, 1 => r.TopRight, 2 => r.BottomRight, _ => r.BottomLeft } + d;
        double w = Math.Max(4, Math.Abs(moving.X - fixedCorner.X)), h = Math.Max(4, Math.Abs(moving.Y - fixedCorner.Y));
        if (!free)
        {
            double k = Math.Max(w / r.Width, h / r.Height);
            w = r.Width * k;
            h = r.Height * k;
        }
        double x = moving.X < fixedCorner.X ? fixedCorner.X - w : fixedCorner.X;
        double y = moving.Y < fixedCorner.Y ? fixedCorner.Y - h : fixedCorner.Y;
        return new Rect(x, y, w, h);
    }

    private void OnDragUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragItem == null) return;
        var item = _dragItem;
        _dragItem = null;
        ((UIElement)sender).ReleaseMouseCapture();
        if (_ghost != null) { Children.Remove(_ghost); _ghost = null; }
        if (!_dragged || _owner == null || W <= 0 || H <= 0) return;
        e.Handled = true;
        var d = e.GetPosition(this) - _dragStart;
        if (_dragCorner < 0)
        {
            _ = _owner.MoveEditItemAsync(item, new Vector(d.X / W, d.Y / H));
        }
        else
        {
            var g = GhostRect(ToScreen(item.Bounds), d, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            _ = _owner.ResizeEditItemAsync(item, new Rect(g.X / W, g.Y / H, g.Width / W, g.Height / H));
        }
    }

    private void OnBackgroundDown(object sender, MouseButtonEventArgs e)
    {
        if (_owner == null || !ReferenceEquals(e.OriginalSource, this)) return;
        if (_surface != null)
        {
            // A click elsewhere on the page keeps the paragraph's edit.
            e.Handled = true;
            CommitEditor();
            return;
        }
        if (_owner.IsAddingText && W > 0 && H > 0)
        {
            e.Handled = true;
            CommitEditor();
            var p = e.GetPosition(this);
            _addAt = new Point(p.X / W, p.Y / H);
            OpenEditor(new Rect(p.X, p.Y, Math.Max(120, W * 0.3), 0));
        }
    }

    // ------------------------------------------------------------------ editing a paragraph on the page

    /// <summary>
    /// Starts editing a paragraph where it is: the caret, the selection and the edited text drawn on
    /// the page. An edit being written is waited for first (the paragraph is then found again in the
    /// new revision).
    /// </summary>
    public void BeginEdit(ContentEditItem item)
    {
        if (item.Kind != ContentEditKind.Text || _owner == null || Page == null) return;
        CommitEditor();
        _ = ObserveAsync(BeginEditAsync(_owner, item));
    }

    /// <summary>Edits a paragraph with a new, empty paragraph below it, the caret in it.</summary>
    private async Task NewParagraphBelowAsync(ContentEditItem item)
    {
        if (item.Kind != ContentEditKind.Text || _owner is not { } owner) return;
        CommitEditor();
        await BeginEditAsync(owner, item);
        if (owner.ActiveTextEdit is { } session && ReferenceEquals(_surface?.Session, session)) session.NewParagraphBelowCommand.Execute(null);
    }

    private async Task BeginEditAsync(MainViewModel owner, ContentEditItem item)
    {
        var session = await owner.BeginTextEditAsync(item);
        if (session != null && ReferenceEquals(_owner, owner) && ReferenceEquals(owner.ActiveTextEdit, session) && _surface?.Session != session)
            OpenSurface(session);
    }

    private void OpenSurface(ParagraphEditSession session)
    {
        CloseSurface();
        _editing = session.Item;
        _surface = new ParagraphEditorSurface(session) { Width = W, Height = H };
        _surface.CommitRequested += OnSurfaceCommit;
        _surface.CancelRequested += OnSurfaceCancel;
        _surface.FocusLeft += OnSurfaceFocusLeft;
        session.GeometryChanged += OnSessionGeometryChanged;
        Panel.SetZIndex(_surface, 1);
        Children.Add(_surface);
        _bar = new TextFormatBar(session, _surface);
        Panel.SetZIndex(_bar, 2);
        Children.Add(_bar);
        PlaceBar();
        UpdateMode();
        Rebuild();
        _surface.Loaded += (_, _) => _surface?.Focus();
        _surface.Focus();
    }

    /// <summary>Runs a write or a start in the background, reporting what goes wrong in the status bar instead of losing it.</summary>
    private async Task ObserveAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException))
        {
            if (_owner != null) _owner.StatusText = $"The text edit could not be finished: {ex.Message}";
        }
    }

    /// <summary>The formatting bar above the paragraph (below it when there is no room above), upright as the page is shown.</summary>
    private void PlaceBar()
    {
        if (_bar == null || _editing == null || Page == null) return;
        var r = ToScreen(_editing.Bounds);
        _bar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double h = _bar.DesiredSize.Height;
        double y = r.Y - h - 8 >= 0 ? r.Y - h - 8 : r.Bottom + 8;
        SetLeft(_bar, Math.Max(0, Math.Min(r.X, W - _bar.DesiredSize.Width)));
        SetTop(_bar, y);
        double turn = Page.OverlayRotationAngle;
        _bar.RenderTransform = Math.Abs(turn) > 0.5 ? new RotateTransform(-turn) : Transform.Identity;
    }

    private void OnSurfaceCommit(object? sender, EventArgs e) => CommitEditor();

    private void OnSurfaceCancel(object? sender, EventArgs e) => CancelEditor();

    /// <summary>The focus went elsewhere in the window: the edit is kept, unless it went to the formatting bar (or its lists).</summary>
    private void OnSurfaceFocusLeft(object? sender, EventArgs e)
    {
        var surface = _surface;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (surface == null || !ReferenceEquals(surface, _surface) || surface.IsKeyboardFocusWithin || _bar?.IsKeyboardFocusWithin == true) return;
            // To the layer itself (a click on the bar's buttons can end there), or nowhere: still editing.
            if (Keyboard.FocusedElement == null || ReferenceEquals(Keyboard.FocusedElement, this))
            {
                surface.Focus();
                return;
            }
            CommitEditor();
        });
    }

    private void CloseSurface()
    {
        if (_surface != null)
        {
            _surface.CommitRequested -= OnSurfaceCommit;
            _surface.CancelRequested -= OnSurfaceCancel;
            _surface.FocusLeft -= OnSurfaceFocusLeft;
            _surface.Session.GeometryChanged -= OnSessionGeometryChanged;
            _surface.Detach();
            Children.Remove(_surface);
            _surface = null;
        }
        if (_bar != null)
        {
            _bar.Detach();
            Children.Remove(_bar);
            _bar = null;
        }
        _editing = null;
        UpdateMode();
    }

    // ------------------------------------------------------------------ typing new text

    /// <summary>A text box where new text starts, in the look new text takes.</summary>
    private void OpenEditor(Rect r)
    {
        if (Page is not { } page) return;
        var fmt = _owner?.NewTextFormat ?? new PdfEngine.Vector.Editing.PdfTextFormat("Arial", 12);
        double size = fmt.Size * page.DisplayScale;
        _editor = new TextBox
        {
            FontFamily = new FontFamily(fmt.FontFamily),
            FontSize = Math.Max(4, size),
            FontWeight = fmt.Bold ? FontWeights.Bold : FontWeights.Normal,
            FontStyle = fmt.Italic ? FontStyles.Italic : FontStyles.Normal,
            Foreground = new SolidColorBrush(Color.FromRgb((byte)(fmt.Red * 255), (byte)(fmt.Green * 255), (byte)(fmt.Blue * 255))),
            Background = Brushes.White,
            BorderBrush = Accent,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(0),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            MinWidth = Math.Max(40, r.Width + 6),
            MinHeight = Math.Max(size * 1.3, r.Height + 4),
        };
        AutomationProperties.SetName(_editor, "New text");
        _editor.PreviewKeyDown += OnEditorKey;
        _editor.LostKeyboardFocus += (_, _) => CommitEditor();
        SetLeft(_editor, r.X - 3);
        SetTop(_editor, r.Y - 2);
        Children.Add(_editor);
        _editor.Loaded += (_, _) => _editor?.Focus();
        if (_owner != null) _owner.StatusText = "Adding text: Ctrl+Enter or click elsewhere to keep it, Esc to cancel.";
    }

    private void OnEditorKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelEditor();
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            CommitEditor();
        }
    }

    private void CancelEditor()
    {
        if (_surface != null)
        {
            var session = _surface.Session;
            CloseSurface();
            if (ReferenceEquals(_owner?.ActiveTextEdit, session)) _owner!.CancelTextEdit();
            Rebuild();
            return;
        }
        if (_editor == null) return;
        var editor = _editor;
        _editor = null;
        _addAt = null;
        Children.Remove(editor);
        if (_owner != null) _owner.IsAddingText = false;
        Rebuild();
    }

    private void CommitEditor()
    {
        if (_surface != null)
        {
            var session = _surface.Session;
            CloseSurface();
            // A write that is declined or fails gives the edit back (the surface opens again).
            if (_owner != null) _ = ObserveAsync(_owner.CommitTextEditAsync(session));
            Rebuild();
            return;
        }
        if (_editor == null || _owner == null || Page == null) return;
        var editor = _editor;
        var at = _addAt;
        _editor = null;
        _addAt = null;
        string text = editor.Text.Replace("\r\n", "\n");
        Children.Remove(editor);
        if (at is { } point) _ = _owner.AddTextAtAsync(Page.PageNumber, point, text);
        Rebuild();
    }
}
