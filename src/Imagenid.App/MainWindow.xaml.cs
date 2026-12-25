using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Text.RegularExpressions;
using Imagenid.App.Controls;
using Imagenid.App.Dialogs;
using Imagenid.App.Services;
using Imagenid.Core.Assets;
using Imagenid.Core.History;
using Imagenid.Core.Model;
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
    private string? _renamingTabId;
    private long _lastCopyTick;
    private long _lastPasteTick;
    private readonly DispatcherTimer _autoSaveTimer;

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
            RebuildLayersList();
            RebuildInspector();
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

        RootGrid.KeyDown += RootGrid_KeyDown;
        RootGrid.KeyUp += (_, e) => { if (e.Key == VirtualKey.Space) CanvasControl.SetSpacePan(false); };

        // Apply saved theme explicitly
        var savedTheme = App.Database.GetPreference("theme", "Dark");
        RootGrid.RequestedTheme = savedTheme == "Light" ? ElementTheme.Light : ElementTheme.Dark;
        CanvasControl.IsDarkWorkspace = RootGrid.RequestedTheme != ElementTheme.Light;

        // Auto-save timer
        int autoSaveSec = int.TryParse(App.Database.GetPreference("autosave_sec", "90"), out var sec) ? Math.Clamp(sec, 15, 600) : 90;
        _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(autoSaveSec) };
        _autoSaveTimer.Tick += (_, _) => TryAutoSave();
        _autoSaveTimer.Start();

        // Built-in full-permission MCP server
        InitializeMcpServer();

        if (!string.IsNullOrEmpty(startupFilePath) && File.Exists(startupFilePath))
            LoadFileByPath(startupFilePath, openInNewTab: false, replaceEmptyInitial: true);

        // Silent update check (per standard updater behavior — shows status only if newer release exists)
        _ = CheckForUpdatesSilentlyAsync();

        RefreshAll();
        Closed += (_, _) =>
        {
            _autoSaveTimer.Stop();
            _mcpServer.Dispose();
            CanvasControl.Renderer.Dispose();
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
        SaveActiveTabViewport();
        _activeTab = target;
        CanvasControl.Document = _doc;
        CanvasControl.SelectedIds.Clear();
        foreach (var id in target.SelectedIds) CanvasControl.SelectedIds.Add(id);
        CanvasControl.ActivePerspectiveObjectId = target.ActivePerspectiveObjectId;
        CanvasControl.ResetActiveDrawingObject();
        RefreshAll();
        if (target.HasViewportInitialized)
            CanvasControl.RestoreViewportState(target.Zoom, target.PanX, target.PanY);
        else
            CanvasControl.FitCanvas();
    }

    private void CloseTab(DocumentTab tab)
    {
        if (_tabs.Count <= 1)
        {
            // Keep at least one tab open (reset to blank)
            _activeTab.Document = ProjectDocument.CreateBlank(1080, 1080, "Untitled 1");
            _activeTab.FilePath = null;
            _activeTab.IsDirty = false;
            _activeTab.History.Reset(_activeTab.Document);
            CanvasControl.SelectedIds.Clear();
            RefreshAll();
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
            RefreshAll();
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

    private void RefreshAll()
    {
        CanvasControl.Document = _doc;
        CanvasControl.Renderer.InvalidateAssetCaches();
        MenuGrid.IsChecked = _doc.ShowGrid;
        BtnGrid.IsChecked = _doc.ShowGrid;
        MenuGuides.IsChecked = _doc.ShowGuides;
        MenuSnapGrid.IsChecked = _doc.SnapToGrid;
        RebuildTabsStrip();
        UpdateTitle();
        RebuildLayersList();
        RebuildInspector();
        UpdateStatusBar();
        UpdateHistoryButtons();
        UpdateTitleBarRegions();
        CanvasControl.InvalidateCanvas();
    }

    private void CommitChange(string description, string? coalesceKey = null)
    {
        _doc.Metadata.ModifiedUtc = DateTime.UtcNow;
        _isDirty = true;
        _history.Record(_doc, description, coalesceKey);
        RebuildTabsStrip();
        UpdateTitle();
        UpdateStatusBar();
    }

    private void UpdateTitle()
    {
        var name = string.IsNullOrWhiteSpace(_doc.Metadata.Title) ? "Untitled" : _doc.Metadata.Title;
        var dot = _isDirty ? " •" : "";
        TitleText.Text = $"Imagenid — {name}{dot}";
        Title = TitleText.Text;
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
        StatusCanvasSize.Text = $"{_doc.Width} × {_doc.Height} px";
        StatusTool.Text = $"Tool: {CanvasControl.ActiveTool}";
        StatusZoom.Text = $"{(int)MathF.Round(CanvasControl.Zoom * 100)}%";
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
        await SettingsDialog.ShowAsync(RootGrid.XamlRoot, _mcpServer, theme =>
        {
            bool toLight = theme == "Light";
            RootGrid.RequestedTheme = toLight ? ElementTheme.Light : ElementTheme.Dark;
            CanvasControl.IsDarkWorkspace = !toLight;
            CanvasControl.InvalidateCanvas();
        }, tabIdx);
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
        try
        {
            ImagenidProjectSerializer.Save(_doc, path, includeThumbnail: true);
            _currentFilePath = path;
            _isDirty = false;
            var thumb = ImagenidProjectSerializer.ReadThumbnail(path);
            App.Database.UpsertRecentProject(new RecentProjectItem(path, _doc.Metadata.Title, _doc.Width, _doc.Height, thumb, DateTime.UtcNow));
            App.Database.DeleteAutoSave(_doc.Id);
            RebuildTabsStrip();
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
                CanvasControl.Renderer.InvalidateAssetCaches();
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
        _doc.Width = res.Value.Width;
        _doc.Height = res.Value.Height;
        CommitChange("Resize canvas");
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
            CanvasControl.Renderer.InvalidateAssetCaches();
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
        foreach (var id in CanvasControl.SelectedIds)
        {
            var o = _doc.FindObjectById(id);
            if (o != null && !o.Locked) apply(o);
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
        FloatingModeBar.Visibility = Visibility.Collapsed;
        SyncToolRail();
        RebuildInspector();
        UpdateStatusBar();
        CanvasControl.InvalidateCanvas();
    }

    private void ToolDraw_Click(object sender, RoutedEventArgs e)
    {
        CanvasControl.ActiveTool = EditorTool.Draw;
        CanvasControl.ActivePerspectiveObjectId = null;
        FloatingModeLabel.Text = "Drawing Mode — Drag on canvas to paint";
        FloatingModeBar.Visibility = Visibility.Visible;
        SyncToolRail();
        RebuildInspector();
        UpdateStatusBar();
        CanvasControl.InvalidateCanvas();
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
    }

    private void FloatingDone_Click(object sender, RoutedEventArgs e) => ToolSelect_Click(sender, e);

    private void SyncToolRail()
    {
        ToolSelect.IsChecked = CanvasControl.ActiveTool == EditorTool.Select;
        ToolDraw.IsChecked = CanvasControl.ActiveTool == EditorTool.Draw;
        ToolPersp.IsChecked = CanvasControl.ActiveTool == EditorTool.Perspective;
        ToolPan.IsChecked = CanvasControl.ActiveTool == EditorTool.Pan;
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
        CanvasControl.InvalidateCanvas();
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

    private void RebuildLayersList()
    {
        _syncingLayers = true;
        LayersList.Items.Clear();
        LayerCountText.Text = _doc.Objects.Count.ToString();

        for (int i = _doc.Objects.Count - 1; i >= 0; i--)
        {
            var obj = _doc.Objects[i];
            var row = new Grid { ColumnSpacing = 6, Padding = new Thickness(4, 2, 2, 2), Tag = obj.Id };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });

            var typeIcon = new TextBlock
            {
                Text = obj.ObjectType switch
                {
                    SceneObjectType.Text => "T",
                    SceneObjectType.Shape => "◆",
                    SceneObjectType.Image => "▣",
                    SceneObjectType.Sticker => "★",
                    SceneObjectType.Drawing => "✎",
                    _ => "▣"
                },
                FontSize = 12, Opacity = obj.Visible ? 0.9 : 0.35, VerticalAlignment = VerticalAlignment.Center
            };
            var nameTb = new TextBlock
            {
                Text = obj.Name,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Opacity = obj.Visible ? 1 : 0.45,
                VerticalAlignment = VerticalAlignment.Center
            };
            var eyeBtn = new Button
            {
                Content = new FontIcon { Glyph = obj.Visible ? "\uE7B3" : "\uED1A", FontSize = 11 },
                Padding = new Thickness(2), Width = 22, Height = 22, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            eyeBtn.Click += (_, _) =>
            {
                obj.Visible = !obj.Visible;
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

            Grid.SetColumn(typeIcon, 0);
            Grid.SetColumn(nameTb, 1);
            Grid.SetColumn(eyeBtn, 2);
            Grid.SetColumn(lockBtn, 3);
            row.Children.Add(typeIcon);
            row.Children.Add(nameTb);
            row.Children.Add(eyeBtn);
            row.Children.Add(lockBtn);

            var lvi = new ListViewItem { Content = row, Tag = obj.Id, Padding = new Thickness(2, 1, 2, 1), MinHeight = 28 };
            LayersList.Items.Add(lvi);
            if (CanvasControl.SelectedIds.Contains(obj.Id))
                LayersList.SelectedItems.Add(lvi);
        }
        _syncingLayers = false;
    }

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
            CommitChange("Nudge layer", "nudge");
            CanvasControl.InvalidateCanvas();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == VirtualKey.C) { Copy_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.X) { Cut_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.V) { Paste_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.D) { Duplicate_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.Z) { Undo_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.Y) { Redo_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.T) { NewTab_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.W) { CloseActiveTab_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.Add) { ZoomIn_Click(sender, e); e.Handled = true; }
        else if (ctrl && e.Key == VirtualKey.Subtract) { ZoomOut_Click(sender, e); e.Handled = true; }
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
