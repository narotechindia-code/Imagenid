using System.IO;
using System.Text.Json;
using Imagenid.App.Services;
using Imagenid.Core.Assets;
using Imagenid.Core.Export;
using Imagenid.Core.Geometry;
using Imagenid.Core.Layout;
using Imagenid.Core.Model;
using Imagenid.Core.Serialization;
using Imagenid.Core.Storage;

namespace Imagenid.App;

public sealed partial class MainWindow
{
    private void InitializeMcpServer()
    {
        _mcpServer = new ImagenidMcpServer(DispatcherQueue, HandleMcpToolCallAsync);
        _mcpServer.RequireAuth = App.Database.GetPreference("mcp_require_auth", "false") == "true";
        _mcpServer.AuthToken = App.Database.GetPreference("mcp_token", "") ?? "";
        if (string.IsNullOrWhiteSpace(_mcpServer.AuthToken))
        {
            _mcpServer.AuthToken = "imgz_" + Guid.NewGuid().ToString("N");
            App.Database.SetPreference("mcp_token", _mcpServer.AuthToken);
        }

        _mcpServer.StatusChanged += (_, _) => DispatcherQueue.TryEnqueue(UpdateMcpStatusBadge);

        int port = int.TryParse(App.Database.GetPreference("mcp_port", "3847"), out var p) ? p : 3847;
        bool autoStart = App.Database.GetPreference("mcp_autostart", "true") == "true";
        if (autoStart)
        {
            try { _mcpServer.Start(port); }
            catch (Exception ex) { StatusMessage.Text = $"MCP start warning: {ex.Message}"; }
        }
        UpdateMcpStatusBadge();
    }

    private void UpdateMcpStatusBadge()
    {
        if (_mcpServer == null) return;
        StatusMcpBtn.Content = _mcpServer.IsRunning
            ? $"● MCP :{_mcpServer.Port}"
            : "○ MCP Off";
    }

    private async Task<object?> HandleMcpToolCallAsync(string name, JsonElement args)
    {
        static string? GetStr(JsonElement a, string k) => a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static float? GetFlt(JsonElement a, string k) => a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? (float)v.GetDouble() : null;
        static int? GetInt(JsonElement a, string k) => a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
        static bool? GetBool(JsonElement a, string k) => a.TryGetProperty(k, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : null;

        switch (name)
        {
            case "imagenid_status":
                return new
                {
                    app = "Imagenid",
                    version = UpdateService.CurrentVersion,
                    edition = AppPaths.IsPortable ? "portable" : "installed",
                    activeTabId = _activeTab.Id,
                    activeTabTitle = _doc.Metadata.Title,
                    tabCount = _tabs.Count,
                    canvas = new { _doc.Width, _doc.Height, objectCount = _doc.Objects.Count },
                    mcp = new { running = _mcpServer.IsRunning, url = _mcpServer.EndpointUrl, tools = ImagenidMcpServer.Tools.Count }
                };

            case "tab_list":
                return _tabs.Select((t, i) => new
                {
                    index = i,
                    id = t.Id,
                    title = t.Document.Metadata.Title,
                    width = t.Document.Width,
                    height = t.Document.Height,
                    dirty = t.IsDirty,
                    active = t.Id == _activeTab.Id
                }).ToArray();

            case "tab_new":
            {
                int w = Math.Clamp(GetInt(args, "width") ?? 1080, 64, 8192);
                int h = Math.Clamp(GetInt(args, "height") ?? 1080, 64, 8192);
                var title = GetStr(args, "title") ?? $"Untitled {_tabs.Count + 1}";
                var useTemplate = GetBool(args, "template") == true;
                var doc = useTemplate ? ProjectDocument.CreateDefault(w, h, title) : ProjectDocument.CreateBlank(w, h, title);
                if (GetBool(args, "transparent") == true) doc.Background.IsTransparent = true;
                var tab = AddNewTab(doc, null);
                return new { id = tab.Id, title = tab.Document.Metadata.Title, width = w, height = h };
            }

            case "tab_switch":
            {
                var tid = GetStr(args, "tabId");
                var idx = GetInt(args, "index");
                DocumentTab? target = !string.IsNullOrEmpty(tid)
                    ? _tabs.FirstOrDefault(t => t.Id == tid)
                    : (idx is >= 0 && idx.Value < _tabs.Count ? _tabs[idx.Value] : null);
                if (target == null) throw new InvalidOperationException("Tab not found.");
                SwitchToTab(target);
                return new { switchedTo = target.Id, title = target.Document.Metadata.Title };
            }

            case "tab_rename":
            {
                var newTitle = GetStr(args, "title") ?? throw new InvalidOperationException("title is required");
                var tid = GetStr(args, "tabId");
                var target = !string.IsNullOrEmpty(tid) ? _tabs.FirstOrDefault(t => t.Id == tid) : _activeTab;
                if (target == null) throw new InvalidOperationException("Tab not found.");
                target.Document.Metadata.Title = newTitle;
                RebuildTabsStrip();
                UpdateTitle();
                return new { id = target.Id, title = newTitle };
            }

            case "tab_close":
            {
                var tid = GetStr(args, "tabId");
                var target = !string.IsNullOrEmpty(tid) ? _tabs.FirstOrDefault(t => t.Id == tid) : _activeTab;
                if (target == null) throw new InvalidOperationException("Tab not found.");
                CloseTab(target);
                return new { closed = target.Id, remainingTabs = _tabs.Count };
            }

            case "document_get":
                return JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(_doc, DocumentJson.Options));

            case "document_open":
            {
                var p = GetStr(args, "path") ?? throw new InvalidOperationException("path is required");
                if (!File.Exists(p)) throw new FileNotFoundException("File not found", p);
                LoadFileByPath(p, openInNewTab: GetBool(args, "newTab") == true);
                return new { tabId = _activeTab.Id, title = _doc.Metadata.Title, _doc.Width, _doc.Height };
            }

            case "document_save":
            {
                var p = GetStr(args, "path") ?? _currentFilePath ?? throw new InvalidOperationException("path is required for unsaved document");
                SaveToPath(p);
                return new { saved = p };
            }

            case "document_resize":
            {
                _doc.Width = Math.Clamp(GetInt(args, "width") ?? _doc.Width, 64, 8192);
                _doc.Height = Math.Clamp(GetInt(args, "height") ?? _doc.Height, 64, 8192);
                CommitChange("MCP resize canvas");
                RefreshAll();
                CanvasControl.FitCanvas();
                return new { _doc.Width, _doc.Height };
            }

            case "document_set_background":
            {
                if (GetBool(args, "transparent") is bool tr) _doc.Background.IsTransparent = tr;
                if (GetStr(args, "colorHex") is string hex)
                {
                    _doc.Background.IsTransparent = false;
                    _doc.Background.ImageAssetId = null;
                    _doc.Background.Fill = BrushDefinition.SolidHex(hex);
                }
                if (GetStr(args, "gradientKind") is string gk)
                {
                    _doc.Background.IsTransparent = false;
                    _doc.Background.ImageAssetId = null;
                    var stops = new List<GradientStop>();
                    if (args.TryGetProperty("stops", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var s in arr.EnumerateArray())
                            stops.Add(new GradientStop(GetFlt(s, "offset") ?? 0f, ColorRgba.FromHex(GetStr(s, "colorHex") ?? "#FFFFFF")));
                    }
                    if (stops.Count < 2)
                        stops = [new(0f, ColorRgba.FromHex("#1E3A8A")), new(1f, ColorRgba.FromHex("#7C3AED"))];
                    _doc.Background.Fill = new BrushDefinition
                    {
                        Kind = gk == "RadialGradient" ? BrushKind.RadialGradient : BrushKind.LinearGradient,
                        GradientAngleDegrees = GetFlt(args, "gradientAngle") ?? 135f,
                        Stops = stops
                    };
                }
                CommitChange("MCP background");
                RefreshAll();
                return new { ok = true };
            }

            case "document_set_effects":
            {
                var fx = _doc.Effects;
                if (GetFlt(args, "rotation") is float rot) fx.RotationDegrees = rot;
                if (GetFlt(args, "brightness") is float b) fx.Brightness = b;
                if (GetFlt(args, "contrast") is float c) fx.Contrast = c;
                if (GetFlt(args, "saturation") is float s) fx.Saturation = s;
                if (GetFlt(args, "hue") is float h) fx.Hue = h;
                if (GetFlt(args, "temperature") is float tm) fx.Temperature = tm;
                if (GetFlt(args, "exposure") is float ex) fx.Exposure = ex;
                if (GetBool(args, "vignetteEnabled") is bool ve) fx.VignetteEnabled = ve;
                if (GetFlt(args, "vignetteIntensity") is float vi) fx.VignetteIntensity = vi;
                if (GetBool(args, "noiseEnabled") is bool ne) fx.NoiseEnabled = ne;
                if (GetFlt(args, "noiseOpacity") is float no) fx.NoiseOpacity = no;
                if (GetBool(args, "stripesEnabled") is bool se) fx.StripesEnabled = se;
                if (GetFlt(args, "stripesOpacity") is float so) fx.StripesOpacity = so;
                if (GetStr(args, "preset") is string pr && Enum.TryParse<ImageFilterPreset>(pr, true, out var fp)) fx.Preset = fp;
                CommitChange("MCP canvas effects");
                RefreshAll();
                return new { ok = true };
            }

            case "document_export":
            {
                var p = GetStr(args, "path") ?? throw new InvalidOperationException("path is required");
                var fmtStr = (GetStr(args, "format") ?? Path.GetExtension(p).TrimStart('.')).ToLowerInvariant();
                var fmt = fmtStr switch
                {
                    "jpg" or "jpeg" => ExportImageFormat.Jpeg,
                    "webp" => ExportImageFormat.WebP,
                    _ => ExportImageFormat.Png
                };
                var opts = new ExportOptions
                {
                    Format = fmt,
                    Width = GetInt(args, "width") ?? _doc.Width,
                    Height = GetInt(args, "height") ?? _doc.Height,
                    Quality = GetInt(args, "quality") ?? 95,
                    TransparentBackground = GetBool(args, "transparent") ?? _doc.Background.IsTransparent
                };
                ProjectExporter.ExportToFile(_doc, opts, p);
                return new { exported = p, opts.Width, opts.Height, format = fmt.ToString() };
            }

            case "document_screenshot":
            {
                int max = Math.Clamp(GetInt(args, "maxSize") ?? 960, 128, 2048);
                var bytes = ProjectExporter.RenderThumbnailPng(_doc, max);
                var outPath = Path.Combine(AppPaths.LogsDir, $"mcp_preview_{DateTime.Now:HHmmss_fff}.png");
                File.WriteAllBytes(outPath, bytes);
                return new
                {
                    path = outPath,
                    bytes = bytes.Length,
                    base64 = GetBool(args, "includeBase64") == true ? Convert.ToBase64String(bytes) : null
                };
            }

            case "object_list":
                return _doc.Objects.Select((o, i) => new
                {
                    index = i, o.Id, o.Name, type = o.ObjectType.ToString(),
                    o.X, o.Y, o.Width, o.Height, o.Rotation, o.Visible, o.Locked, o.Opacity
                }).ToArray();

            case "object_get":
            {
                var id = GetStr(args, "id") ?? throw new InvalidOperationException("id is required");
                var o = _doc.FindObjectById(id) ?? throw new InvalidOperationException("Object not found");
                return JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize<SceneObject>(o, DocumentJson.Options));
            }

            case "object_add_text":
            {
                var txt = new TextObject
                {
                    Name = GetStr(args, "name") ?? "Text",
                    Text = GetStr(args, "text") ?? "New Text",
                    X = GetFlt(args, "x") ?? _doc.Width * 0.5f,
                    Y = GetFlt(args, "y") ?? _doc.Height * 0.5f,
                    FontSize = GetFlt(args, "fontSize") ?? 72f,
                    FontFamily = GetStr(args, "fontFamily") ?? "Segoe UI",
                    Bold = GetBool(args, "bold") ?? true,
                    Italic = GetBool(args, "italic") ?? false,
                    Underline = GetBool(args, "underline") ?? false,
                    AllCaps = GetBool(args, "allCaps") ?? false,
                    LetterSpacing = GetFlt(args, "letterSpacing") ?? 0f,
                    CurveAngleDegrees = GetFlt(args, "curveAngle") ?? 0f,
                    Fill = BrushDefinition.SolidHex(GetStr(args, "colorHex") ?? "#FFFFFF"),
                    MaxWidth = _doc.Width * 0.85f,
                    Width = _doc.Width * 0.65f,
                    Height = 120
                };
                if (GetFlt(args, "strokeWidth") is float sw && sw > 0)
                    txt.Stroke = new StrokeEffect { Enabled = true, Width = sw, Fill = BrushDefinition.SolidHex(GetStr(args, "strokeColorHex") ?? "#000000") };
                if (GetBool(args, "shadowEnabled") == true)
                    txt.Shadow = new ShadowEffect { Enabled = true, BlurRadius = 16, OffsetY = 6, Color = new ColorRgba(0, 0, 0, 180) };
                if (GetBool(args, "threeDEnabled") == true)
                    txt.ThreeD = new ThreeDSettings { Enabled = true, Depth = GetFlt(args, "threeDDepth") ?? 16f, LightingEnabled = true };
                _doc.Objects.Add(txt);
                SelectSingle(txt.Id);
                CommitChange("MCP add text");
                RefreshAll();
                return new { id = txt.Id, txt.Name };
            }

            case "object_add_shape":
            {
                var kindStr = GetStr(args, "kind") ?? "RoundedRectangle";
                var kind = Enum.TryParse<ShapeKind>(kindStr, true, out var sk) ? sk : ShapeKind.RoundedRectangle;
                var sh = new ShapeObject
                {
                    Name = GetStr(args, "name") ?? kind.ToString(),
                    Kind = kind,
                    X = GetFlt(args, "x") ?? _doc.Width * 0.5f,
                    Y = GetFlt(args, "y") ?? _doc.Height * 0.5f,
                    Width = GetFlt(args, "width") ?? 260f,
                    Height = GetFlt(args, "height") ?? 200f,
                    CornerRadius = GetFlt(args, "cornerRadius") ?? 20f,
                    PolygonSides = GetInt(args, "polygonSides") ?? 6,
                    Fill = BrushDefinition.SolidHex(GetStr(args, "fillHex") ?? "#3B82F6")
                };
                if (GetFlt(args, "strokeWidth") is float sw && sw > 0)
                    sh.Stroke = new StrokeEffect { Enabled = true, Width = sw, Fill = BrushDefinition.SolidHex(GetStr(args, "strokeColorHex") ?? "#FFFFFF") };
                _doc.Objects.Add(sh);
                SelectSingle(sh.Id);
                CommitChange("MCP add shape");
                RefreshAll();
                return new { id = sh.Id, kind = kind.ToString() };
            }

            case "object_add_sticker":
            {
                var sid = GetStr(args, "stickerId");
                var emoji = GetStr(args, "emoji");
                var def = !string.IsNullOrEmpty(sid) ? BuiltInCatalog.Stickers.FirstOrDefault(x => x.Id == sid) : null;
                float size = GetFlt(args, "size") ?? 200f;
                var st = new StickerObject
                {
                    Name = def?.Name ?? (emoji != null ? $"Emoji {emoji}" : "Sticker"),
                    StickerId = def?.Id ?? "",
                    SvgContent = def?.SvgContent,
                    EmojiText = emoji,
                    X = GetFlt(args, "x") ?? _doc.Width * 0.5f,
                    Y = GetFlt(args, "y") ?? _doc.Height * 0.5f,
                    Width = size,
                    Height = size
                };
                _doc.Objects.Add(st);
                SelectSingle(st.Id);
                CommitChange("MCP add sticker");
                RefreshAll();
                return new { id = st.Id };
            }

            case "object_add_image":
            {
                var p = GetStr(args, "path") ?? throw new InvalidOperationException("path is required");
                if (!File.Exists(p)) throw new FileNotFoundException("Image not found", p);
                var tid = GetStr(args, "tabId");
                if (!string.IsNullOrEmpty(tid) && _tabs.FirstOrDefault(t => t.Id == tid) is DocumentTab tt) SwitchToTab(tt);
                var bytes = File.ReadAllBytes(p);
                AddImageFromBytes(bytes, Path.GetFileName(p), GetFlt(args, "x"), GetFlt(args, "y"), GetFlt(args, "width"), GetFlt(args, "height"));
                var added = _doc.Objects[^1];
                return new { id = added.Id, tabId = _activeTab.Id };
            }

            case "object_add_image_url":
            {
                var url = GetStr(args, "url") ?? throw new InvalidOperationException("url is required");
                var bytes = await ImageSearchService.DownloadImageBytesAsync(url);
                if (GetBool(args, "newTab") == true)
                {
                    AddNewTab(ProjectDocument.CreateBlank(_doc.Width, _doc.Height, GetStr(args, "name") ?? "Web Image"), null);
                }
                else if (GetStr(args, "tabId") is string tid && _tabs.FirstOrDefault(t => t.Id == tid) is DocumentTab tt)
                {
                    SwitchToTab(tt);
                }
                AddImageFromBytes(bytes, (GetStr(args, "name") ?? "web_image") + ".png");
                return new { id = _doc.Objects[^1].Id, tabId = _activeTab.Id };
            }

            case "object_update":
            {
                var id = GetStr(args, "id") ?? throw new InvalidOperationException("id is required");
                var o = _doc.FindObjectById(id) ?? throw new InvalidOperationException("Object not found");
                if (GetStr(args, "name") is string nm) o.Name = nm;
                if (GetFlt(args, "x") is float x) o.X = x;
                if (GetFlt(args, "y") is float y) o.Y = y;
                if (GetFlt(args, "width") is float w) o.Width = w;
                if (GetFlt(args, "height") is float h) o.Height = h;
                if (GetFlt(args, "rotation") is float r) o.Rotation = r;
                if (GetFlt(args, "opacity") is float op) o.Opacity = Math.Clamp(op, 0f, 1f);
                if (GetBool(args, "visible") is bool vis) o.Visible = vis;
                if (GetBool(args, "locked") is bool lk) o.Locked = lk;
                if (GetBool(args, "threeDEnabled") is bool td) o.ThreeD.Enabled = td;
                if (GetFlt(args, "threeDDepth") is float dd) o.ThreeD.Depth = dd;
                if (o is TextObject to)
                {
                    if (GetStr(args, "text") is string tv) to.Text = tv;
                    if (GetFlt(args, "fontSize") is float fs) to.FontSize = fs;
                    if (GetStr(args, "fontFamily") is string ff) to.FontFamily = ff;
                    if (GetStr(args, "colorHex") is string ch) to.Fill = BrushDefinition.SolidHex(ch);
                    if (GetFlt(args, "curveAngle") is float ca) to.CurveAngleDegrees = ca;
                }
                else if (o is ShapeObject so && GetStr(args, "colorHex") is string sch)
                {
                    so.Fill = BrushDefinition.SolidHex(sch);
                }
                CommitChange("MCP update object");
                RefreshAll();
                return new { ok = true, id = o.Id };
            }

            case "object_delete":
            {
                var id = GetStr(args, "id") ?? throw new InvalidOperationException("id is required");
                _doc.RemoveObjectById(id);
                CanvasControl.SelectedIds.Remove(id);
                CommitChange("MCP delete object");
                RefreshAll();
                return new { deleted = id };
            }

            case "object_duplicate":
            {
                var id = GetStr(args, "id") ?? throw new InvalidOperationException("id is required");
                var o = _doc.FindObjectById(id) ?? throw new InvalidOperationException("Object not found");
                var copy = o.CloneWithNewIds();
                copy.X += 28; copy.Y += 28;
                _doc.Objects.Add(copy);
                SelectSingle(copy.Id);
                CommitChange("MCP duplicate");
                RefreshAll();
                return new { id = copy.Id };
            }

            case "object_reorder":
            {
                var id = GetStr(args, "id") ?? throw new InvalidOperationException("id is required");
                var act = GetStr(args, "action") ?? "front";
                var o = _doc.FindObjectById(id) ?? throw new InvalidOperationException("Object not found");
                int idx = _doc.Objects.IndexOf(o);
                if (idx >= 0)
                {
                    _doc.Objects.RemoveAt(idx);
                    int target = act switch
                    {
                        "back" => 0,
                        "forward" => Math.Min(_doc.Objects.Count, idx + 1),
                        "backward" => Math.Max(0, idx - 1),
                        _ => _doc.Objects.Count
                    };
                    _doc.Objects.Insert(target, o);
                    CommitChange("MCP reorder");
                    RefreshAll();
                }
                return new { ok = true };
            }

            case "object_select":
            {
                CanvasControl.SelectedIds.Clear();
                if (args.TryGetProperty("ids", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                        if (el.GetString() is string sid) CanvasControl.SelectedIds.Add(sid);
                }
                SyncLayerSelectionFromCanvas();
                RebuildInspector();
                CanvasControl.InvalidateCanvas();
                return new { selected = CanvasControl.SelectedIds.ToArray() };
            }

            case "object_align":
            {
                var id = GetStr(args, "id") ?? throw new InvalidOperationException("id is required");
                var al = GetStr(args, "alignment") ?? "centerH";
                var o = _doc.FindObjectById(id) ?? throw new InvalidOperationException("Object not found");
                switch (al)
                {
                    case "left": o.X = o.Width * 0.5f; break;
                    case "right": o.X = _doc.Width - o.Width * 0.5f; break;
                    case "top": o.Y = o.Height * 0.5f; break;
                    case "bottom": o.Y = _doc.Height - o.Height * 0.5f; break;
                    case "centerV": o.Y = _doc.Height * 0.5f; break;
                    default: o.X = _doc.Width * 0.5f; break;
                }
                CommitChange("MCP align");
                RefreshAll();
                return new { ok = true, o.X, o.Y };
            }

            case "image_remove_background":
            {
                var id = GetStr(args, "id") ?? throw new InvalidOperationException("id is required");
                if (_doc.FindObjectById(id) is not ImageObject img) throw new InvalidOperationException("Image object not found");
                img.ChromaKey.Enabled = GetBool(args, "enabled") ?? true;
                if (GetStr(args, "targetColorHex") is string hex) img.ChromaKey.TargetColor = ColorRgba.FromHex(hex);
                if (GetFlt(args, "tolerance") is float tol) img.ChromaKey.Tolerance = tol;
                if (GetFlt(args, "smoothEdge") is float sm) img.ChromaKey.SmoothEdge = sm;
                if (GetBool(args, "spillSuppression") is bool sp) img.ChromaKey.SpillSuppression = sp;
                CanvasControl.Renderer.InvalidateObjectCache(img.Id);
                CommitChange("MCP remove background");
                RefreshAll();
                return new { ok = true };
            }

            case "drawing_add_stroke":
            {
                var drawObj = _doc.Objects.OfType<DrawingObject>().LastOrDefault();
                if (drawObj == null)
                {
                    drawObj = new DrawingObject { Name = "Drawing", X = _doc.Width * 0.5f, Y = _doc.Height * 0.5f, Width = _doc.Width, Height = _doc.Height };
                    _doc.Objects.Add(drawObj);
                }
                var pts = new List<Point2D>();
                foreach (var p in args.GetProperty("points").EnumerateArray())
                    pts.Add(new Point2D(GetFlt(p, "x") ?? 0, GetFlt(p, "y") ?? 0));
                var mode = Enum.TryParse<DrawingPenMode>(GetStr(args, "mode") ?? "Pen", true, out var dm) ? dm : DrawingPenMode.Pen;
                drawObj.Strokes.Add(new DrawingStroke
                {
                    Mode = mode,
                    Color = ColorRgba.FromHex(GetStr(args, "colorHex") ?? "#38BDF8"),
                    Width = GetFlt(args, "width") ?? 8f,
                    Opacity = GetFlt(args, "opacity") ?? 1f,
                    Points = pts
                });
                CommitChange("MCP add stroke");
                RefreshAll();
                return new { drawingId = drawObj.Id, strokeCount = drawObj.Strokes.Count };
            }

            case "history_undo":
                Undo_Click(this, new Microsoft.UI.Xaml.RoutedEventArgs());
                return new { ok = true };

            case "history_redo":
                Redo_Click(this, new Microsoft.UI.Xaml.RoutedEventArgs());
                return new { ok = true };

            case "search_images":
            {
                var q = GetStr(args, "query") ?? "";
                var lim = GetInt(args, "limit") ?? 10;
                var (items, provider) = await ImageSearchService.SearchAsync(q, lim);
                return new { provider, count = items.Count, results = items };
            }

            case "object_boolean_op":
            {
                var shapes = new List<ShapeObject>();
                foreach (var el in args.GetProperty("ids").EnumerateArray())
                    if (el.GetString() is string sid && _doc.FindObjectById(sid) is ShapeObject sh) shapes.Add(sh);
                var opStr = GetStr(args, "op") ?? "Union";
                var op = Enum.TryParse<BooleanShapeOp>(opStr, true, out var parsed) ? parsed : BooleanShapeOp.Union;
                var combined = ShapeBooleanOps.Combine(shapes, op) ?? throw new InvalidOperationException("Boolean op requires 2+ valid shapes.");
                foreach (var sh in shapes) _doc.RemoveObjectById(sh.Id);
                _doc.Objects.Add(combined);
                SelectSingle(combined.Id);
                CommitChange($"MCP {op} shapes");
                RefreshAll();
                return new { id = combined.Id, op = op.ToString() };
            }

            case "object_copy_style":
            {
                var src = _doc.FindObjectById(GetStr(args, "sourceId") ?? "") ?? throw new InvalidOperationException("sourceId not found");
                var dst = _doc.FindObjectById(GetStr(args, "targetId") ?? "") ?? throw new InvalidOperationException("targetId not found");
                ApplyCopiedStyle(src, dst, copyTextProps: true);
                CommitChange("MCP copy style");
                RefreshAll();
                return new { ok = true };
            }

            case "document_magic_resize":
            {
                int w = Math.Clamp(GetInt(args, "width") ?? _doc.Width, 64, 8192);
                int h = Math.Clamp(GetInt(args, "height") ?? _doc.Height, 64, 8192);
                MagicResizer.ResizeWithReflow(_doc, w, h, true);
                CommitChange("MCP magic resize");
                RefreshAll();
                CanvasControl.FitCanvas();
                return new { _doc.Width, _doc.Height };
            }

            case "document_find_replace_text":
            {
                var find = GetStr(args, "find") ?? "";
                var replace = GetStr(args, "replace") ?? "";
                bool mc = GetBool(args, "matchCase") == true;
                int changed = ReplaceTextAcrossDocument(find, replace, mc);
                return new { replacedLayers = changed };
            }

            case "document_batch_export":
            {
                var folder = GetStr(args, "folder") ?? throw new InvalidOperationException("folder is required");
                Directory.CreateDirectory(folder);
                var fmtStr = (GetStr(args, "format") ?? "png").ToLowerInvariant();
                var fmt = fmtStr switch { "jpg" or "jpeg" => ExportImageFormat.Jpeg, "webp" => ExportImageFormat.WebP, _ => ExportImageFormat.Png };
                string ext = fmt switch { ExportImageFormat.Jpeg => ".jpg", ExportImageFormat.WebP => ".webp", _ => ".png" };
                (string Name, int W, int H)[] sizes = [("square", 1080, 1080), ("landscape", 1920, 1080), ("story", 1080, 1920), ("portrait", 1080, 1350)];
                var files = new List<string>();
                foreach (var (sn, w, h) in sizes)
                {
                    var d = MagicResizer.CloneAndReflow(_doc, w, h, sn);
                    var p = Path.Combine(folder, $"{_doc.Metadata.Title}_{sn}{ext}");
                    ProjectExporter.ExportToFile(d, new ExportOptions { Format = fmt, Width = w, Height = h, Quality = 92 }, p);
                    files.Add(p);
                }
                return new { exported = files };
            }

            case "text_style_save":
            {
                if (_doc.FindObjectById(GetStr(args, "id") ?? "") is not TextObject txt) throw new InvalidOperationException("Text object not found");
                var nameStr = GetStr(args, "name") ?? "Custom Style";
                var json = JsonSerializer.Serialize<SceneObject>(txt, DocumentJson.CompactOptions);
                App.Database.SaveTextStyle(new SavedTextStyleItem(Guid.NewGuid().ToString("N")[..10], nameStr, json, DateTime.UtcNow));
                return new { saved = nameStr };
            }

            default:
                throw new InvalidOperationException($"Unknown MCP tool: {name}");
        }
    }
}
