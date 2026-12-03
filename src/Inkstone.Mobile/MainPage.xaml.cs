using System.ComponentModel;
using Inkstone.Core.Models;
using Inkstone.Mobile.Controls;
using Inkstone.Mobile.ViewModels;

namespace Inkstone.Mobile;

public partial class MainPage : ContentView, IPrimarySectionView
{
    private readonly WorkspaceViewModel _viewModel;
    private readonly ReviewViewModel _reviewViewModel;
    private bool _isNavigatorOpen;
    private bool _isApplyingReviewHighlights;
    private bool _isApplyingAutoIndent;
    private bool _isTypewriterScrollQueued;
    private object? _highlightedEditor;
    private string _highlightedContent = string.Empty;
    private int _highlightedVersion = -1;

    public MainPage(WorkspaceViewModel viewModel, ReviewViewModel reviewViewModel)
    {
        InitializeComponent();
        BindingContext = _viewModel = viewModel;
        _reviewViewModel = reviewViewModel;
        _viewModel.EditorFocusRequested += OnEditorFocusRequested;
        _viewModel.EditorUnfocusRequested += (_, _) =>
            Dispatcher.Dispatch(() => ChapterEditor.Unfocus());
        _viewModel.FindFocusRequested += (_, _) =>
            Dispatcher.Dispatch(() => FindQueryEntry.Focus());
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        ChapterEditor.HandlerChanged += (_, _) =>
        {
            _highlightedEditor = null;
            ApplyReviewHighlights();
            ApplyEditorPreferences();
        };
        ChapterEditor.PropertyChanged += ChapterEditor_PropertyChanged;
    }

    public string Route => "write";
    public View SwipeSurface => PrimarySwipeSurface;

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        UpdateEditorFrameWidth(width);
        if (height <= 0) return;
        _viewModel.SetCompactLayout(height < 720);
        NavigatorSheet.HeightRequest = Math.Clamp(height * 0.72, 380, 640);
    }

    public async Task ActivateAsync()
    {
        await _viewModel.InitializeAsync();
        ApplyReviewHighlights();
        ApplyEditorPreferences();
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceViewModel.IsProjectInfoVisible)
            && _viewModel.IsProjectInfoVisible)
        {
            Dispatcher.Dispatch(() => UiAnimations.Reveal(ProjectInfoPanel, -6, 220));
        }
        else if (e.PropertyName == nameof(WorkspaceViewModel.ReviewHighlightVersion))
        {
            Dispatcher.Dispatch(ApplyReviewHighlights);
        }
        else if (e.PropertyName == nameof(WorkspaceViewModel.IsReviewSuggestionsVisible)
            && _viewModel.IsReviewSuggestionsVisible)
        {
            Dispatcher.Dispatch(() => UiAnimations.Reveal(ReviewSuggestionLayer, 8, 220));
        }
        else if (e.PropertyName == nameof(WorkspaceViewModel.IsFindPanelVisible)
            && _viewModel.IsFindPanelVisible)
        {
            Dispatcher.Dispatch(() => UiAnimations.Reveal(FindPanel, -5, 180));
        }
        else if (e.PropertyName is nameof(WorkspaceViewModel.EditorFontSize)
            or nameof(WorkspaceViewModel.EditorLineHeight)
            or nameof(WorkspaceViewModel.EditorContentWidth))
        {
            Dispatcher.Dispatch(ApplyEditorPreferences);
        }
    }

    private void OnActionButtonClicked(object? sender, EventArgs e)
    {
        if (sender is VisualElement element) UiAnimations.Tap(element);
    }

    private void OnEditorFocusRequested(object? sender, EventArgs e)
    {
        var contentLength = _viewModel.ChapterContent?.Length ?? 0;
        var requestedStart = Math.Clamp(_viewModel.EditorCursorPosition, 0, contentLength);
        var requestedEnd = Math.Clamp(
            requestedStart + _viewModel.EditorSelectionLength,
            requestedStart,
            contentLength);

        Dispatcher.Dispatch(() =>
        {
            ChapterEditor.Focus();
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(90), () =>
            {
                ChapterEditor.CursorPosition = requestedStart;
                ChapterEditor.SelectionLength = requestedEnd - requestedStart;
#if ANDROID
                if (ChapterEditor.Handler?.PlatformView is Android.Widget.EditText nativeEditor)
                {
                    nativeEditor.SetSelection(requestedStart, requestedEnd);
                    nativeEditor.BringPointIntoView(requestedStart);
                }
#endif
                KeepCaretCentered();
            });
        });
    }

    private void OnChapterEditorTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_isApplyingReviewHighlights || _isApplyingAutoIndent)
        {
            QueueTypewriterScroll();
            return;
        }

        var previous = e.OldTextValue ?? string.Empty;
        var current = e.NewTextValue ?? string.Empty;
        if (!WorkTypeCatalog.IsScriptLike(_viewModel.ActiveProject?.WorkType ?? WorkType.Novel)
            && _viewModel.AutoIndentNewParagraph
            && current.Length == previous.Length + 1)
        {
            var insertion = 0;
            while (insertion < previous.Length
                && insertion < current.Length
                && previous[insertion] == current[insertion])
                insertion++;

            if (insertion < current.Length && current[insertion] == '\n')
            {
                _isApplyingAutoIndent = true;
                try
                {
                    ChapterEditor.Text = current.Insert(insertion + 1, "　　");
                    ChapterEditor.CursorPosition = insertion + 3;
                    ChapterEditor.SelectionLength = 0;
                }
                finally
                {
                    _isApplyingAutoIndent = false;
                }
            }
        }

        QueueTypewriterScroll();
    }

    private void ChapterEditor_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Editor.CursorPosition)) QueueTypewriterScroll();
    }

    private async void OnQuickReviewClicked(object? sender, EventArgs e)
    {
        if (_reviewViewModel.IsBusy) return;
        if (sender is VisualElement element) UiAnimations.Tap(element);
        SetQuickReviewBusy(true);
        try
        {
            ChapterEditor.Unfocus();
            await _reviewViewModel.RefreshAsync();
            await _reviewViewModel.RunAiReviewCommand.ExecuteAsync(null);

            if (_reviewViewModel.HasError)
            {
                _viewModel.SaveStatus = "AI 审校未完成";
                if (Shell.Current?.CurrentPage is Page page)
                    await page.DisplayAlertAsync("AI 审校", _reviewViewModel.StatusMessage, "确定");
                return;
            }

            _viewModel.SaveStatus = _reviewViewModel.HasIssues
                ? "AI 审校完成"
                : "审校完成，未发现问题";
        }
        finally
        {
            SetQuickReviewBusy(false);
        }
    }

    private void SetQuickReviewBusy(bool isBusy)
    {
        QuickReviewButton.IsEnabled = !isBusy;
        QuickReviewButton.Opacity = isBusy ? 0.25 : 1;
        QuickReviewActivityIndicator.IsVisible = isBusy;
        QuickReviewActivityIndicator.IsRunning = isBusy;
    }

    private void OnNavigatorButtonClicked(object? sender, EventArgs e)
    {
        if (sender is VisualElement element) UiAnimations.Tap(element);
        OpenNavigator();
    }

    private async void OnToolsButtonClicked(object? sender, EventArgs e)
    {
        ChapterEditor.Unfocus();
        await UiAnimations.NavigateAsync(this, "//main/tools", sender as VisualElement, 1);
    }

    private async void OnAiTasksButtonClicked(object? sender, EventArgs e)
    {
        ChapterEditor.Unfocus();
        await UiAnimations.NavigateAsync(this, "aitasks", sender as VisualElement, 1);
    }

    private void OnBreadcrumbTapped(object? sender, TappedEventArgs e) => OpenNavigator();
    private void OnNavigatorBackdropTapped(object? sender, TappedEventArgs e) => CloseNavigator();
    private void OnNavigatorCloseClicked(object? sender, EventArgs e) => CloseNavigator();

    private void OnNavigatorActionButtonClicked(object? sender, EventArgs e)
    {
        if (sender is VisualElement element) UiAnimations.Tap(element);
    }

    private async void OnNavigatorChapterTapped(object? sender, TappedEventArgs e)
    {
        await Task.Delay(90);
        CloseNavigator();
    }

    private void OpenNavigator()
    {
        if (_isNavigatorOpen) return;
        _isNavigatorOpen = true;
        ChapterEditor.Unfocus();
        _viewModel.ChapterSearchText = string.Empty;
        UiAnimations.ShowSheet(NavigatorOverlay, NavigatorBackdrop, NavigatorSheet);
    }

    private void CloseNavigator()
    {
        if (!_isNavigatorOpen) return;
        _isNavigatorOpen = false;
        UiAnimations.HideSheet(NavigatorOverlay, NavigatorBackdrop, NavigatorSheet);
    }

    private void ApplyReviewHighlights()
    {
#if ANDROID
        if (ChapterEditor.Handler?.PlatformView is not Android.Widget.EditText nativeEditor) return;

        var content = _viewModel.ChapterContent ?? string.Empty;
        if (ReferenceEquals(_highlightedEditor, nativeEditor)
            && _highlightedVersion == _viewModel.ReviewHighlightVersion
            && string.Equals(_highlightedContent, content, StringComparison.Ordinal))
            return;

        var selectionStart = nativeEditor.SelectionStart >= 0
            ? nativeEditor.SelectionStart
            : _viewModel.EditorCursorPosition;
        var selectionEnd = nativeEditor.SelectionEnd >= 0
            ? nativeEditor.SelectionEnd
            : selectionStart;
        var styledText = new Android.Text.SpannableString(content);
        foreach (var range in _viewModel.ReviewHighlightRanges)
        {
            var start = Math.Clamp(range.Start, 0, content.Length);
            var end = Math.Clamp(range.Start + range.Length, start, content.Length);
            if (start == end) continue;

            styledText.SetSpan(
                new Android.Text.Style.BackgroundColorSpan(Android.Graphics.Color.ParseColor("#F5E8E9")),
                start,
                end,
                Android.Text.SpanTypes.ExclusiveExclusive);
            styledText.SetSpan(
                new Android.Text.Style.ForegroundColorSpan(Android.Graphics.Color.ParseColor("#94484E")),
                start,
                end,
                Android.Text.SpanTypes.ExclusiveExclusive);
            styledText.SetSpan(
                new Android.Text.Style.UnderlineSpan(),
                start,
                end,
                Android.Text.SpanTypes.ExclusiveExclusive);
        }

        _isApplyingReviewHighlights = true;
        try
        {
            nativeEditor.SetText(styledText, Android.Widget.TextView.BufferType.Spannable);
            selectionStart = Math.Clamp(selectionStart, 0, content.Length);
            selectionEnd = Math.Clamp(selectionEnd, selectionStart, content.Length);
            nativeEditor.SetSelection(selectionStart, selectionEnd);
            _highlightedEditor = nativeEditor;
            _highlightedContent = content;
            _highlightedVersion = _viewModel.ReviewHighlightVersion;
        }
        finally
        {
            _isApplyingReviewHighlights = false;
        }
#endif
    }

    private void ApplyEditorPreferences()
    {
        UpdateEditorFrameWidth(Width);
#if ANDROID
        if (ChapterEditor.Handler?.PlatformView is not Android.Widget.EditText nativeEditor) return;
        var multiplier = (float)Math.Clamp(
            _viewModel.EditorLineHeight / Math.Max(1, _viewModel.EditorFontSize),
            1.1,
            2.6);
        nativeEditor.SetLineSpacing(0, multiplier);
#endif
    }

    private void UpdateEditorFrameWidth(double pageWidth)
    {
        if (pageWidth <= 0) return;
        EditorFrame.WidthRequest = Math.Max(
            1,
            Math.Min(pageWidth - 28, _viewModel.EditorContentWidth));
    }

    private void QueueTypewriterScroll()
    {
        if (!_viewModel.TypewriterMode || !ChapterEditor.IsFocused || _isTypewriterScrollQueued) return;
        _isTypewriterScrollQueued = true;
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(55), () =>
        {
            _isTypewriterScrollQueued = false;
            KeepCaretCentered();
        });
    }

    private void KeepCaretCentered()
    {
#if ANDROID
        if (!_viewModel.TypewriterMode
            || ChapterEditor.Handler?.PlatformView is not Android.Widget.EditText nativeEditor
            || nativeEditor.Layout is null)
            return;

        var cursor = Math.Clamp(nativeEditor.SelectionStart, 0, nativeEditor.Text?.Length ?? 0);
        var line = nativeEditor.Layout.GetLineForOffset(cursor);
        var lineCenter = (nativeEditor.Layout.GetLineTop(line) + nativeEditor.Layout.GetLineBottom(line)) / 2;
        var viewportHeight = Math.Max(1, nativeEditor.Height - nativeEditor.CompoundPaddingTop - nativeEditor.CompoundPaddingBottom);
        nativeEditor.ScrollTo(0, Math.Max(0, lineCenter - (viewportHeight / 2)));
#endif
    }

    public bool HandleBack()
    {
        if (_isNavigatorOpen)
        {
            CloseNavigator();
            return true;
        }
        if (_viewModel.IsFindPanelVisible)
        {
            _viewModel.CloseFindCommand.Execute(null);
            return true;
        }
        return false;
    }

    public void Deactivate()
    {
        if (_isNavigatorOpen)
        {
            _isNavigatorOpen = false;
            NavigatorOverlay.IsVisible = false;
        }
        _ = SaveAfterTransitionAsync();
    }

    private async Task SaveAfterTransitionAsync()
    {
        try
        {
            await Task.Delay(260);
            await _viewModel.SaveNowAsync();
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine($"Deferred workspace save failed: {error.Message}");
        }
    }
}
