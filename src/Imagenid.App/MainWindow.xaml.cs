using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Text.RegularExpressions;
using Imagenid.App.Controls;
using Imagenid.App.Dialogs;
using Imagenid.App.Services;
using Imagenid.Core.Assets;
using Imagenid.Core.Export;
using Imagenid.Core.Geometry;
using Imagenid.Core.History;
using Imagenid.Core.Layout;
using Imagenid.Core.Model;
using Imagenid.Core.Selection;
using Imagenid.Core.Serialization;
using Imagenid.Core.Storage;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace Imagenid.App;

public sealed partial class MainWindow : Window
{
    private readonly List<DocumentTab> _tabs = [];
    private DocumentTab _activeTab = null!;
    private ImagenidMcpServer _mcpServer = null!;

    private ProjectDocument _doc { get => _activeTab.Document; set => _activeTab.Document = value; }
    private UndoRedoManager _history => _activeTab.History;
    private string? _currentFilePath { get => _activeTab.FilePath; set => _activeTab.FilePath = value; }
    private bool _isDirty { get => _activeTab.IsDirty; set => _activeTab.IsDirty = value; }

    private bool _syncingLayers;
    private bool _syncingTabs;
    private string? _clipboardObjectJson;
    private string? _copiedStyleJson;
    private bool _alignToSelection;
    private string? _soloLayerId;
    private List<string>? _preSoloHiddenIds;
    private string? _renamingLayerId;
    private string? _renamingTabId;
    private readonly Dictionary<string, (string Key, Microsoft.UI.Xaml.Media.Imaging.BitmapImage Img)> _layerThumbCache = [];
    private MagicWandResult? _activeWandSelection;
    private ImageObject? _activeWandTarget;
    private Action<ColorRgba>? _targetedEyedropperCallback;
    private long _lastCopyTick;
    private long _lastPasteTick;
    private readonly DispatcherTimer _autoSaveTimer;
    private readonly DispatcherTimer _pendingHistoryTimer;
    private DocumentTab? _pendingHistoryTab;
    private string? _pendingHistoryDescription;
    private string? _pendingHistoryCoalesceKey;
    private string _lastStatusZoom = "";
    private string _lastStatusCanvasSize = "";
    private string _lastTitleText = "";

    public MainWindow(string? startupFilePath = null)
    {
        InitializeComponent();

        // Integrated native Windows 11 title bar & icon
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        var hWnd = WindowNative.GetWindowHandle(this);
        var winId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hWnd);
        var appWin = AppWindow.GetFromWindowId(winId);
        appWin.Resize(new SizeInt32(1480, 900));
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Imagenid.ico");
        if (File.Exists(iconPath)) appWin.SetIcon(iconPath);

        // Keep top-center Search Bar & top-right Theme/MCP/Settings clickable inside the integrated title bar
        TopTitleRow.SizeChanged += (_, _) => UpdateTitleBarRegions();
        TopSearchHost.SizeChanged += (_, _) => UpdateTitleBarRegions();
        TopRightControls.SizeChanged += (_, _) => UpdateTitleBarRegions();

        EditionBadge.Text = AppPaths.IsPortable ? "PORTABLE" : "";

        // Create initial blank/starter tab
        var initialDoc = ProjectDocument.CreateBlank(1080, 1080, "Untitled 1");
        _activeTab = new DocumentTab(initialDoc);
        _tabs.Add(_activeTab);
        _activeTab.History.HistoryChanged += (_, _) => UpdateHistoryButtons();

        CanvasControl.Document = _doc;
        CanvasControl.IsDarkWorkspace = RootGrid.ActualTheme != ElementTheme.Light;

        CanvasControl.SelectionChanged += (_, _) =>
        {
            SyncLayerSelectionFromCanvas();
            RebuildInspector();
            UpdateStatusBar();
        };
        CanvasControl.DocumentMutated += (_, reason) =>
        {
            CommitChange(reason);
            // Layer list only needs full rebuild if count/order changed (e.g. new drawing stroke)
            if (LayersList.Items.Count != _doc.Objects.Count)
                RebuildLayersList();
        };
        CanvasControl.TextDoubleClicked += async (_, txt) => await QuickEditTextAsync(txt);
        CanvasControl.ViewportChanged += (_, _) =>
        {
            var vp = CanvasControl.GetViewportState();
            _activeTab.Zoom = vp.Zoom;
            _activeTab.PanX = vp.PanX;
            _activeTab.PanY = vp.PanY;
            _activeTab.HasViewportInitialized = true;
            UpdateStatusBar();
        };
        CanvasControl.PointerDocMoved += (_, p) => StatusCoords.Text = $"X: {(int)p.X}  Y: {(int)p.Y}";
        CanvasControl.ContextMenuRequested += (_, args) => ShowCanvasContextMenu(args.Object, args.ViewPoint);
        CanvasControl.ColorSampled += OnCanvasColorSampled;
        CanvasControl.EyedropperHovered += (_, c) => StatusMessage.Text = $"Sample: {c.ToHex(false)}  RGB({c.R}, {c.G}, {c.B})";
        CanvasControl.CropCommitted += OnCanvasCropCommitted;
        CanvasControl.MagicWandSeedClicked += OnMagicWandSeedClicked;
        CanvasControl.PenPathCompleted += OnPenPathCompleted;

        RootGrid.KeyDown += RootGrid_KeyDown;
        RootGrid.KeyUp += (_, e) => { if (e.Key == VirtualKey.Space) CanvasControl.SetSpacePan(false); };

        // Apply saved theme & render quality explicitly
        var savedTheme = App.Database.GetPreference("theme", "Dark");
        RootGrid.RequestedTheme = savedTheme == "Light" ? ElementTheme.Light : ElementTheme.Dark;
        CanvasControl.IsDarkWorkspace = RootGrid.RequestedTheme != ElementTheme.Light;
        ApplyRenderQuality(App.Database.GetPreference("render_quality", "Auto") ?? "Auto");

        // Debounced undo/history timer (prevents synchronous JSON serialization on every slider tick)
        _pendingHistoryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
        _pendingHistoryTimer.Tick += (_, _) => FlushPendingHistory();

        // Auto-save timer
        int autoSaveSec = int.TryParse(App.Database.GetPreference("autosave_sec", "90"), out var sec) ? Math.Clamp(sec, 15, 600) : 90;
        _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(autoSaveSec) };
        _autoSaveTimer.Tick += (_, _) => TryAutoSave();
        _autoSaveTimer.Start();

        // Built-in full-permission MCP server
        InitializeMcpServer();

        if (!string.IsNullOrEmpty(startupFilePath) && File.Exists(startupFilePath))
            LoadFileByPath(startupFilePath, openInNewTab: false, replaceEmptyInitial: true);

        // Silent update check & auto-save recovery prompt
        _ = CheckForUpdatesSilentlyAsync();
        RootGrid.Loaded += async (_, _) => await CheckAutoSaveRecoveryAsync();

        RefreshAll();
        Closed += (_, _) =>
        {
            FlushPendingHistory();
            _pendingHistoryTimer.Stop();
            _autoSaveTimer.Stop();
            _mcpServer.Dispose();
            CanvasControl.DisposeResources();
        };
    }

    // === Multi-Tab Management ===

    private DocumentTab AddNewTab(ProjectDocument doc, string? filePath)
    {
        SaveActiveTabViewport();
        var tab = new DocumentTab(doc, filePath);
        tab.History.HistoryChanged += (_, _) => { if (tab == _activeTab) UpdateHistoryButtons(); };
        _tabs.Add(tab);
        SwitchToTab(tab);
        return tab;
    }

    private void SaveActiveTabViewport()
    {
        if (_activeTab == null) return;
        _activeTab.SelectedIds.Clear();
        foreach (var id in CanvasControl.SelectedIds) _activeTab.SelectedIds.Add(id);
        _activeTab.ActivePerspectiveObjectId = CanvasControl.ActivePerspectiveObjectId;
        var vp = CanvasControl.GetViewportState();
        _activeTab.Zoom = vp.Zoom;
        _activeTab.PanX = vp.PanX;
        _activeTab.PanY = vp.PanY;
    }

    private void SwitchToTab(DocumentTab target)
    {
        if (target == _activeTab && _tabs.Contains(target))
        {
            RebuildTabsStrip();
            return;
        }
        FlushPendingHistory();
        SaveActiveTabViewport();
        _activeTab = target;
        CanvasControl.Document = _doc;
        CanvasControl.SelectedIds.Clear();
        foreach (var id in target.SelectedIds) CanvasControl.SelectedIds.Add(id);
        CanvasControl.ActivePerspectiveObjectId = target.ActivePerspectiveObjectId;
        CanvasControl.ResetActiveDrawingObject();
        RefreshAll(rebuildTabs: true);
        if (target.HasViewportInitialized)
            CanvasControl.RestoreViewportState(target.Zoom, target.PanX, target.PanY);
        else
            CanvasControl.FitCanvas();
    }

    private void CloseTab(DocumentTab tab)
    {
        FlushPendingHistory();
        if (_tabs.Count <= 1)
        {
            // Keep at least one tab open (reset to blank)
            _activeTab.Document = ProjectDocument.CreateBlank(1080, 1080, "Untitled 1");
            _activeTab.FilePath = null;
            _activeTab.IsDirty = false;
            _activeTab.History.Reset(_activeTab.Document);
            CanvasControl.SelectedIds.Clear();
            RefreshAll(rebuildTabs: true);
            CanvasControl.FitCanvas();
            return;
        }

        int idx = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        if (tab == _activeTab)
        {
            var next = _tabs[Math.Clamp(idx, 0, _tabs.Count - 1)];
            _activeTab = next;
            CanvasControl.Document = _doc;
            CanvasControl.SelectedIds.Clear();
            foreach (var id in next.SelectedIds) CanvasControl.SelectedIds.Add(id);
            RefreshAll(rebuildTabs: true);
            if (next.HasViewportInitialized)
                CanvasControl.RestoreViewportState(next.Zoom, next.PanX, next.PanY);
            else
                CanvasControl.FitCanvas();
        }
        else
        {
            RebuildTabsStrip();
        }
    }

    private void RebuildTabsStrip()
    {
        _syncingTabs = true;
        DocTabView.TabItems.Clear();
        TabViewItem? activeItem = null;

        foreach (var tab in _tabs)
        {
            bool active = tab.Id == _activeTab.Id;
            var item = new TabViewItem
            {
                Tag = tab.Id,
                IsClosable = true
            };

            if (_renamingTabId == tab.Id)
            {
                var box = new TextBox
                {
                    Text = tab.Document.Metadata.Title,
                    MinWidth = 86,
                    MaxWidth = 160,
                    Height = 24,
                    MinHeight = 24,
                    Padding = new Thickness(6, 1, 6, 1),
                    VerticalAlignment = VerticalAlignment.Center
                };
                void CommitRename()
                {
                    var nt = box.Text.Trim();
                    if (!string.IsNullOrEmpty(nt)) tab.Document.Metadata.Title = nt;
                    _renamingTabId = null;
                    RebuildTabsStrip();
                    UpdateTitle();
                }
                box.KeyDown += (_, e) =>
                {
                    if (e.Key == VirtualKey.Enter) CommitRename();
                    else if (e.Key == VirtualKey.Escape) { _renamingTabId = null; RebuildTabsStrip(); }
                };
                box.LostFocus += (_, _) => { if (_renamingTabId == tab.Id) CommitRename(); };
                box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
                item.Header = box;
            }
            else
            {
                var headerTb = new TextBlock
                {
                    Text = tab.DisplayTitle,
                    Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                headerTb.Tapped += (_, e) =>
                {
                    if (tab.Id == _activeTab.Id)
                    {
                        _renamingTabId = tab.Id;
                        e.Handled = true;
                        RebuildTabsStrip();
                    }
                };
                ToolTipService.SetToolTip(item, active ? "Click name to rename tab" : tab.Document.Metadata.Title);
                item.Header = headerTb;
            }

            // Tab right-click context menu
            var tabMenu = new MenuFlyout();
            var dupItem = new MenuFlyoutItem { Text = "Duplicate Tab" };
            dupItem.Click += (_, _) =>
            {
                var copy = tab.Document.CloneStructureOnly();
                copy.Assets = new Dictionary<string, (string Extension, byte[] Data)>(tab.Document.Assets, StringComparer.OrdinalIgnoreCase);
                copy.Metadata.Title = $"{tab.Document.Metadata.Title} Copy";
                AddNewTab(copy, null);
            };
            var renItem = new MenuFlyoutItem { Text = "Rename Tab" };
            renItem.Click += (_, _) => { _renamingTabId = tab.Id; RebuildTabsStrip(); };
            var closeOthersItem = new MenuFlyoutItem { Text = "Close Other Tabs" };
            closeOthersItem.Click += (_, _) =>
            {
                foreach (var other in _tabs.Where(t => t.Id != tab.Id).ToList())
                    CloseTab(other);
            };
            tabMenu.Items.Add(dupItem);
            tabMenu.Items.Add(renItem);
            tabMenu.Items.Add(closeOthersItem);
            if (!string.IsNullOrEmpty(tab.FilePath) && File.Exists(tab.FilePath))
            {
                var locItem = new MenuFlyoutItem { Text = "Open File Location" };
                locItem.Click += (_, _) =>
                {
                    try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{tab.FilePath}\""); } catch { }
                };
                tabMenu.Items.Add(locItem);
            }
            item.ContextFlyout = tabMenu;

            DocTabView.TabItems.Add(item);
            if (active) activeItem = item;
        }

        if (activeItem != null)
            DocTabView.SelectedItem = activeItem;

        _syncingTabs = false;
    }

    private void DocTabView_AddTabButtonClick(TabView sender, object args) => NewTab_Click(sender, new RoutedEventArgs());

    private void DocTabView_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Tab.Tag is string id)
        {
            var tab = _tabs.FirstOrDefault(t => t.Id == id);
            if (tab != null) CloseTab(tab);
        }
    }

    private void DocTabView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingTabs) return;
        if (DocTabView.SelectedItem is TabViewItem tvi && tvi.Tag is string id)
        {
            var tab = _tabs.FirstOrDefault(t => t.Id == id);
            if (tab != null && tab != _activeTab)
                SwitchToTab(tab);
        }
    }

    private void DocTabView_TabItemsChanged(TabView sender, Windows.Foundation.Collections.IVectorChangedEventArgs args)
    {
        if (_syncingTabs) return;
        // Sync drag-reorder order back to _tabs
        if (sender.TabItems.Count == _tabs.Count)
        {
            var reordered = new List<DocumentTab>();
            foreach (var obj in sender.TabItems)
            {
                if (obj is TabViewItem tvi && tvi.Tag is string id)
                {
                    var match = _tabs.FirstOrDefault(t => t.Id == id);
                    if (match != null) reordered.Add(match);
                }
            }
            if (reordered.Count == _tabs.Count)
            {
                _tabs.Clear();
                _tabs.AddRange(reordered);
            }
        }
    }

    private void NewTab_Click(object sender, RoutedEventArgs e)
    {
        AddNewTab(ProjectDocument.CreateBlank(1080, 1080, $"Untitled {_tabs.Count + 1}"), null);
        StatusMessage.Text = "Opened new blank tab";
    }

    private void CloseActiveTab_Click(object sender, RoutedEventArgs e) => CloseTab(_activeTab);

    // === Refresh & State ===

    private void RefreshAll(bool invalidateAssets = false, bool rebuildTabs = false)
    {
        CanvasControl.Document = _doc;
        if (invalidateAssets)
            CanvasControl.Renderer.InvalidateAssetCaches();
        CanvasControl.InvalidateSceneSnapshot();
        MenuGrid.IsChecked = _doc.ShowGrid;
        BtnGrid.IsChecked = _doc.ShowGrid;
        MenuGuides.IsChecked = _doc.ShowGuides;
        MenuSnapGrid.IsChecked = _doc.SnapToGrid;
        if (rebuildTabs || DocTabView.TabItems.Count != _tabs.Count)
            RebuildTabsStrip();
        else
            UpdateActiveTabHeader();
        UpdateTitle();
        RebuildLayersList();
        RebuildInspector(force: true);
        UpdateStatusBar();
        UpdateHistoryButtons();
        UpdateTitleBarRegions();
        CanvasControl.InvalidateCanvas();
    }

    private void ApplyRenderQuality(string mode)
    {
        switch (mode)
        {
            case "Balanced":
                CanvasControl.RenderQuality = RenderQualityMode.Balanced;
                CanvasControl.Renderer.SetPreviewMaxDimension(1024);
                break;
            case "HighQuality":
                CanvasControl.RenderQuality = RenderQualityMode.HighQuality;
                CanvasControl.Renderer.SetPreviewMaxDimension(2400);
                break;
            default:
                CanvasControl.RenderQuality = RenderQualityMode.Auto;
                CanvasControl.Renderer.SetPreviewMaxDimension(1600);
                break;
        }
        CanvasControl.InvalidateSceneSnapshot();
        CanvasControl.InvalidateCanvas();
    }

    private void UpdateActiveTabHeader()
    {
        if (_activeTab == null) return;
        foreach (var item in DocTabView.TabItems)
        {
            if (item is TabViewItem tvi && tvi.Tag is string id && id == _activeTab.Id)
            {
                if (tvi.Header is TextBlock tb)
                {
                    var desired = _activeTab.DisplayTitle;
                    if (tb.Text != desired) tb.Text = desired;
                }
                break;
            }
        }
    }

    private void CommitPreview(string description, string? coalesceKey = null)
    {
        _doc.Metadata.ModifiedUtc = DateTime.UtcNow;
        bool flippedDirty = !_isDirty;
        _isDirty = true;
        if (flippedDirty)
        {
            UpdateActiveTabHeader();
            UpdateTitle();
        }

        if (_pendingHistoryTab != null && _pendingHistoryTab != _activeTab)
            FlushPendingHistory();

        _pendingHistoryTab = _activeTab;
        _pendingHistoryDescription = description;
        _pendingHistoryCoalesceKey = coalesceKey;
        _pendingHistoryTimer.Stop();
        _pendingHistoryTimer.Start();
    }

    private void FlushPendingHistory()
    {
        _pendingHistoryTimer.Stop();
        if (_pendingHistoryTab == null || _pendingHistoryDescription == null) return;
        var tab = _pendingHistoryTab;
        var desc = _pendingHistoryDescription;
        var key = _pendingHistoryCoalesceKey;
        _pendingHistoryTab = null;
        _pendingHistoryDescription = null;
        _pendingHistoryCoalesceKey = null;
        tab.History.Record(tab.Document, desc, key);
    }

    private void CommitChange(string description, string? coalesceKey = null)
    {
        if (_pendingHistoryTab != null && (_pendingHistoryTab != _activeTab || _pendingHistoryCoalesceKey != coalesceKey))
            FlushPendingHistory();
        else
        {
            _pendingHistoryTimer.Stop();
            _pendingHistoryTab = null;
            _pendingHistoryDescription = null;
            _pendingHistoryCoalesceKey = null;
        }

        _doc.Metadata.ModifiedUtc = DateTime.UtcNow;
        bool flippedDirty = !_isDirty;
        _isDirty = true;
        _history.Record(_doc, description, coalesceKey);
        if (flippedDirty)
        {
            UpdateActiveTabHeader();
            UpdateTitle();
        }
        UpdateStatusBar();
    }

    private void UpdateTitle()
    {
        var name = string.IsNullOrWhiteSpace(_doc.Metadata.Title) ? "Untitled" : _doc.Metadata.Title;
        var dot = _isDirty ? " •" : "";
        var next = $"Imagenid — {name}{dot}";
        if (next == _lastTitleText) return;
        _lastTitleText = next;
        TitleText.Text = next;
        Title = next;
    }

    private void UpdateHistoryButtons()
    {
        BtnUndo.IsEnabled = _history.CanUndo;
        BtnRedo.IsEnabled = _history.CanRedo;
        MenuUndo.IsEnabled = _history.CanUndo;
        MenuRedo.IsEnabled = _history.CanRedo;
        MenuUndo.Text = _history.CanUndo ? $"Undo {_history.NextUndoDescription}" : "Undo";
        MenuRedo.Text = _history.CanRedo ? $"Redo {_history.NextRedoDescription}" : "Redo";
    }

    private void UpdateStatusBar()
    {
        var size = $"{_doc.Width} × {_doc.Height} px";
        if (size != _lastStatusCanvasSize)
        {
            _lastStatusCanvasSize = size;
            StatusCanvasSize.Text = size;
        }
        StatusTool.Text = $"Tool: {CanvasControl.ActiveTool}";
        var zoom = $"{(int)MathF.Round(CanvasControl.Zoom * 100)}%";
        if (zoom != _lastStatusZoom)
        {
            _lastStatusZoom = zoom;
            StatusZoom.Text = zoom;
        }
    }

    private void TryAutoSave()
    {
        if (!_isDirty) return;
        try
        {
            var recPath = Path.Combine(AppPaths.AutoSaveDir, $"{_doc.Id}.imagenid");
            ImagenidProjectSerializer.Save(_doc, recPath, includeThumbnail: false);
            App.Database.UpsertAutoSave(new AutoSaveEntry(_doc.Id, _doc.Metadata.Title, _currentFilePath, recPath, DateTime.UtcNow));
            StatusMessage.Text = $"Auto-saved {DateTime.Now:HH:mm}";
        }
        catch { }
    }

    // === Top Image Search Bar ===

    private async void TopSearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await OpenImageSearchModalAsync(TopSearchBox.Text);
        }
    }

    private async void TopSearch_Click(object sender, RoutedEventArgs e) =>
        await OpenImageSearchModalAsync(TopSearchBox.Text);

    private async Task OpenImageSearchModalAsync(string query)
    {
        var req = await ImageSearchDialog.ShowAsync(RootGrid.XamlRoot, query, _tabs, _activeTab.Id);
        if (req == null) return;

        if (req.OpenInNewTab)
        {
            using var bmp = SKBitmap.Decode(req.ImageBytes);
            int w = bmp != null ? Math.Clamp(bmp.Width, 256, 4096) : 1080;
            int h = bmp != null ? Math.Clamp(bmp.Height, 256, 4096) : 1080;
            AddNewTab(ProjectDocument.CreateBlank(w, h, Path.GetFileNameWithoutExtension(req.Title)), null);
        }
        else if (!string.IsNullOrEmpty(req.TargetTabId))
        {
            var target = _tabs.FirstOrDefault(t => t.Id == req.TargetTabId);
            if (target != null) SwitchToTab(target);
        }

        AddImageFromBytes(req.ImageBytes, string.IsNullOrWhiteSpace(req.Title) ? "search_image.png" : req.Title);
        StatusMessage.Text = $"Imported \"{req.Title}\"";
    }

    // === Settings Dialog ===

    private async Task CheckForUpdatesSilentlyAsync()
    {
        try
        {
            await Task.Delay(3500);
            var info = await UpdateService.CheckForUpdateAsync();
            if (info == null) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                StatusMessage.Text = $"Update available: v{info.LatestVersion} (Settings → General → Check for Updates)";
            });
        }
        catch { }
    }

    private async void OpenSettings_Click(object sender, RoutedEventArgs e) => await OpenSettingsTabAsync(0);
    private async void OpenMcpSettings_Click(object sender, RoutedEventArgs e) => await OpenSettingsTabAsync(1);
    private async void OpenSearchSettings_Click(object sender, RoutedEventArgs e) => await OpenSettingsTabAsync(2);

    private async Task OpenSettingsTabAsync(int tabIdx)
    {
        await SettingsDialog.ShowAsync(
            RootGrid.XamlRoot,
            _mcpServer,
            theme =>
            {
                bool toLight = theme == "Light";
                RootGrid.RequestedTheme = toLight ? ElementTheme.Light : ElementTheme.Dark;
                CanvasControl.IsDarkWorkspace = !toLight;
                CanvasControl.InvalidateCanvas();
            },
            mode => ApplyRenderQuality(mode),
            tabIdx);
        UpdateMcpStatusBadge();
    }

    // === File Menu Actions ===

    private async void NewProject_Click(object sender, RoutedEventArgs e)
    {
        var res = await EditorDialogs.ShowCanvasSizeDialogAsync(RootGrid.XamlRoot, 1080, 1080, $"Untitled {_tabs.Count + 1}", true);
        if (res == null) return;
        var doc = ProjectDocument.CreateBlank(res.Value.Width, res.Value.Height, string.IsNullOrWhiteSpace(res.Value.Title) ? $"Untitled {_tabs.Count + 1}" : res.Value.Title);
        if (res.Value.Transparent) doc.Background.IsTransparent = true;
        AddNewTab(doc, null);
        StatusMessage.Text = "Created new project tab";
    }

    private void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = NativeFileDialogs.OpenFile(
                WindowNative.GetWindowHandle(this),
                "Open Imagenid Project",
                "Imagenid Projects (*.imagenid)|*.imagenid|All Files|*.*");
            if (!string.IsNullOrEmpty(path)) LoadFileByPath(path, openInNewTab: true);
        }
        catch (Exception ex)
        {
            StatusMessage.Text = $"Open failed: {ex.Message}";
        }
    }

    private void LoadFileByPath(string path, bool openInNewTab = false, bool replaceEmptyInitial = false)
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".imagenid")
            {
                var loaded = ImagenidProjectSerializer.Load(path);
                if (openInNewTab && !(replaceEmptyInitial && _doc.Objects.Count == 0 && !_isDirty))
                {
                    AddNewTab(loaded, path);
                }
                else
                {
                    _doc = loaded;
                    _currentFilePath = path;
                    _isDirty = false;
                    CanvasControl.SelectedIds.Clear();
                    CanvasControl.ResetActiveDrawingObject();
                    _history.Reset(_doc);
                    RefreshAll();
                    CanvasControl.FitCanvas();
                }
                var thumb = ImagenidProjectSerializer.ReadThumbnail(path);
                App.Database.UpsertRecentProject(new RecentProjectItem(path, _doc.Metadata.Title, _doc.Width, _doc.Height, thumb, DateTime.UtcNow));
                StatusMessage.Text = $"Opened {Path.GetFileName(path)}";
            }
            else
            {
                // Try decoding any image (even temp files with non-standard extensions!)
                if (ext == ".svg")
                {
                    ImportImageFile(path);
                    return;
                }
                var bytes = File.ReadAllBytes(path);
                if (SKBitmap.DecodeBounds(bytes).Width > 0)
                {
                    if (replaceEmptyInitial && _doc.Objects.Count == 0 && !_isDirty)
                    {
                        var b = SKBitmap.DecodeBounds(bytes);
                        _doc.Width = Math.Clamp(b.Width, 64, 4096);
                        _doc.Height = Math.Clamp(b.Height, 64, 4096);
                        _doc.Metadata.Title = Path.GetFileNameWithoutExtension(path);
                    }
                    AddImageFromBytes(bytes, Path.GetFileName(path));
                }
                else
                {
                    StatusMessage.Text = $"Unsupported file: {Path.GetFileName(path)}";
                }
            }
        }
        catch (Exception ex)
        {
            StatusMessage.Text = $"Open failed: {ex.Message}";
        }
    }

    private async void RecentProjects_Click(object sender, RoutedEventArgs e)
    {
        var picked = await EditorDialogs.ShowRecentProjectsDialogAsync(RootGrid.XamlRoot, App.Database);
        if (picked != null && File.Exists(picked)) LoadFileByPath(picked, openInNewTab: true);
    }

    private async void SaveProject_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentFilePath))
            await SaveProjectAsAsync();
        else
            SaveToPath(_currentFilePath);
    }

    private async void SaveProjectAs_Click(object sender, RoutedEventArgs e) => await SaveProjectAsAsync();

    private Task SaveProjectAsAsync()
    {
        try
        {
            var suggested = string.IsNullOrWhiteSpace(_doc.Metadata.Title) ? "project" : _doc.Metadata.Title;
            var path = NativeFileDialogs.SaveFile(
                WindowNative.GetWindowHandle(this),
                "Save Imagenid Project",
                "Imagenid Project (*.imagenid)|*.imagenid|All Files|*.*",
                suggested,
                "imagenid");
            if (!string.IsNullOrEmpty(path))
            {
                _doc.Metadata.Title = Path.GetFileNameWithoutExtension(path);
                SaveToPath(path);
            }
        }
        catch (Exception ex)
        {
            StatusMessage.Text = $"Save failed: {ex.Message}";
        }
        return Task.CompletedTask;
    }

    private void SaveToPath(string path)
    {
        FlushPendingHistory();
        try
        {
            ImagenidProjectSerializer.Save(_doc, path, includeThumbnail: true);
            _currentFilePath = path;
            _isDirty = false;
            var thumb = ImagenidProjectSerializer.ReadThumbnail(path);
            App.Database.UpsertRecentProject(new RecentProjectItem(path, _doc.Metadata.Title, _doc.Width, _doc.Height, thumb, DateTime.UtcNow));
            App.Database.DeleteAutoSave(_doc.Id);
            UpdateActiveTabHeader();
            UpdateTitle();
            StatusMessage.Text = $"Saved {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            StatusMessage.Text = $"Save failed: {ex.Message}";
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        FlushPendingHistory();
        try
        {
            await EditorDialogs.ShowExportDialogAsync(RootGrid.XamlRoot, this, _doc);
            StatusMessage.Text = "Export complete";
        }
        catch (Exception ex)
        {
            StatusMessage.Text = $"Export failed: {ex.Message}";
        }
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    // === Edit / History / Clipboard ===

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        FlushPendingHistory();
        var restored = _history.Undo(_doc);
        if (restored == null) return;
        _doc = restored;
        CanvasControl.Document = _doc;
        _isDirty = true;
        RefreshAll();
        StatusMessage.Text = "Undid last change";
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        FlushPendingHistory();
        var restored = _history.Redo(_doc);
        if (restored == null) return;
        _doc = restored;
        CanvasControl.Document = _doc;
        _isDirty = true;
        RefreshAll();
        StatusMessage.Text = "Redid change";
    }

    private sealed class ClipboardAssetDto
    {
        public string Ext { get; set; } = ".png";
        public string Base64 { get; set; } = "";
    }

    private sealed class ClipboardPayload
    {
        public List<string> ObjectsJson { get; set; } = [];
        public Dictionary<string, ClipboardAssetDto> Assets { get; set; } = [];
    }

    private const string ImagenidClipboardFormat = "ImagenidObjectsV1";

    private void CollectReferencedAssets(SceneObject obj, Dictionary<string, ClipboardAssetDto> assets)
    {
        void AddIfPresent(string? id)
        {
            if (string.IsNullOrEmpty(id) || assets.ContainsKey(id)) return;
            if (_doc.Assets.TryGetValue(id, out var data))
                assets[id] = new ClipboardAssetDto { Ext = data.Extension, Base64 = Convert.ToBase64String(data.Data) };
        }

        switch (obj)
        {
            case ImageObject img:
                AddIfPresent(img.AssetId);
                AddIfPresent(img.EraseMaskAssetId);
                AddIfPresent(img.Stroke.Fill.Texture.AssetId);
                AddIfPresent(img.Adjustments.ColorOverlay.Texture.AssetId);
                break;
            case TextObject txt:
                AddIfPresent(txt.CustomFontAssetId);
                AddIfPresent(txt.Fill.Texture.AssetId);
                AddIfPresent(txt.Stroke.Fill.Texture.AssetId);
                AddIfPresent(txt.Background.Fill.Texture.AssetId);
                break;
            case ShapeObject sh:
                AddIfPresent(sh.Fill.Texture.AssetId);
                AddIfPresent(sh.Stroke.Fill.Texture.AssetId);
                break;
            case StickerObject st:
                AddIfPresent(st.AssetId);
                AddIfPresent(st.TintFill.Texture.AssetId);
                break;
            case GroupObject grp:
                foreach (var child in grp.Children) CollectReferencedAssets(child, assets);
                break;
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (FocusManager.GetFocusedElement(RootGrid.XamlRoot) is TextBox or NumberBox or PasswordBox)
            return;
        if (Environment.TickCount64 - _lastCopyTick < 150) return;
        _lastCopyTick = Environment.TickCount64;

        var selected = _doc.Objects.Where(o => CanvasControl.SelectedIds.Contains(o.Id)).ToList();
        if (selected.Count == 0)
        {
            StatusMessage.Text = "Nothing selected to copy.";
            return;
        }

        var payload = new ClipboardPayload();
        foreach (var obj in selected)
        {
            payload.ObjectsJson.Add(JsonSerializer.Serialize<SceneObject>(obj, DocumentJson.Options));
            CollectReferencedAssets(obj, payload.Assets);
        }

        var payloadJson = JsonSerializer.Serialize(payload);
        _clipboardObjectJson = payloadJson;

        try
        {
            var dp = new DataPackage();
            dp.SetData(ImagenidClipboardFormat, payloadJson);
            // If copying a single text object, also offer its text cleanly? Keep custom format primary so OS doesn't confuse it!
            Clipboard.SetContent(dp);
            Clipboard.Flush();
        }
        catch
        {
            // Internal fallback _clipboardObjectJson still works across tabs in this window
        }

        StatusMessage.Text = selected.Count == 1
            ? $"Copied '{selected[0].Name}'"
            : $"Copied {selected.Count} layers";
    }

    private void Cut_Click(object sender, RoutedEventArgs e)
    {
        if (FocusManager.GetFocusedElement(RootGrid.XamlRoot) is TextBox or NumberBox or PasswordBox)
            return;
        if (CanvasControl.SelectedIds.Count == 0) return;
        Copy_Click(sender, e);
        Delete_Click(sender, e);
    }

    private async void Paste_Click(object sender, RoutedEventArgs e)
    {
        if (FocusManager.GetFocusedElement(RootGrid.XamlRoot) is TextBox or NumberBox or PasswordBox)
            return;
        if (Environment.TickCount64 - _lastPasteTick < 150) return;
        _lastPasteTick = Environment.TickCount64;

        await ImportFromDataPackageAsync(Clipboard.GetContent(), allowObjectClipboard: true);
    }

    private bool TryPasteImagenidPayload(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            var payload = JsonSerializer.Deserialize<ClipboardPayload>(json);
            if (payload == null || payload.ObjectsJson.Count == 0) return false;

            // Ensure all referenced assets (images, erase masks, textures, custom fonts) exist in target tab!
            var assetMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (oldId, dto) in payload.Assets)
            {
                var bytes = Convert.FromBase64String(dto.Base64);
                var newId = _doc.AddAsset(bytes, dto.Ext);
                assetMap[oldId] = newId;
            }

            void RemapAssets(SceneObject obj)
            {
                string? MapId(string? id) => (!string.IsNullOrEmpty(id) && assetMap.TryGetValue(id, out var nid)) ? nid : id;
                switch (obj)
                {
                    case ImageObject img:
                        img.AssetId = MapId(img.AssetId);
                        img.EraseMaskAssetId = MapId(img.EraseMaskAssetId);
                        img.Stroke.Fill.Texture.AssetId = MapId(img.Stroke.Fill.Texture.AssetId);
                        img.Adjustments.ColorOverlay.Texture.AssetId = MapId(img.Adjustments.ColorOverlay.Texture.AssetId);
                        break;
                    case TextObject txt:
                        txt.CustomFontAssetId = MapId(txt.CustomFontAssetId);
                        txt.Fill.Texture.AssetId = MapId(txt.Fill.Texture.AssetId);
                        txt.Stroke.Fill.Texture.AssetId = MapId(txt.Stroke.Fill.Texture.AssetId);
                        txt.Background.Fill.Texture.AssetId = MapId(txt.Background.Fill.Texture.AssetId);
                        break;
                    case ShapeObject sh:
                        sh.Fill.Texture.AssetId = MapId(sh.Fill.Texture.AssetId);
                        sh.Stroke.Fill.Texture.AssetId = MapId(sh.Stroke.Fill.Texture.AssetId);
                        break;
                    case StickerObject st:
                        st.AssetId = MapId(st.AssetId);
                        st.TintFill.Texture.AssetId = MapId(st.TintFill.Texture.AssetId);
                        break;
                    case GroupObject grp:
                        foreach (var child in grp.Children) RemapAssets(child);
                        break;
                }
            }

            var pastedIds = new List<string>();
            foreach (var objJson in payload.ObjectsJson)
            {
                var copy = JsonSerializer.Deserialize<SceneObject>(objJson, DocumentJson.Options)?.CloneWithNewIds();
                if (copy == null) continue;
                RemapAssets(copy);

                // Offset slightly only if an object with identical position already exists in this tab
                if (_doc.Objects.Any(o => MathF.Abs(o.X - copy.X) < 2f && MathF.Abs(o.Y - copy.Y) < 2f && o.Name == copy.Name))
                {
                    copy.X += 24;
                    copy.Y += 24;
                }

                _doc.Objects.Add(copy);
                pastedIds.Add(copy.Id);
            }

            if (pastedIds.Count == 0) return false;
            CanvasControl.SelectedIds.Clear();
            foreach (var id in pastedIds) CanvasControl.SelectedIds.Add(id);
            CommitChange(pastedIds.Count == 1 ? "Paste layer" : $"Paste {pastedIds.Count} layers");
            RefreshAll();
            StatusMessage.Text = pastedIds.Count == 1 ? "Pasted layer" : $"Pasted {pastedIds.Count} layers";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage.Text = $"Paste failed: {ex.Message}";
            return false;
        }
    }

    private async Task ImportFromDataPackageAsync(DataPackageView dataView, bool allowObjectClipboard)
    {
        // 0. Imagenid copied objects (highest priority when user last copied inside Imagenid — works across ALL tabs & windows!)
        if (allowObjectClipboard && dataView.Contains(ImagenidClipboardFormat))
        {
            try
            {
                var raw = await dataView.GetDataAsync(ImagenidClipboardFormat);
                if (raw is string json && TryPasteImagenidPayload(json))
                    return;
            }
            catch { }
        }

        // 1. Files dragged/copied from File Explorer or apps
        if (dataView.Contains(StandardDataFormats.StorageItems))
        {
            try
            {
                var items = await dataView.GetStorageItemsAsync();
                foreach (var item in items.OfType<StorageFile>())
                {
                    LoadFileByPath(item.Path, openInNewTab: false);
                }
                return;
            }
            catch { }
        }

        // 2. Bitmap image data (browsers, screenshots, Snipping Tool, Paint, etc.)
        if (dataView.Contains(StandardDataFormats.Bitmap))
        {
            try
            {
                var streamRef = await dataView.GetBitmapAsync();
                using var stream = await streamRef.OpenReadAsync();
                var pngBytes = await DecodeRandomAccessStreamToPngAsync(stream);
                if (pngBytes != null)
                {
                    AddImageFromBytes(pngBytes, $"Image_{DateTime.Now:HHmmss}.png");
                    return;
                }
            }
            catch { }
        }

        // 3. HTML drag from browser (<img src="https://..."> or data URI)
        if (dataView.Contains(StandardDataFormats.Html))
        {
            try
            {
                var html = await dataView.GetHtmlFormatAsync();
                var match = Regex.Match(html, @"<img[^>]+src=[""']([^""']+)[""']", RegexOptions.IgnoreCase);
                if (match.Success)
                {
                    var src = match.Groups[1].Value;
                    if (src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                    {
                        var comma = src.IndexOf(',');
                        if (comma > 0)
                        {
                            var b = Convert.FromBase64String(src[(comma + 1)..]);
                            AddImageFromBytes(b, $"WebImage_{DateTime.Now:HHmmss}.png");
                            return;
                        }
                    }
                    else if (src.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        var b = await ImageSearchService.DownloadImageBytesAsync(src);
                        AddImageFromBytes(b, $"WebImage_{DateTime.Now:HHmmss}.png");
                        return;
                    }
                }
            }
            catch { }
        }

        // 4. WebLink URL directly pointing to an image
        if (dataView.Contains(StandardDataFormats.WebLink))
        {
            try
            {
                var uri = await dataView.GetWebLinkAsync();
                if (uri != null && uri.Scheme.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    var b = await ImageSearchService.DownloadImageBytesAsync(uri.ToString());
                    if (SKBitmap.DecodeBounds(b).Width > 0)
                    {
                        AddImageFromBytes(b, Path.GetFileName(uri.LocalPath) is { Length: > 0 } fn ? fn : "web_image.png");
                        return;
                    }
                }
            }
            catch { }
        }

        // 5. Fallback: internal Imagenid clipboard if OS clipboard didn't carry custom format
        if (allowObjectClipboard && !string.IsNullOrEmpty(_clipboardObjectJson))
        {
            TryPasteImagenidPayload(_clipboardObjectJson);
        }
    }

    private static async Task<byte[]?> DecodeRandomAccessStreamToPngAsync(IRandomAccessStream stream)
    {
        try
        {
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                new BitmapTransform(),
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.DoNotColorManage);
            var pixels = pixelData.DetachPixelData();
            int w = (int)decoder.PixelWidth;
            int h = (int)decoder.PixelHeight;
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bmp = new SKBitmap(info);
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                using var srcBmp = new SKBitmap();
                srcBmp.InstallPixels(info, handle.AddrOfPinnedObject(), w * 4);
                using var img = SKImage.FromBitmap(srcBmp);
                using var data = img.Encode(SKEncodedImageFormat.Png, 100);
                return data.ToArray();
            }
            finally { handle.Free(); }
        }
        catch
        {
            // Fallback raw bytes decode
            try
            {
                stream.Seek(0);
                using var ms = new MemoryStream();
                await stream.AsStreamForRead().CopyToAsync(ms);
                var raw = ms.ToArray();
                return SKBitmap.DecodeBounds(raw).Width > 0 ? raw : null;
            }
            catch { return null; }
        }
    }

    // === Custom Right-Click Context Menu ===

    private void ShowCanvasContextMenu(SceneObject? hitObj, Windows.Foundation.Point viewPoint)
    {
        var menu = new MenuFlyout();

        if (hitObj != null)
        {
            if (hitObj is TextObject txt)
            {
                var editItem = new MenuFlyoutItem { Text = "Edit Text...", Icon = new FontIcon { Glyph = "\uE70F" } };
                editItem.Click += async (_, _) => await QuickEditTextAsync(txt);
                menu.Items.Add(editItem);
                menu.Items.Add(new MenuFlyoutSeparator());
            }
            else if (hitObj is ImageObject)
            {
                var bgItem = new MenuFlyoutItem { Text = "Remove Background / Eraser...", Icon = new FontIcon { Glyph = "\uE75C" } };
                bgItem.Click += RemoveBg_Click;
                menu.Items.Add(bgItem);
                menu.Items.Add(new MenuFlyoutSeparator());
            }

            menu.Items.Add(MakeMenuItem("Perspective Warp", "\uE7A8", TogglePerspective_Click));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MakeMenuItem("Cut", "\uE8C6", Cut_Click));
            menu.Items.Add(MakeMenuItem("Copy", "\uE8C8", Copy_Click));
            menu.Items.Add(MakeMenuItem("Paste", "\uE77F", Paste_Click));
            menu.Items.Add(MakeMenuItem("Duplicate", "\uF413", Duplicate_Click));
            menu.Items.Add(new MenuFlyoutSeparator());

            var orderSub = new MenuFlyoutSubItem { Text = "Arrange Layer", Icon = new FontIcon { Glyph = "\uE81E" } };
            orderSub.Items.Add(MakeMenuItem("Bring to Front", "\uE81C", BringToFront_Click));
            orderSub.Items.Add(MakeMenuItem("Bring Forward", "\uE70E", BringForward_Click));
            orderSub.Items.Add(MakeMenuItem("Send Backward", "\uE70D", SendBackward_Click));
            orderSub.Items.Add(MakeMenuItem("Send to Back", "\uE81D", SendToBack_Click));
            menu.Items.Add(orderSub);

            var alignSub = new MenuFlyoutSubItem { Text = "Align to Canvas", Icon = new FontIcon { Glyph = "\uE8E3" } };
            alignSub.Items.Add(MakeMenuItem("Center Horizontal", null, AlignCenterH_Click));
            alignSub.Items.Add(MakeMenuItem("Center Vertical", null, AlignCenterV_Click));
            alignSub.Items.Add(MakeMenuItem("Align Left", null, AlignLeft_Click));
            alignSub.Items.Add(MakeMenuItem("Align Right", null, AlignRight_Click));
            alignSub.Items.Add(MakeMenuItem("Align Top", null, AlignTop_Click));
            alignSub.Items.Add(MakeMenuItem("Align Bottom", null, AlignBottom_Click));
            menu.Items.Add(alignSub);

            if (CanvasControl.SelectedIds.Count > 1)
                menu.Items.Add(MakeMenuItem("Group Selected", "\uF168", Group_Click));
            else if (hitObj is GroupObject)
                menu.Items.Add(MakeMenuItem("Ungroup", "\uF169", Ungroup_Click));

            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MakeMenuItem(hitObj.Locked ? "Unlock Layer" : "Lock Layer", hitObj.Locked ? "\uE785" : "\uE72E", ToggleLock_Click));
            menu.Items.Add(MakeMenuItem(hitObj.Visible ? "Hide Layer" : "Show Layer", "\uE7B3", ToggleVisible_Click));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MakeMenuItem("Delete", "\uE74D", Delete_Click));
        }
        else
        {
            menu.Items.Add(MakeMenuItem("Paste", "\uE77F", Paste_Click));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MakeMenuItem("Add Text", "\uE8D2", AddText_Click));
            menu.Items.Add(MakeMenuItem("Add 3D Text", "\uF158", Add3DText_Click));
            menu.Items.Add(MakeMenuItem("Add Shape", "\uF158", AddShape_Click));
            menu.Items.Add(MakeMenuItem("Add Sticker / Emoji...", "\uE734", AddSticker_Click));
            menu.Items.Add(MakeMenuItem("Import Image...", "\uE91B", ImportImage_Click));
            menu.Items.Add(MakeMenuItem("Search Web Images...", "\uE721", TopSearch_Click));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MakeMenuItem("Resize Canvas...", "\uE740", ResizeCanvas_Click));
            menu.Items.Add(MakeMenuItem("Toggle Grid", "\uF0E2", ToggleGrid_Click));
            menu.Items.Add(MakeMenuItem("Fit Canvas", "\uE9A6", FitCanvas_Click));
        }

        menu.ShowAt(CanvasControl, viewPoint);
    }

    private static MenuFlyoutItem MakeMenuItem(string text, string? glyph, RoutedEventHandler click)
    {
        var item = new MenuFlyoutItem { Text = text };
        if (!string.IsNullOrEmpty(glyph))
            item.Icon = new FontIcon { Glyph = glyph };
        item.Click += click;
        return item;
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        var newIds = new List<string>();
        foreach (var id in CanvasControl.SelectedIds.ToList())
        {
            var obj = _doc.FindObjectById(id);
            if (obj == null) continue;
            var clone = obj.CloneWithNewIds();
            clone.Name = obj.Name + " Copy";
            clone.X += 28;
            clone.Y += 28;
            _doc.Objects.Add(clone);
            newIds.Add(clone.Id);
        }
        if (newIds.Count == 0) return;
        CanvasControl.SelectedIds.Clear();
        foreach (var nid in newIds) CanvasControl.SelectedIds.Add(nid);
        CommitChange("Duplicate layer");
        RefreshAll();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (CanvasControl.SelectedIds.Count == 0) return;
        foreach (var id in CanvasControl.SelectedIds.ToList())
            _doc.RemoveObjectById(id);
        CanvasControl.SelectedIds.Clear();
        CanvasControl.ActivePerspectiveObjectId = null;
        CommitChange("Delete layer");
        RefreshAll();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        CanvasControl.SelectedIds.Clear();
        foreach (var obj in _doc.Objects) CanvasControl.SelectedIds.Add(obj.Id);
        SyncLayerSelectionFromCanvas();
        RebuildInspector();
        CanvasControl.InvalidateCanvas();
    }

    private void Deselect_Click(object sender, RoutedEventArgs e)
    {
        CanvasControl.SelectedIds.Clear();
        CanvasControl.ActivePerspectiveObjectId = null;
        CanvasControl.ActiveTool = EditorTool.Select;
        SyncToolRail();
        SyncLayerSelectionFromCanvas();
        RebuildInspector();
        CanvasControl.InvalidateCanvas();
    }

    private void Group_Click(object sender, RoutedEventArgs e)
    {
        if (CanvasControl.SelectedIds.Count < 2) return;
        var selected = _doc.Objects.Where(o => CanvasControl.SelectedIds.Contains(o.Id)).ToList();
        if (selected.Count < 2) return;

        float minX = selected.Min(o => o.X - o.Width * 0.5f);
        float maxX = selected.Max(o => o.X + o.Width * 0.5f);
        float minY = selected.Min(o => o.Y - o.Height * 0.5f);
        float maxY = selected.Max(o => o.Y + o.Height * 0.5f);

        var grp = new GroupObject
        {
            Name = $"Group ({selected.Count})",
            X = (minX + maxX) * 0.5f,
            Y = (minY + maxY) * 0.5f,
            Width = Math.Max(40, maxX - minX),
            Height = Math.Max(40, maxY - minY),
            Children = selected
        };
        foreach (var s in selected) _doc.Objects.Remove(s);
        _doc.Objects.Add(grp);
        CanvasControl.SelectedIds.Clear();
        CanvasControl.SelectedIds.Add(grp.Id);
        CommitChange("Group layers");
        RefreshAll();
    }

    private void Ungroup_Click(object sender, RoutedEventArgs e)
    {
        var grp = GetPrimarySelected() as GroupObject;
        if (grp == null) return;
        int idx = _doc.Objects.IndexOf(grp);
        if (idx < 0) return;
        _doc.Objects.RemoveAt(idx);
        CanvasControl.SelectedIds.Clear();
        foreach (var child in grp.Children)
        {
            _doc.Objects.Insert(idx++, child);
            CanvasControl.SelectedIds.Add(child.Id);
        }
        CommitChange("Ungroup layers");
        RefreshAll();
    }

    // === Object Creation ===

    private void AddText_Click(object sender, RoutedEventArgs e)
    {
        var txt = new TextObject
        {
            Name = "Text Layer",
            Text = "New Text",
            FontFamily = "Segoe UI",
            FontSize = 72,
            Bold = true,
            X = _doc.Width * 0.5f,
            Y = _doc.Height * 0.5f,
            Width = Math.Min(_doc.Width * 0.65f, 520),
            Height = 110,
            MaxWidth = _doc.Width * 0.85f,
            Fill = BrushDefinition.Solid(ColorRgba.White)
        };
        _doc.Objects.Add(txt);
        SelectSingle(txt.Id);
        CommitChange("Add text");
        RefreshAll();
    }

    private void Add3DText_Click(object sender, RoutedEventArgs e)
    {
        var txt = new TextObject
        {
            Name = "3D Text",
            Text = "3D STYLE",
            FontFamily = "Segoe UI",
            FontSize = 86,
            Bold = true,
            LetterSpacing = 3,
            X = _doc.Width * 0.5f,
            Y = _doc.Height * 0.5f,
            Width = Math.Min(_doc.Width * 0.72f, 640),
            Height = 130,
            MaxWidth = _doc.Width * 0.88f,
            Fill = BrushDefinition.Linear(105, (0f, "#FEF08A"), (0.5f, "#F59E0B"), (1f, "#B45309")),
            Stroke = new StrokeEffect { Enabled = true, Width = 3, Fill = BrushDefinition.SolidHex("#451A03") },
            ThreeD = new ThreeDSettings
            {
                Enabled = true,
                ViewType = ThreeDViewType.Perspective,
                Depth = 20,
                Darken = 0.5f,
                LightingEnabled = true,
                GroundShadowEnabled = true,
                GroundShadowBlur = 20,
                GroundShadowOpacity = 0.6f
            }
        };
        _doc.Objects.Add(txt);
        SelectSingle(txt.Id);
        CommitChange("Add 3D text");
        RefreshAll();
    }

    private void AddShape_Click(object sender, RoutedEventArgs e)
    {
        var shape = new ShapeObject
        {
            Name = "Shape",
            Kind = ShapeKind.RoundedRectangle,
            X = _doc.Width * 0.5f,
            Y = _doc.Height * 0.5f,
            Width = 280,
            Height = 200,
            Fill = BrushDefinition.Linear(135, (0f, "#3B82F6"), (1f, "#8B5CF6")),
            CornerRadius = 24
        };
        _doc.Objects.Add(shape);
        SelectSingle(shape.Id);
        CommitChange("Add shape");
        RefreshAll();
    }

    private async void AddSticker_Click(object sender, RoutedEventArgs e)
    {
        var picked = await EditorDialogs.ShowStickerPickerAsync(RootGrid.XamlRoot);
        if (picked == null) return;
        var s = new StickerObject
        {
            Name = picked.Value.Sticker?.Name ?? $"Emoji {picked.Value.Emoji}",
            StickerId = picked.Value.Sticker?.Id ?? "",
            SvgContent = picked.Value.Sticker?.SvgContent,
            EmojiText = picked.Value.Emoji,
            X = _doc.Width * 0.5f,
            Y = _doc.Height * 0.5f,
            Width = 220,
            Height = 220
        };
        _doc.Objects.Add(s);
        SelectSingle(s.Id);
        CommitChange("Add sticker");
        RefreshAll();
    }

    private void ImportImage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = NativeFileDialogs.OpenFile(
                WindowNative.GetWindowHandle(this),
                "Import Image",
                "Images (*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.svg)|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.svg|All Files|*.*");
            if (!string.IsNullOrEmpty(path)) ImportImageFile(path);
        }
        catch (Exception ex)
        {
            StatusMessage.Text = $"Import failed: {ex.Message}";
        }
    }

    private void ImportImageFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".svg")
        {
            var svgText = File.ReadAllText(path);
            var st = new StickerObject
            {
                Name = Path.GetFileNameWithoutExtension(path),
                SvgContent = svgText,
                X = _doc.Width * 0.5f,
                Y = _doc.Height * 0.5f,
                Width = 300,
                Height = 300
            };
            _doc.Objects.Add(st);
            SelectSingle(st.Id);
            CommitChange("Import SVG sticker");
            RefreshAll();
            return;
        }
        var bytes = File.ReadAllBytes(path);
        AddImageFromBytes(bytes, Path.GetFileName(path));
    }

    private void AddImageFromBytes(byte[] bytes, string fileName, float? x = null, float? y = null, float? wOverride = null, float? hOverride = null)
    {
        using var bmp = SKBitmap.Decode(bytes);
        if (bmp == null)
        {
            StatusMessage.Text = "Could not decode image data.";
            return;
        }
        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext)) ext = ".png";
        var assetId = _doc.AddAsset(bytes, ext);
        float maxDim = Math.Min(_doc.Width, _doc.Height) * 0.72f;
        float scale = Math.Min(maxDim / bmp.Width, maxDim / bmp.Height);
        var img = new ImageObject
        {
            Name = Path.GetFileNameWithoutExtension(fileName) is { Length: > 0 } n ? n : "Image",
            AssetId = assetId,
            OriginalFileName = fileName,
            X = x ?? _doc.Width * 0.5f,
            Y = y ?? _doc.Height * 0.5f,
            Width = wOverride ?? Math.Max(40, bmp.Width * scale),
            Height = hOverride ?? Math.Max(40, bmp.Height * scale)
        };
        _doc.Objects.Add(img);
        SelectSingle(img.Id);
        CommitChange("Import image");
        RefreshAll();
    }

    private void ImportFont_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = NativeFileDialogs.OpenFile(
                WindowNative.GetWindowHandle(this),
                "Import Custom Font",
                "Fonts (*.ttf;*.otf)|*.ttf;*.otf|All Files|*.*");
            if (string.IsNullOrEmpty(path)) return;
            var bytes = File.ReadAllBytes(path);
            var assetId = _doc.AddAsset(bytes, Path.GetExtension(path));
            if (GetPrimarySelected() is TextObject txt)
            {
                txt.CustomFontAssetId = assetId;
                txt.FontFamily = Path.GetFileNameWithoutExtension(path);
                CanvasControl.Renderer.InvalidateAsset(assetId);
                CommitChange("Apply custom font");
                RefreshAll();
            }
            else
            {
                StatusMessage.Text = $"Loaded font '{Path.GetFileNameWithoutExtension(path)}'. Select a text layer to apply.";
            }
        }
        catch (Exception ex)
        {
            StatusMessage.Text = $"Font import failed: {ex.Message}";
        }
    }

    private void UpdateTitleBarRegions()
    {
        try
        {
            if (TopTitleRow.XamlRoot == null) return;
            var scale = TopTitleRow.XamlRoot.RasterizationScale;
            var rects = new List<RectInt32>();

            void AddPassthrough(FrameworkElement el)
            {
                if (el.ActualWidth <= 0 || el.ActualHeight <= 0) return;
                var pt = el.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
                rects.Add(new RectInt32(
                    (int)Math.Round(pt.X * scale),
                    (int)Math.Round(pt.Y * scale),
                    (int)Math.Round(el.ActualWidth * scale),
                    (int)Math.Round(el.ActualHeight * scale)));
            }

            AddPassthrough(TopSearchHost);
            AddPassthrough(TopRightControls);

            var hWnd = WindowNative.GetWindowHandle(this);
            var winId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hWnd);
            var nonClient = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(winId);
            nonClient.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, rects.ToArray());
        }
        catch { }
    }

    private async void ResizeCanvas_Click(object sender, RoutedEventArgs e)
    {
        var res = await EditorDialogs.ShowCanvasSizeDialogAsync(RootGrid.XamlRoot, _doc.Width, _doc.Height, _doc.Metadata.Title, false);
        if (res == null) return;
        if (res.Value.MagicReflow)
            MagicResizer.ResizeWithReflow(_doc, res.Value.Width, res.Value.Height, true);
        else
        {
            _doc.Width = res.Value.Width;
            _doc.Height = res.Value.Height;
        }
        CommitChange(res.Value.MagicReflow ? "Magic resize canvas" : "Resize canvas");
        RefreshAll();
        CanvasControl.FitCanvas();
    }

    private async void RemoveBg_Click(object sender, RoutedEventArgs e)
    {
        if (GetPrimarySelected() is not ImageObject img)
        {
            StatusMessage.Text = "Select an image layer to remove its background.";
            return;
        }
        if (await EditorDialogs.ShowBackgroundRemovalDialogAsync(RootGrid.XamlRoot, _doc, img))
        {
            CanvasControl.Renderer.InvalidateObjectCache(img.Id);
            CommitChange("Remove background");
            RefreshAll();
        }
    }

    // === Layer Order, Align & Distribute ===

    private void BringForward_Click(object sender, RoutedEventArgs e) => ReorderSelected(+1);
    private void SendBackward_Click(object sender, RoutedEventArgs e) => ReorderSelected(-1);

    private void ReorderSelected(int delta)
    {
        var obj = GetPrimarySelected();
        if (obj == null) return;
        int idx = _doc.Objects.IndexOf(obj);
        if (idx < 0) return;
        int target = Math.Clamp(idx + delta, 0, _doc.Objects.Count - 1);
        if (target == idx) return;
        _doc.Objects.RemoveAt(idx);
        _doc.Objects.Insert(target, obj);
        CommitChange("Reorder layer");
        RefreshAll();
    }

    private void BringToFront_Click(object sender, RoutedEventArgs e)
    {
        var obj = GetPrimarySelected();
        if (obj == null) return;
        _doc.Objects.Remove(obj);
        _doc.Objects.Add(obj);
        CommitChange("Bring to front");
        RefreshAll();
    }

    private void SendToBack_Click(object sender, RoutedEventArgs e)
    {
        var obj = GetPrimarySelected();
        if (obj == null) return;
        _doc.Objects.Remove(obj);
        _doc.Objects.Insert(0, obj);
        CommitChange("Send to back");
        RefreshAll();
    }

    private void AlignCenterH_Click(object sender, RoutedEventArgs e) => AlignSelected(o => o.X = _doc.Width * 0.5f, "Align center H");
    private void AlignCenterV_Click(object sender, RoutedEventArgs e) => AlignSelected(o => o.Y = _doc.Height * 0.5f, "Align center V");
    private void AlignLeft_Click(object sender, RoutedEventArgs e) => AlignSelected(o => o.X = o.Width * 0.5f, "Align left");
    private void AlignRight_Click(object sender, RoutedEventArgs e) => AlignSelected(o => o.X = _doc.Width - o.Width * 0.5f, "Align right");
    private void AlignTop_Click(object sender, RoutedEventArgs e) => AlignSelected(o => o.Y = o.Height * 0.5f, "Align top");
    private void AlignBottom_Click(object sender, RoutedEventArgs e) => AlignSelected(o => o.Y = _doc.Height - o.Height * 0.5f, "Align bottom");

    private void AlignSelected(Action<SceneObject> apply, string reason)
    {
        if (CanvasControl.SelectedIds.Count == 0) return;
        var selected = CanvasControl.SelectedIds.Select(id => _doc.FindObjectById(id)).Where(o => o != null && !o.Locked).Cast<SceneObject>().ToList();
        if (selected.Count == 0) return;

        if (_alignToSelection && selected.Count >= 2)
        {
            float minL = selected.Min(o => o.X - o.Width * 0.5f);
            float maxR = selected.Max(o => o.X + o.Width * 0.5f);
            float minT = selected.Min(o => o.Y - o.Height * 0.5f);
            float maxB = selected.Max(o => o.Y + o.Height * 0.5f);
            float midX = (minL + maxR) * 0.5f;
            float midY = (minT + maxB) * 0.5f;
            foreach (var o in selected)
            {
                if (reason.Contains("left", StringComparison.OrdinalIgnoreCase)) o.X = minL + o.Width * 0.5f;
                else if (reason.Contains("right", StringComparison.OrdinalIgnoreCase)) o.X = maxR - o.Width * 0.5f;
                else if (reason.Contains("top", StringComparison.OrdinalIgnoreCase)) o.Y = minT + o.Height * 0.5f;
                else if (reason.Contains("bottom", StringComparison.OrdinalIgnoreCase)) o.Y = maxB - o.Height * 0.5f;
                else if (reason.Contains("center H", StringComparison.OrdinalIgnoreCase)) o.X = midX;
                else if (reason.Contains("center V", StringComparison.OrdinalIgnoreCase)) o.Y = midY;
            }
        }
        else
        {
            foreach (var o in selected) apply(o);
        }
        CommitChange(reason);
        CanvasControl.InvalidateCanvas();
        RebuildInspector();
    }

    private void DistributeH_Click(object sender, RoutedEventArgs e) => Distribute(horizontal: true);
    private void DistributeV_Click(object sender, RoutedEventArgs e) => Distribute(horizontal: false);

    private void Distribute(bool horizontal)
    {
        var objs = CanvasControl.SelectedIds.Select(id => _doc.FindObjectById(id)).Where(o => o != null && !o.Locked).Cast<SceneObject>().ToList();
        if (objs.Count < 3) return;
        var sorted = horizontal ? objs.OrderBy(o => o.X).ToList() : objs.OrderBy(o => o.Y).ToList();
        float start = horizontal ? sorted[0].X : sorted[0].Y;
        float end = horizontal ? sorted[^1].X : sorted[^1].Y;
        float step = (end - start) / (sorted.Count - 1);
        for (int i = 1; i < sorted.Count - 1; i++)
        {
            if (horizontal) sorted[i].X = start + step * i;
            else sorted[i].Y = start + step * i;
        }
        CommitChange(horizontal ? "Distribute horizontally" : "Distribute vertically");
        CanvasControl.InvalidateCanvas();
    }

    private void ToggleLock_Click(object sender, RoutedEventArgs e)
    {
        foreach (var id in CanvasControl.SelectedIds)
        {
            var o = _doc.FindObjectById(id);
            if (o != null) o.Locked = !o.Locked;
        }
        CommitChange("Toggle lock");
        RefreshAll();
    }

    private void ToggleVisible_Click(object sender, RoutedEventArgs e)
    {
        foreach (var id in CanvasControl.SelectedIds)
        {
            var o = _doc.FindObjectById(id);
            if (o != null) o.Visible = !o.Visible;
        }
        CommitChange("Toggle visibility");
        RefreshAll();
    }

    // === Tool Rail & View Actions ===

    private void ToolSelect_Click(object sender, RoutedEventArgs e)
    {
        CanvasControl.ActiveTool = EditorTool.Select;
        CanvasControl.ActivePerspectiveObjectId = null;
        _targetedEyedropperCallback = null;
        CanvasControl.CancelCrop();
        CanvasControl.CancelPenPath();
        FloatingModeDone.Content = "Done";
        FloatingModeBar.Visibility = Visibility.Collapsed;
        FloatingCropRatio.Visibility = Visibility.Collapsed;
        FloatingWandControls.Visibility = Visibility.Collapsed;
        SyncToolRail();
        RebuildInspector();
        UpdateStatusBar();
        CanvasControl.InvalidateCanvas();
    }

    private void ToolDraw_Click(object sender, RoutedEventArgs e)
    {
        CanvasControl.ActiveTool = EditorTool.Draw;
        CanvasControl.ActivePerspectiveObjectId = null;
        FloatingModeLabel.Text = "Drawing Mode — Drag to paint (Shift = straight line)";
        FloatingCropRatio.Visibility = Visibility.Collapsed;
        FloatingWandControls.Visibility = Visibility.Collapsed;
        FloatingModeReset.Content = "New Layer";
        FloatingModeReset.Visibility = Visibility.Visible;
        FloatingModeBar.Visibility = Visibility.Visible;
        SyncToolRail();
        RebuildInspector();
        UpdateStatusBar();
        CanvasControl.InvalidateCanvas();
    }

    private void AddFrame_Click(object sender, RoutedEventArgs e)
    {
        var frame = new FrameObject
        {
            Name = "Photo Frame",
            Kind = FrameKind.Circle,
            X = _doc.Width * 0.5f,
            Y = _doc.Height * 0.5f,
            Width = 360,
            Height = 360,
            FrameBorderWidth = 6,
            FrameBorderColor = ColorRgba.White
        };
        _doc.Objects.Add(frame);
        SelectSingle(frame.Id);
        CommitChange("Add frame");
        RefreshAll();
    }

    private void AssignPhotoToFrame(FrameObject frame)
    {
        try
        {
            var path = NativeFileDialogs.OpenFile(
                WindowNative.GetWindowHandle(this),
                "Assign Photo to Frame",
                "Images (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp|All Files|*.*");
            if (string.IsNullOrEmpty(path)) return;
            var bytes = File.ReadAllBytes(path);
            frame.ImageAssetId = _doc.AddAsset(bytes, Path.GetExtension(path));
            frame.ImageScale = 1f; frame.ImageOffsetX = 0f; frame.ImageOffsetY = 0f;
            CommitChange("Assign photo to frame");
            RefreshAll();
        }
        catch (Exception ex) { StatusMessage.Text = $"Frame photo error: {ex.Message}"; }
    }

    private void ToolEyedropper_Click(object sender, RoutedEventArgs e)
    {
        CanvasControl.ActiveTool = EditorTool.Eyedropper;
        FloatingModeLabel.Text = "Eyedropper — Click canvas to sample & apply color";
        FloatingCropRatio.Visibility = Visibility.Collapsed;
        FloatingWandControls.Visibility = Visibility.Collapsed;
        FloatingModeReset.Visibility = Visibility.Collapsed;
        FloatingModeBar.Visibility = Visibility.Visible;
        SyncToolRail();
        UpdateStatusBar();
    }

    private void ToolCrop_Click(object sender, RoutedEventArgs e)
    {
        CanvasControl.ActiveTool = EditorTool.Crop;
        CanvasControl.BeginCrop("Free");
        FloatingModeLabel.Text = GetPrimarySelected() is ImageObject ? "Crop Image" : "Crop Canvas";
        FloatingCropRatio.SelectedIndex = 0;
        FloatingCropRatio.Visibility = Visibility.Visible;
        FloatingWandControls.Visibility = Visibility.Collapsed;
        FloatingModeReset.Content = "Cancel";
        FloatingModeReset.Visibility = Visibility.Visible;
        FloatingModeDone.Content = "Apply";
        FloatingModeBar.Visibility = Visibility.Visible;
        SyncToolRail();
        UpdateStatusBar();
    }

    private void FloatingCropRatio_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CanvasControl?.ActiveTool != EditorTool.Crop) return;
        if (FloatingCropRatio.SelectedItem is ComboBoxItem cbi && cbi.Content is string ratio)
            CanvasControl.SetCropAspect(ratio);
    }

    private void ToolMagicWand_Click(object sender, RoutedEventArgs e)
    {
        CanvasControl.ActiveTool = EditorTool.MagicWand;
        FloatingModeLabel.Text = "Magic Wand — Click any image pixel";
        FloatingCropRatio.Visibility = Visibility.Collapsed;
        FloatingWandControls.Visibility = Visibility.Visible;
        FloatingModeReset.Visibility = Visibility.Collapsed;
        FloatingModeDone.Content = "Done";
        FloatingModeBar.Visibility = Visibility.Visible;
        SyncToolRail();
        UpdateStatusBar();
    }

    private void ToolPen_Click(object sender, RoutedEventArgs e)
    {
        CanvasControl.ActiveTool = EditorTool.Pen;
        FloatingModeLabel.Text = "Pen Tool — Click/drag curve • Click first node or Done";
        FloatingCropRatio.Visibility = Visibility.Collapsed;
        FloatingWandControls.Visibility = Visibility.Collapsed;
        FloatingModeReset.Content = "Undo Pt";
        FloatingModeReset.Visibility = Visibility.Visible;
        FloatingModeDone.Content = "Finish";
        FloatingModeBar.Visibility = Visibility.Visible;
        SyncToolRail();
        UpdateStatusBar();
    }

    private async void OpenTemplates_Click(object sender, RoutedEventArgs e)
    {
        var (tmpl, brand) = await TemplatesBrandDialog.ShowAsync(RootGrid.XamlRoot);
        if (tmpl != null)
        {
            var built = tmpl.Template.Build();
            if (tmpl.OpenInNewTab) AddNewTab(built, null);
            else
            {
                _doc = built;
                _currentFilePath = null;
                _isDirty = true;
                _history.Reset(_doc);
                RefreshAll(rebuildTabs: true);
                CanvasControl.FitCanvas();
            }
            StatusMessage.Text = $"Loaded template \"{tmpl.Template.Name}\"";
        }
        else if (brand != null)
        {
            var obj = GetPrimarySelected();
            if (brand.Color != null)
            {
                if (obj is TextObject t) t.Fill = BrushDefinition.Solid(brand.Color);
                else if (obj is ShapeObject s) s.Fill = BrushDefinition.Solid(brand.Color);
                else if (obj is FrameObject f) f.FrameBorderColor = brand.Color;
                else _doc.Background.Fill = BrushDefinition.Solid(brand.Color);
                CommitChange("Apply brand color");
                RefreshAll();
            }
            else if (!string.IsNullOrEmpty(brand.FontFamily) && obj is TextObject tx)
            {
                tx.FontFamily = brand.FontFamily;
                tx.CustomFontAssetId = null;
                CommitChange("Apply brand font");
                RefreshAll();
            }
        }
    }

    private void StartTargetedEyedropper(string label, Action<ColorRgba> onSampled)
    {
        _targetedEyedropperCallback = onSampled;
        CanvasControl.ActiveTool = EditorTool.Eyedropper;
        FloatingModeLabel.Text = $"Pick color for \"{label}\" — Click canvas";
        FloatingCropRatio.Visibility = Visibility.Collapsed;
        FloatingWandControls.Visibility = Visibility.Collapsed;
        FloatingModeReset.Visibility = Visibility.Collapsed;
        FloatingModeDone.Content = "Cancel";
        FloatingModeBar.Visibility = Visibility.Visible;
        SyncToolRail();
        UpdateStatusBar();
    }

    private async void OpenGoogleFonts_Click(object sender, RoutedEventArgs e)
    {
        var result = await GoogleFontsDialog.ShowAsync(RootGrid.XamlRoot, () => ImportFont_Click(sender, e));
        if (result == null) return;

        var assetId = _doc.AddAsset(result.Bytes, result.Extension);
        CanvasControl.Renderer.InvalidateAsset(assetId);
        if (GetPrimarySelected() is TextObject txt)
        {
            txt.CustomFontAssetId = assetId;
            txt.FontFamily = result.Family;
            CommitChange($"Apply font {result.Family}");
            RefreshAll();
            StatusMessage.Text = $"Installed & applied \"{result.Family}\"";
        }
        else
        {
            var newTxt = new TextObject
            {
                Name = result.Family,
                Text = result.Family,
                FontFamily = result.Family,
                CustomFontAssetId = assetId,
                FontSize = 78,
                Bold = true,
                X = _doc.Width * 0.5f,
                Y = _doc.Height * 0.5f,
                Width = Math.Min(_doc.Width * 0.7f, 560),
                Height = 120,
                Fill = BrushDefinition.Solid(ColorRgba.White)
            };
            _doc.Objects.Add(newTxt);
            SelectSingle(newTxt.Id);
            CommitChange($"Install font {result.Family}");
            RefreshAll();
            StatusMessage.Text = $"Installed \"{result.Family}\" & added preview text";
        }
    }

    private void OnCanvasColorSampled(object? sender, ColorRgba col)
    {
        var hex = col.ToHex(false);
        App.Database.AddRecentColor(hex);
        var dp = new DataPackage(); dp.SetText(hex); Clipboard.SetContent(dp);

        if (_targetedEyedropperCallback != null)
        {
            var cb = _targetedEyedropperCallback;
            _targetedEyedropperCallback = null;
            cb(col);
            FloatingModeDone.Content = "Done";
            ToolSelect_Click(this, new RoutedEventArgs());
            StatusMessage.Text = $"Picked {hex} (also copied)";
            return;
        }

        var obj = GetPrimarySelected();
        if (obj is TextObject t) t.Fill = BrushDefinition.Solid(col);
        else if (obj is ShapeObject s) s.Fill = BrushDefinition.Solid(col);
        else if (obj is FrameObject f) f.FrameBorderColor = col;
        else if (CanvasControl.ActiveTool == EditorTool.Eyedropper && CanvasControl.SelectedIds.Count == 0)
        {
            StatusMessage.Text = $"Copied {hex} to clipboard";
            return;
        }
        CommitChange($"Sample color {hex}");
        RefreshAll();
        StatusMessage.Text = $"Applied & copied {hex}";
    }

    private void OnCanvasCropCommitted(object? sender, (ImageObject? Target, Rect2D CropNormalized, bool CropCanvas) args)
    {
        if (!args.CropCanvas && args.Target != null)
        {
            args.Target.CropNormalized = args.CropNormalized;
            CommitChange("Crop image");
        }
        else if (args.CropCanvas)
        {
            float dx = args.CropNormalized.X, dy = args.CropNormalized.Y;
            _doc.Width = Math.Max(64, (int)MathF.Round(args.CropNormalized.Width));
            _doc.Height = Math.Max(64, (int)MathF.Round(args.CropNormalized.Height));
            foreach (var o in _doc.Objects) { o.X -= dx; o.Y -= dy; }
            CommitChange("Crop canvas");
        }
        FloatingModeDone.Content = "Done";
        ToolSelect_Click(this, new RoutedEventArgs());
        RefreshAll();
        CanvasControl.FitCanvas();
    }

    private void OnMagicWandSeedClicked(object? sender, (ImageObject Img, int PixelX, int PixelY) args)
    {
        if (string.IsNullOrEmpty(args.Img.AssetId) || !_doc.Assets.TryGetValue(args.Img.AssetId, out var raw)) return;
        using var bmp = SKBitmap.Decode(raw.Data);
        if (bmp == null) return;
        float tol = (float)WandTolSlider.Value;
        bool contig = WandContigToggle.IsChecked == true;
        _activeWandTarget = args.Img;
        _activeWandSelection = MagicWandSelector.SelectRegion(bmp, args.PixelX, args.PixelY, tol, contig);
        using var ovBmp = MagicWandSelector.BuildOverlayPreview(_activeWandSelection);
        var ovImg = SKImage.FromBitmap(ovBmp);
        var rect = SKRect.Create(args.Img.X - args.Img.Width * 0.5f, args.Img.Y - args.Img.Height * 0.5f, args.Img.Width, args.Img.Height);
        CanvasControl.SetMagicWandOverlay(ovImg, rect);
        StatusMessage.Text = $"Selected {_activeWandSelection.SelectedCount:N0} px (tolerance {tol:0})";
    }

    private void WandErase_Click(object sender, RoutedEventArgs e)
    {
        if (_activeWandSelection == null || _activeWandTarget == null || string.IsNullOrEmpty(_activeWandTarget.AssetId)) return;
        if (!_doc.Assets.TryGetValue(_activeWandTarget.AssetId, out var raw)) return;
        using var src = SKBitmap.Decode(raw.Data);
        if (src == null) return;
        using var erased = MagicWandSelector.ApplyErase(src, _activeWandSelection);
        using var enc = SKImage.FromBitmap(erased).Encode(SKEncodedImageFormat.Png, 100);
        _activeWandTarget.AssetId = _doc.AddAsset(enc.ToArray(), ".png");
        CanvasControl.Renderer.InvalidateObjectCache(_activeWandTarget.Id);
        WandClear_Click(sender, e);
        CommitChange("Magic Wand erase");
        RefreshAll();
    }

    private void WandExtract_Click(object sender, RoutedEventArgs e)
    {
        if (_activeWandSelection == null || _activeWandTarget == null || string.IsNullOrEmpty(_activeWandTarget.AssetId)) return;
        if (!_doc.Assets.TryGetValue(_activeWandTarget.AssetId, out var raw)) return;
        using var src = SKBitmap.Decode(raw.Data);
        if (src == null) return;
        using var ext = MagicWandSelector.ExtractSelection(src, _activeWandSelection);
        using var enc = SKImage.FromBitmap(ext).Encode(SKEncodedImageFormat.Png, 100);
        AddImageFromBytes(enc.ToArray(), $"{_activeWandTarget.Name}_cutout.png", _activeWandTarget.X + 24, _activeWandTarget.Y + 24);
        WandClear_Click(sender, e);
    }

    private void WandClear_Click(object sender, RoutedEventArgs e)
    {
        _activeWandSelection = null;
        _activeWandTarget = null;
        CanvasControl.SetMagicWandOverlay(null, null);
    }

    private void OnPenPathCompleted(object? sender, (List<BezierNode> Nodes, bool Closed) args)
    {
        float minX = args.Nodes.Min(n => n.X), maxX = args.Nodes.Max(n => n.X);
        float minY = args.Nodes.Min(n => n.Y), maxY = args.Nodes.Max(n => n.Y);
        float w = Math.Max(20f, maxX - minX), h = Math.Max(20f, maxY - minY);
        var norm = args.Nodes.Select(n => new BezierNode((n.X - minX) / w, (n.Y - minY) / h, n.InX / w, n.InY / h, n.OutX / w, n.OutY / h)).ToList();
        var sh = new ShapeObject
        {
            Name = "Pen Path",
            Kind = ShapeKind.CustomBezier,
            BezierNodes = norm,
            CloseCustomPath = args.Closed,
            X = minX + w * 0.5f,
            Y = minY + h * 0.5f,
            Width = w,
            Height = h,
            Fill = args.Closed ? BrushDefinition.Linear(135, (0f, "#38BDF8"), (1f, "#8B5CF6")) : BrushDefinition.Solid(ColorRgba.Transparent),
            Stroke = new StrokeEffect { Enabled = !args.Closed, Width = 4, Fill = BrushDefinition.SolidHex("#38BDF8") }
        };
        _doc.Objects.Add(sh);
        SelectSingle(sh.Id);
        CommitChange("Pen Bezier path");
        ToolSelect_Click(this, new RoutedEventArgs());
        RefreshAll();
    }

    private void ToolPan_Click(object sender, RoutedEventArgs e)
    {
        CanvasControl.ActiveTool = EditorTool.Pan;
        FloatingModeBar.Visibility = Visibility.Collapsed;
        SyncToolRail();
        UpdateStatusBar();
    }

    private void TogglePerspective_Click(object sender, RoutedEventArgs e)
    {
        var obj = GetPrimarySelected();
        if (obj == null)
        {
            StatusMessage.Text = "Select an object to apply 4-point perspective warp.";
            ToolPersp.IsChecked = false;
            return;
        }
        CanvasControl.ActiveTool = EditorTool.Perspective;
        CanvasControl.ActivePerspectiveObjectId = obj.Id;
        obj.Perspective.Enabled = true;
        FloatingModeLabel.Text = "Perspective Mode — Drag green corners";
        FloatingModeBar.Visibility = Visibility.Visible;
        SyncToolRail();
        UpdateStatusBar();
        CanvasControl.InvalidateCanvas();
    }

    private void FloatingReset_Click(object sender, RoutedEventArgs e)
    {
        if (CanvasControl.ActiveTool == EditorTool.Perspective && !string.IsNullOrEmpty(CanvasControl.ActivePerspectiveObjectId))
        {
            var obj = _doc.FindObjectById(CanvasControl.ActivePerspectiveObjectId);
            if (obj != null)
            {
                obj.Perspective = new PerspectiveQuad();
                CommitChange("Reset perspective");
                CanvasControl.InvalidateCanvas();
            }
        }
        else if (CanvasControl.ActiveTool == EditorTool.Draw)
        {
            CanvasControl.ResetActiveDrawingObject();
            StatusMessage.Text = "Next stroke starts a new drawing layer";
        }
        else if (CanvasControl.ActiveTool == EditorTool.Crop)
        {
            FloatingModeDone.Content = "Done";
            ToolSelect_Click(sender, e);
        }
        else if (CanvasControl.ActiveTool == EditorTool.Pen)
        {
            CanvasControl.UndoPenPoint();
        }
    }

    private void FloatingDone_Click(object sender, RoutedEventArgs e)
    {
        if (CanvasControl.ActiveTool == EditorTool.Crop)
        {
            CanvasControl.ApplyCrop();
            return;
        }
        if (CanvasControl.ActiveTool == EditorTool.Pen)
        {
            CanvasControl.FinishPenPath(closed: false);
            return;
        }
        FloatingModeDone.Content = "Done";
        ToolSelect_Click(sender, e);
    }

    private void SyncToolRail()
    {
        ToolSelect.IsChecked = CanvasControl.ActiveTool == EditorTool.Select;
        ToolDraw.IsChecked = CanvasControl.ActiveTool == EditorTool.Draw;
        ToolPersp.IsChecked = CanvasControl.ActiveTool == EditorTool.Perspective;
        ToolPan.IsChecked = CanvasControl.ActiveTool == EditorTool.Pan;
        ToolEyedropper.IsChecked = CanvasControl.ActiveTool == EditorTool.Eyedropper;
        ToolCrop.IsChecked = CanvasControl.ActiveTool == EditorTool.Crop;
        ToolMagicWand.IsChecked = CanvasControl.ActiveTool == EditorTool.MagicWand;
        ToolPen.IsChecked = CanvasControl.ActiveTool == EditorTool.Pen;
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => CanvasControl.SetZoom(CanvasControl.Zoom * 1.2f);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => CanvasControl.SetZoom(CanvasControl.Zoom / 1.2f);
    private void FitCanvas_Click(object sender, RoutedEventArgs e) => CanvasControl.FitCanvas();
    private void ActualSize_Click(object sender, RoutedEventArgs e) => CanvasControl.ZoomToActualSize();

    private void ToggleGrid_Click(object sender, RoutedEventArgs e)
    {
        _doc.ShowGrid = !_doc.ShowGrid;
        MenuGrid.IsChecked = _doc.ShowGrid;
        BtnGrid.IsChecked = _doc.ShowGrid;
        CanvasControl.InvalidateCanvas(interactive: false, preserveSnapshot: true);
    }

    private void ToggleGuides_Click(object sender, RoutedEventArgs e) => _doc.ShowGuides = MenuGuides.IsChecked;
    private void ToggleSnapGrid_Click(object sender, RoutedEventArgs e) => _doc.SnapToGrid = MenuSnapGrid.IsChecked;

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        bool toLight = RootGrid.RequestedTheme != ElementTheme.Light;
        RootGrid.RequestedTheme = toLight ? ElementTheme.Light : ElementTheme.Dark;
        CanvasControl.IsDarkWorkspace = !toLight;
        App.Database.SetPreference("theme", toLight ? "Light" : "Dark");
        CanvasControl.InvalidateCanvas();
    }

    private async void Shortcuts_Click(object sender, RoutedEventArgs e) => await EditorDialogs.ShowShortcutsDialogAsync(RootGrid.XamlRoot);
    private async void About_Click(object sender, RoutedEventArgs e) => await EditorDialogs.ShowAboutDialogAsync(RootGrid.XamlRoot, AppPaths.IsPortable, AppPaths.DataRoot);

    // === Layers Panel ===

    private void UpdateLayerRowName(SceneObject obj)
    {
        foreach (var item in LayersList.Items)
        {
            if (item is ListViewItem lvi && lvi.Tag is string id && id == obj.Id && lvi.Content is Grid row)
            {
                if (row.Children.Count > 2 && row.Children[2] is TextBlock tb)
                    tb.Text = obj.Name;
                break;
            }
        }
    }

    private void LayerSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool filtering = !string.IsNullOrWhiteSpace(LayerSearchBox.Text);
        LayersList.CanReorderItems = !filtering;
        LayersList.CanDragItems = !filtering;
        RebuildLayersList();
    }

    private void LayersList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (!string.IsNullOrWhiteSpace(LayerSearchBox.Text)) return;
        var reordered = new List<SceneObject>();
        for (int i = LayersList.Items.Count - 1; i >= 0; i--)
        {
            if (LayersList.Items[i] is ListViewItem lvi && lvi.Tag is string id)
            {
                var obj = _doc.Objects.FirstOrDefault(o => o.Id == id);
                if (obj != null) reordered.Add(obj);
            }
        }
        if (reordered.Count == _doc.Objects.Count)
        {
            _doc.Objects.Clear();
            _doc.Objects.AddRange(reordered);
            CommitChange("Reorder layers");
            CanvasControl.InvalidateCanvas();
        }
    }

    private void RebuildLayersList()
    {
        _syncingLayers = true;
        LayersList.Items.Clear();
        LayerCountText.Text = _doc.Objects.Count.ToString();
        var filter = (LayerSearchBox?.Text ?? "").Trim();

        for (int i = _doc.Objects.Count - 1; i >= 0; i--)
        {
            var obj = _doc.Objects[i];
            if (!string.IsNullOrEmpty(filter) &&
                !obj.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !obj.ObjectType.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase))
                continue;

            var row = new Grid { ColumnSpacing = 5, Padding = new Thickness(3, 2, 2, 2), Tag = obj.Id };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });

            // Cached miniature thumbnail (only re-rendered when THIS specific layer changes!)
            UIElement thumbEl;
            var thumbKey = ComputeLayerThumbKey(obj);
            Microsoft.UI.Xaml.Media.Imaging.BitmapImage? cachedBi = null;
            if (_layerThumbCache.TryGetValue(obj.Id, out var entry) && entry.Key == thumbKey)
            {
                cachedBi = entry.Img;
            }
            else
            {
                var thumbBytes = CanvasControl.Renderer.RenderObjectThumbnailBytes(_doc, obj, 24);
                if (thumbBytes != null && thumbBytes.Length > 0)
                {
                    cachedBi = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                    using var ms = new MemoryStream(thumbBytes);
                    cachedBi.SetSource(ms.AsRandomAccessStream());
                    _layerThumbCache[obj.Id] = (thumbKey, cachedBi);
                }
            }
            if (cachedBi != null)
            {
                thumbEl = new Image { Source = cachedBi, Width = 22, Height = 22, Stretch = Stretch.Uniform, Opacity = obj.Visible ? 1 : 0.35 };
            }
            else
            {
                thumbEl = new TextBlock
                {
                    Text = obj.ObjectType switch { SceneObjectType.Text => "T", SceneObjectType.Shape => "◆", SceneObjectType.Image => "▣", SceneObjectType.Sticker => "★", SceneObjectType.Drawing => "✎", SceneObjectType.Frame => "▭", _ => "▤" },
                    FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
            }

            var tagHex = obj.ColorTag switch
            {
                "Red" => "#EF4444", "Orange" => "#F97316", "Green" => "#10B981", "Blue" => "#3B82F6", "Purple" => "#A855F7", _ => null
            };
            var tagDot = new Border
            {
                Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
                VerticalAlignment = VerticalAlignment.Center,
                Background = tagHex != null ? new SolidColorBrush(EditorDialogs.ToWinUIColor(ColorRgba.FromHex(tagHex))) : new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };

            UIElement nameEl;
            if (_renamingLayerId == obj.Id)
            {
                var rBox = new TextBox { Text = obj.Name, Height = 22, MinHeight = 22, Padding = new Thickness(4, 0, 4, 0), FontSize = 11.5 };
                void FinishRename() { if (!string.IsNullOrWhiteSpace(rBox.Text)) obj.Name = rBox.Text.Trim(); _renamingLayerId = null; CommitChange("Rename layer"); RebuildLayersList(); }
                rBox.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) FinishRename(); else if (e.Key == VirtualKey.Escape) { _renamingLayerId = null; RebuildLayersList(); } };
                rBox.LostFocus += (_, _) => { if (_renamingLayerId == obj.Id) FinishRename(); };
                rBox.Loaded += (_, _) => { rBox.Focus(FocusState.Programmatic); rBox.SelectAll(); };
                nameEl = rBox;
            }
            else
            {
                var nameTb = new TextBlock
                {
                    Text = obj.Name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                    Opacity = obj.Visible ? 1 : 0.45, VerticalAlignment = VerticalAlignment.Center
                };
                nameTb.DoubleTapped += (_, e) => { _renamingLayerId = obj.Id; e.Handled = true; RebuildLayersList(); };
                nameEl = nameTb;
            }

            var eyeBtn = new Button
            {
                Content = new FontIcon { Glyph = obj.Visible ? "\uE7B3" : "\uED1A", FontSize = 11 },
                Padding = new Thickness(2), Width = 22, Height = 22, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            ToolTipService.SetToolTip(eyeBtn, "Click: Hide/Show • Alt+Click: Solo");
            eyeBtn.Click += (_, _) =>
            {
                bool alt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (alt)
                {
                    if (_soloLayerId == obj.Id)
                    {
                        foreach (var o in _doc.Objects) o.Visible = _preSoloHiddenIds == null || !_preSoloHiddenIds.Contains(o.Id);
                        _soloLayerId = null; _preSoloHiddenIds = null;
                    }
                    else
                    {
                        _preSoloHiddenIds = _doc.Objects.Where(o => !o.Visible).Select(o => o.Id).ToList();
                        _soloLayerId = obj.Id;
                        foreach (var o in _doc.Objects) o.Visible = o.Id == obj.Id;
                    }
                }
                else
                {
                    obj.Visible = !obj.Visible;
                }
                CommitChange("Toggle layer visibility");
                RefreshAll();
            };
            var lockBtn = new Button
            {
                Content = new FontIcon { Glyph = obj.Locked ? "\uE72E" : "\uE785", FontSize = 11 },
                Padding = new Thickness(2), Width = 22, Height = 22, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            lockBtn.Click += (_, _) =>
            {
                obj.Locked = !obj.Locked;
                CommitChange("Toggle layer lock");
                RefreshAll();
            };

            Grid.SetColumn((FrameworkElement)thumbEl, 0);
            Grid.SetColumn(tagDot, 1);
            Grid.SetColumn((FrameworkElement)nameEl, 2);
            Grid.SetColumn(eyeBtn, 3);
            Grid.SetColumn(lockBtn, 4);
            row.Children.Add(thumbEl);
            row.Children.Add(tagDot);
            row.Children.Add(nameEl);
            row.Children.Add(eyeBtn);
            row.Children.Add(lockBtn);

            var lvi = new ListViewItem { Content = row, Tag = obj.Id, Padding = new Thickness(2, 1, 2, 1), MinHeight = 30 };
            LayersList.Items.Add(lvi);
            if (CanvasControl.SelectedIds.Contains(obj.Id))
                LayersList.SelectedItems.Add(lvi);
        }
        _syncingLayers = false;
        // Prune deleted layer thumbnails to keep memory tiny
        if (_layerThumbCache.Count > _doc.Objects.Count + 8)
        {
            var live = new HashSet<string>(_doc.Objects.Select(o => o.Id));
            foreach (var k in _layerThumbCache.Keys.Where(id => !live.Contains(id)).ToList())
                _layerThumbCache.Remove(k);
        }
    }

    private static string ComputeLayerThumbKey(SceneObject obj) => obj switch
    {
        TextObject t => $"T|{t.Text}|{t.FontFamily}|{t.CustomFontAssetId}|{t.FontSize:F0}|{t.Bold}|{t.Italic}|{t.Fill.SolidColor.ToHex()}|{t.Fill.Kind}",
        ShapeObject s => $"S|{s.Kind}|{s.Width:F0}x{s.Height:F0}|{s.Fill.SolidColor.ToHex()}|{s.Fill.Kind}|{s.CornerRadius:F0}|{s.RingThicknessNormalized:F2}",
        ImageObject i => $"I|{i.AssetId}|{i.EraseMaskAssetId}|{i.ChromaKey.Enabled}|{i.CircularCrop}|{i.CornerRadius:F0}",
        FrameObject f => $"F|{f.Kind}|{f.ImageAssetId}|{f.FrameBorderColor.ToHex()}|{f.CornerRadius:F0}",
        StickerObject st => $"ST|{st.StickerId}|{st.EmojiText}|{st.AssetId}|{st.UseTint}",
        DrawingObject d => $"D|{d.Strokes.Count}|{d.SymmetryMode}",
        _ => $"{obj.ObjectType}|{obj.Width:F0}x{obj.Height:F0}|{obj.Opacity:F1}"
    };

    private void SyncLayerSelectionFromCanvas()
    {
        if (_syncingLayers) return;
        _syncingLayers = true;
        LayersList.SelectedItems.Clear();
        foreach (var obj in LayersList.Items)
        {
            if (obj is ListViewItem lvi && lvi.Tag is string id && CanvasControl.SelectedIds.Contains(id))
                LayersList.SelectedItems.Add(lvi);
        }
        _syncingLayers = false;
    }

    private void LayersList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLayers) return;
        CanvasControl.SelectedIds.Clear();
        foreach (var item in LayersList.SelectedItems)
        {
            if (item is ListViewItem lvi && lvi.Tag is string id)
                CanvasControl.SelectedIds.Add(id);
        }
        RebuildInspector();
        CanvasControl.InvalidateCanvas();
    }

    // === Drag & Drop + Keyboard ===

    private void RootGrid_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Import to current tab";
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsGlyphVisible = true;
        e.Handled = true;
    }

    private async void RootGrid_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        try
        {
            await ImportFromDataPackageAsync(e.DataView, allowObjectClipboard: false);
        }
        catch (Exception ex)
        {
            StatusMessage.Text = $"Drop failed: {ex.Message}";
        }
    }

    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (FocusManager.GetFocusedElement(RootGrid.XamlRoot) is TextBox or NumberBox or PasswordBox)
            return;

        bool ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        if (e.Key == VirtualKey.Space) { CanvasControl.SetSpacePan(true); return; }
        if (e.Key == VirtualKey.Escape) { Deselect_Click(sender, e); return; }
        if (e.Key == VirtualKey.Delete) { Delete_Click(sender, e); e.Handled = true; return; }

        if (!ctrl && e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down)
        {
            float step = shift ? 10f : 1f;
            float dx = e.Key == VirtualKey.Left ? -step : (e.Key == VirtualKey.Right ? step : 0);
            float dy = e.Key == VirtualKey.Up ? -step : (e.Key == VirtualKey.Down ? step : 0);
            foreach (var id in CanvasControl.SelectedIds)
            {
                var o = _doc.FindObjectById(id);
                if (o != null && !o.Locked) { o.X += dx; o.Y += dy; }
            }
            CommitPreview("Nudge layer", "nudge");
            CanvasControl.InvalidateCanvas(interactive: true);
            e.Handled = true;
            return;
        }

        if (!ctrl && e.Key == VirtualKey.F) { AddFrame_Click(sender, e); e.Handled = true; return; }
        if (!ctrl && e.Key == VirtualKey.I) { ToolEyedropper_Click(sender, e); e.Handled = true; return; }
        if (!ctrl && e.Key == VirtualKey.C) { ToolCrop_Click(sender, e); e.Handled = true; return; }
        if (!ctrl && e.Key == VirtualKey.W) { ToolMagicWand_Click(sender, e); e.Handled = true; return; }
        if (!ctrl && e.Key == VirtualKey.B) { OpenTemplates_Click(sender, e); e.Handled = true; return; }
        if (!ctrl && e.Key == VirtualKey.P) { ToolPen_Click(sender, e); e.Handled = true; return; }
        if (e.Key == VirtualKey.Enter && CanvasControl.ActiveTool == EditorTool.Crop) { CanvasControl.ApplyCrop(); e.Handled = true; return; }
        if (e.Key == VirtualKey.Enter && CanvasControl.ActiveTool == EditorTool.Pen) { CanvasControl.FinishPenPath(false); e.Handled = true; return; }
        if (e.Key == VirtualKey.Back && CanvasControl.ActiveTool == EditorTool.Pen) { CanvasControl.UndoPenPoint(); e.Handled = true; return; }

        if (ctrl && e.Key == VirtualKey.C) { Copy_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.X) { Cut_Click(sender, e); e.Handled = true; }
        else if (ctrl && shift && e.Key == VirtualKey.V) { PasteInPlace_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.V) { Paste_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.D) { Duplicate_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.H) { FindReplace_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.K) { CommandPalette_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.Z) { Undo_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.Y) { Redo_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.T) { NewTab_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.W) { CloseActiveTab_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.Add) { ZoomIn_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.Subtract) { ZoomOut_Click(sender, e); e.Handled = true; }
    }

    // === Phase A/B/C Studio Actions ===

    private async Task CheckAutoSaveRecoveryAsync()
    {
        try
        {
            var entries = App.Database.GetAutoSaves();
            var valid = new List<AutoSaveEntry>();
            foreach (var entry in entries)
            {
                if (File.Exists(entry.RecoveryPath)) valid.Add(entry);
                else App.Database.DeleteAutoSave(entry.DocId);
            }
            if (valid.Count == 0) return;
            var picked = await EditorDialogs.ShowRecoveryDialogAsync(RootGrid.XamlRoot, valid);
            if (picked != null && File.Exists(picked.RecoveryPath))
            {
                var doc = ImagenidProjectSerializer.Load(picked.RecoveryPath);
                AddNewTab(doc, picked.OriginalPath);
                StatusMessage.Text = $"Recovered \"{doc.Metadata.Title}\"";
            }
            foreach (var v in valid)
            {
                App.Database.DeleteAutoSave(v.DocId);
                try { if (File.Exists(v.RecoveryPath)) File.Delete(v.RecoveryPath); } catch { }
            }
        }
        catch { }
    }

    private void PasteInPlace_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_clipboardObjectJson)) { Paste_Click(sender, e); return; }
        try
        {
            var payload = JsonSerializer.Deserialize<ClipboardPayload>(_clipboardObjectJson, DocumentJson.Options);
            if (payload == null) return;
            var pastedIds = new List<string>();
            foreach (var objJson in payload.ObjectsJson)
            {
                var copy = JsonSerializer.Deserialize<SceneObject>(objJson, DocumentJson.Options)?.CloneWithNewIds();
                if (copy == null) continue;
                _doc.Objects.Add(copy);
                pastedIds.Add(copy.Id);
            }
            CanvasControl.SelectedIds.Clear();
            foreach (var id in pastedIds) CanvasControl.SelectedIds.Add(id);
            CommitChange("Paste in place");
            RefreshAll();
        }
        catch { }
    }

    private void CopyStyle_Click(object sender, RoutedEventArgs e)
    {
        var obj = GetPrimarySelected();
        if (obj == null) return;
        _copiedStyleJson = JsonSerializer.Serialize<SceneObject>(obj, DocumentJson.CompactOptions);
        StatusMessage.Text = $"Copied style from \"{obj.Name}\"";
    }

    private void PasteStyle_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_copiedStyleJson) || CanvasControl.SelectedIds.Count == 0) return;
        var src = JsonSerializer.Deserialize<SceneObject>(_copiedStyleJson, DocumentJson.CompactOptions);
        if (src == null) return;
        foreach (var id in CanvasControl.SelectedIds)
        {
            var dst = _doc.FindObjectById(id);
            if (dst != null && !dst.Locked) ApplyCopiedStyle(src, dst, copyTextProps: true);
        }
        CommitChange("Paste style");
        RefreshAll();
    }

    private static void ApplyCopiedStyle(SceneObject src, SceneObject dst, bool copyTextProps)
    {
        dst.Opacity = src.Opacity;
        dst.BlendMode = src.BlendMode;
        dst.Shadow = JsonSerializer.Deserialize<ShadowEffect>(JsonSerializer.Serialize(src.Shadow, DocumentJson.CompactOptions), DocumentJson.CompactOptions)!;
        dst.InnerShadow = JsonSerializer.Deserialize<InnerShadowEffect>(JsonSerializer.Serialize(src.InnerShadow, DocumentJson.CompactOptions), DocumentJson.CompactOptions)!;
        dst.Stroke = JsonSerializer.Deserialize<StrokeEffect>(JsonSerializer.Serialize(src.Stroke, DocumentJson.CompactOptions), DocumentJson.CompactOptions)!;
        dst.Emboss = JsonSerializer.Deserialize<EmbossEffect>(JsonSerializer.Serialize(src.Emboss, DocumentJson.CompactOptions), DocumentJson.CompactOptions)!;
        dst.ThreeD = JsonSerializer.Deserialize<ThreeDSettings>(JsonSerializer.Serialize(src.ThreeD, DocumentJson.CompactOptions), DocumentJson.CompactOptions)!;

        if (copyTextProps && src is TextObject st && dst is TextObject dt)
        {
            dt.FontFamily = st.FontFamily;
            dt.FontSize = st.FontSize;
            dt.Bold = st.Bold;
            dt.Italic = st.Italic;
            dt.Underline = st.Underline;
            dt.Strikethrough = st.Strikethrough;
            dt.AllCaps = st.AllCaps;
            dt.Fill = st.Fill.Clone();
            dt.Background = JsonSerializer.Deserialize<TextBackgroundEffect>(JsonSerializer.Serialize(st.Background, DocumentJson.CompactOptions), DocumentJson.CompactOptions)!;
            dt.Reflection = JsonSerializer.Deserialize<ReflectionEffect>(JsonSerializer.Serialize(st.Reflection, DocumentJson.CompactOptions), DocumentJson.CompactOptions)!;
        }
        else if (src is ShapeObject ss && dst is ShapeObject ds)
        {
            ds.Fill = ss.Fill.Clone();
        }
    }

    private async void FindReplace_Click(object sender, RoutedEventArgs e)
    {
        var req = await EditorDialogs.ShowFindReplaceDialogAsync(RootGrid.XamlRoot);
        if (req == null) return;
        int n = ReplaceTextAcrossDocument(req.Value.Find, req.Value.Replace, req.Value.MatchCase);
        StatusMessage.Text = $"Replaced text in {n} layer(s)";
    }

    private int ReplaceTextAcrossDocument(string find, string replace, bool matchCase)
    {
        if (string.IsNullOrEmpty(find)) return 0;
        var cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int changed = 0;
        foreach (var t in _doc.Objects.OfType<TextObject>())
        {
            var updated = t.Text.Replace(find, replace, cmp);
            if (updated != t.Text) { t.Text = updated; changed++; }
        }
        if (changed > 0) { CommitChange("Find & replace text"); RefreshAll(); }
        return changed;
    }

    private async void StepAndRepeat_Click(object sender, RoutedEventArgs e)
    {
        var src = GetPrimarySelected();
        if (src == null) { StatusMessage.Text = "Select a layer first."; return; }
        var req = await EditorDialogs.ShowStepAndRepeatDialogAsync(RootGrid.XamlRoot);
        if (req == null) return;

        var added = new List<string>();
        if (req.Value.Radial)
        {
            int count = req.Value.RowsOrCount;
            float radius = req.Value.SpacingXOrRadius;
            for (int i = 0; i < count; i++)
            {
                float angle = i * (360f / count) * MathF.PI / 180f;
                var clone = src.CloneWithNewIds();
                clone.X = src.X + MathF.Cos(angle) * radius;
                clone.Y = src.Y + MathF.Sin(angle) * radius;
                clone.Rotation = (i * 360f / count) % 360f;
                _doc.Objects.Add(clone);
                added.Add(clone.Id);
            }
        }
        else
        {
            for (int r = 0; r < req.Value.RowsOrCount; r++)
            {
                for (int c = 0; c < req.Value.Cols; c++)
                {
                    if (r == 0 && c == 0) continue;
                    var clone = src.CloneWithNewIds();
                    clone.X = src.X + c * req.Value.SpacingXOrRadius;
                    clone.Y = src.Y + r * req.Value.SpacingY;
                    _doc.Objects.Add(clone);
                    added.Add(clone.Id);
                }
            }
        }
        CommitChange("Step & repeat pattern");
        RefreshAll();
        StatusMessage.Text = $"Created {added.Count} patterned copies";
    }

    private void ApplyBooleanOp(IReadOnlyList<ShapeObject> shapes, BooleanShapeOp op)
    {
        var result = ShapeBooleanOps.Combine(shapes, op);
        if (result == null) { StatusMessage.Text = "Boolean operation failed on selected shapes."; return; }
        foreach (var sh in shapes) _doc.RemoveObjectById(sh.Id);
        _doc.Objects.Add(result);
        SelectSingle(result.Id);
        CommitChange($"Boolean {op}");
        RefreshAll();
    }

    private void MergeSelected_Click(object sender, RoutedEventArgs e) => MergeSelectedLayers();

    private void MergeSelectedLayers()
    {
        var selected = _doc.Objects.Where(o => CanvasControl.SelectedIds.Contains(o.Id)).ToList();
        if (selected.Count < 2) return;
        RasterizeLayersToImage(selected, "Merged Layer");
    }

    private void FlattenGroup(GroupObject grp)
    {
        RasterizeLayersToImage([grp], $"{grp.Name} (Flat)");
    }

    private void RasterizeLayersToImage(IReadOnlyList<SceneObject> objects, string name)
    {
        var tempDoc = new ProjectDocument { Width = _doc.Width, Height = _doc.Height, Background = new CanvasBackground { IsTransparent = true }, Assets = _doc.Assets };
        foreach (var o in objects) tempDoc.Objects.Add(o);
        var png = ProjectExporter.RenderToBytes(tempDoc, new ExportOptions { Format = ExportImageFormat.Png, Width = _doc.Width, Height = _doc.Height, TransparentBackground = true });
        var assetId = _doc.AddAsset(png, ".png");
        foreach (var o in objects) _doc.Objects.Remove(o);
        var merged = new ImageObject { Name = name, AssetId = assetId, X = _doc.Width * 0.5f, Y = _doc.Height * 0.5f, Width = _doc.Width, Height = _doc.Height };
        _doc.Objects.Add(merged);
        SelectSingle(merged.Id);
        CommitChange($"Flatten to {name}");
        RefreshAll();
    }

    private async void BatchExport_Click(object sender, RoutedEventArgs e)
    {
        var msg = await EditorDialogs.ShowBatchExportDialogAsync(RootGrid.XamlRoot, this, _doc, _tabs);
        if (!string.IsNullOrEmpty(msg)) StatusMessage.Text = msg;
    }

    private void AddCenterGuides_Click(object sender, RoutedEventArgs e)
    {
        if (!_doc.VerticalGuides.Contains(_doc.Width * 0.5f)) _doc.VerticalGuides.Add(_doc.Width * 0.5f);
        if (!_doc.HorizontalGuides.Contains(_doc.Height * 0.5f)) _doc.HorizontalGuides.Add(_doc.Height * 0.5f);
        CommitChange("Add center guides");
        CanvasControl.InvalidateCanvas(interactive: false, preserveSnapshot: true);
    }

    private void ClearGuides_Click(object sender, RoutedEventArgs e)
    {
        _doc.VerticalGuides.Clear();
        _doc.HorizontalGuides.Clear();
        CommitChange("Clear guides");
        CanvasControl.InvalidateCanvas(interactive: false, preserveSnapshot: true);
    }

    private async void CommandPalette_Click(object sender, RoutedEventArgs e)
    {
        var cmds = new List<PaletteCommand>
        {
            new("New Blank Tab", "File", "Ctrl+T", () => NewTab_Click(sender, e)),
            new("New Project Dialog", "File", "Ctrl+N", () => NewProject_Click(sender, e)),
            new("Open Project...", "File", "Ctrl+O", () => OpenProject_Click(sender, e)),
            new("Save Project", "File", "Ctrl+S", () => SaveProject_Click(sender, e)),
            new("Export Image / PDF / ICO...", "File", "Ctrl+E", () => Export_Click(sender, e)),
            new("Batch Export (Sizes / Tabs)...", "File", "", () => BatchExport_Click(sender, e)),
            new("Add Text", "Object", "", () => AddText_Click(sender, e)),
            new("Add 3D Text", "Object", "", () => Add3DText_Click(sender, e)),
            new("Add Shape", "Object", "", () => AddShape_Click(sender, e)),
            new("Add Sticker / Emoji...", "Object", "", () => AddSticker_Click(sender, e)),
            new("Import Image...", "Object", "", () => ImportImage_Click(sender, e)),
            new("Find & Replace Text...", "Edit", "Ctrl+H", () => FindReplace_Click(sender, e)),
            new("Copy Style", "Edit", "", () => CopyStyle_Click(sender, e)),
            new("Paste Style", "Edit", "", () => PasteStyle_Click(sender, e)),
            new("Paste in Place", "Edit", "Ctrl+Shift+V", () => PasteInPlace_Click(sender, e)),
            new("Step & Repeat Pattern...", "Object", "", () => StepAndRepeat_Click(sender, e)),
            new("Merge Selected Layers", "Object", "", () => MergeSelected_Click(sender, e)),
            new("Remove Background / Eraser...", "Image", "", () => RemoveBg_Click(sender, e)),
            new("Resize / Magic Resize Canvas...", "Image", "", () => ResizeCanvas_Click(sender, e)),
            new("Add Center Guides", "View", "", () => AddCenterGuides_Click(sender, e)),
            new("Clear Guides", "View", "", () => ClearGuides_Click(sender, e)),
            new("Toggle Grid Overlay", "View", "", () => ToggleGrid_Click(sender, e)),
            new("Fit Canvas", "View", "Ctrl+0", () => FitCanvas_Click(sender, e)),
            new("Actual Size (100%)", "View", "Ctrl+1", () => ActualSize_Click(sender, e)),
            new("Toggle Light / Dark Theme", "View", "", () => ToggleTheme_Click(sender, e)),
            new("Open Settings / MCP", "Settings", "", () => OpenSettings_Click(sender, e))
        };
        await CommandPaletteDialog.ShowAsync(RootGrid.XamlRoot, cmds);
    }

    private async Task QuickEditTextAsync(TextObject txt)
    {
        var box = new TextBox
        {
            Text = txt.Text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinWidth = 340,
            MinHeight = 110
        };
        var dlg = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = "Edit Text",
            Content = box,
            PrimaryButtonText = "Apply",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary)
        {
            txt.Text = box.Text;
            CommitChange("Edit text");
            RefreshAll();
        }
    }

    private void SelectSingle(string id)
    {
        CanvasControl.SelectedIds.Clear();
        CanvasControl.SelectedIds.Add(id);
        CanvasControl.ActiveTool = EditorTool.Select;
        SyncToolRail();
    }

    private SceneObject? GetPrimarySelected()
    {
        var first = CanvasControl.SelectedIds.FirstOrDefault();
        return first == null ? null : _doc.FindObjectById(first);
    }
}
