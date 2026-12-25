using System.Runtime.InteropServices.WindowsRuntime;
using Imagenid.Core.Model;
using Imagenid.Core.Rendering;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using Windows.Foundation;
using Windows.System;

namespace Imagenid.App.Controls;

public enum EditorTool
{
    Select,
    Draw,
    Perspective,
    Pan
}

public enum HandleKind
{
    None,
    Body,
    TopLeft,
    TopRight,
    BottomRight,
    BottomLeft,
    RightSide,
    BottomSide,
    Rotate,
    PerspTL,
    PerspTR,
    PerspBR,
    PerspBL
}

public sealed class SkiaCanvasControl : Grid
{
    private readonly Image _imageView;
    private WriteableBitmap? _bitmap;
    private int _bitmapW;
    private int _bitmapH;

    public SceneRenderer Renderer { get; } = new();
    public ProjectDocument Document { get; set; } = ProjectDocument.CreateDefault();
    public HashSet<string> SelectedIds { get; } = [];
    public EditorTool ActiveTool { get; set; } = EditorTool.Select;
    public string? ActivePerspectiveObjectId { get; set; }
    public bool IsDarkWorkspace { get; set; } = true;

    // Drawing brush settings
    public DrawingPenMode BrushMode { get; set; } = DrawingPenMode.Pen;
    public ColorRgba BrushColor { get; set; } = ColorRgba.FromHex("#38BDF8");
    public float BrushWidth { get; set; } = 10f;
    public float BrushBlur { get; set; } = 0f;
    public bool BrushFilled { get; set; }
    public float BrushOpacity { get; set; } = 1f;

    // Viewport state
    public float Zoom { get; private set; } = 0.65f;
    public float PanX { get; private set; }
    public float PanY { get; private set; }

    // Interaction state
    private bool _spaceHeld;
    private bool _isPanning;
    private Point _lastPointerView;
    private HandleKind _dragHandle = HandleKind.None;
    private SceneObject? _dragObject;
    private float _startObjX, _startObjY, _startObjW, _startObjH, _startObjRot, _startTextSize, _startMaxW;
    private Point2D _startDocPt = new();
    private float _startAngle;
    private SKRect? _marqueeRect;
    private readonly List<SnapGuide> _activeGuides = [];
    private DrawingObject? _activeDrawingObj;
    private DrawingStroke? _activeStroke;
    private bool _dirtyDuringDrag;

    // Events
    public event EventHandler? SelectionChanged;
    public event EventHandler<string>? DocumentMutated;
    public event EventHandler<TextObject>? TextDoubleClicked;
    public event EventHandler? ViewportChanged;
    public event EventHandler<Point2D>? PointerDocMoved;
    public event EventHandler<(SceneObject? Object, Point ViewPoint)>? ContextMenuRequested;

    private DateTime _lastClickTime = DateTime.MinValue;
    private string? _lastClickId;

    public SkiaCanvasControl()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        IsTabStop = true;
        AllowFocusOnInteraction = true;

        _imageView = new Image
        {
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        Children.Add(_imageView);

        SizeChanged += (_, _) =>
        {
            EnsureBitmap();
            if (MathF.Abs(PanX) < 0.01f && MathF.Abs(PanY) < 0.01f && ActualWidth > 40)
                FitCanvas();
            else
                InvalidateCanvas();
        };

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCanceled += OnPointerReleased;
        PointerWheelChanged += OnPointerWheelChanged;
        KeyDown += (_, e) => { if (e.Key == VirtualKey.Space) _spaceHeld = true; };
        KeyUp += (_, e) => { if (e.Key == VirtualKey.Space) _spaceHeld = false; };
    }

    public void SetSpacePan(bool active) => _spaceHeld = active;

    public (float Zoom, float PanX, float PanY) GetViewportState() => (Zoom, PanX, PanY);
    public void RestoreViewportState(float zoom, float panX, float panY)
    {
        Zoom = Math.Clamp(zoom, 0.08f, 8f);
        PanX = panX;
        PanY = panY;
        ViewportChanged?.Invoke(this, EventArgs.Empty);
        InvalidateCanvas();
    }

    public void SetZoom(float zoom, Point? anchorView = null)
    {
        float newZoom = Math.Clamp(zoom, 0.08f, 8f);
        if (anchorView is Point ap)
        {
            var docPt = ViewToDoc(ap);
            Zoom = newZoom;
            PanX = (float)ap.X - docPt.X * Zoom;
            PanY = (float)ap.Y - docPt.Y * Zoom;
        }
        else
        {
            var cx = (float)(ActualWidth * 0.5);
            var cy = (float)(ActualHeight * 0.5);
            var docPt = ViewToDoc(new Point(cx, cy));
            Zoom = newZoom;
            PanX = cx - docPt.X * Zoom;
            PanY = cy - docPt.Y * Zoom;
        }
        ViewportChanged?.Invoke(this, EventArgs.Empty);
        InvalidateCanvas();
    }

    public void FitCanvas()
    {
        if (ActualWidth < 40 || ActualHeight < 40) return;
        float pad = 56f;
        float sx = ((float)ActualWidth - pad * 2) / Math.Max(1, Document.Width);
        float sy = ((float)ActualHeight - pad * 2) / Math.Max(1, Document.Height);
        Zoom = Math.Clamp(Math.Min(sx, sy), 0.1f, 4f);
        PanX = ((float)ActualWidth - Document.Width * Zoom) * 0.5f;
        PanY = ((float)ActualHeight - Document.Height * Zoom) * 0.5f;
        ViewportChanged?.Invoke(this, EventArgs.Empty);
        InvalidateCanvas();
    }

    public void ZoomToActualSize()
    {
        if (ActualWidth < 40 || ActualHeight < 40) return;
        Zoom = 1f;
        PanX = ((float)ActualWidth - Document.Width) * 0.5f;
        PanY = ((float)ActualHeight - Document.Height) * 0.5f;
        ViewportChanged?.Invoke(this, EventArgs.Empty);
        InvalidateCanvas();
    }

    public void InvalidateCanvas()
    {
        EnsureBitmap();
        if (_bitmap == null || _bitmapW <= 0 || _bitmapH <= 0) return;

        using var stream = _bitmap.PixelBuffer.AsStream();
        var info = new SKImageInfo(_bitmapW, _bitmapH, SKColorType.Bgra8888, SKAlphaType.Premul);
        var buffer = new byte[_bitmapW * _bitmapH * 4];

        var handle = System.Runtime.InteropServices.GCHandle.Alloc(buffer, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            using var surface = SKSurface.Create(info, handle.AddrOfPinnedObject(), _bitmapW * 4);
            var canvas = surface.Canvas;

            // Studio backdrop around the document canvas
            canvas.Clear(IsDarkWorkspace ? new SKColor(28, 30, 36) : new SKColor(226, 230, 238));

            canvas.Save();
            canvas.Translate(PanX, PanY);
            canvas.Scale(Zoom, Zoom);

            // Soft document shadow
            using (var docShadow = new SKPaint
            {
                Color = new SKColor(0, 0, 0, IsDarkWorkspace ? (byte)135 : (byte)55),
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 18f / Math.Max(0.2f, Zoom))
            })
            {
                canvas.DrawRect(SKRect.Create(0, 6f / Zoom, Document.Width, Document.Height), docShadow);
            }

            Renderer.RenderDocument(canvas, Document, new RenderOptions
            {
                IsExport = false,
                ShowCheckerboard = true,
                SelectedIds = SelectedIds,
                ActivePerspectiveObjectId = ActivePerspectiveObjectId,
                MarqueeSelection = _marqueeRect,
                ActiveGuides = _activeGuides,
                ViewportZoom = Zoom
            });

            // Thin crisp document border
            using (var border = new SKPaint
            {
                Color = IsDarkWorkspace ? new SKColor(255, 255, 255, 38) : new SKColor(15, 23, 42, 42),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1f / Math.Max(0.15f, Zoom)
            })
            {
                canvas.DrawRect(SKRect.Create(0, 0, Document.Width, Document.Height), border);
            }

            canvas.Restore();
        }
        finally
        {
            handle.Free();
        }

        stream.Position = 0;
        stream.Write(buffer, 0, buffer.Length);
        _bitmap.Invalidate();
    }

    private void EnsureBitmap()
    {
        int w = Math.Max(1, (int)Math.Ceiling(ActualWidth));
        int h = Math.Max(1, (int)Math.Ceiling(ActualHeight));
        if (_bitmap != null && _bitmapW == w && _bitmapH == h) return;

        _bitmapW = w;
        _bitmapH = h;
        _bitmap = new WriteableBitmap(w, h);
        _imageView.Source = _bitmap;
    }

    public SKPoint ViewToDoc(Point p) => new(((float)p.X - PanX) / Zoom, ((float)p.Y - PanY) / Zoom);

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        Focus(FocusState.Pointer);
        var pt = e.GetCurrentPoint(this);
        _lastPointerView = pt.Position;
        var docPt = ViewToDoc(pt.Position);
        _startDocPt = new Point2D(docPt.X, docPt.Y);
        _dirtyDuringDrag = false;
        _activeGuides.Clear();

        if (pt.Properties.IsRightButtonPressed)
        {
            var rHit = HitTestTopObject(docPt);
            if (rHit != null && !SelectedIds.Contains(rHit.Id))
            {
                SelectedIds.Clear();
                SelectedIds.Add(rHit.Id);
                SelectionChanged?.Invoke(this, EventArgs.Empty);
                InvalidateCanvas();
            }
            ContextMenuRequested?.Invoke(this, (rHit, pt.Position));
            e.Handled = true;
            return;
        }

        if (pt.Properties.IsMiddleButtonPressed || _spaceHeld || ActiveTool == EditorTool.Pan)
        {
            _isPanning = true;
            CapturePointer(e.Pointer);
            return;
        }

        if (ActiveTool == EditorTool.Draw)
        {
            StartDrawingStroke(pt, docPt);
            CapturePointer(e.Pointer);
            return;
        }

        if (ActiveTool == EditorTool.Perspective && !string.IsNullOrEmpty(ActivePerspectiveObjectId))
        {
            var perspObj = Document.FindObjectById(ActivePerspectiveObjectId);
            if (perspObj != null)
            {
                var h = HitTestPerspectiveHandle(perspObj, docPt);
                if (h != HandleKind.None)
                {
                    _dragHandle = h;
                    _dragObject = perspObj;
                    CapturePointer(e.Pointer);
                    return;
                }
            }
        }

        // Standard Select/Transform
        if (SelectedIds.Count == 1)
        {
            var single = Document.FindObjectById(SelectedIds.First());
            if (single != null && !single.Locked)
            {
                var h = HitTestHandle(single, docPt);
                if (h != HandleKind.None && h != HandleKind.Body)
                {
                    BeginObjectDrag(single, h, docPt);
                    CapturePointer(e.Pointer);
                    return;
                }
            }
        }

        var hit = HitTestTopObject(docPt);
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        if (hit != null)
        {
            // Double-click text detection
            var now = DateTime.UtcNow;
            if (hit is TextObject txt && _lastClickId == hit.Id && (now - _lastClickTime).TotalMilliseconds < 420)
            {
                TextDoubleClicked?.Invoke(this, txt);
                _lastClickId = null;
                return;
            }
            _lastClickId = hit.Id;
            _lastClickTime = now;

            if (shift)
            {
                if (!SelectedIds.Add(hit.Id)) SelectedIds.Remove(hit.Id);
                SelectionChanged?.Invoke(this, EventArgs.Empty);
                InvalidateCanvas();
                return;
            }

            if (!SelectedIds.Contains(hit.Id))
            {
                SelectedIds.Clear();
                SelectedIds.Add(hit.Id);
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }

            if (!hit.Locked)
            {
                BeginObjectDrag(hit, HandleKind.Body, docPt);
                CapturePointer(e.Pointer);
            }
            InvalidateCanvas();
        }
        else
        {
            if (!shift)
            {
                SelectedIds.Clear();
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
            _marqueeRect = SKRect.Create(docPt.X, docPt.Y, 0, 0);
            CapturePointer(e.Pointer);
            InvalidateCanvas();
        }
    }

    private void BeginObjectDrag(SceneObject obj, HandleKind handle, SKPoint docPt)
    {
        _dragObject = obj;
        _dragHandle = handle;
        _startObjX = obj.X;
        _startObjY = obj.Y;
        _startObjW = obj.Width;
        _startObjH = obj.Height;
        _startObjRot = obj.Rotation;
        if (obj is TextObject t)
        {
            _startTextSize = t.FontSize;
            _startMaxW = t.MaxWidth;
        }
        _startAngle = MathF.Atan2(docPt.Y - obj.Y, docPt.X - obj.X) * 180f / MathF.PI;
    }

    private void StartDrawingStroke(PointerPoint pt, SKPoint docPt)
    {
        _activeDrawingObj ??= Document.Objects.OfType<DrawingObject>().LastOrDefault(d => !d.Locked && d.Visible);
        if (_activeDrawingObj == null)
        {
            _activeDrawingObj = new DrawingObject
            {
                Name = "Drawing",
                X = Document.Width * 0.5f,
                Y = Document.Height * 0.5f,
                Width = Document.Width,
                Height = Document.Height
            };
            Document.Objects.Add(_activeDrawingObj);
            SelectedIds.Clear();
            SelectedIds.Add(_activeDrawingObj.Id);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        _activeStroke = new DrawingStroke
        {
            Mode = BrushMode,
            Color = BrushColor.Clone(),
            Width = BrushWidth,
            BlurRadius = BrushBlur,
            Filled = BrushFilled,
            Opacity = BrushOpacity,
            Points = [new Point2D(docPt.X, docPt.Y)],
            Pressures = [pt.Properties.Pressure > 0 ? pt.Properties.Pressure : 1f]
        };
        _activeDrawingObj.Strokes.Add(_activeStroke);
        _dirtyDuringDrag = true;
        InvalidateCanvas();
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(this);
        var docPt = ViewToDoc(pt.Position);
        PointerDocMoved?.Invoke(this, new Point2D(docPt.X, docPt.Y));

        if (_isPanning)
        {
            PanX += (float)(pt.Position.X - _lastPointerView.X);
            PanY += (float)(pt.Position.Y - _lastPointerView.Y);
            _lastPointerView = pt.Position;
            ViewportChanged?.Invoke(this, EventArgs.Empty);
            InvalidateCanvas();
            return;
        }

        if (_activeStroke != null)
        {
            var last = _activeStroke.Points[^1];
            if (MathFEx.hypot(docPt.X - last.X, docPt.Y - last.Y) >= 1.8f / Math.Max(0.2f, Zoom))
            {
                _activeStroke.Points.Add(new Point2D(docPt.X, docPt.Y));
                _activeStroke.Pressures.Add(pt.Properties.Pressure > 0 ? pt.Properties.Pressure : 1f);
                InvalidateCanvas();
            }
            return;
        }

        if (_marqueeRect is SKRect mr)
        {
            _marqueeRect = new SKRect(
                Math.Min(_startDocPt.X, docPt.X),
                Math.Min(_startDocPt.Y, docPt.Y),
                Math.Max(_startDocPt.X, docPt.X),
                Math.Max(_startDocPt.Y, docPt.Y));
            InvalidateCanvas();
            return;
        }

        if (_dragObject != null && _dragHandle != HandleKind.None)
        {
            float dx = docPt.X - _startDocPt.X;
            float dy = docPt.Y - _startDocPt.Y;
            _activeGuides.Clear();

            switch (_dragHandle)
            {
                case HandleKind.Body:
                {
                    float nx = _startObjX + dx;
                    float ny = _startObjY + dy;

                    if (Document.SnapToGrid && Document.GridSpacing >= 8)
                    {
                        nx = MathF.Round(nx / Document.GridSpacing) * Document.GridSpacing;
                        ny = MathF.Round(ny / Document.GridSpacing) * Document.GridSpacing;
                    }
                    else if (Document.ShowGuides)
                    {
                        (nx, ny) = ApplySmartSnap(_dragObject, nx, ny);
                    }

                    float moveX = nx - _dragObject.X;
                    float moveY = ny - _dragObject.Y;
                    foreach (var id in SelectedIds)
                    {
                        var o = Document.FindObjectById(id);
                        if (o != null && !o.Locked)
                        {
                            o.X += moveX;
                            o.Y += moveY;
                        }
                    }
                    _dirtyDuringDrag = true;
                    break;
                }

                case HandleKind.Rotate:
                {
                    float curAngle = MathF.Atan2(docPt.Y - _dragObject.Y, docPt.X - _dragObject.X) * 180f / MathF.PI;
                    float angle = _startObjRot + (curAngle - _startAngle);
                    bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                    if (shift) angle = MathF.Round(angle / 15f) * 15f;
                    _dragObject.Rotation = ((angle % 360f) + 360f) % 360f;
                    _dirtyDuringDrag = true;
                    break;
                }

                case HandleKind.TopLeft:
                case HandleKind.TopRight:
                case HandleKind.BottomRight:
                case HandleKind.BottomLeft:
                {
                    float origDist = MathF.Max(12f, MathF.Sqrt((_startDocPt.X - _startObjX) * (_startDocPt.X - _startObjX) + (_startDocPt.Y - _startObjY) * (_startDocPt.Y - _startObjY)));
                    float curDist = MathF.Max(12f, MathF.Sqrt((docPt.X - _startObjX) * (docPt.X - _startObjX) + (docPt.Y - _startObjY) * (docPt.Y - _startObjY)));
                    float scale = Math.Clamp(curDist / origDist, 0.12f, 12f);

                    _dragObject.Width = Math.Max(20f, _startObjW * scale);
                    _dragObject.Height = Math.Max(20f, _startObjH * scale);
                    if (_dragObject is TextObject t)
                        t.FontSize = Math.Clamp(_startTextSize * scale, 8f, 600f);
                    _dirtyDuringDrag = true;
                    break;
                }

                case HandleKind.RightSide:
                {
                    var local = ToLocal(_dragObject, docPt);
                    float nw = Math.Max(32f, MathF.Abs(local.X) * 2f);
                    _dragObject.Width = nw;
                    if (_dragObject is TextObject t) t.MaxWidth = nw;
                    _dirtyDuringDrag = true;
                    break;
                }

                case HandleKind.BottomSide:
                {
                    var local = ToLocal(_dragObject, docPt);
                    _dragObject.Height = Math.Max(24f, MathF.Abs(local.Y) * 2f);
                    _dirtyDuringDrag = true;
                    break;
                }

                case HandleKind.PerspTL:
                case HandleKind.PerspTR:
                case HandleKind.PerspBR:
                case HandleKind.PerspBL:
                {
                    var r = SKRect.Create(_dragObject.X - _dragObject.Width * 0.5f, _dragObject.Y - _dragObject.Height * 0.5f, _dragObject.Width, _dragObject.Height);
                    var local = ToLocal(_dragObject, docPt);
                    float nx = Math.Clamp((local.X + r.Width * 0.5f) / r.Width, -0.6f, 1.6f);
                    float ny = Math.Clamp((local.Y + r.Height * 0.5f) / r.Height, -0.6f, 1.6f);
                    var q = _dragObject.Perspective;
                    q.Enabled = true;
                    switch (_dragHandle)
                    {
                        case HandleKind.PerspTL: q.TopLeft = new(nx, ny); break;
                        case HandleKind.PerspTR: q.TopRight = new(nx, ny); break;
                        case HandleKind.PerspBR: q.BottomRight = new(nx, ny); break;
                        case HandleKind.PerspBL: q.BottomLeft = new(nx, ny); break;
                    }
                    _dirtyDuringDrag = true;
                    break;
                }
            }

            InvalidateCanvas();
        }
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        ReleasePointerCapture(e.Pointer);
        _activeGuides.Clear();

        if (_isPanning)
        {
            _isPanning = false;
            return;
        }

        if (_activeStroke != null)
        {
            _activeStroke = null;
            DocumentMutated?.Invoke(this, "Draw stroke");
            InvalidateCanvas();
            return;
        }

        if (_marqueeRect is SKRect mr)
        {
            _marqueeRect = null;
            if (mr.Width > 6f || mr.Height > 6f)
            {
                SelectedIds.Clear();
                foreach (var obj in Document.Objects)
                {
                    if (!obj.Visible) continue;
                    var ob = SKRect.Create(obj.X - obj.Width * 0.5f, obj.Y - obj.Height * 0.5f, obj.Width, obj.Height);
                    if (mr.IntersectsWith(ob)) SelectedIds.Add(obj.Id);
                }
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
            InvalidateCanvas();
            return;
        }

        if (_dragObject != null)
        {
            var reason = _dragHandle switch
            {
                HandleKind.Rotate => "Rotate layer",
                HandleKind.Body => "Move layer",
                HandleKind.PerspTL or HandleKind.PerspTR or HandleKind.PerspBR or HandleKind.PerspBL => "Perspective warp",
                _ => "Resize layer"
            };
            _dragObject = null;
            _dragHandle = HandleKind.None;
            if (_dirtyDuringDrag)
            {
                _dirtyDuringDrag = false;
                DocumentMutated?.Invoke(this, reason);
            }
            InvalidateCanvas();
        }
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(this);
        float delta = pt.Properties.MouseWheelDelta;
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (ctrl || ActiveTool == EditorTool.Select)
        {
            float factor = delta > 0 ? 1.12f : 1f / 1.12f;
            SetZoom(Zoom * factor, pt.Position);
            e.Handled = true;
        }
    }

    private (float X, float Y) ApplySmartSnap(SceneObject moving, float targetX, float targetY)
    {
        float snapDist = 8f / Math.Max(0.2f, Zoom);
        float[] snapXs = [0, Document.Width * 0.5f, Document.Width];
        float[] snapYs = [0, Document.Height * 0.5f, Document.Height];

        var candX = new List<float>(snapXs);
        var candY = new List<float>(snapYs);
        foreach (var o in Document.Objects)
        {
            if (o.Id == moving.Id || !o.Visible) continue;
            candX.Add(o.X);
            candY.Add(o.Y);
        }

        float sx = targetX, sy = targetY;
        foreach (var cx in candX)
        {
            if (MathF.Abs(targetX - cx) < snapDist)
            {
                sx = cx;
                _activeGuides.Add(new SnapGuide(true, cx));
                break;
            }
        }
        foreach (var cy in candY)
        {
            if (MathF.Abs(targetY - cy) < snapDist)
            {
                sy = cy;
                _activeGuides.Add(new SnapGuide(false, cy));
                break;
            }
        }
        return (sx, sy);
    }

    private SceneObject? HitTestTopObject(SKPoint docPt)
    {
        for (int i = Document.Objects.Count - 1; i >= 0; i--)
        {
            var obj = Document.Objects[i];
            if (!obj.Visible) continue;
            var local = ToLocal(obj, docPt);
            if (MathF.Abs(local.X) <= obj.Width * 0.5f + 8f && MathF.Abs(local.Y) <= obj.Height * 0.5f + 8f)
                return obj;
        }
        return null;
    }

    private HandleKind HitTestHandle(SceneObject obj, SKPoint docPt)
    {
        var local = ToLocal(obj, docPt);
        float hw = obj.Width * 0.5f;
        float hh = obj.Height * 0.5f;
        float tol = 14f / Math.Max(0.15f, Zoom);

        if (Dist(local, new SKPoint(0, -hh - 28f / Math.Max(0.15f, Zoom))) <= tol) return HandleKind.Rotate;
        if (Dist(local, new SKPoint(-hw, -hh)) <= tol) return HandleKind.TopLeft;
        if (Dist(local, new SKPoint(hw, -hh)) <= tol) return HandleKind.TopRight;
        if (Dist(local, new SKPoint(hw, hh)) <= tol) return HandleKind.BottomRight;
        if (Dist(local, new SKPoint(-hw, hh)) <= tol) return HandleKind.BottomLeft;
        if (Dist(local, new SKPoint(hw, 0)) <= tol) return HandleKind.RightSide;
        if (Dist(local, new SKPoint(0, hh)) <= tol) return HandleKind.BottomSide;
        if (MathF.Abs(local.X) <= hw && MathF.Abs(local.Y) <= hh) return HandleKind.Body;
        return HandleKind.None;
    }

    private HandleKind HitTestPerspectiveHandle(SceneObject obj, SKPoint docPt)
    {
        var local = ToLocal(obj, docPt);
        float hw = obj.Width * 0.5f;
        float hh = obj.Height * 0.5f;
        float tol = 18f / Math.Max(0.15f, Zoom);
        var q = obj.Perspective;

        SKPoint QPt(Point2D p) => new(-hw + p.X * obj.Width, -hh + p.Y * obj.Height);
        if (Dist(local, QPt(q.TopLeft)) <= tol) return HandleKind.PerspTL;
        if (Dist(local, QPt(q.TopRight)) <= tol) return HandleKind.PerspTR;
        if (Dist(local, QPt(q.BottomRight)) <= tol) return HandleKind.PerspBR;
        if (Dist(local, QPt(q.BottomLeft)) <= tol) return HandleKind.PerspBL;
        return HandleKind.None;
    }

    private static SKPoint ToLocal(SceneObject obj, SKPoint docPt)
    {
        float dx = docPt.X - obj.X;
        float dy = docPt.Y - obj.Y;
        float rad = -obj.Rotation * MathF.PI / 180f;
        float cos = MathF.Cos(rad);
        float sin = MathF.Sin(rad);
        return new SKPoint(dx * cos - dy * sin, dx * sin + dy * cos);
    }

    private static float Dist(SKPoint a, SKPoint b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    public void ResetActiveDrawingObject() => _activeDrawingObj = null;
}

internal static class MathFEx
{
    public static float hypot(float dx, float dy) => MathF.Sqrt(dx * dx + dy * dy);
}
