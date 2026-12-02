using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PdfViewer.Models;
using PdfViewer.Services;
using PdfViewer.ViewModels;
using PdfViewer.Views.Dialogs;

namespace PdfViewer.Views;

public partial class MainWindow : Window
{
    private readonly ShellViewModel _shell;
    private Point _panStartPoint;
    private double _panStartHOffset;
    private double _panStartVOffset;
    private bool _isMousePanning;
    private GridLength _savedSidebarWidth = new GridLength(280);

    /// <summary>
    /// The document currently on screen. A property rather than a field because the window
    /// now shows one of several open documents, and every handler below should act on
    /// whichever that is.
    /// </summary>
    private MainViewModel _vm => _shell.ActiveDocument!;

    public MainWindow()
    {
        InitializeComponent();

        _shell = (ShellViewModel)DataContext;

        // Each tab needs its own wiring to this window's dialogs, so a document opened in a
        // new tab is not left unable to ask for a password or show a save dialog.
        foreach (var document in _shell.Documents) AttachToWindow(document);
        _shell.Documents.CollectionChanged += (s, e) =>
        {
            foreach (var added in e.NewItems?.OfType<MainViewModel>() ?? Enumerable.Empty<MainViewModel>())
            {
                AttachToWindow(added);
            }
        };

        _shell.ActiveDocumentChanged += OnActiveDocumentChanged;

        Loaded += MainWindow_Loaded;
        SizeChanged += (s, e) => ReapplyFitMode();
        DocumentScrollViewer.SizeChanged += (s, e) => ReapplyFitMode();
    }

    private void ReapplyFitMode()
    {
        if (_shell.ActiveDocument is { IsDocumentLoaded: true, FitMode: not PageFitMode.Custom } document)
        {
            document.ApplyFitMode();
        }
    }

    /// <summary>The document's vertical scroll bar width, from its style (the system width before the template applies).</summary>
    private double DocumentVerticalScrollBarWidth()
    {
        if (DocumentScrollViewer.Template?.FindName("PART_VerticalScrollBar", DocumentScrollViewer) is System.Windows.Controls.Primitives.ScrollBar bar)
        {
            double width = bar.ActualWidth > 0 ? bar.ActualWidth : bar.Width;
            if (width > 0 && !double.IsNaN(width)) return width;
        }
        return SystemParameters.VerticalScrollBarWidth;
    }

    /// <summary>Gives one document the callbacks it needs to reach this window.</summary>
    private void AttachToWindow(MainViewModel document)
    {
        document.RequestPasswordFunc = PromptForPasswordAsync;
        document.ShowPropertiesAction = ShowPropertiesDialog;
        document.ShowReadModeAction = () => ShowReadMode(document);
        document.ShowFormFieldsFunc = ShowFormFieldsDialog;
        document.ShowExportDialogFunc = ShowExportImagesDialog;
        document.ShowSaveAnnotatedDialogFunc = ShowSaveAnnotatedDialog;
        document.ShowPrintSetupFunc = ShowPrintPreviewDialog;
        document.ShowOrganizePagesFunc = ShowOrganizePagesDialog;
        document.ShowAttachmentsFunc = ShowAttachmentsDialog;
        document.ConfirmFunc = ConfirmDialog;
        document.ConfirmComponentDownloadFunc = ConfirmComponentDownload;
        document.ConfirmSaveBeforeClosingFunc = ConfirmSaveBeforeClosing;
        document.ShowCompareAction = async (oldPath, newPath, password) =>
        {
            var compare = new CompareViewModel();
            var window = new CompareWindow(compare) { Owner = this };
            window.Show();
            try
            {
                await compare.LoadAsync(oldPath, newPath, password);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
            {
                compare.Summary = $"The documents could not be compared: {ex.Message}";
            }
        };
        document.ShowPageMarkDialogFunc = vm => PageMarkDialogs.Show(vm, this);
        document.ShowPdfAAction = vm => new PdfAWindow(vm, path => document.RequestOpenDocumentAsync?.Invoke(path) ?? document.LoadDocumentAsync(path)) { Owner = this }.Show();
        document.ShowAccessibilityCheckAction = vm => new AccessibilityCheckWindow(vm, document.ClearAccessibilityHighlight) { Owner = this }.Show();
        document.ShowPreflightAction = vm => new PreflightWindow(vm, document.ClearAccessibilityHighlight) { Owner = this }.Show();
        document.ShowOutputPreviewAction = vm =>
        {
            // The preview follows the page the main window shows.
            var window = new OutputPreviewWindow(vm) { Owner = this };
            void OnPage(object? s, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(MainViewModel.CurrentPageNumber)) window.ShowPage(document.CurrentPageNumber);
            }
            document.PropertyChanged += OnPage;
            window.Closed += (_, _) => document.PropertyChanged -= OnPage;
            window.Show();
        };
        // The tagged copy opens (in its own tab) and is checked there.
        document.ShowMakeAccessibleAction = vm => new MakeAccessibleWindow(vm, async path =>
        {
            await (document.RequestOpenDocumentAsync?.Invoke(path) ?? document.LoadDocumentAsync(path));
            if (_shell.ActiveDocument is { IsDocumentLoaded: true } opened) opened.ShowAccessibilityCheck();
        }) { Owner = this }.Show();
        document.ShowCreatePdfAction = vm => new CreatePdfWindow(vm) { Owner = this }.Show();
        document.ShowScanAction = vm => new ScanWindow(vm) { Owner = this }.Show();
        document.ShowReduceSizeAction =vm => new ReduceSizeWindow(vm, path => document.RequestOpenDocumentAsync?.Invoke(path) ?? document.LoadDocumentAsync(path)) { Owner = this }.ShowDialog();
        document.PickImageFileFunc = () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose a picture",
                Filter = "Pictures|*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.bmp;*.gif|All files|*.*",
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        };
        document.ShowApplyRedactionsFunc = (marks, suggested) =>
        {
            var dialog = new ApplyRedactionsDialog(marks, suggested) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Result : null;
        };
        document.ShowProtectDialogFunc = name =>
        {
            var dialog = new ProtectDocumentDialog(name) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Result : null;
        };
        document.RequestOwnerPasswordFunc = name =>
        {
            var dialog = new PasswordDialog(name, "Permissions Password",
                $"Changing the security of '{name}' needs its permissions password:", "Continue") { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Password : null;
        };
        document.ShowSignDialogFunc = (placement, canCertify) =>
        {
            var dialog = new SignDocumentDialog(placement, document.Metadata?.FilePath ?? string.Empty, canCertify) { Owner = this };
            return dialog.ShowDialog() == true ? dialog.Result : null;
        };
        document.ShowMeasureScaleFunc = current => MeasureStampDialogs.AskScale(this, current);
        document.RequestStampIdentityFunc = initial => MeasureStampDialogs.AskText(this, "Name on Dynamic Stamps",
            "The name dynamic stamps show with the date and time. It is kept in this computer's settings and never sent anywhere.", initial);
        document.RequestStampNameFunc = initial => MeasureStampDialogs.AskText(this, "Custom Stamp", "A name for the stamp in the Stamp menu:", initial);
        document.EditAnnotationAction = EditExistingAnnotation;
        document.PickStampPdfFunc = () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose the PDF whose page becomes a stamp", Filter = "PDF files|*.pdf" };
            if (dialog.ShowDialog(this) != true) return null;
            int pages;
            try
            {
                using var doc = PdfEngine.Vector.Document.PdfVectorDocument.Open(new PdfEngine.Vector.Parsing.PdfMemoryByteSource(File.ReadAllBytes(dialog.FileName)));
                pages = doc.PageCount;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                MessageBox.Show(this, $"The PDF could not be read:\n\n{ex.Message}", "Custom Stamp", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
            return MeasureStampDialogs.AskPage(this, pages) is int page ? (dialog.FileName, page) : null;
        };
        document.ScrollToPageAction = ScrollToPage;
        document.ScrollToMatchAction = ScrollToMatch;
        document.ScrollToLocationAction = ScrollToLocation;
        document.CaptureViewFunc = CaptureView;
        document.GetViewportSizeFunc = () =>
        {
            // The whole width, with the vertical bar's width kept free: the fit then holds
            // whether the bar shows or not, and never brings on a horizontal bar.
            document.VerticalScrollBarWidth = DocumentVerticalScrollBarWidth();
            return (DocumentScrollViewer.ActualWidth, DocumentScrollViewer.ActualHeight);
        };

        document.PropertyChanged += (s, e) =>
        {
            // Only the document on screen may drive the window's chrome; a background tab
            // toggling its sidebar must not move the visible one's.
            if (!ReferenceEquals(s, _shell.ActiveDocument)) return;

            if (e.PropertyName == nameof(MainViewModel.IsSidebarOpen))
            {
                UpdateSidebarColumnVisibility(document.IsSidebarOpen);
            }
            else if (e.PropertyName == nameof(MainViewModel.ActiveAnnotationTool) ||
                     e.PropertyName == nameof(MainViewModel.IsPanningEnabled))
            {
                ResetPageCanvasCursors();
                RefreshShapePreview();
            }
            else if (e.PropertyName == nameof(MainViewModel.ShapePreviewPoints))
            {
                RefreshShapePreview();
            }
            else if (e.PropertyName == nameof(MainViewModel.ZoomLevel) && document.IsDrawingShapePoints)
            {
                // The polygon being drawn follows the new page size once the pages are laid out again.
                Dispatcher.BeginInvoke(RefreshShapePreview, System.Windows.Threading.DispatcherPriority.Loaded);
            }
            else if (e.PropertyName is nameof(MainViewModel.ActiveMeasureTool) or nameof(MainViewModel.MeasurePreviewPoints))
            {
                RefreshMeasurePreview();
            }
            else if (e.PropertyName == nameof(MainViewModel.WindowTitle))
            {
                Title = document.WindowTitle;
            }
        };
    }

    /// <summary>
    /// Remembers where the outgoing document was scrolled to and restores the incoming one's
    /// position, so switching tabs returns you to where you were rather than to page one.
    /// </summary>
    private void OnActiveDocumentChanged(MainViewModel? outgoing, MainViewModel? incoming)
    {
        if (outgoing != null) _scrollOffsets[outgoing] = DocumentScrollViewer.VerticalOffset;

        if (incoming == null) return;

        Title = incoming.WindowTitle;
        UpdateSidebarColumnVisibility(incoming.IsSidebarOpen);

        // The new document's pages have to be laid out before an offset means anything.
        Dispatcher.InvokeAsync(() =>
        {
            double offset = _scrollOffsets.TryGetValue(incoming, out double saved) ? saved : 0;
            DocumentScrollViewer.ScrollToVerticalOffset(offset);
            incoming.RenderPagesInViewport(offset, DocumentScrollViewer.ViewportHeight);
            ResetPageCanvasCursors();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private readonly Dictionary<MainViewModel, double> _scrollOffsets = new();

    private void DocumentTab_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MainViewModel document })
        {
            _shell.ActiveDocument = document;
        }
    }

    private async void CloseDocumentTab_Click(object sender, RoutedEventArgs e)
    {
        // Stops the click also selecting the tab that is on its way out.
        e.Handled = true;

        if (sender is FrameworkElement { DataContext: MainViewModel document })
        {
            await _shell.CloseDocumentAsync(document);
        }
    }

    private void UpdateSidebarColumnVisibility(bool isOpen)
    {
        if (isOpen)
        {
            SidebarColumn.MinWidth = 180;
            SidebarColumn.Width = _savedSidebarWidth.Value >= 180 ? _savedSidebarWidth : new GridLength(280);
            SidebarSplitterColumn.Width = GridLength.Auto;
        }
        else
        {
            if (SidebarColumn.ActualWidth >= 100)
            {
                _savedSidebarWidth = new GridLength(SidebarColumn.ActualWidth);
            }
            SidebarColumn.MinWidth = 0;
            SidebarColumn.Width = new GridLength(0);
            SidebarSplitterColumn.Width = new GridLength(0);
        }

        if (_vm.IsDocumentLoaded && _vm.FitMode != PageFitMode.Custom)
        {
            Dispatcher.InvokeAsync(() =>
            {
                _vm.ApplyFitMode();
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private void ShowReadMode(MainViewModel document)
    {
        string title = System.IO.Path.GetFileName(document.Metadata?.FilePath ?? "Document");
        var window = new ReadModeWindow(title, document.IsNightMode || document.CurrentTheme == PdfViewer.Services.AppTheme.Dark) { Owner = this };
        window.Show();
        _ = window.FillAsync(document.ExtractAccessibleContentAsync, document.PageCount, document.CurrentPageNumber);
    }

    private GpuTilePresenter? _gpuPresenter;

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var probe = App.Probe;
        probe?.Mark("windowLoaded");

        // Zoomed detail tiles go straight from Direct2D to the screen where the display allows it.
        // Loaded can fire again (the window re-enters the tree): create the presenter once.
        if (_gpuPresenter == null && GpuTilePresenter.TryCreate(this) is { } presenter)
        {
            _gpuPresenter = presenter;
            PageViewModel.GpuPresenter = presenter.Present;
            Closed += (_, _) =>
            {
                PageViewModel.GpuPresenter = null;
                presenter.Dispose();
            };
        }

        if (probe != null)
        {
            // A startup measurement: open the document, report when page 1 is on screen, exit.
            // No first-run privacy question and no update check - it must not wait on a
            // person or touch the network.
            if (!File.Exists(probe.DocumentPath))
            {
                probe.Finish($"document not found: {probe.DocumentPath}");
                return;
            }

            probe.Watch(this, _shell);
            probe.Mark("documentOpenStart");
            await _shell.OpenDocumentAsync(probe.DocumentPath);
            return;
        }

        if (!string.IsNullOrEmpty(App.StartupPdfPath) && File.Exists(App.StartupPdfPath))
        {
            await _shell.OpenDocumentAsync(App.StartupPdfPath);
        }

        // The Store updates a packaged install: no update question, no update check, no menu item.
        if (Services.PackagedApp.IsPackaged)
        {
            CheckForUpdatesMenuItem.Visibility = Visibility.Collapsed;
            CheckForUpdatesSeparator.Visibility = Visibility.Collapsed;
            ViewReleasesMenuItem.Visibility = Visibility.Collapsed;
            ReadAloudMenuItem.ToolTip = "Reads the document from the current page.";
            return;
        }

        // The first launch asks before anything touches the network; afterwards the stored
        // answer is honoured. A privacy-first reader must not phone home unasked.
        var action = Services.UpdateService.DecideStartupAction(false, Services.PrivacySettings.AutomaticUpdateChecksEnabled);
        if (action == Services.UpdateService.StartupUpdateAction.AskConsent)
        {
            ShowPrivacyDialog();
            action = Services.UpdateService.DecideStartupAction(false, Services.PrivacySettings.AutomaticUpdateChecksEnabled);
        }

        if (action == Services.UpdateService.StartupUpdateAction.Check)
        {
            CheckForUpdatesOnStartup();
        }
    }

    private void ShowPrivacyDialog()
    {
        new PrivacyDialog { Owner = this }.ShowDialog();
    }

    private void PrivacyMenuItem_Click(object sender, RoutedEventArgs e)
    {
        ShowPrivacyDialog();
    }

    #region Dialog Helpers

    private Task<string?> PromptForPasswordAsync(string fileName)
    {
        var tcs = new TaskCompletionSource<string?>();
        var dialog = new PasswordDialog(fileName)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            tcs.SetResult(dialog.Password);
        }
        else
        {
            tcs.SetResult(null);
        }

        return tcs.Task;
    }

    /// <summary>
    /// Shows the form field editor. Returns the edited fields, or null when cancelled.
    /// </summary>
    private IReadOnlyList<PdfEngine.Forms.FormFieldModel>? ShowFormFieldsDialog(
        IReadOnlyList<PdfEngine.Forms.FormFieldModel> fields, string documentName)
    {
        var dialog = new FormFieldsDialog(fields, documentName) { Owner = this };
        bool? result = dialog.ShowDialog();

        return result == true && dialog.SaveRequested ? dialog.Fields.ToList() : null;
    }

    private void ShowPropertiesDialog(DocumentMetadata metadata)
    {
        var dialog = new PropertiesDialog(metadata)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private (bool Confirmed, string OutDir, string Prefix, int Start, int End, string Format, int Dpi, int JpegQuality) ShowExportImagesDialog(DocumentMetadata metadata)
    {
        var dialog = new ExportImagesDialog(metadata, _vm.CurrentPageNumber)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            return (true, dialog.OutputDirectory, dialog.FileNamePrefix, dialog.StartPage, dialog.EndPage, dialog.SelectedFormat, dialog.SelectedDpi, dialog.SelectedJpegQuality);
        }

        return (false, string.Empty, string.Empty, 1, 1, "PNG", 300, PageImageFormats.DefaultJpegQuality);
    }

    private PrintRequest? ShowPrintPreviewDialog(IPdfDocumentService docService, int currentPage)
    {
        var dialog = new PrintPreviewDialog(docService, currentPage)
        {
            Owner = this
        };
        dialog.ShowDialog();
        return dialog.ViewModel.DialogResult ? dialog.ViewModel.Request : null;
    }

    /// <summary>
    /// Shows the page organizer. Returns the arrangement the user built, or null when
    /// cancelled or when nothing was actually changed.
    /// </summary>
    private IReadOnlyList<PdfEngine.Pages.PageArrangementEntry>? ShowOrganizePagesDialog(
        int pageCount, string documentName)
    {
        var dialog = new OrganizePagesDialog(pageCount, documentName) { Owner = this };
        bool? result = dialog.ShowDialog();

        return result == true && dialog.SaveRequested ? dialog.BuildArrangement() : null;
    }

    private PdfEngine.Safety.EmbeddedFileInfo? ShowAttachmentsDialog(
        IReadOnlyList<PdfEngine.Safety.EmbeddedFileInfo> files, string documentName)
    {
        var dialog = new AttachmentsDialog(files, documentName) { Owner = this };
        dialog.ShowDialog();
        return dialog.Chosen;
    }

    private bool ConfirmDialog(string message, string caption) =>
        MessageBox.Show(this, message, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning)
            == MessageBoxResult.Yes;

    /// <summary>
    /// Asks before fetching an optional component. This is the only network request the
    /// application makes besides the update check, so it says plainly what it will download,
    /// how big it is, and where from.
    /// </summary>
    private bool ConfirmComponentDownload(PdfViewer.Core.Components.OptionalComponent component) =>
        MessageBox.Show(this,
            $"{component.DisplayName} is not installed.\n\n" +
            $"It can be downloaded now ({component.SizeText}) from this project's GitHub releases page. " +
            "The file is checked against a checksum built into this application and discarded if it does not match.\n\n" +
            "Download and install it?",
            "Read Aloud",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) == MessageBoxResult.Yes;

    /// <summary>
    /// Presentation mode: the document fills the screen and every chrome element gets out of
    /// the way. Escape and F11 both return, because a full-screen window with no visible way
    /// out is the kind of thing users have to kill from Task Manager.
    /// </summary>
    private WindowState _preFullScreenState = WindowState.Normal;
    private bool _isFullScreen;

    private void ToggleFullScreen()
    {
        if (_isFullScreen)
        {
            _isFullScreen = false;
            MainMenuBar.Visibility = Visibility.Visible;
            MainToolBar.Visibility = Visibility.Visible;
            MainStatusBar.Visibility = Visibility.Visible;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = _preFullScreenState;
        }
        else
        {
            _preFullScreenState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            _isFullScreen = true;
            MainMenuBar.Visibility = Visibility.Collapsed;
            MainToolBar.Visibility = Visibility.Collapsed;
            MainStatusBar.Visibility = Visibility.Collapsed;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;

            // Toggling through Normal forces WPF to re-measure, otherwise a window that was
            // already maximized keeps the taskbar-sized bounds it had with a title bar.
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }

        _vm.StatusText = _isFullScreen
            ? "Full screen - press Esc or F11 to exit."
            : "Ready";
    }

    private void FullScreenMenuItem_Click(object sender, RoutedEventArgs e) => ToggleFullScreen();

    /// <summary>
    /// Yes / No / Cancel on unsaved work. Null means cancel, which leaves the document open.
    /// </summary>
    private bool? ConfirmSaveBeforeClosing(string fileName)
    {
        var answer = MessageBox.Show(this,
            $"\"{fileName}\" has changes that are not saved.\n\nSave them?",
            "Unsaved Changes",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning);

        return answer switch
        {
            MessageBoxResult.Yes => true,
            MessageBoxResult.No => false,
            _ => null
        };
    }

    private ClosePrompt? _closePrompt;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);

        // Every open document is asked about, not just the one on screen - closing the window
        // takes them all with it.
        _closePrompt ??= new ClosePrompt(this, () => _shell.Documents.Any(d => d.HasUnsavedChanges), _shell.ConfirmCloseAllAsync);
        _closePrompt.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        // Silence Read Aloud and release every open document, so the application does not
        // carry on talking through its own shutdown or leave native buffers held.
        _shell.ShutdownAll();
        base.OnClosed(e);
    }

    /// <summary>
    /// Window-level keys. Handled in preview so they work wherever focus happens to be, but
    /// skipped while a text box or a paragraph being edited on the page has focus, so typing a
    /// page number, a search term or the paragraph is never swallowed.
    /// </summary>
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or ParagraphEditorSurface) return;

        // In the comments panel, Tab, Enter and Delete are the panel's own (its buttons), not the selected annotation's.
        if (_shell.ActiveDocument != null && !CommentsPanel.IsKeyboardFocusWithin && TryEditSelectedAnnotationWithKeyboard(e))
        {
            e.Handled = true;
            return;
        }

        if (TryExtendSelectionWithKeyboard(e))
        {
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.F11:
                ToggleFullScreen();
                e.Handled = true;
                break;

            case Key.Escape or Key.Enter or Key.Back when Keyboard.Modifiers == ModifierKeys.None && TryShapeKey(e.Key):
                e.Handled = true;
                break;

            case Key.Escape when _vm.IsMeasuring:
                if (_vm.MeasurePreviewPoints.Count > 0) _vm.CancelMeasurement();
                else { _vm.ActiveMeasureTool = null; _vm.StatusText = "Measuring stopped."; }
                RefreshMeasurePreview();
                e.Handled = true;
                break;

            case Key.Enter when _vm.IsMeasuring:
                _vm.FinishMeasurement();
                RefreshMeasurePreview();
                e.Handled = true;
                break;

            case Key.Back when _vm.IsMeasuring:
                _vm.UndoMeasurePoint();
                RefreshMeasurePreview();
                e.Handled = true;
                break;

            case Key.Escape when _vm.IsPlacingStamp:
                _vm.ActiveStamp = null;
                _vm.StatusText = "Stamp cancelled.";
                e.Handled = true;
                break;

            case Key.Escape when _vm.IsMarkingRedaction:
                _vm.IsMarkingRedaction = false;
                _vm.StatusText = "Marking stopped.";
                e.Handled = true;
                break;

            case Key.Escape when _vm.IsEditingContent:
                if (_vm.IsAddingText) _vm.IsAddingText = false;
                else if (_vm.SelectedEditItem != null) _vm.SelectedEditItem = null;
                else _vm.IsEditingContent = false;
                e.Handled = true;
                break;

            case Key.Delete when _vm.IsEditingContent && _vm.SelectedEditItem != null:
                _ = _vm.DeleteSelectedContentAsync();
                e.Handled = true;
                break;

            // One history per document: comments and markup as well as text and image edits.
            // Not KeyBindings, so a focused text box keeps Ctrl+Z for its own typing (see above).
            case Key.Z when Keyboard.Modifiers == ModifierKeys.Control:
                if (_vm.UndoCommand.CanExecute(null)) _vm.UndoCommand.Execute(null);
                e.Handled = true;
                break;

            case Key.Y when Keyboard.Modifiers == ModifierKeys.Control:
            case Key.Z when Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift):
                if (_vm.RedoCommand.CanExecute(null)) _vm.RedoCommand.Execute(null);
                e.Handled = true;
                break;

            case Key.Escape when _vm.IsPlacingSignature:
                _vm.IsPlacingSignature = false;
                _vm.StatusText = "Signing cancelled.";
                e.Handled = true;
                break;

            case Key.Escape when _isFullScreen:
                ToggleFullScreen();
                e.Handled = true;
                break;

            case Key.Left when Keyboard.Modifiers == ModifierKeys.Alt:
            case Key.System when e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt:
                if (_vm.GoBackCommand.CanExecute(null)) _vm.GoBackCommand.Execute(null);
                e.Handled = true;
                break;

            case Key.Right when Keyboard.Modifiers == ModifierKeys.Alt:
            case Key.System when e.SystemKey == Key.Right && Keyboard.Modifiers == ModifierKeys.Alt:
                if (_vm.GoForwardCommand.CanExecute(null)) _vm.GoForwardCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// Keys for the selected annotation: arrows nudge it (Shift: further), Delete removes it,
    /// Enter opens its comment, Esc lets go of it (or puts back a drag in progress), Tab and
    /// Shift+Tab go through the page's annotations. Tab also starts there when the page has
    /// focus; past the last annotation it moves on through the window as usual.
    /// </summary>
    private bool TryEditSelectedAnnotationWithKeyboard(KeyEventArgs e)
    {
        // A tool in use has the keys (Enter finishes a measurement, Esc stops it).
        if (_vm.IsMeasuring || _vm.IsPlacingStamp || _vm.IsEditingContent || _vm.ActiveAnnotationTool != null
            || _vm.IsPlacingSignature || _vm.IsMarkingRedaction)
        {
            _vm.SelectedAnnotation = null;
            _vm.FocusedLink = null;
            return false;
        }
        var mods = Keyboard.Modifiers;
        // A link that has the keyboard: Enter or Space follows it, Esc lets go of it.
        if (TryFollowFocusedLinkWithKeyboard(e, mods)) return true;
        if (e.Key == Key.Tab && (mods & ~ModifierKeys.Shift) == ModifierKeys.None
            && (_vm.SelectedAnnotation != null || _vm.FocusedLink != null || IsDocumentFocused()))
        {
            // The page's annotations, then its links.
            bool found = _vm.MoveKeyboardFocus(backwards: mods == ModifierKeys.Shift);
            if (found && _vm.SelectedAnnotation is { } next)
            {
                if (next.PageNumber != _vm.CurrentPageNumber) ScrollToPage(next.PageNumber);
                Keyboard.Focus(DocumentScrollViewer);
            }
            else if (found && _vm.FocusedLink is { } link)
            {
                FocusLinkHotspot(link);
            }
            return found;
        }
        if (_vm.SelectedAnnotation == null) return false;
        bool plain = mods == ModifierKeys.None, shift = mods == ModifierKeys.Shift;
        switch (e.Key)
        {
            case Key.Escape:
                if (_vm.IsDraggingAnnotation) _vm.CancelAnnotationDrag();
                else _vm.SelectedAnnotation = null;
                return true;
            case Key.Delete when plain:
                _vm.DeleteSelectedAnnotation();
                return true;
            case Key.Enter when plain:
                _vm.EditSelectedAnnotation();
                return true;
            case Key.Apps when plain:
            // Shift+F10 arrives as F10; it is also matched as a system key, in case Windows reports it as one.
            case Key.F10 when shift:
            case Key.System when e.SystemKey == Key.F10 && shift:
                // The annotation's menu (reply, status, edit, delete), as a right-click opens it.
                if (_vm.SelectedAnnotation is { } selected && _vm.AllAnnotations.Contains(selected))
                    OpenAnnotationMenu(selected, DocumentScrollViewer, System.Windows.Controls.Primitives.PlacementMode.Center);
                return true;
            case Key.Left when plain || shift:
                _vm.NudgeSelectedAnnotation(-1, 0, shift);
                return true;
            case Key.Right when plain || shift:
                _vm.NudgeSelectedAnnotation(1, 0, shift);
                return true;
            case Key.Up when plain || shift:
                _vm.NudgeSelectedAnnotation(0, -1, shift);
                return true;
            case Key.Down when plain || shift:
                _vm.NudgeSelectedAnnotation(0, 1, shift);
                return true;
        }
        return false;
    }

    /// <summary>The page area has keyboard focus (not a toolbar, panel or menu).</summary>
    private bool IsDocumentFocused() =>
        Keyboard.FocusedElement is DependencyObject focused
        && (ReferenceEquals(focused, DocumentScrollViewer) || focused is Visual v && v.IsDescendantOf(DocumentScrollViewer));

    /// <summary>
    /// Shift+Left/Right (by character), Ctrl+Shift+Left/Right (by word), Shift+Up/Down (by line),
    /// Shift+Home/End (line), Ctrl+Shift+Home/End (page) move the selection's active end.
    /// </summary>
    private bool TryExtendSelectionWithKeyboard(KeyEventArgs e)
    {
        if (_shell.ActiveDocument == null || !_vm.TextSelection.HasAnchor) return false;
        var mods = Keyboard.Modifiers;
        if ((mods & ModifierKeys.Shift) == 0 || (mods & ModifierKeys.Alt) != 0) return false;
        bool ctrl = (mods & ModifierKeys.Control) != 0;
        SelectionMove? move = e.Key switch
        {
            Key.Left => ctrl ? SelectionMove.WordLeft : SelectionMove.CharacterLeft,
            Key.Right => ctrl ? SelectionMove.WordRight : SelectionMove.CharacterRight,
            Key.Up when !ctrl => SelectionMove.LineUp,
            Key.Down when !ctrl => SelectionMove.LineDown,
            Key.Home => ctrl ? SelectionMove.PageStart : SelectionMove.LineStart,
            Key.End => ctrl ? SelectionMove.PageEnd : SelectionMove.LineEnd,
            _ => null,
        };
        return move is { } m && _vm.TextSelection.Extend(m);
    }

    #endregion

    #region Viewport & Page Scrolling

    private void ScrollToPage(int pageNumber)
    {
        if (pageNumber < 1 || pageNumber > _vm.Pages.Count) return;

        if (_vm.IsMultiPageLayout)
        {
            // The view model owns the layout, so scrolling can never disagree with where the
            // pages actually are - including when two sit side by side.
            double offset = _vm.GetPageOffset(pageNumber);

            DocumentScrollViewer.ScrollToVerticalOffset(offset);
            _vm.RenderPagesInViewport(offset, DocumentScrollViewer.ViewportHeight);
        }

        ScrollThumbnailIntoView(pageNumber);
    }

    private void ScrollToMatch(int pageNumber, double normX, double normY)
    {
        if (pageNumber < 1 || pageNumber > _vm.Pages.Count) return;

        // A match is reported in unrotated page space, the same as a text box or an annotation
        // rectangle. The scroll offsets are in the page as it is drawn, so the point has to be
        // turned first - otherwise jumping to a match on a rotated page landed wherever that
        // match would have been had the page never been turned.
        if (_vm.IsMultiPageLayout)
        {
            var page = _vm.Pages[pageNumber - 1];
            var (displayX, displayY) = page.ToDisplayNormalized(normX, normY);

            double matchTop = _vm.GetPageOffset(pageNumber) + (displayY * page.DisplayHeight);
            double targetVOffset = Math.Max(0, matchTop - (DocumentScrollViewer.ViewportHeight / 3.0));

            double matchLeft = displayX * page.DisplayWidth;
            double targetHOffset = Math.Max(0, matchLeft - (DocumentScrollViewer.ViewportWidth / 4.0));

            DocumentScrollViewer.ScrollToVerticalOffset(targetVOffset);
            DocumentScrollViewer.ScrollToHorizontalOffset(targetHOffset);
            _vm.RenderPagesInViewport(targetVOffset, DocumentScrollViewer.ViewportHeight);
        }
        else
        {
            if (_vm.SingleCurrentPage is { } singlePage)
            {
                var (displayX, displayY) = singlePage.ToDisplayNormalized(normX, normY);

                double matchTop = displayY * singlePage.DisplayHeight;
                double targetVOffset = Math.Max(0, matchTop - (DocumentScrollViewer.ViewportHeight / 3.0));

                double matchLeft = displayX * singlePage.DisplayWidth;
                double targetHOffset = Math.Max(0, matchLeft - (DocumentScrollViewer.ViewportWidth / 4.0));

                DocumentScrollViewer.ScrollToVerticalOffset(targetVOffset);
                DocumentScrollViewer.ScrollToHorizontalOffset(targetHOffset);
            }
        }

        ScrollThumbnailIntoView(pageNumber);
    }

    private System.Windows.Threading.DispatcherTimer? _detailTimer;

    /// <summary>
    /// Debounced: once scrolling/zooming pauses, ask every visible page for a viewport detail tile
    /// at device resolution (the page bitmap is shown, stretched, until it arrives).
    /// </summary>
    private void ScheduleDetailTiles()
    {
        if (_detailTimer == null)
        {
            _detailTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(90),
            };
            _detailTimer.Tick += (_, _) =>
            {
                _detailTimer!.Stop();
                RequestDetailTiles();
            };
        }
        _detailTimer.Stop();
        _detailTimer.Start();
    }

    private void RequestDetailTiles()
    {
        if (!_vm.IsDocumentLoaded || DocumentScrollViewer == null)
            return;
        double deviceScale = System.Windows.Media.VisualTreeHelper.GetDpi(DocumentScrollViewer).DpiScaleX;
        var viewport = new Size(DocumentScrollViewer.ViewportWidth, DocumentScrollViewer.ViewportHeight);
        foreach (var (page, visible) in PageDetailHost.VisiblePages(DocumentScrollViewer, viewport))
        {
            _ = _vm.RequestPageDetailAsync(page, visible, deviceScale);
        }
    }

    /// <summary>
    /// A zoom step changed the layout: start the visible pages' tile work now, while the zoom
    /// settles, instead of after the debounce.
    /// </summary>
    private void PrepareDetailTiles()
    {
        double deviceScale = System.Windows.Media.VisualTreeHelper.GetDpi(DocumentScrollViewer).DpiScaleX;
        var viewport = new Size(DocumentScrollViewer.ViewportWidth, DocumentScrollViewer.ViewportHeight);
        foreach (var (page, visible) in PageDetailHost.VisiblePages(DocumentScrollViewer, viewport))
            _vm.PreparePageDetail(page, visible, deviceScale);
    }

    private void DocumentScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!_vm.IsDocumentLoaded || _vm.Pages.Count == 0) return;
        if (_vm.IsDrawingShapePoints) RefreshShapePreview(); // its page may have a new canvas
        if (e.ExtentWidthChange != 0 || e.ExtentHeightChange != 0)
            PrepareDetailTiles();
        ScheduleDetailTiles();

        if (_vm.IsMultiPageLayout)
        {
            // Determine current visible page from the center of the viewport
            double viewportTop = DocumentScrollViewer.VerticalOffset;
            double viewportHeight = DocumentScrollViewer.ViewportHeight;
            double centerOffset = viewportTop + (viewportHeight / 2.0);

            int centerPage = _vm.GetPageAtOffset(centerOffset);

            _vm.SetCurrentPageFromScroll(centerPage);
            _vm.RenderPagesInViewport(viewportTop, viewportHeight);

            ScrollThumbnailIntoView(centerPage);
        }
    }

    private void ScrollThumbnailIntoView(int pageNumber)
    {
        if (pageNumber < 1 || pageNumber > _vm.Thumbnails.Count || ThumbnailsScrollViewer == null) return;

        double total = _vm.Thumbnails.Count;
        if (total == 0) return;

        double extent = ThumbnailsScrollViewer.ExtentHeight;
        if (extent <= 0)
        {
            extent = total * 190.0;
        }

        double itemHeight = extent / total;
        double targetTop = (pageNumber - 1) * itemHeight;
        double viewportHeight = ThumbnailsScrollViewer.ViewportHeight;
        double targetOffset = targetTop - (viewportHeight / 2.0) + (itemHeight / 2.0);

        ThumbnailsScrollViewer.ScrollToVerticalOffset(Math.Max(0, targetOffset));
    }

    #endregion

    #region Mouse Pan & Dynamic Zoom

    private void DocumentScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (e.Delta > 0)
            {
                _vm.ZoomIn();
            }
            else if (e.Delta < 0)
            {
                _vm.ZoomOut();
            }
        }
    }

    private void DocumentScrollViewer_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.MiddleButton == MouseButtonState.Pressed || (_vm.IsPanningEnabled && e.LeftButton == MouseButtonState.Pressed))
        {
            _isMousePanning = true;
            _panStartPoint = e.GetPosition(DocumentScrollViewer);
            _panStartHOffset = DocumentScrollViewer.HorizontalOffset;
            _panStartVOffset = DocumentScrollViewer.VerticalOffset;
            // With the hand tool, a click (not a drag) on a link follows it.
            NoteLinkPress(e.ChangedButton == MouseButton.Left && PageCanvasUnder(e) is { } under ? LinkUnder(under.Canvas, under.Page, e) : null,
                _panStartPoint);
            DocumentScrollViewer.Cursor = Cursors.SizeAll;
            DocumentScrollViewer.CaptureMouse();
            e.Handled = true;
            return;
        }

        // A click on the grey space around the pages ends the text selection, as a click on
        // an empty part of a page does. A click on a scroll bar does not.
        if (e.ChangedButton == MouseButton.Left && _vm.HasTextSelection && IsOffPage(e.OriginalSource as DependencyObject))
        {
            _vm.ClearSelection();
        }
    }

    /// <summary>
    /// True when the element is in the document viewport but on no page and on no scroll bar.
    /// The page area holds the pages (continuous) or the page (single): whatever is inside one
    /// of its children is on a page; the space around them hits nothing in it.
    /// </summary>
    private bool IsOffPage(DependencyObject? element)
    {
        if (element == null) return false;
        for (var node = element; node != null && !ReferenceEquals(node, DocumentScrollViewer);)
        {
            if (node is System.Windows.Controls.Primitives.ScrollBar) return false;
            var parent = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            if (ReferenceEquals(parent, PageArea)) return false;
            node = parent;
        }
        return true;
    }

    private void DocumentScrollViewer_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isMousePanning)
        {
            var currentPoint = e.GetPosition(DocumentScrollViewer);
            var delta = currentPoint - _panStartPoint;
            CancelLinkPressIfDragged(currentPoint);

            DocumentScrollViewer.ScrollToHorizontalOffset(_panStartHOffset - delta.X);
            DocumentScrollViewer.ScrollToVerticalOffset(_panStartVOffset - delta.Y);
            e.Handled = true;
        }
    }

    private void DocumentScrollViewer_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isMousePanning)
        {
            _isMousePanning = false;
            DocumentScrollViewer.ReleaseMouseCapture();
            DocumentScrollViewer.Cursor = _vm.IsPanningEnabled ? Cursors.Hand : Cursors.Arrow;
            e.Handled = true;
            if (e.ChangedButton == MouseButton.Left) FollowPendingLink();
            else _pendingLinkClick = null;
        }
    }

    #endregion

    #region Drag & Drop

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            string[]? files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
            if (files != null && files.Length > 0 && files[0].EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
                return;
            }
        }
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            string[]? files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
            if (files != null && files.Length > 0)
            {
                string firstPdf = files.FirstOrDefault(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) ?? files[0];
                if (File.Exists(firstPdf))
                {
                    await _shell.OpenDocumentAsync(firstPdf);
                }
            }
        }
    }

    #endregion

    #region Navigation Event Handlers

    private void Thumbnail_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement elem && elem.DataContext is ThumbnailViewModel thumb)
        {
            _vm.NavigateToPage(thumb.PageNumber);
        }
    }

    private void BookmarkTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is BookmarkItem bookmark)
        {
            _vm.NavigateBookmark(bookmark);
        }
    }

    private void SearchMatch_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox lb && lb.SelectedItem is SearchMatch match)
        {
            _vm.SelectSearchMatch(match);
        }
    }

    private void SearchResultsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox lb && lb.SelectedItem is SearchMatch match)
        {
            _vm.SelectSearchMatch(match);
        }
    }

    private void SearchResultItem_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem item && item.DataContext is SearchMatch match)
        {
            _vm.SelectSearchMatch(match);
        }
    }

    private void PageInputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (sender is TextBox tb && int.TryParse(tb.Text, out int page))
            {
                _vm.GoToPage(page);
            }
        }
    }

    private async void SearchInputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            await _vm.ExecuteSearchAsync();
        }
    }

    private void ExitMenuItem_Click(object sender, RoutedEventArgs e)
    {
        // Close, not Application.Shutdown. Shutdown tears the application down without
        // raising the window's Closing event, so File > Exit skipped the unsaved-changes
        // prompt entirely and annotations went with it, silently. Closing the window runs
        // the same path as the title bar's close button.
        Close();
    }

    private void AboutMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var aboutDialog = new AboutDialog
        {
            Owner = this
        };
        aboutDialog.ShowDialog();
    }

    private void CheckForUpdatesMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var updateDialog = new UpdateDialog(_vm.LatestUpdateInfo)
        {
            Owner = this
        };
        updateDialog.ShowDialog();
    }

    private void GitHubRepoMenuItem_Click(object sender, RoutedEventArgs e)
    {
        Services.UpdateService.OpenBrowser(Services.UpdateService.GitHubRepoUrl);
    }

    private void ViewReleasesMenuItem_Click(object sender, RoutedEventArgs e)
    {
        Services.UpdateService.OpenBrowser(Services.UpdateService.GitHubReleasesUrl);
    }

    private void UpdateBadge_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var updateDialog = new UpdateDialog(_vm.LatestUpdateInfo)
        {
            Owner = this
        };
        updateDialog.ShowDialog();
    }

    /// <summary>
    /// Runs a non-blocking background check for updates after the window is fully loaded.
    /// Only ever reached when the user has explicitly opted in; see <see cref="PrivacySettings"/>.
    /// </summary>
    private async void CheckForUpdatesOnStartup()
    {
        await Task.Delay(3000); // Allow the UI to fully initialize first
        await _vm.CheckForUpdatesInBackgroundAsync();
    }

    private (bool Confirmed, string TargetPath, AnnotationSaveMode Mode) ShowSaveAnnotatedDialog(DocumentMetadata metadata)
    {
        var dialog = new SaveAnnotatedDialog(metadata.FilePath)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true && dialog.Confirmed)
        {
            return (true, dialog.TargetPath, dialog.SelectedMode);
        }

        return (false, string.Empty, AnnotationSaveMode.Embedded);
    }

    #endregion

    #region Interactive Annotation Drawing

    private Point _annotStartPoint;
    /// <summary>A sticky note's footprint on the page, in PDF points - about a 24pt square.</summary>
    private const double NoteSizePoints = 24.0;

    private bool _isDrawingAnnotation;
    private System.Windows.Shapes.Shape? _previewShape;
    private bool _isPlacingSignatureBox;
    private readonly System.Collections.Generic.List<Point> _currentInkPoints = new();

    private bool _isSelectingText;
    private Point _textSelectStartPoint;
    private Canvas? _selectionCanvas;
    private AnnotationModel? _pendingAnnotationClick;
    private System.Windows.Threading.DispatcherTimer? _selectionScrollTimer;
    private readonly System.Collections.Generic.List<Canvas> _selectionCanvases = new();
    private DateTime _selectionCanvasesAt;

    private void SignatureItem_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox { SelectedItem: SignatureItemViewModel item } && item.HasPage)
            _vm.CurrentPageNumber = item.PageNumber;
    }

    private void PageCanvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (sender is not Canvas canvas || canvas.Tag is not PageViewModel page) return;

        // A click on the page, away from the selected annotation's handles, lets go of it.
        _vm.SelectedAnnotation = null;
        _vm.FocusedLink = null;

        // Placing a signature, or marking an area for redaction: drag a box.
        if (_vm.IsPlacingSignature || _vm.IsMarkingRedaction)
        {
            _annotStartPoint = e.GetPosition(canvas);
            _isPlacingSignatureBox = true;
            _isDrawingAnnotation = true; // the drag preview below follows the pointer
            canvas.CaptureMouse();
            var tint = _vm.IsMarkingRedaction ? Color.FromRgb(0xD9, 0x30, 0x25) : Color.FromRgb(0x1A, 0x73, 0xE8);
            _previewShape = new System.Windows.Shapes.Rectangle
            {
                Stroke = new SolidColorBrush(tint),
                StrokeDashArray = new DoubleCollection { 4, 3 },
                StrokeThickness = 1.5,
                Fill = new SolidColorBrush(Color.FromArgb(0x22, tint.R, tint.G, tint.B)),
            };
            Canvas.SetLeft(_previewShape, _annotStartPoint.X);
            Canvas.SetTop(_previewShape, _annotStartPoint.Y);
            canvas.Children.Add(_previewShape);
            e.Handled = true;
            return;
        }

        // Measuring: each click places a point (snapped unless Shift is held); a double-click finishes.
        if (_vm.IsMeasuring)
        {
            e.Handled = true;
            var norm = MeasurePointer(canvas, page, e, out _);
            if (e.ClickCount >= 2)
            {
                _vm.FinishMeasurement();
                RefreshMeasurePreview();
                return;
            }
            _measureCanvas = canvas;
            _ = PlaceMeasurePointAsync(page.PageNumber, norm);
            return;
        }

        // Placing a stamp: a click puts it there at its usual size, a drag gives its box.
        if (_vm.IsPlacingStamp)
        {
            _annotStartPoint = e.GetPosition(canvas);
            _isPlacingStampBox = true;
            _isDrawingAnnotation = true; // the drag preview follows the pointer
            canvas.CaptureMouse();
            _previewShape = new System.Windows.Shapes.Rectangle
            {
                Stroke = new SolidColorBrush(Color.FromRgb(0x1F, 0x4F, 0xD8)),
                StrokeDashArray = new DoubleCollection { 4, 3 },
                StrokeThickness = 1.5,
                Fill = new SolidColorBrush(Color.FromArgb(0x18, 0x1F, 0x4F, 0xD8)),
            };
            Canvas.SetLeft(_previewShape, _annotStartPoint.X);
            Canvas.SetTop(_previewShape, _annotStartPoint.Y);
            canvas.Children.Add(_previewShape);
            e.Handled = true;
            return;
        }

        // Lines and arrows are dragged; polygons and connected lines get a point per click.
        if (TryStartShape(canvas, page, e)) return;

        // Mode 1: Active Annotation Tool is drawing
        if (_vm.ActiveAnnotationTool != null)
        {
            _annotStartPoint = e.GetPosition(canvas);
            _isDrawingAnnotation = true;
            _currentInkPoints.Clear();
            _currentInkPoints.Add(_annotStartPoint);
            canvas.CaptureMouse();

            // If Sticky Note click: Open Comment Textarea Dialog immediately
            if (_vm.ActiveAnnotationTool == AnnotationType.Note)
            {
                double normX = Math.Max(0, Math.Min(1, _annotStartPoint.X / page.UnrotatedDisplayWidth));
                double normY = Math.Max(0, Math.Min(1, _annotStartPoint.Y / page.UnrotatedDisplayHeight));

                var annot = new AnnotationModel
                {
                    PageNumber = page.PageNumber,
                    Type = AnnotationType.Note,
                    X = normX,
                    Y = normY,

                    // A sticky note is a fixed size on the page, not a fixed size on screen.
                    // Dividing 24 screen pixels by the zoomed width baked the current zoom
                    // into the stored box: a note dropped at 400% ended up a quarter of the
                    // size, with a hit area far smaller than the icon drawn over it.
                    Width = NoteSizePoints / Math.Max(1.0, page.UnrotatedWidthPt),
                    Height = NoteSizePoints / Math.Max(1.0, page.UnrotatedHeightPt),
                    ColorHex = _vm.SelectedAnnotationColor,
                    Author = _vm.SelectedAnnotationAuthor,
                    Title = "Sticky Note",
                    Contents = string.Empty
                };

                _isDrawingAnnotation = false;
                canvas.ReleaseMouseCapture();

                var dialog = new EditCommentDialog(annot, isNew: true) { Owner = this };
                if (dialog.ShowDialog() == true && dialog.IsConfirmed)
                {
                    _vm.AddAnnotation(annot);
                }
                return;
            }

            // Create preview shape
            if (_vm.ActiveAnnotationTool == AnnotationType.Highlight)
            {
                var brush = (Brush)new BrushConverter().ConvertFrom(_vm.SelectedAnnotationColor)!;
                _previewShape = new System.Windows.Shapes.Rectangle
                {
                    Fill = brush,
                    Stroke = brush,
                    Opacity = 0.45,
                    StrokeThickness = 1
                };
            }
            else if (_vm.ActiveAnnotationTool == AnnotationType.Rectangle)
            {
                _previewShape = new System.Windows.Shapes.Rectangle
                {
                    Stroke = (Brush)new BrushConverter().ConvertFrom(_vm.SelectedAnnotationColor)!,
                    StrokeThickness = PdfViewer.Converters.ScaledStrokeConverter.Scaled(_vm.SelectedAnnotationThickness, page.DisplayScale)
                };
            }
            else if (_vm.ActiveAnnotationTool == AnnotationType.Ellipse)
            {
                _previewShape = new System.Windows.Shapes.Ellipse
                {
                    Stroke = (Brush)new BrushConverter().ConvertFrom(_vm.SelectedAnnotationColor)!,
                    StrokeThickness = PdfViewer.Converters.ScaledStrokeConverter.Scaled(_vm.SelectedAnnotationThickness, page.DisplayScale)
                };
            }
            else if (_vm.ActiveAnnotationTool == AnnotationType.Underline)
            {
                _previewShape = new System.Windows.Shapes.Rectangle
                {
                    Fill = (Brush)new BrushConverter().ConvertFrom(_vm.SelectedAnnotationColor)!,
                    Height = 3
                };
            }
            else if (_vm.ActiveAnnotationTool == AnnotationType.FreeText)
            {
                _previewShape = new System.Windows.Shapes.Rectangle
                {
                    Stroke = (Brush)new BrushConverter().ConvertFrom(_vm.SelectedAnnotationColor)!,
                    StrokeDashArray = new DoubleCollection { 2, 2 },
                    StrokeThickness = 1
                };
            }

            if (_previewShape != null)
            {
                Canvas.SetLeft(_previewShape, _annotStartPoint.X);
                Canvas.SetTop(_previewShape, _annotStartPoint.Y);
                _previewShape.Width = 0;
                _previewShape.Height = 0;
                canvas.Children.Add(_previewShape);
            }
            return;
        }

        // Mode 2: text selection, as in a word processor. Click places the caret, drag selects by
        // character, double-click selects a word (only the word), triple-click a paragraph,
        // Ctrl+click a sentence; dragging after a double/triple click extends by that unit, and
        // Shift+click extends the current selection. A drag may cross pages.
        if (!_vm.IsPanningEnabled)
        {
            var clickPos = e.GetPosition(canvas);
            double normClickX = clickPos.X / page.UnrotatedDisplayWidth;
            double normClickY = clickPos.Y / page.UnrotatedDisplayHeight;

            // A single click on an annotation opens it - on release, when the press did not
            // become a drag, so text under a highlight can still be selected by dragging.
            _pendingAnnotationClick = e.ClickCount == 1 && Keyboard.Modifiers == ModifierKeys.None
                ? page.AnnotationsOnPage.FirstOrDefault(a => a.HasQuads
                    ? a.Quads.Any(q => q.Contains(new Point(normClickX, normClickY)))
                    : normClickX >= a.X && normClickX <= a.X + a.Width &&
                      normClickY >= a.Y && normClickY <= a.Y + a.Height)
                : null;
            // A click on a link follows it on release; a drag from it still selects text.
            NoteLinkPress(_pendingAnnotationClick == null && e.ClickCount == 1 && Keyboard.Modifiers == ModifierKeys.None
                ? LinkUnder(canvas, page, e) : null, clickPos);

            if (!page.IsTextExtracted)
                _ = page.LoadTextSegmentsAsync(_vm.DocumentService);

            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            _vm.TextSelection.PointerDown(page, new Point(normClickX, normClickY), e.ClickCount, shift, ctrl);
            // Keys go to the document now (Shift+arrows extend, Ctrl+C copies), not to a search box.
            if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase)
                Keyboard.Focus(DocumentScrollViewer);

            _isSelectingText = true;
            _textSelectStartPoint = clickPos;
            _selectionCanvas = canvas;
            RefreshSelectionCanvases(force: true);
            canvas.CaptureMouse();
            canvas.Cursor = Cursors.IBeam;
            StartSelectionAutoScroll();
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ selection drag helpers

    /// <summary>The realized page canvases (the pages a drag can reach), refreshed as pages are realized.</summary>
    private void RefreshSelectionCanvases(bool force = false)
    {
        if (!force && (DateTime.UtcNow - _selectionCanvasesAt).TotalMilliseconds < 150) return;
        _selectionCanvasesAt = DateTime.UtcNow;
        _selectionCanvases.Clear();
        void Walk(DependencyObject node)
        {
            int n = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is Canvas c && c.Tag is PageViewModel && c.IsVisible)
                {
                    _selectionCanvases.Add(c);
                    continue;
                }
                Walk(child);
            }
        }
        if (_selectionCanvas != null)
        {
            // The single-page view has one canvas; the continuous view has one per realized page.
            DependencyObject root = _vm.IsMultiPageLayout ? DocumentScrollViewer : (DependencyObject?)VisualTreeHelper.GetParent(_selectionCanvas) ?? _selectionCanvas;
            Walk(root);
        }
        if (_selectionCanvas != null && !_selectionCanvases.Contains(_selectionCanvas))
            _selectionCanvases.Add(_selectionCanvas);
    }

    /// <summary>While a selection drag is near the viewport's top or bottom edge, scroll and keep extending.</summary>
    private void StartSelectionAutoScroll()
    {
        _selectionScrollTimer ??= CreateSelectionScrollTimer();
        _selectionScrollTimer.Start();
    }

    private System.Windows.Threading.DispatcherTimer CreateSelectionScrollTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(16),
        };
        timer.Tick += (_, _) =>
        {
            if (!_isSelectingText || Mouse.LeftButton != MouseButtonState.Pressed)
            {
                timer.Stop();
                return;
            }
            var pos = Mouse.GetPosition(DocumentScrollViewer);
            double h = DocumentScrollViewer.ActualHeight, w = DocumentScrollViewer.ActualWidth;
            const double edge = 28;
            double vy = pos.Y < edge ? pos.Y - edge : pos.Y > h - edge ? pos.Y - (h - edge) : 0;
            double vx = pos.X < edge ? pos.X - edge : pos.X > w - edge ? pos.X - (w - edge) : 0;
            if (vy == 0 && vx == 0) return;
            // Speed grows with the distance past the edge, like a word processor's.
            double Speed(double v) => Math.Sign(v) * Math.Min(60, 2 + Math.Abs(v) * 0.6);
            if (vy != 0) DocumentScrollViewer.ScrollToVerticalOffset(DocumentScrollViewer.VerticalOffset + Speed(vy));
            if (vx != 0) DocumentScrollViewer.ScrollToHorizontalOffset(DocumentScrollViewer.HorizontalOffset + Speed(vx));
            DocumentScrollViewer.UpdateLayout();
            RefreshSelectionCanvases();
            ExtendSelectionToPointer();
        };
        return timer;
    }

    /// <summary>
    /// Extends the selection to the pointer: to the page it is over or - between pages and in
    /// the margins - the nearest one, with the point unclamped in that page's normalized space
    /// (points beyond the text map to the nearest line, as in a word processor).
    /// </summary>
    private void ExtendSelectionToPointer()
    {
        (PageViewModel Page, Point Norm)? hit = null;
        double bestDist = double.MaxValue;
        var screen = Mouse.GetPosition(this);
        foreach (var c in _selectionCanvases)
        {
            if (c.Tag is not PageViewModel p || p.UnrotatedDisplayWidth <= 0 || p.UnrotatedDisplayHeight <= 0) continue;
            Rect bounds;
            Point local;
            try
            {
                bounds = c.TransformToAncestor(this).TransformBounds(new Rect(0, 0, c.ActualWidth, c.ActualHeight));
                local = Mouse.GetPosition(c); // the canvas's own, unrotated coordinates
            }
            catch (InvalidOperationException) { continue; } // no longer in the tree
            double dx = Math.Max(0, Math.Max(bounds.Left - screen.X, screen.X - bounds.Right));
            double dy = Math.Max(0, Math.Max(bounds.Top - screen.Y, screen.Y - bounds.Bottom));
            double d = dx * dx + dy * dy;
            if (d < bestDist)
            {
                bestDist = d;
                hit = (p, new Point(local.X / p.UnrotatedDisplayWidth, local.Y / p.UnrotatedDisplayHeight));
            }
        }
        if (hit is not { } h) return;
        if (!h.Page.IsTextExtracted)
        {
            _ = h.Page.LoadTextSegmentsAsync(_vm.DocumentService);
            return;
        }
        _vm.TextSelection.PointerMove(h.Page, h.Norm);
    }

    private void PageCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Canvas canvas || canvas.Tag is not PageViewModel page) return;

        // 0. Measuring: the pointer snaps, the info panel and the rubber band follow it.
        if (_vm.IsMeasuring)
        {
            canvas.Cursor = Cursors.Cross;
            var norm = MeasurePointer(canvas, page, e, out var kind);
            _vm.MeasureMove(page.PageNumber, norm, kind);
            if (_vm.MeasurePageNumber == 0 || _vm.MeasurePageNumber == page.PageNumber)
            {
                _measureCanvas = canvas;
                _measureCursor = (page, norm, kind);
                RefreshMeasurePreview();
            }
            return;
        }

        // A line follows the pointer; a polygon's rubber band too.
        if (TryMoveShape(canvas, page, e)) return;

        // 1. Updating annotation drawing preview
        if (_isDrawingAnnotation)
        {
            var currentPoint = e.GetPosition(canvas);
            _currentInkPoints.Add(currentPoint);

            if (_previewShape != null)
            {
                double left = Math.Min(_annotStartPoint.X, currentPoint.X);
                double top = Math.Min(_annotStartPoint.Y, currentPoint.Y);
                double width = Math.Abs(currentPoint.X - _annotStartPoint.X);
                double height = Math.Abs(currentPoint.Y - _annotStartPoint.Y);

                Canvas.SetLeft(_previewShape, left);
                Canvas.SetTop(_previewShape, top);
                _previewShape.Width = width;
                _previewShape.Height = height;
            }
            return;
        }

        // 2. Extending the text selection while dragging (possibly onto another page)
        if (_isSelectingText)
        {
            var currentPoint = e.GetPosition(canvas);
            if (_pendingAnnotationClick != null &&
                (Math.Abs(currentPoint.X - _textSelectStartPoint.X) > 4 || Math.Abs(currentPoint.Y - _textSelectStartPoint.Y) > 4))
                _pendingAnnotationClick = null; // it became a drag
            CancelLinkPressIfDragged(currentPoint);
            ExtendSelectionToPointer();
            return;
        }

        // 3. Placing a signature: crosshair. Hovering over text: I-beam cursor
        if (_vm.IsPlacingSignature || _vm.IsMarkingRedaction || _vm.IsPlacingStamp)
        {
            canvas.Cursor = Cursors.Cross;
        }
        else if (UpdateLinkHover(canvas, page, e))
        {
            // A link: hand cursor and its target in a tooltip.
        }
        else if (_vm.ActiveAnnotationTool == null && !_vm.IsPanningEnabled)
        {
            var hoverPt = e.GetPosition(canvas);
            var norm = new Point(hoverPt.X / page.UnrotatedDisplayWidth, hoverPt.Y / page.UnrotatedDisplayHeight);
            if (!page.IsTextExtracted && !page.IsExtractingText)
                _ = page.LoadTextSegmentsAsync(_vm.DocumentService);
            canvas.Cursor = page.IsOverText(norm) ? Cursors.IBeam : null;
        }
        else
        {
            canvas.Cursor = null;
        }
    }

    private void PageCanvas_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is Canvas canvas && !_isSelectingText && !_isDrawingAnnotation)
        {
            HideLinkToolTip();
            canvas.Cursor = null;
        }
    }

    private void ResetPageCanvasCursors()
    {
        foreach (var page in _vm.Pages)
        {
            var canvas = FindPageCanvas(this, page);
            if (canvas != null)
            {
                canvas.Cursor = null;
            }
        }
    }

    private static Canvas? FindPageCanvas(DependencyObject root, PageViewModel page)
    {
        int childCount = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < childCount; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Canvas canvas && ReferenceEquals(canvas.Tag, page))
            {
                return canvas;
            }

            var found = FindPageCanvas(child, page);
            if (found != null)
            {
                return found;
            }
        }
        return null;
    }

    private void PageCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Canvas canvas || canvas.Tag is not PageViewModel page) return;

        // Stamp placed: at the click at its usual size, or in the dragged box.
        if (_isPlacingStampBox)
        {
            _isPlacingStampBox = false;
            _isDrawingAnnotation = false;
            canvas.ReleaseMouseCapture();
            if (_previewShape != null)
            {
                canvas.Children.Remove(_previewShape);
                _previewShape = null;
            }
            var end = e.GetPosition(canvas);
            double w = page.UnrotatedDisplayWidth, h = page.UnrotatedDisplayHeight;
            var centre = new Point(Math.Clamp(end.X / w, 0, 1), Math.Clamp(end.Y / h, 0, 1));
            Rect? box = null;
            if (Math.Abs(end.X - _annotStartPoint.X) > 6 && Math.Abs(end.Y - _annotStartPoint.Y) > 6)
                box = new Rect(new Point(_annotStartPoint.X / w, _annotStartPoint.Y / h), new Point(end.X / w, end.Y / h));
            e.Handled = true;
            _ = _vm.PlaceStampAsync(page.PageNumber, centre, box);
            return;
        }

        // Signature box placed: sign into it.
        if (_isPlacingSignatureBox)
        {
            _isPlacingSignatureBox = false;
            _isDrawingAnnotation = false;
            canvas.ReleaseMouseCapture();
            if (_previewShape != null)
            {
                canvas.Children.Remove(_previewShape);
                _previewShape = null;
            }
            var end = e.GetPosition(canvas);
            double left = Math.Max(0, Math.Min(_annotStartPoint.X, end.X));
            double top = Math.Max(0, Math.Min(_annotStartPoint.Y, end.Y));
            double width = Math.Abs(end.X - _annotStartPoint.X), height = Math.Abs(end.Y - _annotStartPoint.Y);
            if (_vm.IsMarkingRedaction)
            {
                e.Handled = true;
                if (width >= 3 && height >= 3)
                    _vm.AddRedactionMark(page.PageNumber, new Rect(left / page.UnrotatedDisplayWidth, top / page.UnrotatedDisplayHeight,
                        Math.Min(1 - left / page.UnrotatedDisplayWidth, width / page.UnrotatedDisplayWidth),
                        Math.Min(1 - top / page.UnrotatedDisplayHeight, height / page.UnrotatedDisplayHeight)));
                return; // marking stays on for the next area
            }
            if (width < 8 || height < 8)
            {
                // A click, not a drag: a box of the usual signature size (180 x 50 pt) centred there.
                width = 180 * page.DisplayScale;
                height = 50 * page.DisplayScale;
                left = Math.Max(0, Math.Min(page.UnrotatedDisplayWidth - width, end.X - width / 2));
                top = Math.Max(0, Math.Min(page.UnrotatedDisplayHeight - height, end.Y - height / 2));
            }
            var bounds = new Rect(
                left / page.UnrotatedDisplayWidth,
                top / page.UnrotatedDisplayHeight,
                Math.Min(1 - left / page.UnrotatedDisplayWidth, width / page.UnrotatedDisplayWidth),
                Math.Min(1 - top / page.UnrotatedDisplayHeight, height / page.UnrotatedDisplayHeight));
            e.Handled = true;
            _ = _vm.PlaceSignatureAsync(new SignaturePlacement(page.PageNumber, bounds));
            return;
        }

        // A line or arrow drag ends: it is added.
        if (TryFinishLine(canvas, page, e)) return;

        // 1. Finalizing annotation creation
        if (_isDrawingAnnotation)
        {
            _isDrawingAnnotation = false;
            canvas.ReleaseMouseCapture();

            if (_previewShape != null)
            {
                canvas.Children.Remove(_previewShape);
                _previewShape = null;
            }

            var endPoint = e.GetPosition(canvas);
            bool isInk = _vm.ActiveAnnotationTool == AnnotationType.Ink;

            // A freehand stroke is not the rectangle between where the drag started and where
            // it ended - a loop starts and finishes in nearly the same place. Its box has to
            // come from the stroke itself, or the drawing sits outside the box that carries it
            // and a horizontal line gets thrown away for being less than 4 pixels tall.
            double left, top, width, height;
            if (isInk && _currentInkPoints.Count > 1)
            {
                left = _currentInkPoints.Min(p => p.X);
                top = _currentInkPoints.Min(p => p.Y);
                width = Math.Max(1, _currentInkPoints.Max(p => p.X) - left);
                height = Math.Max(1, _currentInkPoints.Max(p => p.Y) - top);
            }
            else
            {
                left = Math.Min(_annotStartPoint.X, endPoint.X);
                top = Math.Min(_annotStartPoint.Y, endPoint.Y);
                width = Math.Max(10, Math.Abs(endPoint.X - _annotStartPoint.X));
                height = Math.Max(10, Math.Abs(endPoint.Y - _annotStartPoint.Y));
            }

            double normX = Math.Max(0, left / page.UnrotatedDisplayWidth);
            double normY = Math.Max(0, top / page.UnrotatedDisplayHeight);
            double normW = Math.Min(1 - normX, width / page.UnrotatedDisplayWidth);
            double normH = Math.Min(1 - normY, height / page.UnrotatedDisplayHeight);

            bool bigEnough = isInk
                ? _currentInkPoints.Count > 1 && (width > 4 || height > 4)
                : width > 4 && height > 4;

            if (_vm.ActiveAnnotationTool.HasValue && bigEnough)
            {
                var annot = new AnnotationModel
                {
                    PageNumber = page.PageNumber,
                    Type = _vm.ActiveAnnotationTool.Value,
                    X = normX,
                    Y = normY,
                    Width = normW,
                    Height = normH,
                    ColorHex = _vm.SelectedAnnotationColor,
                    StrokeThickness = _vm.SelectedAnnotationThickness,
                    Author = _vm.SelectedAnnotationAuthor,
                    Title = _vm.ActiveAnnotationTool.Value.ToString(),
                    Contents = string.Empty,

                    // A highlight has to let the text through; a pen stroke or a shape does
                    // not. The model's 0.5 default was drawing both at half strength, and it
                    // is also the alpha that gets written into the file.
                    Opacity = _vm.ActiveAnnotationTool.Value == AnnotationType.Highlight ? 0.4 : 1.0
                };

                if (_vm.ActiveAnnotationTool.Value == AnnotationType.Ink && _currentInkPoints.Count > 1)
                {
                    annot.InkStrokes = new System.Collections.Generic.List<System.Collections.Generic.List<Point>>
                    {
                        _currentInkPoints
                            .Select(p => new Point(p.X / page.UnrotatedDisplayWidth, p.Y / page.UnrotatedDisplayHeight))
                            .ToList()
                    };
                }

                if (_vm.ActiveAnnotationTool.Value == AnnotationType.FreeText)
                {
                    // In a turned view the text box reads upright on screen, as in Acrobat.
                    annot.TextRotation = _vm.NewTextBoxRotation(page.PageNumber);
                    var dialog = new EditCommentDialog(annot, isNew: true) { Owner = this };
                    if (dialog.ShowDialog() == true && dialog.IsConfirmed)
                    {
                        _vm.AddAnnotation(annot);
                    }
                }
                else
                {
                    _vm.AddAnnotation(annot);
                }
            }
            return;
        }

        // 2. Finishing a selection drag
        if (_isSelectingText)
        {
            _isSelectingText = false;
            _selectionScrollTimer?.Stop();
            (_selectionCanvas ?? canvas).ReleaseMouseCapture();
            _selectionCanvas = null;

            if (_pendingAnnotationClick is { } annot)
            {
                // A click on an annotation selects it: handles to move and resize it, keys to
                // nudge or delete it; a double-click (or Enter) opens its comment.
                _pendingAnnotationClick = null;
                _vm.ClearSelection();
                _vm.SelectAnnotation(annot);
                Keyboard.Focus(DocumentScrollViewer);
                return;
            }
            if (FollowPendingLink()) return;
            _vm.UpdateSelectionFromPages();
        }
    }

    private void Annotation_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement elem && elem.DataContext is AnnotationModel annot)
        {
            // If user is currently drawing with an active tool, let canvas handle it
            if (_vm.ActiveAnnotationTool != null) return;

            _vm.SelectAnnotation(annot);
            if (e.ClickCount == 2) EditExistingAnnotation(annot);
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ the comments panel

    /// <summary>A comment in the panel, clicked or chosen with Enter: the page shows it, selected.</summary>
    private void CommentThread_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AnnotationModel annot })
        {
            _vm.CurrentPageNumber = annot.PageNumber;
            ScrollToPage(annot.PageNumber);
            _vm.SelectAnnotation(annot);
            // The keys now act on the selected annotation (Delete, Enter, arrows, the Menu key), as after Tab on the page.
            Keyboard.Focus(DocumentScrollViewer);
        }
    }

    /// <summary>A comment in the panel, double-clicked: its comment editor opens.</summary>
    private void CommentThread_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AnnotationModel annot } && _vm.AllAnnotations.Contains(annot))
        {
            EditExistingAnnotation(annot);
            e.Handled = true;
        }
    }

    /// <summary>The Status button opens its menu of review statuses under it (with the keyboard too).</summary>
    private void CommentStatusButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    /// <summary>
    /// A reply box (or a reply being edited) takes the keyboard focus when it opens; when it
    /// closes with the focus in it, the focus goes to the button that opened it (its Tag), so
    /// the keyboard user stays in the thread.
    /// </summary>
    private void CommentTextBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (box.IsVisible)
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
            {
                if (!box.IsVisible) return;
                box.Focus();
                box.CaretIndex = box.Text.Length;
            });
        }
        else if (box.IsKeyboardFocusWithin || Keyboard.FocusedElement == null || ReferenceEquals(Keyboard.FocusedElement, this))
        {
            var back = box.Tag as UIElement;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
            {
                if (back is { IsVisible: true }) back.Focus();
            });
        }
    }

    /// <summary>
    /// A right-click on an annotation on the page (or the menu key with one selected): its own
    /// menu, to reply, set its status, edit or delete it. Anywhere else the page's menu opens.
    /// </summary>
    private void PageCanvas_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not Canvas canvas || canvas.Tag is not PageViewModel page || _vm.ActiveAnnotationTool != null) return;
        var at = Mouse.GetPosition(canvas);
        var annot = AnnotationAt(page, new Point(at.X / page.UnrotatedDisplayWidth, at.Y / page.UnrotatedDisplayHeight));
        if (annot == null) return;
        e.Handled = true;
        _vm.SelectAnnotation(annot);
        OpenAnnotationMenu(annot, canvas, System.Windows.Controls.Primitives.PlacementMode.MousePoint);
    }

    /// <summary>The topmost of the page's annotations under a point of the normalized page, or null.</summary>
    private static AnnotationModel? AnnotationAt(PageViewModel page, Point p) =>
        page.AnnotationsOnPage.LastOrDefault(a => a.HasQuads
            ? a.Quads.Any(q => q.Contains(p))
            : p.X >= a.X && p.X <= a.X + a.Width && p.Y >= a.Y && p.Y <= a.Y + a.Height);

    /// <summary>The menu of an annotation on the page: Reply, Set Status, Edit Comment, Delete.</summary>
    private void OpenAnnotationMenu(AnnotationModel annot, UIElement target, System.Windows.Controls.Primitives.PlacementMode placement)
    {
        var document = _vm;
        MenuItem Item(string header, Action action, string? glyph = null)
        {
            var item = new MenuItem { Header = header };
            if (glyph != null) item.Icon = new TextBlock { Text = glyph, Style = (Style)FindResource("MenuGlyph") };
            item.Click += (_, _) => action();
            return item;
        }
        var menu = new ContextMenu();
        menu.Items.Add(Item("_Reply", () => document.BeginReply(annot), Themes.IconGlyphs.Note));
        var status = new MenuItem { Header = "Set _Status", Icon = new TextBlock { Text = Themes.IconGlyphs.Check, Style = (Style)FindResource("MenuGlyph") } };
        string? current = document.ReviewStateOf(annot);
        foreach (var state in MainViewModel.ReviewStates)
        {
            var item = Item("_" + state, () => document.SetReviewState(annot, state));
            // The current status is marked: a check, bold, and "current" for screen readers. The others have no mark.
            if (string.Equals(current ?? "None", state, StringComparison.Ordinal))
            {
                item.Icon = new TextBlock { Text = Themes.IconGlyphs.Check, Style = (Style)FindResource("MenuGlyph") };
                item.FontWeight = FontWeights.SemiBold;
                System.Windows.Automation.AutomationProperties.SetItemStatus(item, "Current status");
            }
            status.Items.Add(item);
        }
        menu.Items.Add(status);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("_Edit Comment...", () => EditExistingAnnotation(annot), Themes.IconGlyphs.EditContent));
        menu.Items.Add(Item("_Delete", () => document.DeleteAnnotation(annot), Themes.IconGlyphs.Delete));
        menu.PlacementTarget = target;
        menu.Placement = placement;
        menu.IsOpen = true;
    }

    private void EditAnnotationButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement elem && elem.Tag is AnnotationModel annot)
        {
            _vm.CurrentPageNumber = annot.PageNumber;
            ScrollToPage(annot.PageNumber);
            _vm.SelectAnnotation(annot);
            EditExistingAnnotation(annot);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Opens the comment editor and, if the edit is confirmed, tells the document that it now
    /// has work that is not on disk. Every route into this dialog used to skip that, so an
    /// edited comment left no asterisk, no enabled Save, and no prompt on the way out.
    /// </summary>
    private void EditExistingAnnotation(AnnotationModel annot)
    {
        var dialog = new EditCommentDialog(annot, isNew: false) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.IsConfirmed)
        {
            _vm.NoteAnnotationEdited(annot);
        }
    }

    #endregion
}
