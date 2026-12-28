// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using System.Runtime.InteropServices.WindowsRuntime;
using EZDiff.Models;
using EZDiff.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace EZDiff.Pages;

public sealed partial class HomePage : Page
{
    private string? _originalPath;
    private string? _newPath;
    private FileMetadata? _originalMeta;
    private FileMetadata? _newMeta;
    private ComparisonResult? _currentResult;

    private ComparisonMode _requestedMode = ComparisonMode.Auto;
    private bool _showOnlyChanges;
    private bool _ignoreWhitespace;
    private bool _ignoreCase;
    private bool _wordWrap;
    private int _imageTolerance;
    private string _activeImageViewMode = "SideBySide";
    private string _searchQuery = string.Empty;

    private List<int> _visibleChunkIndices = [];
    private int _currentChunkCursor = -1;
    private CancellationTokenSource? _compareCts;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _searchDebounceTimer;
    private bool _isSettingsSubscribed;
    private bool _isUnloaded;
    private bool _isPickerOpen;
    private long _appliedSettingsVersion = -1;
    private int _appliedBinaryBytesPerRow = 16;
    private bool _isInitializing = true;

    public HomePage()
    {
        InitializeComponent();

        _searchDebounceTimer = DispatcherQueue.CreateTimer();
        _searchDebounceTimer.Interval = TimeSpan.FromMilliseconds(150);
        _searchDebounceTimer.IsRepeating = false;
        _searchDebounceTimer.Tick += SearchDebounceTimer_Tick;

        SyncFromSettings(SettingsService.Instance.Current);
        _appliedSettingsVersion = SettingsService.Instance.Version;
        _appliedBinaryBytesPerRow = SettingsService.Instance.Current.BinaryBytesPerRow;
        SubscribeSettings();
        Loaded += HomePage_Loaded;
        Unloaded += HomePage_Unloaded;
        ActualThemeChanged += (_, _) =>
        {
            if (_isUnloaded) return;
            UpdateRoleStyling();
            RenderMinimap();
        };

        _isInitializing = false;
        UpdateRoleStyling();
        UpdateFileCardDisplays();
    }

    private void HomePage_Loaded(object sender, RoutedEventArgs e)
    {
        _isUnloaded = false;
        SubscribeSettings();

        // Sync any settings modified on SettingsPage while HomePage was unloaded
        if (_appliedSettingsVersion != SettingsService.Instance.Version)
        {
            ApplySettingsSnapshotAsync(SettingsService.Instance.Current);
        }
    }

    private void HomePage_Unloaded(object sender, RoutedEventArgs e)
    {
        _isUnloaded = true;
        _searchDebounceTimer.Stop();
        UnsubscribeSettings();

        CancellationTokenSource? active = _compareCts;
        _compareCts = null;
        SafeCancel(active);
    }

    private static void SafeCancel(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already completed and disposed.
        }
    }

    private void SubscribeSettings()
    {
        if (_isSettingsSubscribed) return;
        SettingsService.Instance.SettingsChanged += OnSettingsChanged;
        _isSettingsSubscribed = true;
    }

    private void UnsubscribeSettings()
    {
        if (!_isSettingsSubscribed) return;
        SettingsService.Instance.SettingsChanged -= OnSettingsChanged;
        _isSettingsSubscribed = false;
    }

    public async Task LoadFilesAsync(string? originalPath, string? newPath)
    {
        if (!string.IsNullOrWhiteSpace(originalPath))
        {
            _originalPath = originalPath;
            _originalMeta = null;
        }

        if (!string.IsNullOrWhiteSpace(newPath))
        {
            _newPath = newPath;
            _newMeta = null;
        }

        await RefreshFilesAndCompareAsync();
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        DispatcherQueue?.TryEnqueue(() => ApplySettingsSnapshotAsync(settings));
    }

    private async void ApplySettingsSnapshotAsync(AppSettings settings)
    {
        if (_isUnloaded) return;

        try
        {
            bool needsTextRecompare = _ignoreWhitespace != settings.IgnoreWhitespace
                || _ignoreCase != settings.IgnoreCase;
            bool needsBinaryRecompare = _appliedBinaryBytesPerRow != settings.BinaryBytesPerRow;

            _appliedSettingsVersion = SettingsService.Instance.Version;
            _appliedBinaryBytesPerRow = settings.BinaryBytesPerRow;

            SyncFromSettings(settings);
            UpdateRoleStyling();
            UpdateFileCardDisplays();

            if (_currentResult is not null)
            {
                bool recompare = (_currentResult.EffectiveMode == ComparisonMode.Binary && needsBinaryRecompare)
                    || (_currentResult.EffectiveMode != ComparisonMode.Binary && _currentResult.EffectiveMode != ComparisonMode.Image && needsTextRecompare);

                if (recompare)
                {
                    await RunComparisonAsync();
                }
                else
                {
                    BindDiffRows();
                }
            }
        }
        catch (Exception ex)
        {
            if (!_isUnloaded)
            {
                ShowBanner("Unable to apply settings", ex.Message, InfoBarSeverity.Error);
            }
        }
    }

    private void SyncFromSettings(AppSettings settings)
    {
        _showOnlyChanges = settings.ShowOnlyChanges;
        _ignoreWhitespace = settings.IgnoreWhitespace;
        _ignoreCase = settings.IgnoreCase;
        _wordWrap = settings.WordWrap;

        ChangesOnlyToggle.IsChecked = _showOnlyChanges;
        IgnoreWhitespaceToggle.IsChecked = _ignoreWhitespace;
        IgnoreCaseToggle.IsChecked = _ignoreCase;
        WordWrapToggle.IsChecked = _wordWrap;
    }

    private static bool OriginalOnLeft => SettingsService.Instance.Current.OriginalOnLeft;

    private void UpdateRoleStyling()
    {
        Brush origAccent = ResolveThemeBrush("OriginalAccentStrokeBrush");
        Brush origBg = ResolveThemeBrush("OriginalBadgeBackgroundBrush");
        Brush origFg = ResolveThemeBrush("OriginalBadgeForegroundBrush");

        Brush newAccent = ResolveThemeBrush("NewAccentStrokeBrush");
        Brush newBg = ResolveThemeBrush("NewBadgeBackgroundBrush");
        Brush newFg = ResolveThemeBrush("NewBadgeForegroundBrush");

        if (OriginalOnLeft)
        {
            ApplyRoleChrome(LeftAccentStrip, LeftRolePill, LeftRoleIcon, LeftRoleText, "ORIGINAL", "\uE81C", origAccent, origBg, origFg);
            ApplyRoleChrome(RightAccentStrip, RightRolePill, RightRoleIcon, RightRoleText, "NEW", "\uE734", newAccent, newBg, newFg);

            TextHeaderLeftRole.Text = "ORIGINAL (LEFT)";
            TextHeaderLeftRole.Foreground = origFg;
            TextHeaderRightRole.Text = "NEW (RIGHT)";
            TextHeaderRightRole.Foreground = newFg;

            BinaryHeaderLeftRole.Text = "ORIGINAL (LEFT)";
            BinaryHeaderLeftRole.Foreground = origFg;
            BinaryHeaderRightRole.Text = "NEW (RIGHT)";
            BinaryHeaderRightRole.Foreground = newFg;

            ToolTipService.SetToolTip(LeftBrowseButton, "Choose original file (Ctrl+O)");
            ToolTipService.SetToolTip(RightBrowseButton, "Choose new file (Ctrl+Shift+O)");
        }
        else
        {
            ApplyRoleChrome(LeftAccentStrip, LeftRolePill, LeftRoleIcon, LeftRoleText, "NEW", "\uE734", newAccent, newBg, newFg);
            ApplyRoleChrome(RightAccentStrip, RightRolePill, RightRoleIcon, RightRoleText, "ORIGINAL", "\uE81C", origAccent, origBg, origFg);

            TextHeaderLeftRole.Text = "NEW (LEFT)";
            TextHeaderLeftRole.Foreground = newFg;
            TextHeaderRightRole.Text = "ORIGINAL (RIGHT)";
            TextHeaderRightRole.Foreground = origFg;

            BinaryHeaderLeftRole.Text = "NEW (LEFT)";
            BinaryHeaderLeftRole.Foreground = newFg;
            BinaryHeaderRightRole.Text = "ORIGINAL (RIGHT)";
            BinaryHeaderRightRole.Foreground = origFg;

            ToolTipService.SetToolTip(LeftBrowseButton, "Choose new file (Ctrl+Shift+O)");
            ToolTipService.SetToolTip(RightBrowseButton, "Choose original file (Ctrl+O)");
        }
    }

    private static void ApplyRoleChrome(
        Border accentStrip,
        Border pill,
        FontIcon icon,
        TextBlock label,
        string roleText,
        string glyph,
        Brush accent,
        Brush bg,
        Brush fg)
    {
        accentStrip.Background = accent;
        pill.Background = bg;
        icon.Glyph = glyph;
        icon.Foreground = fg;
        label.Text = roleText;
        label.Foreground = fg;
    }

    private void UpdateFileCardDisplays()
    {
        (FileMetadata? leftMeta, string? leftPath, bool leftIsOriginal) = OriginalOnLeft
            ? (_originalMeta, _originalPath, true)
            : (_newMeta, _newPath, false);

        (FileMetadata? rightMeta, string? rightPath, bool rightIsOriginal) = OriginalOnLeft
            ? (_newMeta, _newPath, false)
            : (_originalMeta, _originalPath, true);

        UpdateSingleCard(
            leftMeta,
            leftPath,
            leftIsOriginal,
            isLeftPane: true,
            LeftFileNameText,
            LeftMetadataText,
            LeftFormatBadge,
            LeftFormatBadgeText,
            LeftClearButton,
            LeftFileCard);

        UpdateSingleCard(
            rightMeta,
            rightPath,
            rightIsOriginal,
            isLeftPane: false,
            RightFileNameText,
            RightMetadataText,
            RightFormatBadge,
            RightFormatBadgeText,
            RightClearButton,
            RightFileCard);

        // Size delta badge on the New file's pane
        if (_originalMeta is not null && _newMeta is not null)
        {
            long delta = _newMeta.SizeBytes - _originalMeta.SizeBytes;
            SizeDeltaBadgeText.Text = delta == 0
                ? "Same size"
                : delta > 0
                    ? $"+{FileMetadata.FormatByteSize(delta)}"
                    : FileMetadata.FormatByteSize(delta);
            SizeDeltaBadge.Visibility = Visibility.Visible;
        }
        else
        {
            SizeDeltaBadge.Visibility = Visibility.Collapsed;
        }

        // Update viewer sticky headers
        TextHeaderLeftFile.Text = leftMeta?.FileName ?? string.Empty;
        TextHeaderRightFile.Text = rightMeta?.FileName ?? string.Empty;
        BinaryHeaderLeftFile.Text = leftMeta?.FileName ?? string.Empty;
        BinaryHeaderRightFile.Text = rightMeta?.FileName ?? string.Empty;
    }

    private static void UpdateSingleCard(
        FileMetadata? meta,
        string? path,
        bool isOriginalRole,
        bool isLeftPane,
        TextBlock fileNameBlock,
        TextBlock metadataBlock,
        Border formatBadge,
        TextBlock formatBadgeText,
        Button clearButton,
        FrameworkElement tooltipHost)
    {
        string roleWord = isOriginalRole ? "original" : "new";
        string paneLabel = isLeftPane ? "Left pane" : "Right pane";
        string roleDesc = isOriginalRole ? "Original (base) file" : "New (updated) file";

        if (meta is not null)
        {
            fileNameBlock.Text = meta.FileName;
            string detail = string.IsNullOrEmpty(meta.SummaryDetail) ? meta.FormattedSize : $"{meta.FormattedSize} · {meta.SummaryDetail}";
            metadataBlock.Text = $"{detail} · Modified {meta.FormattedLastModified} · SHA-256 {meta.Sha256Short}";
            formatBadgeText.Text = meta.FormatBadge;
            formatBadge.Visibility = Visibility.Visible;
            clearButton.Visibility = Visibility.Visible;
            ToolTipService.SetToolTip(tooltipHost, meta.FullPath);
        }
        else if (!string.IsNullOrEmpty(path))
        {
            fileNameBlock.Text = System.IO.Path.GetFileName(path);
            metadataBlock.Text = path;
            formatBadge.Visibility = Visibility.Collapsed;
            clearButton.Visibility = Visibility.Visible;
            ToolTipService.SetToolTip(tooltipHost, path);
        }
        else
        {
            fileNameBlock.Text = $"Drop or browse {roleWord} file…";
            metadataBlock.Text = $"{paneLabel} · {roleDesc}";
            formatBadge.Visibility = Visibility.Collapsed;
            clearButton.Visibility = Visibility.Collapsed;
            ToolTipService.SetToolTip(tooltipHost, null);
        }
    }

    private async Task RefreshFilesAndCompareAsync()
    {
        StatusInfoBar.IsOpen = false;

        // When both paths are present, CompareAsync inspects (or reuses cached metadata) in parallel
        // so files are never hashed twice.
        if (!string.IsNullOrWhiteSpace(_originalPath) && !string.IsNullOrWhiteSpace(_newPath))
        {
            UpdateFileCardDisplays();
            await RunComparisonAsync();
            return;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(_originalPath) && _originalMeta is null)
            {
                _originalMeta = await FileDetectorService.InspectFileAsync(_originalPath);
            }

            if (!string.IsNullOrWhiteSpace(_newPath) && _newMeta is null)
            {
                _newMeta = await FileDetectorService.InspectFileAsync(_newPath);
            }
        }
        catch (Exception ex)
        {
            ShowBanner("Unable to inspect file", ex.Message, InfoBarSeverity.Error);
        }

        UpdateFileCardDisplays();
        ClearComparisonDisplay();
    }

    private async Task RunComparisonAsync()
    {
        if (string.IsNullOrWhiteSpace(_originalPath) || string.IsNullOrWhiteSpace(_newPath))
        {
            ClearComparisonDisplay();
            return;
        }

        CancellationTokenSource? previousCts = _compareCts;
        CancellationTokenSource cts = new();
        _compareCts = cts;
        SafeCancel(previousCts);

        CancellationToken ct = cts.Token;
        LoadingOverlay.Visibility = Visibility.Visible;
        StatusInfoBar.IsOpen = false;

        try
        {
            ComparisonOptions options = new()
            {
                RequestedMode = _requestedMode,
                IgnoreWhitespace = _ignoreWhitespace,
                IgnoreCase = _ignoreCase,
                BinaryBytesPerRow = SettingsService.Instance.Current.BinaryBytesPerRow,
                ImagePixelTolerance = _imageTolerance
            };

            ComparisonResult result = await FileComparisonService.CompareAsync(
                _originalPath,
                _newPath,
                options,
                _originalMeta,
                _newMeta,
                ct);

            if (ct.IsCancellationRequested || _isUnloaded)
            {
                return;
            }

            _currentResult = result;
            _originalMeta = result.OriginalFile;
            _newMeta = result.NewFile;

            UpdateFileCardDisplays();
            UpdateSummaryAndOptionsUi(result);
            BindDiffRows();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer comparison request.
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested && !_isUnloaded)
            {
                ClearComparisonDisplay();
                ShowBanner("Comparison failed", ex.Message, InfoBarSeverity.Error);
            }
        }
        finally
        {
            if (ReferenceEquals(_compareCts, cts))
            {
                _compareCts = null;
                if (!_isUnloaded)
                {
                    LoadingOverlay.Visibility = Visibility.Collapsed;
                }
            }

            cts.Dispose();
        }
    }

    private void ClearComparisonDisplay()
    {
        _currentResult = null;
        _visibleChunkIndices.Clear();
        _currentChunkCursor = -1;

        TextDiffListView.ItemsSource = null;
        BinaryDiffListView.ItemsSource = null;
        DocxPropertiesList.ItemsSource = null;
        TextMinimapCanvas.Children.Clear();
        BinaryMinimapCanvas.Children.Clear();
        ClearImageSources();

        TextDiffContainer.Visibility = Visibility.Collapsed;
        BinaryDiffContainer.Visibility = Visibility.Collapsed;
        ImageDiffContainer.Visibility = Visibility.Collapsed;
        DocxPropertiesExpander.Visibility = Visibility.Collapsed;
        SummaryPillsPanel.Visibility = Visibility.Collapsed;
        EmptyStatePanel.Visibility = Visibility.Visible;

        PrevChangeButton.IsEnabled = false;
        NextChangeButton.IsEnabled = false;
        ExportButton.IsEnabled = false;
        ChangeCounterText.Text = "0 / 0";
    }

    private void UpdateSummaryAndOptionsUi(ComparisonResult result)
    {
        bool isBinary = result.EffectiveMode == ComparisonMode.Binary;
        bool isImage = result.EffectiveMode == ComparisonMode.Image;
        bool isArchive = result.EffectiveMode == ComparisonMode.Archive;
        bool showTextOptions = !isBinary && !isImage && !isArchive;

        IgnoreWhitespaceToggle.Visibility = showTextOptions ? Visibility.Visible : Visibility.Collapsed;
        IgnoreCaseToggle.Visibility = showTextOptions ? Visibility.Visible : Visibility.Collapsed;
        WordWrapToggle.Visibility = !isBinary && !isImage ? Visibility.Visible : Visibility.Collapsed;
        ChangesOnlyToggle.Visibility = isImage ? Visibility.Collapsed : Visibility.Visible;
        SearchBox.Visibility = isImage ? Visibility.Collapsed : Visibility.Visible;
        SearchBox.PlaceholderText = isBinary ? "Filter hex / offset…" : isArchive ? "Filter entries…" : "Filter lines…";

        SummaryPillsPanel.Visibility = Visibility.Visible;
        ExportButton.IsEnabled = true;

        if (result.AreContentsIdentical)
        {
            IdenticalPill.Visibility = Visibility.Visible;
            AddedPill.Visibility = Visibility.Collapsed;
            RemovedPill.Visibility = Visibility.Collapsed;
            ModifiedPill.Visibility = Visibility.Collapsed;
            MovedPill.Visibility = Visibility.Collapsed;
        }
        else if (isImage && result.ImageDiff is { } img)
        {
            IdenticalPill.Visibility = Visibility.Collapsed;
            AddedPill.Visibility = Visibility.Collapsed;
            RemovedPill.Visibility = Visibility.Collapsed;
            MovedPill.Visibility = Visibility.Collapsed;
            ModifiedPill.Visibility = Visibility.Visible;
            ModifiedPillText.Text = $"{img.ChangedPixelCount:N0} px changed ({img.ChangedPercentage:F2}%)";
        }
        else if (isBinary)
        {
            IdenticalPill.Visibility = Visibility.Collapsed;
            AddedPill.Visibility = Visibility.Collapsed;
            RemovedPill.Visibility = Visibility.Collapsed;
            MovedPill.Visibility = Visibility.Collapsed;
            ModifiedPill.Visibility = Visibility.Visible;
            ModifiedPillText.Text = $"{result.Stats.DifferingBytes:N0} diff bytes · {result.Stats.TotalDifferences:N0} rows";
        }
        else
        {
            IdenticalPill.Visibility = Visibility.Collapsed;

            AddedPill.Visibility = result.Stats.AddedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            AddedPillText.Text = $"+{result.Stats.AddedCount:N0} added";

            RemovedPill.Visibility = result.Stats.RemovedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            RemovedPillText.Text = $"−{result.Stats.RemovedCount:N0} removed";

            ModifiedPill.Visibility = result.Stats.ModifiedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            ModifiedPillText.Text = $"~{result.Stats.ModifiedCount:N0} modified";

            MovedPill.Visibility = result.Stats.MovedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            MovedPillText.Text = $"↕{result.Stats.MovedCount:N0} moved";
        }

        // Word / Excel document metadata diffs
        if (result.DocxPropertyDiffs.Count > 0)
        {
            string docKind = result.EffectiveMode == ComparisonMode.Xlsx ? "Excel Workbook" : "Word Document";
            DocxPropertiesHeaderText.Text = $"{docKind} Property Differences ({result.DocxPropertyDiffs.Count})";
            DocxPropertiesList.ItemsSource = result.DocxPropertyDiffs;
            DocxPropertiesExpander.Visibility = Visibility.Visible;
        }
        else
        {
            DocxPropertiesExpander.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(result.InfoBannerMessage))
        {
            bool isTruncated = result.IsBinaryTruncated || result.IsTextTruncated;
            ShowBanner(
                isTruncated ? "Large File Window" : "Comparison Note",
                result.InfoBannerMessage,
                isTruncated ? InfoBarSeverity.Warning : InfoBarSeverity.Informational);
        }
    }

    private void BindDiffRows()
    {
        if (_currentResult is null)
        {
            return;
        }

        EmptyStatePanel.Visibility = Visibility.Collapsed;
        AppSettings settings = SettingsService.Instance.Current;
        bool origOnLeft = settings.OriginalOnLeft;
        string query = _searchQuery.Trim();
        bool hasQuery = query.Length > 0;

        _visibleChunkIndices = [];
        _currentChunkCursor = -1;

        if (_currentResult.EffectiveMode == ComparisonMode.Image && _currentResult.ImageDiff is { } imgData)
        {
            TextDiffContainer.Visibility = Visibility.Collapsed;
            BinaryDiffContainer.Visibility = Visibility.Collapsed;
            ImageDiffContainer.Visibility = Visibility.Visible;
            TextDiffListView.ItemsSource = null;
            BinaryDiffListView.ItemsSource = null;

            BindImageDiffView(imgData, origOnLeft);
            UpdateChangeNavigationUi();
            return;
        }

        ImageDiffContainer.Visibility = Visibility.Collapsed;
        ClearImageSources();

        if (_currentResult.EffectiveMode == ComparisonMode.Binary)
        {
            TextDiffContainer.Visibility = Visibility.Collapsed;
            BinaryDiffContainer.Visibility = Visibility.Visible;

            List<BinaryDiffRow> filtered = FilterBinaryRows(_currentResult.BinaryRows, _showOnlyChanges, settings.ContextLines, query);
            List<BinaryDiffDisplayRow> displayRows = new(filtered.Count);

            int lastChunkId = -1;
            for (int i = 0; i < filtered.Count; i++)
            {
                BinaryDiffRow row = filtered[i];
                if (row.HasDifferences && row.ChunkIndex != lastChunkId)
                {
                    _visibleChunkIndices.Add(i);
                    lastChunkId = row.ChunkIndex;
                }

                displayRows.Add(new BinaryDiffDisplayRow(row, origOnLeft, settings.EditorFontSize));
            }

            BinaryDiffListView.ItemsSource = displayRows;
        }
        else
        {
            BinaryDiffContainer.Visibility = Visibility.Collapsed;
            TextDiffContainer.Visibility = Visibility.Visible;

            List<TextDiffRow> filtered = FilterTextRows(_currentResult.TextRows, _showOnlyChanges, settings.ContextLines, query);
            List<TextDiffDisplayRow> displayRows = new(filtered.Count);

            int lastChunkId = -1;
            for (int i = 0; i < filtered.Count; i++)
            {
                TextDiffRow row = filtered[i];
                if (row.Kind != DiffRowKind.Unchanged && row.ChunkIndex != lastChunkId)
                {
                    _visibleChunkIndices.Add(i);
                    lastChunkId = row.ChunkIndex;
                }

                displayRows.Add(new TextDiffDisplayRow(row, origOnLeft, settings.ShowLineNumbers, _wordWrap, settings.EditorFontSize));
            }

            TextDiffListView.ItemsSource = displayRows;
        }

        UpdateChangeNavigationUi();
        RenderMinimap();

        if (hasQuery && _visibleChunkIndices.Count == 0 && _currentResult.Stats.TotalDifferences > 0)
        {
            ChangeCounterText.Text = "0 / 0";
        }
    }

    private static List<TextDiffRow> FilterTextRows(
        List<TextDiffRow> allRows,
        bool onlyChanges,
        int contextLines,
        string query)
    {
        bool hasQuery = !string.IsNullOrEmpty(query);
        if (!onlyChanges && !hasQuery)
        {
            return allRows;
        }

        bool[] include = new bool[allRows.Count];
        if (!onlyChanges)
        {
            Array.Fill(include, true);
        }
        else
        {
            for (int i = 0; i < allRows.Count; i++)
            {
                if (allRows[i].Kind != DiffRowKind.Unchanged)
                {
                    int start = Math.Max(0, i - contextLines);
                    int end = Math.Min(allRows.Count - 1, i + contextLines);
                    for (int k = start; k <= end; k++)
                    {
                        include[k] = true;
                    }
                }
            }
        }

        List<TextDiffRow> result = [];
        for (int i = 0; i < allRows.Count; i++)
        {
            if (!include[i]) continue;
            TextDiffRow row = allRows[i];
            if (hasQuery &&
                !row.OriginalText.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.NewText.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.OriginalSectionTag.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.NewSectionTag.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(row);
        }

        return result;
    }

    private static List<BinaryDiffRow> FilterBinaryRows(
        List<BinaryDiffRow> allRows,
        bool onlyChanges,
        int contextLines,
        string query)
    {
        bool hasQuery = !string.IsNullOrEmpty(query);
        if (!onlyChanges && !hasQuery)
        {
            return allRows;
        }

        bool[] include = new bool[allRows.Count];
        if (!onlyChanges)
        {
            Array.Fill(include, true);
        }
        else
        {
            for (int i = 0; i < allRows.Count; i++)
            {
                if (allRows[i].HasDifferences)
                {
                    int start = Math.Max(0, i - contextLines);
                    int end = Math.Min(allRows.Count - 1, i + contextLines);
                    for (int k = start; k <= end; k++)
                    {
                        include[k] = true;
                    }
                }
            }
        }

        List<BinaryDiffRow> result = [];
        for (int i = 0; i < allRows.Count; i++)
        {
            if (!include[i]) continue;
            BinaryDiffRow row = allRows[i];
            if (hasQuery &&
                !row.OffsetHex.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.OriginalHex.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.NewHex.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.OriginalAscii.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.NewAscii.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(row);
        }

        return result;
    }

    private void UpdateChangeNavigationUi()
    {
        int total = _visibleChunkIndices.Count;
        PrevChangeButton.IsEnabled = total > 0;
        NextChangeButton.IsEnabled = total > 0;

        if (total == 0)
        {
            ChangeCounterText.Text = "0 / 0";
        }
        else if (_currentChunkCursor < 0)
        {
            ChangeCounterText.Text = $"– / {total}";
        }
        else
        {
            ChangeCounterText.Text = $"{_currentChunkCursor + 1} / {total}";
        }
    }

    private void NavigateToChange(int delta)
    {
        if (_visibleChunkIndices.Count == 0)
        {
            return;
        }

        if (_currentChunkCursor < 0)
        {
            _currentChunkCursor = delta >= 0 ? 0 : _visibleChunkIndices.Count - 1;
        }
        else
        {
            _currentChunkCursor = (_currentChunkCursor + delta + _visibleChunkIndices.Count) % _visibleChunkIndices.Count;
        }

        int targetRowIndex = _visibleChunkIndices[_currentChunkCursor];
        ScrollToRowIndex(targetRowIndex);
        UpdateChangeNavigationUi();
    }

    private void ScrollToRowIndex(int rowIndex)
    {
        if (_isUnloaded || _currentResult is null) return;

        try
        {
            if (_currentResult.EffectiveMode == ComparisonMode.Binary)
            {
                if (BinaryDiffListView.ItemsSource is IList<BinaryDiffDisplayRow> items && rowIndex >= 0 && rowIndex < items.Count)
                {
                    BinaryDiffListView.SelectedIndex = rowIndex;
                    BinaryDiffListView.ScrollIntoView(items[rowIndex], ScrollIntoViewAlignment.Leading);
                }
            }
            else
            {
                if (TextDiffListView.ItemsSource is IList<TextDiffDisplayRow> items && rowIndex >= 0 && rowIndex < items.Count)
                {
                    TextDiffListView.SelectedIndex = rowIndex;
                    TextDiffListView.ScrollIntoView(items[rowIndex], ScrollIntoViewAlignment.Leading);
                }
            }
        }
        catch
        {
            // Ignore transient scroll errors while ListView containers are realizing.
        }
    }

    private void RenderMinimap()
    {
        if (_isUnloaded) return;
        if (_currentResult is null)
        {
            TextMinimapCanvas.Children.Clear();
            BinaryMinimapCanvas.Children.Clear();
            return;
        }

        Brush addedBrush = ResolveThemeBrush("DiffAddedGutterBrush");
        Brush removedBrush = ResolveThemeBrush("DiffRemovedGutterBrush");
        Brush modifiedBrush = ResolveThemeBrush("DiffModifiedGutterBrush");
        Brush movedBrush = ResolveThemeBrush("DiffMovedGutterBrush");

        if (_currentResult.EffectiveMode == ComparisonMode.Binary)
        {
            DrawMinimapMarkers(
                BinaryMinimapCanvas,
                BinaryDiffListView.ItemsSource as IList<BinaryDiffDisplayRow>,
                r => r.Source.Kind,
                _ => false,
                addedBrush,
                removedBrush,
                modifiedBrush,
                movedBrush);
        }
        else
        {
            DrawMinimapMarkers(
                TextMinimapCanvas,
                TextDiffListView.ItemsSource as IList<TextDiffDisplayRow>,
                r => r.Source.Kind,
                r => r.Source.IsMoved,
                addedBrush,
                removedBrush,
                modifiedBrush,
                movedBrush);
        }
    }

    private static void DrawMinimapMarkers<T>(
        Canvas canvas,
        IList<T>? items,
        Func<T, DiffRowKind> kindSelector,
        Func<T, bool> isMovedSelector,
        Brush addedBrush,
        Brush removedBrush,
        Brush modifiedBrush,
        Brush movedBrush)
    {
        canvas.Children.Clear();
        if (items is null || items.Count == 0 || canvas.ActualHeight <= 4 || canvas.ActualWidth <= 2)
        {
            return;
        }

        double height = canvas.ActualHeight;
        double width = canvas.ActualWidth;
        int total = items.Count;
        int maxBuckets = Math.Max(1, (int)(height / 2.0));

        // 0 = unchanged, 1 = added, 2 = removed, 3 = modified, 4 = moved
        byte[] buckets = new byte[maxBuckets];
        for (int i = 0; i < total; i++)
        {
            DiffRowKind k = kindSelector(items[i]);
            if (k == DiffRowKind.Unchanged) continue;

            byte code = isMovedSelector(items[i])
                ? (byte)4
                : k switch
                {
                    DiffRowKind.Added => (byte)1,
                    DiffRowKind.Removed => (byte)2,
                    _ => (byte)3
                };

            int b = Math.Clamp((int)((long)i * maxBuckets / total), 0, maxBuckets - 1);
            if (buckets[b] == 0 || code == 3)
            {
                buckets[b] = code;
            }
        }

        double bucketHeight = Math.Max(2.5, height / maxBuckets);
        for (int b = 0; b < maxBuckets; b++)
        {
            if (buckets[b] == 0) continue;

            Rectangle rect = new()
            {
                Width = Math.Max(2, width - 2),
                Height = bucketHeight,
                Fill = buckets[b] switch
                {
                    1 => addedBrush,
                    2 => removedBrush,
                    4 => movedBrush,
                    _ => modifiedBrush
                }
            };

            Canvas.SetLeft(rect, 1);
            Canvas.SetTop(rect, (b * height) / maxBuckets);
            canvas.Children.Add(rect);
        }
    }

    private void MinimapCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Canvas canvas || canvas.ActualHeight <= 0 || _currentResult is null)
        {
            return;
        }

        double y = e.GetCurrentPoint(canvas).Position.Y;
        double ratio = Math.Clamp(y / canvas.ActualHeight, 0.0, 1.0);

        int count = _currentResult.EffectiveMode == ComparisonMode.Binary
            ? (BinaryDiffListView.ItemsSource as IList<BinaryDiffDisplayRow>)?.Count ?? 0
            : (TextDiffListView.ItemsSource as IList<TextDiffDisplayRow>)?.Count ?? 0;

        if (count > 0)
        {
            int targetIdx = Math.Clamp((int)(ratio * (count - 1)), 0, count - 1);
            ScrollToRowIndex(targetIdx);
        }
    }

    private void TextMinimapCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isUnloaded) RenderMinimap();
    }

    private void BinaryMinimapCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isUnloaded) RenderMinimap();
    }

    // --- File Picking ---

    private async Task PickFileForRoleAsync(bool isOriginalRole)
    {
        if (_isUnloaded || _isPickerOpen || App.MainWindowHandle == 0)
        {
            return;
        }

        _isPickerOpen = true;
        try
        {
            FileOpenPicker picker = new()
            {
                ViewMode = PickerViewMode.List,
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add("*");
            picker.FileTypeFilter.Add(".docx");
            picker.FileTypeFilter.Add(".xlsx");
            picker.FileTypeFilter.Add(".csv");
            picker.FileTypeFilter.Add(".tsv");
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".webp");
            picker.FileTypeFilter.Add(".bmp");
            picker.FileTypeFilter.Add(".zip");
            picker.FileTypeFilter.Add(".msix");
            picker.FileTypeFilter.Add(".txt");
            picker.FileTypeFilter.Add(".md");
            picker.FileTypeFilter.Add(".json");
            picker.FileTypeFilter.Add(".xml");
            picker.FileTypeFilter.Add(".cs");
            picker.FileTypeFilter.Add(".bin");

            InitializeWithWindow.Initialize(picker, App.MainWindowHandle);

            StorageFile? file = await picker.PickSingleFileAsync();
            if (file is null || _isUnloaded)
            {
                return;
            }

            if (isOriginalRole)
            {
                _originalPath = file.Path;
                _originalMeta = null;
            }
            else
            {
                _newPath = file.Path;
                _newMeta = null;
            }

            await RefreshFilesAndCompareAsync();
        }
        catch (Exception ex)
        {
            if (!_isUnloaded) ShowBanner("Unable to open file picker", ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _isPickerOpen = false;
        }
    }

    private async void LeftBrowseButton_Click(object sender, RoutedEventArgs e) =>
        await PickFileForRoleAsync(isOriginalRole: OriginalOnLeft);

    private async void RightBrowseButton_Click(object sender, RoutedEventArgs e) =>
        await PickFileForRoleAsync(isOriginalRole: !OriginalOnLeft);

    private async void LeftClearButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (OriginalOnLeft)
            {
                _originalPath = null;
                _originalMeta = null;
            }
            else
            {
                _newPath = null;
                _newMeta = null;
            }

            await RefreshFilesAndCompareAsync();
        }
        catch (Exception ex)
        {
            if (!_isUnloaded) ShowBanner("Unable to clear file", ex.Message, InfoBarSeverity.Error);
        }
    }

    private async void RightClearButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (OriginalOnLeft)
            {
                _newPath = null;
                _newMeta = null;
            }
            else
            {
                _originalPath = null;
                _originalMeta = null;
            }

            await RefreshFilesAndCompareAsync();
        }
        catch (Exception ex)
        {
            if (!_isUnloaded) ShowBanner("Unable to clear file", ex.Message, InfoBarSeverity.Error);
        }
    }

    private async void SwapFilesButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            (_originalPath, _newPath) = (_newPath, _originalPath);
            (_originalMeta, _newMeta) = (_newMeta, _originalMeta);
            await RefreshFilesAndCompareAsync();
        }
        catch (Exception ex)
        {
            if (!_isUnloaded) ShowBanner("Unable to swap files", ex.Message, InfoBarSeverity.Error);
        }
    }

    // --- Drag and Drop ---

    private void LeftFileCard_DragOver(object sender, DragEventArgs e)
    {
        try
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                if (e.DragUIOverride is not null)
                {
                    e.DragUIOverride.Caption = OriginalOnLeft ? "Set as Original File" : "Set as New File";
                    e.DragUIOverride.IsCaptionVisible = true;
                }

                LeftFileCard.Background = ResolveThemeBrush("DiffDropTargetHighlightBrush");
                e.Handled = true;
            }
        }
        catch
        {
            // Ignore unsupported drag sources.
        }
    }

    private void RightFileCard_DragOver(object sender, DragEventArgs e)
    {
        try
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                if (e.DragUIOverride is not null)
                {
                    e.DragUIOverride.Caption = OriginalOnLeft ? "Set as New File" : "Set as Original File";
                    e.DragUIOverride.IsCaptionVisible = true;
                }

                RightFileCard.Background = ResolveThemeBrush("DiffDropTargetHighlightBrush");
                e.Handled = true;
            }
        }
        catch
        {
            // Ignore unsupported drag sources.
        }
    }

    private void PaneCard_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border card)
        {
            card.ClearValue(Border.BackgroundProperty);
        }
    }

    private async void LeftFileCard_Drop(object sender, DragEventArgs e)
    {
        LeftFileCard.ClearValue(Border.BackgroundProperty);
        e.Handled = true;
        await HandleDropAsync(e, targetIsOriginal: OriginalOnLeft);
    }

    private async void RightFileCard_Drop(object sender, DragEventArgs e)
    {
        RightFileCard.ClearValue(Border.BackgroundProperty);
        e.Handled = true;
        await HandleDropAsync(e, targetIsOriginal: !OriginalOnLeft);
    }

    private void RootGrid_DragOver(object sender, DragEventArgs e)
    {
        try
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                if (e.DragUIOverride is not null)
                {
                    e.DragUIOverride.Caption = "Drop 1 or 2 files to compare";
                    e.DragUIOverride.IsCaptionVisible = true;
                }
            }
        }
        catch
        {
            // Ignore unsupported drag sources.
        }
    }

    private async void RootGrid_Drop(object sender, DragEventArgs e)
    {
        await HandleDropAsync(e, targetIsOriginal: null);
    }

    private async Task HandleDropAsync(DragEventArgs e, bool? targetIsOriginal)
    {
        try
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                return;
            }

            IReadOnlyList<IStorageItem> items = await e.DataView.GetStorageItemsAsync();
            if (_isUnloaded) return;

            List<StorageFile> files = items.OfType<StorageFile>().Where(f => !string.IsNullOrWhiteSpace(f.Path)).ToList();
            if (files.Count == 0)
            {
                return;
            }

            if (files.Count >= 2 && targetIsOriginal is null)
            {
                _originalPath = files[0].Path;
                _newPath = files[1].Path;
                _originalMeta = null;
                _newMeta = null;
            }
            else if (targetIsOriginal == true)
            {
                _originalPath = files[0].Path;
                _originalMeta = null;
            }
            else if (targetIsOriginal == false)
            {
                _newPath = files[0].Path;
                _newMeta = null;
            }
            else
            {
                // Single file dropped on canvas: fill Original first, then New
                if (string.IsNullOrEmpty(_originalPath))
                {
                    _originalPath = files[0].Path;
                    _originalMeta = null;
                }
                else
                {
                    _newPath = files[0].Path;
                    _newMeta = null;
                }
            }

            await RefreshFilesAndCompareAsync();
        }
        catch (Exception ex)
        {
            if (!_isUnloaded)
            {
                ShowBanner("Unable to load dropped file", ex.Message, InfoBarSeverity.Error);
            }
        }
    }

    // --- Toolbar Events ---

    private async void ModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || _isUnloaded || ModeComboBox.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        try
        {
            _requestedMode = item.Tag?.ToString() switch
            {
                "Docx" => ComparisonMode.Docx,
                "Xlsx" => ComparisonMode.Xlsx,
                "Csv" => ComparisonMode.Csv,
                "Image" => ComparisonMode.Image,
                "Archive" => ComparisonMode.Archive,
                "Text" => ComparisonMode.Text,
                "Binary" => ComparisonMode.Binary,
                _ => ComparisonMode.Auto
            };

            if (!string.IsNullOrWhiteSpace(_originalPath) && !string.IsNullOrWhiteSpace(_newPath))
            {
                await RunComparisonAsync();
            }
        }
        catch (Exception ex)
        {
            if (!_isUnloaded) ShowBanner("Unable to switch mode", ex.Message, InfoBarSeverity.Error);
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchQuery = SearchBox.Text ?? string.Empty;
        if (_currentResult is null)
        {
            return;
        }

        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void SearchDebounceTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!_isUnloaded && _currentResult is not null)
        {
            BindDiffRows();
        }
    }

    private void ChangesOnlyToggle_Click(object sender, RoutedEventArgs e)
    {
        _showOnlyChanges = ChangesOnlyToggle.IsChecked == true;
        if (_currentResult is not null)
        {
            BindDiffRows();
        }
    }

    private async void IgnoreWhitespaceToggle_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _ignoreWhitespace = IgnoreWhitespaceToggle.IsChecked == true;
            if (_currentResult is not null)
            {
                await RunComparisonAsync();
            }
        }
        catch (Exception ex)
        {
            if (!_isUnloaded) ShowBanner("Comparison failed", ex.Message, InfoBarSeverity.Error);
        }
    }

    private async void IgnoreCaseToggle_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _ignoreCase = IgnoreCaseToggle.IsChecked == true;
            if (_currentResult is not null)
            {
                await RunComparisonAsync();
            }
        }
        catch (Exception ex)
        {
            if (!_isUnloaded) ShowBanner("Comparison failed", ex.Message, InfoBarSeverity.Error);
        }
    }

    private void WordWrapToggle_Click(object sender, RoutedEventArgs e)
    {
        _wordWrap = WordWrapToggle.IsChecked == true;
        if (_currentResult is not null)
        {
            BindDiffRows();
        }
    }

    private void PrevChangeButton_Click(object sender, RoutedEventArgs e) => NavigateToChange(-1);
    private void NextChangeButton_Click(object sender, RoutedEventArgs e) => NavigateToChange(+1);

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        ComparisonResult? resultSnapshot = _currentResult;
        if (resultSnapshot is null || _isUnloaded || _isPickerOpen || App.MainWindowHandle == 0)
        {
            return;
        }

        _isPickerOpen = true;
        try
        {
            string leftName = SanitizeFileNamePart(System.IO.Path.GetFileNameWithoutExtension(resultSnapshot.OriginalFile.FileName), 32);
            string rightName = SanitizeFileNamePart(System.IO.Path.GetFileNameWithoutExtension(resultSnapshot.NewFile.FileName), 32);

            FileSavePicker picker = new()
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"EZDiff_{leftName}_vs_{rightName}"
            };
            picker.FileTypeChoices.Add("Diff Report (*.txt)", [".txt"]);
            picker.FileTypeChoices.Add("Unified Diff (*.diff)", [".diff"]);

            InitializeWithWindow.Initialize(picker, App.MainWindowHandle);

            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null || _isUnloaded)
            {
                return;
            }

            string targetPath = file.Path;
            await Task.Run(() =>
            {
                string report = FileComparisonService.BuildExportReport(resultSnapshot);
                File.WriteAllText(targetPath, report);
            });

            if (!_isUnloaded)
            {
                ShowBanner("Report exported", $"Saved comparison report to {file.Name}.", InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            if (!_isUnloaded) ShowBanner("Export failed", ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _isPickerOpen = false;
        }
    }

    private static string SanitizeFileNamePart(string name, int maxLength)
    {
        char[] invalid = System.IO.Path.GetInvalidFileNameChars();
        System.Text.StringBuilder sb = new(Math.Min(name.Length, maxLength));
        for (int i = 0; i < name.Length && sb.Length < maxLength; i++)
        {
            char c = name[i];
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }

        return sb.Length > 0 ? sb.ToString() : "file";
    }

    // --- Image Diff Viewer ---

    private void BindImageDiffView(ImageDiffData imgData, bool originalOnLeft)
    {
        ClearImageSources();

        WriteableBitmap origBmp = CreateWriteableBitmap(imgData.CanvasWidth, imgData.CanvasHeight, imgData.OriginalBgraPixels);
        WriteableBitmap newBmp = CreateWriteableBitmap(imgData.CanvasWidth, imgData.CanvasHeight, imgData.NewBgraPixels);
        WriteableBitmap diffBmp = CreateWriteableBitmap(imgData.CanvasWidth, imgData.CanvasHeight, imgData.DiffBgraPixels);

        WriteableBitmap leftBmp = originalOnLeft ? origBmp : newBmp;
        WriteableBitmap rightBmp = originalOnLeft ? newBmp : origBmp;

        ImageLeftView.Source = leftBmp;
        ImageRightView.Source = rightBmp;

        DiffMapLeftImage.Source = leftBmp;
        DiffMapCenterImage.Source = diffBmp;
        DiffMapRightImage.Source = rightBmp;

        SwipeLeftImage.Source = leftBmp;
        SwipeRightImage.Source = rightBmp;

        OverlayLeftImage.Source = leftBmp;
        OverlayRightImage.Source = rightBmp;

        Brush origFg = ResolveThemeBrush("OriginalBadgeForegroundBrush");
        Brush newFg = ResolveThemeBrush("NewBadgeForegroundBrush");

        string origDim = $"{imgData.OriginalWidth}×{imgData.OriginalHeight}";
        string newDim = $"{imgData.NewWidth}×{imgData.NewHeight}";

        if (originalOnLeft)
        {
            ImageLeftRoleLabel.Text = "ORIGINAL (LEFT)";
            ImageLeftRoleLabel.Foreground = origFg;
            ImageLeftMetaLabel.Text = $"{_originalMeta?.FileName} · {origDim}";

            ImageRightRoleLabel.Text = "NEW (RIGHT)";
            ImageRightRoleLabel.Foreground = newFg;
            ImageRightMetaLabel.Text = $"{_newMeta?.FileName} · {newDim}";

            DiffMapLeftCaption.Text = $"ORIGINAL · {origDim}";
            DiffMapLeftCaption.Foreground = origFg;
            DiffMapRightCaption.Text = $"NEW · {newDim}";
            DiffMapRightCaption.Foreground = newFg;

            SwipeLeftBadge.Text = "ORIGINAL (LEFT)";
            SwipeRightBadge.Text = "NEW (RIGHT)";
            OverlayLeftLabel.Text = "Original (0%)";
            OverlayRightLabel.Text = "New (100%)";
        }
        else
        {
            ImageLeftRoleLabel.Text = "NEW (LEFT)";
            ImageLeftRoleLabel.Foreground = newFg;
            ImageLeftMetaLabel.Text = $"{_newMeta?.FileName} · {newDim}";

            ImageRightRoleLabel.Text = "ORIGINAL (RIGHT)";
            ImageRightRoleLabel.Foreground = origFg;
            ImageRightMetaLabel.Text = $"{_originalMeta?.FileName} · {origDim}";

            DiffMapLeftCaption.Text = $"NEW · {newDim}";
            DiffMapLeftCaption.Foreground = newFg;
            DiffMapRightCaption.Text = $"ORIGINAL · {origDim}";
            DiffMapRightCaption.Foreground = origFg;

            SwipeLeftBadge.Text = "NEW (LEFT)";
            SwipeRightBadge.Text = "ORIGINAL (RIGHT)";
            OverlayLeftLabel.Text = "New (0%)";
            OverlayRightLabel.Text = "Original (100%)";
        }

        ImageStatsCaption.Text = imgData.ChangedPixelCount == 0 && imgData.DimensionsMatch
            ? $"Identical pixels ({imgData.OriginalWidth}×{imgData.OriginalHeight})"
            : $"{imgData.ChangedPixelCount:N0} / {imgData.TotalPixelCount:N0} px differ ({imgData.ChangedPercentage:F2}%) · Tolerance {imgData.PixelTolerance}";

        ApplyActiveImageViewMode();
        UpdateSwipeClip();
    }

    private static WriteableBitmap CreateWriteableBitmap(int width, int height, byte[] bgraPixels)
    {
        int safeW = Math.Max(1, width);
        int safeH = Math.Max(1, height);
        WriteableBitmap bmp = new(safeW, safeH);
        int bytesToCopy = Math.Min(bgraPixels.Length, safeW * safeH * 4);
        if (bytesToCopy > 0)
        {
            using Stream stream = bmp.PixelBuffer.AsStream();
            stream.Write(bgraPixels, 0, bytesToCopy);
        }

        bmp.Invalidate();
        return bmp;
    }

    private void ClearImageSources()
    {
        ImageLeftView.Source = null;
        ImageRightView.Source = null;
        DiffMapLeftImage.Source = null;
        DiffMapCenterImage.Source = null;
        DiffMapRightImage.Source = null;
        SwipeLeftImage.Source = null;
        SwipeRightImage.Source = null;
        OverlayLeftImage.Source = null;
        OverlayRightImage.Source = null;
    }

    private void ImageViewMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton btn && btn.Tag is string mode)
        {
            _activeImageViewMode = mode;
            ApplyActiveImageViewMode();
        }
    }

    private void ApplyActiveImageViewMode()
    {
        ImgModeSideBySide.IsChecked = _activeImageViewMode == "SideBySide";
        ImgModeDiffMap.IsChecked = _activeImageViewMode == "DiffMap";
        ImgModeSwipe.IsChecked = _activeImageViewMode == "Swipe";
        ImgModeOverlay.IsChecked = _activeImageViewMode == "Overlay";

        ImageSideBySidePanel.Visibility = _activeImageViewMode == "SideBySide" ? Visibility.Visible : Visibility.Collapsed;
        ImageDiffMapPanel.Visibility = _activeImageViewMode == "DiffMap" ? Visibility.Visible : Visibility.Collapsed;
        ImageSwipePanel.Visibility = _activeImageViewMode == "Swipe" ? Visibility.Visible : Visibility.Collapsed;
        ImageOverlayPanel.Visibility = _activeImageViewMode == "Overlay" ? Visibility.Visible : Visibility.Collapsed;

        if (_activeImageViewMode == "Swipe")
        {
            UpdateSwipeClip();
        }
    }

    private async void ImageToleranceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || _isUnloaded || ImageToleranceComboBox.SelectedItem is not ComboBoxItem item) return;
        if (!int.TryParse(item.Tag?.ToString(), out int tolerance)) return;

        _imageTolerance = tolerance;
        ComparisonResult? snapshot = _currentResult;
        if (snapshot is not { EffectiveMode: ComparisonMode.Image, ImageDiff: { } existing })
        {
            return;
        }

        try
        {
            ImageDiffData updated = await Task.Run(() => ImageDiffService.RecomputeWithTolerance(existing, tolerance));

            // Guard against page unload or user switching files/tolerance while recomputing
            if (_isUnloaded || !ReferenceEquals(_currentResult, snapshot) || _imageTolerance != tolerance)
            {
                return;
            }

            _currentResult = new ComparisonResult
            {
                OriginalFile = snapshot.OriginalFile,
                NewFile = snapshot.NewFile,
                RequestedMode = snapshot.RequestedMode,
                EffectiveMode = ComparisonMode.Image,
                AreBytesIdentical = snapshot.AreBytesIdentical,
                AreContentsIdentical = updated.ChangedPixelCount == 0 && updated.DimensionsMatch,
                ImageDiff = updated,
                Stats = new DiffStatistics
                {
                    ModifiedCount = updated.ChangedPixelCount > 0 ? 1 : 0,
                    DifferingBytes = updated.ChangedPixelCount,
                    TotalBytesCompared = updated.TotalPixelCount
                },
                ElapsedMilliseconds = snapshot.ElapsedMilliseconds,
                InfoBannerMessage = snapshot.InfoBannerMessage
            };

            UpdateSummaryAndOptionsUi(_currentResult);
            BindImageDiffView(updated, SettingsService.Instance.Current.OriginalOnLeft);
        }
        catch (Exception ex)
        {
            if (!_isUnloaded)
            {
                ShowBanner("Image comparison failed", ex.Message, InfoBarSeverity.Error);
            }
        }
    }

    private void SwipeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateSwipeClip();
    }

    private void SwipeStageGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateSwipeClip();
    }

    private void UpdateSwipeClip()
    {
        if (_isUnloaded || SwipeStageGrid is null || SwipeClipGeometry is null || SwipeDividerLine is null || SwipeSlider is null) return;
        double w = SwipeStageGrid.ActualWidth;
        double h = SwipeStageGrid.ActualHeight;
        if (w <= 0 || h <= 0) return;

        double splitX = w * (SwipeSlider.Value / 100.0);
        SwipeClipGeometry.Rect = new Rect(0, 0, splitX, h);
        SwipeDividerLine.Margin = new Thickness(Math.Max(0, splitX - 1), 0, 0, 0);
    }

    private void OverlayOpacitySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_isUnloaded && OverlayRightImage is not null && OverlayOpacitySlider is not null)
        {
            OverlayRightImage.Opacity = OverlayOpacitySlider.Value / 100.0;
        }
    }

    // --- Empty State Quick Browse ---

    private async void EmptyBrowseOriginal_Click(object sender, RoutedEventArgs e) =>
        await PickFileForRoleAsync(isOriginalRole: true);

    private async void EmptyBrowseNew_Click(object sender, RoutedEventArgs e) =>
        await PickFileForRoleAsync(isOriginalRole: false);

    // --- Keyboard Accelerators ---

    private void NextChangeAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        NavigateToChange(+1);
        args.Handled = true;
    }

    private void PrevChangeAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        NavigateToChange(-1);
        args.Handled = true;
    }

    private void SwapFilesAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        SwapFilesButton_Click(sender, new RoutedEventArgs());
        args.Handled = true;
    }

    private async void BrowseOriginalAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await PickFileForRoleAsync(isOriginalRole: true);
    }

    private async void BrowseNewAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await PickFileForRoleAsync(isOriginalRole: false);
    }

    // --- Helpers ---

    private void ShowBanner(string title, string message, InfoBarSeverity severity)
    {
        StatusInfoBar.Title = title;
        StatusInfoBar.Message = message;
        StatusInfoBar.Severity = severity;
        StatusInfoBar.IsOpen = true;
    }

    private Brush ResolveThemeBrush(string resourceKey)
    {
        string themeKey = ActualTheme == ElementTheme.Light ? "Light" : "Default";
        if (Application.Current?.Resources?.ThemeDictionaries.TryGetValue(themeKey, out object? dictObj) == true
            && dictObj is ResourceDictionary themeDict
            && themeDict.TryGetValue(resourceKey, out object? brushObj)
            && brushObj is Brush themedBrush)
        {
            return themedBrush;
        }

        if (Application.Current?.Resources?.TryGetValue(resourceKey, out object? fallbackObj) == true
            && fallbackObj is Brush fallbackBrush)
        {
            return fallbackBrush;
        }

        return new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }
}
