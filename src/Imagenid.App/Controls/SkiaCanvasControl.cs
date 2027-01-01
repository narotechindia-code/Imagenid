using System.Diagnostics;
using System.Runtime.InteropServices;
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
using WinRT;

namespace Imagenid.App.Controls;

public enum EditorTool
{
    Select,
    Draw,
    Perspective,
    Pan,
    Eyedropper,
    Crop,
    MagicWand,
    Pen
}

public enum RenderQualityMode
{
    Auto,
    Balanced,
    HighQuality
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

[ComImport]
[Guid("905a0fef-bc53-11df-8c49-001e4fc686da")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IBufferByteAccess
{
    unsafe void Buffer(out byte* value);
}

public sealed class SkiaCanvasControl : Grid
{
    [DllImport("user32.dll")]
    private static extern int ShowCursor(bool bShow);

    private bool _cursorHidden;
    private void SetOsCursorHidden(bool hidden)
    {
        if (_cursorHidden == hidden) return;
        _cursorHidden = hidden;
        ShowCursor(!hidden);
    }

    private readonly Image _imageView;
    private WriteableBitmap? _bitmap;
    private int _bitmapW;
    private int _bitmapH;

    // Fallback reusable buffer (never allocated per frame!)
    private byte[]? _fallbackBuffer;
    private GCHandle _fallbackHandle;
    private bool _directBufferSupported = true;

    // Frame pacing & adaptive quality
    private bool _frameDirty;
    private bool _frameInteractive;
    private bool _renderingHooked;
    private bool _disposed;
    private readonly DispatcherTimer _settleTimer;
    private readonly Stopwatch _frameTimer = new();
    private double _smoothedFrameMs = 8.0;

    // Cached document snapshot for instant Pan / Zoom / Marquee
    private SKImage? _docSnapshot;
    private bool _docSnapshotValid;
    private float _docSnapshotScale = 1f;
    private ProjectDocument? _snapshotDocRef;

    // 3-tier split-layer drag cache (O(1) drag/resize/rotate even with 50+ layers!)
    private SKImage? _dragBelowSnap;
    private SKImage? _dragAboveSnap;
    private bool _dragSplitValid;
    private int _dragMinIdx = -1;
    private int _dragMaxIdx = -1;
    private SKMaskFilter? _cachedDocShadowFilter;
    private int _cachedDocShadowBucket = -1;

    // Throttled coordinate reporting
    private int _lastReportedX = int.MinValue;
    private int _lastReportedY = int.MinValue;

    public SceneRenderer Renderer { get; } = new();
    public ProjectDocument Document { get; set; } = ProjectDocument.CreateDefault();
    public HashSet<string> SelectedIds { get; } = [];
    public EditorTool ActiveTool { get; set; } = EditorTool.Select;
    public RenderQualityMode RenderQuality { get; set; } = RenderQualityMode.Auto;
    public string? ActivePerspectiveObjectId { get; set; }
    public bool IsDarkWorkspace { get; set; } = true;
    public double LastFrameMs => _smoothedFrameMs;

    // Drawing brush settings
    public DrawingPenMode BrushMode { get; set; } = DrawingPenMode.Pen;
    public ColorRgba BrushColor { get; set; } = ColorRgba.FromHex("#38BDF8");
    public float BrushWidth { get; set; } = 10f;
    public float BrushBlur { get; set; } = 0f;
    public float BrushDashLength { get; set; } = 16f;
    public float BrushDashGap { get; set; } = 12f;
    public DrawingSymmetryMode BrushSymmetry { get; set; } = DrawingSymmetryMode.None;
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
    private readonly List<DistanceBadge> _distanceBadges = [];
    private SKPoint? _brushCursorDoc;
    private SKPoint? _eyedropperDocPt;
    private SKColor _eyedropperColor = SKColors.White;
    private SKRect? _activeCropRect;
    private string? _cropAspectPreset;
    private int _cropDragCorner = -1; // -1 none, 0 TL, 1 TR, 2 BR, 3 BL, 4 move
    private SKRect _cropStartRect;
    private readonly List<BezierNode> _penNodes = [];
    private SKPoint? _penCursorDoc;
    private bool _penDraggingTangent;
    private SKImage? _magicWandOverlay;
    private SKRect? _magicWandBounds;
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
    public event EventHandler<ColorRgba>? ColorSampled;
    public event EventHandler<(ImageObject? Target, Rect2D CropNormalized, bool CropCanvas)>? CropCommitted;
    public event EventHandler<(ImageObject Img, int PixelX, int PixelY)>? MagicWandSeedClicked;
    public event EventHandler<(List<BezierNode> Nodes, bool Closed)>? PenPathCompleted;
    public event EventHandler<ColorRgba>? EyedropperHovered;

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

        _settleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _settleTimer.Tick += (_, _) =>
        {
            _settleTimer.Stop();
            if (_disposed) return;
            _frameInteractive = false;
            ScheduleRender(interactive: false);
        };

        Loaded += (_, _) => AttachRenderingLoop();
        Unloaded += (_, _) => DetachRenderingLoop();

        SizeChanged += (_, _) =>
        {
            EnsureBitmap();
            if (MathF.Abs(PanX) < 0.01f && MathF.Abs(PanY) < 0.01f && ActualWidth > 40)
                FitCanvas();
            else
                InvalidateCanvas(interactive: true);
        };

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCanceled += OnPointerReleased;
        PointerExited += (_, _) =>
        {
            SetOsCursorHidden(false);
            if (ActiveTool == EditorTool.Eyedropper)
            {
                _eyedropperDocPt = null;
                ScheduleRender(interactive: false, preserveSnapshot: true);
            }
        };
        PointerWheelChanged += OnPointerWheelChanged;
        KeyDown += (_, e) => { if (e.Key == VirtualKey.Space) _spaceHeld = true; };
        KeyUp += (_, e) => { if (e.Key == VirtualKey.Space) _spaceHeld = false; };
    }

    public void DisposeResources()
    {
        SetOsCursorHidden(false);
        _disposed = true;
        DetachRenderingLoop();
        _settleTimer.Stop();
        InvalidateSceneSnapshot();
        InvalidateDragSplitCache();
        _cachedDocShadowFilter?.Dispose();
        _cachedDocShadowFilter = null;
        ReleaseFallbackBuffer();
        Renderer.Dispose();
    }

    private void AttachRenderingLoop()
    {
        if (_renderingHooked || _disposed) return;
        CompositionTarget.Rendering += OnCompositionRendering;
        _renderingHooked = true;
        if (_frameDirty) RenderFrame(interactive: _frameInteractive);
    }

    private void DetachRenderingLoop()
    {
        if (!_renderingHooked) return;
        CompositionTarget.Rendering -= OnCompositionRendering;
        _renderingHooked = false;
    }

    private void OnCompositionRendering(object? sender, object e)
    {
        if (!_frameDirty || _disposed) return;
        _frameDirty = false;
        RenderFrame(interactive: _frameInteractive);
    }

    public void SetSpacePan(bool active) => _spaceHeld = active;

    public (float Zoom, float PanX, float PanY) GetViewportState() => (Zoom, PanX, PanY);

    public void RestoreViewportState(float zoom, float panX, float panY)
    {
        Zoom = Math.Clamp(zoom, 0.08f, 8f);
        PanX = panX;
        PanY = panY;
        ViewportChanged?.Invoke(this, EventArgs.Empty);
        InvalidateCanvas(interactive: false);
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
        ScheduleRender(interactive: true, preserveSnapshot: true);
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
        ScheduleRender(interactive: false, preserveSnapshot: true);
    }

    public void ZoomToActualSize()
    {
        if (ActualWidth < 40 || ActualHeight < 40) return;
        Zoom = 1f;
        PanX = ((float)ActualWidth - Document.Width) * 0.5f;
        PanY = ((float)ActualHeight - Document.Height) * 0.5f;
        ViewportChanged?.Invoke(this, EventArgs.Empty);
        ScheduleRender(interactive: false, preserveSnapshot: true);
    }

    public void InvalidateSceneSnapshot()
    {
        _docSnapshotValid = false;
        _docSnapshot?.Dispose();
        _docSnapshot = null;
        _snapshotDocRef = null;
        InvalidateDragSplitCache();
    }

    private void InvalidateDragSplitCache()
    {
        _dragSplitValid = false;
        _dragBelowSnap?.Dispose();
        _dragBelowSnap = null;
        _dragAboveSnap?.Dispose();
        _dragAboveSnap = null;
        _dragMinIdx = -1;
        _dragMaxIdx = -1;
    }

    private void EnsureDragSplitCache()
    {
        if (_dragSplitValid || SelectedIds.Count == 0 || Document.Objects.Count < 2) return;
        if (MathF.Abs(Document.Effects.RotationDegrees) > 0.01f) return;

        int minIdx = int.MaxValue, maxIdx = -1;
        for (int i = 0; i < Document.Objects.Count; i++)
        {
            if (SelectedIds.Contains(Document.Objects[i].Id))
            {
                if (i < minIdx) minIdx = i;
                if (i > maxIdx) maxIdx = i;
            }
        }
        if (minIdx > maxIdx) return;

        // Avoid splitting across active ClipToPrevious masks
        if (maxIdx + 1 < Document.Objects.Count && Document.Objects[maxIdx + 1].ClipToPrevious) return;
        if (minIdx > 0 && Document.Objects[minIdx].ClipToPrevious) return;

        try
        {
            int maxDim = RenderQuality == RenderQualityMode.Balanced ? 1024 : 1600;
            int docMax = Math.Max(Document.Width, Document.Height);
            float scale = docMax > maxDim ? (float)maxDim / docMax : 1f;
            int sw = Math.Max(1, (int)MathF.Round(Document.Width * scale));
            int sh = Math.Max(1, (int)MathF.Round(Document.Height * scale));
            var info = new SKImageInfo(sw, sh, SKColorType.Bgra8888, SKAlphaType.Premul);
            var opts = new RenderOptions { IsExport = false, InteractiveQuality = false, IncludeOverlays = false, ShowCheckerboard = true };

            using (var belowSurf = SKSurface.Create(info))
            {
                if (belowSurf == null) return;
                belowSurf.Canvas.Clear(SKColors.Transparent);
                belowSurf.Canvas.Scale(scale, scale);
                Renderer.RenderLayerRange(belowSurf.Canvas, Document, 0, minIdx, includeBackground: true, includeCanvasEffects: false, opts);
                _dragBelowSnap = belowSurf.Snapshot();
            }

            if (maxIdx + 1 < Document.Objects.Count)
            {
                using var aboveSurf = SKSurface.Create(info);
                if (aboveSurf != null)
                {
                    aboveSurf.Canvas.Clear(SKColors.Transparent);
                    aboveSurf.Canvas.Scale(scale, scale);
                    Renderer.RenderLayerRange(aboveSurf.Canvas, Document, maxIdx + 1, Document.Objects.Count, includeBackground: false, includeCanvasEffects: true, opts);
                    _dragAboveSnap = aboveSurf.Snapshot();
                }
            }

            _dragMinIdx = minIdx;
            _dragMaxIdx = maxIdx;
            _dragSplitValid = _dragBelowSnap != null;
        }
        catch
        {
            InvalidateDragSplitCache();
        }
    }

    public void InvalidateCanvas() => ScheduleRender(interactive: false, preserveSnapshot: false);

    public void InvalidateCanvas(bool interactive, bool preserveSnapshot = false) =>
        ScheduleRender(interactive, preserveSnapshot);

    public void RenderImmediate()
    {
        _settleTimer.Stop();
        _frameDirty = false;
        _frameInteractive = false;
        InvalidateSceneSnapshot();
        RenderFrame(interactive: false);
    }

    private void ScheduleRender(bool interactive, bool preserveSnapshot = false)
    {
        if (_disposed) return;
        if (!preserveSnapshot) _docSnapshotValid = false;

        _frameInteractive = interactive;
        _frameDirty = true;

        if (interactive)
        {
            _settleTimer.Stop();
            _settleTimer.Start();
        }
        else
        {
            _settleTimer.Stop();
        }

        if (!_renderingHooked)
        {
            AttachRenderingLoop();
        }
    }

    private bool ShouldUseInteractiveQuality(bool interactiveRequest)
    {
        if (!interactiveRequest) return false;
        return RenderQuality switch
        {
            RenderQualityMode.HighQuality => false,
            RenderQualityMode.Balanced => true,
            _ => _smoothedFrameMs > 12.0 || Document.Objects.Count >= 6
        };
    }

    private void RenderFrame(bool interactive)
    {
        EnsureBitmap();
        if (_bitmap == null || _bitmapW <= 0 || _bitmapH <= 0) return;

        bool fastQuality = ShouldUseInteractiveQuality(interactive);
        bool useCachedSnapshot = interactive && _docSnapshotValid && _docSnapshot != null && _snapshotDocRef == Document;
        // Also reuse snapshot for pure viewport/selection/marquee redraws at normal zoom
        if (!useCachedSnapshot && _docSnapshotValid && _docSnapshot != null && _snapshotDocRef == Document && !interactive)
        {
            float effectiveDocScale = _docSnapshotScale;
            if (Zoom <= effectiveDocScale * 1.15f)
                useCachedSnapshot = true;
        }

        _frameTimer.Restart();
        var info = new SKImageInfo(_bitmapW, _bitmapH, SKColorType.Bgra8888, SKAlphaType.Premul);
        int rowBytes = _bitmapW * 4;

        bool renderedDirect = false;
        if (_directBufferSupported)
        {
            try
            {
                renderedDirect = RenderDirectToBitmap(info, rowBytes, fastQuality, useCachedSnapshot);
            }
            catch
            {
                // Seamless fallback to single reusable pinned byte[] buffer
                _directBufferSupported = false;
                renderedDirect = false;
            }
        }

        if (!renderedDirect)
        {
            RenderViaReusableFallback(info, rowBytes, fastQuality, useCachedSnapshot);
        }

        _bitmap.Invalidate();
        _frameTimer.Stop();

        double elapsed = _frameTimer.Elapsed.TotalMilliseconds;
        _smoothedFrameMs = _smoothedFrameMs * 0.72 + elapsed * 0.28;
    }

    private unsafe bool RenderDirectToBitmap(SKImageInfo info, int rowBytes, bool fastQuality, bool useCachedSnapshot)
    {
        if (_bitmap == null) return false;
        var byteAccess = _bitmap.PixelBuffer.As<IBufferByteAccess>();
        byteAccess.Buffer(out byte* ptr);
        if (ptr == null) return false;

        using var surface = SKSurface.Create(info, (IntPtr)ptr, rowBytes);
        if (surface == null) return false;
        DrawViewportToCanvas(surface.Canvas, fastQuality, useCachedSnapshot);
        return true;
    }

    private void RenderViaReusableFallback(SKImageInfo info, int rowBytes, bool fastQuality, bool useCachedSnapshot)
    {
        if (_bitmap == null) return;
        int required = rowBytes * _bitmapH;
        if (_fallbackBuffer == null || _fallbackBuffer.Length < required)
        {
            ReleaseFallbackBuffer();
            _fallbackBuffer = new byte[required];
            _fallbackHandle = GCHandle.Alloc(_fallbackBuffer, GCHandleType.Pinned);
        }

        using (var surface = SKSurface.Create(info, _fallbackHandle.AddrOfPinnedObject(), rowBytes))
        {
            if (surface != null)
                DrawViewportToCanvas(surface.Canvas, fastQuality, useCachedSnapshot);
        }

        using var stream = _bitmap.PixelBuffer.AsStream();
        stream.Position = 0;
        stream.Write(_fallbackBuffer, 0, required);
    }

    private void ReleaseFallbackBuffer()
    {
        if (_fallbackHandle.IsAllocated) _fallbackHandle.Free();
        _fallbackBuffer = null;
    }

    private void DrawViewportToCanvas(SKCanvas canvas, bool fastQuality, bool useCachedSnapshot)
    {
        // Studio backdrop around the document canvas
        canvas.Clear(IsDarkWorkspace ? new SKColor(28, 30, 36) : new SKColor(226, 230, 238));

        canvas.Save();
        canvas.Translate(PanX, PanY);
        canvas.Scale(Zoom, Zoom);

        // Cached soft document shadow (never allocates SKMaskFilter per frame!)
        int shadowBucket = Math.Clamp((int)MathF.Round((18f / Math.Max(0.2f, Zoom)) * 2f), 2, 160);
        if (_cachedDocShadowFilter == null || _cachedDocShadowBucket != shadowBucket)
        {
            _cachedDocShadowFilter?.Dispose();
            _cachedDocShadowFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, shadowBucket * 0.5f);
            _cachedDocShadowBucket = shadowBucket;
        }
        using (var docShadow = new SKPaint
        {
            Color = new SKColor(0, 0, 0, IsDarkWorkspace ? (byte)135 : (byte)55),
            MaskFilter = _cachedDocShadowFilter
        })
        {
            canvas.DrawRect(SKRect.Create(0, 6f / Zoom, Document.Width, Document.Height), docShadow);
        }

        var options = new RenderOptions
        {
            IsExport = false,
            InteractiveQuality = fastQuality,
            IncludeOverlays = !useCachedSnapshot,
            ShowCheckerboard = true,
            SelectedIds = SelectedIds,
            ActivePerspectiveObjectId = ActivePerspectiveObjectId,
            MarqueeSelection = _marqueeRect,
            ActiveGuides = _activeGuides,
            DistanceBadges = _distanceBadges,
            BrushCursorPreview = ActiveTool == EditorTool.Draw && _brushCursorDoc is SKPoint bp
                ? (bp, Math.Max(2f, BrushWidth * 0.5f), BrushMode == DrawingPenMode.Eraser ? ColorRgba.FromHex("#F43F5E") : BrushColor)
                : null,
            ActiveCropRect = ActiveTool == EditorTool.Crop ? _activeCropRect : null,
            EyedropperState = ActiveTool == EditorTool.Eyedropper && _eyedropperDocPt is SKPoint ep
                ? (ep, _eyedropperColor, _docSnapshot)
                : null,
            ActivePenState = ActiveTool == EditorTool.Pen && _penNodes.Count > 0
                ? (_penNodes, _penCursorDoc, false)
                : null,
            MagicWandPreview = _magicWandOverlay != null && _magicWandBounds is SKRect wb
                ? (_magicWandOverlay, wb)
                : null,
            ViewportZoom = Zoom
        };

        if (useCachedSnapshot && _docSnapshot != null)
        {
            var dest = SKRect.Create(0, 0, Document.Width, Document.Height);
            using var snapPaint = new SKPaint { IsAntialias = true };
            var sampling = fastQuality
                ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None)
                : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
            canvas.DrawImage(_docSnapshot, dest, sampling, snapPaint);
            Renderer.RenderOverlaysOnly(canvas, Document, options);
        }
        else if (_dragObject != null && _dragSplitValid && _dragBelowSnap != null)
        {
            // Ultra-fast O(1) drag/resize/rotate composite for 50+ layer projects!
            var dest = SKRect.Create(0, 0, Document.Width, Document.Height);
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
            using var p = new SKPaint { IsAntialias = true };
            canvas.DrawImage(_dragBelowSnap, dest, sampling, p);

            for (int i = _dragMinIdx; i <= _dragMaxIdx && i < Document.Objects.Count; i++)
            {
                var o = Document.Objects[i];
                if (o.Visible) Renderer.RenderSingleObject(canvas, Document, o, options);
            }

            if (_dragAboveSnap != null)
                canvas.DrawImage(_dragAboveSnap, dest, sampling, p);

            Renderer.RenderOverlaysOnly(canvas, Document, options);
        }
        else
        {
            Renderer.RenderDocument(canvas, Document, options);

            // Capture crisp settled snapshot (without overlays!) for subsequent Pan / Zoom / Marquee / Hover frames
            if (!fastQuality && _dragObject == null && Document.Objects.Count > 0)
            {
                TryCaptureDocumentSnapshot();
            }
        }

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

    private void TryCaptureDocumentSnapshot()
    {
        try
        {
            int maxDim = RenderQuality == RenderQualityMode.Balanced ? 1280 : 1920;
            int docMax = Math.Max(Document.Width, Document.Height);
            float scale = docMax > maxDim ? (float)maxDim / docMax : 1f;
            int sw = Math.Max(1, (int)MathF.Round(Document.Width * scale));
            int sh = Math.Max(1, (int)MathF.Round(Document.Height * scale));

            var info = new SKImageInfo(sw, sh, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info);
            if (surface == null) return;

            var sc = surface.Canvas;
            sc.Clear(SKColors.Transparent);
            sc.Scale(scale, scale);

            Renderer.RenderDocument(sc, Document, new RenderOptions
            {
                IsExport = false,
                InteractiveQuality = false,
                IncludeOverlays = false,
                ShowCheckerboard = true,
                SelectedIds = []
            });

            _docSnapshot?.Dispose();
            _docSnapshot = surface.Snapshot();
            _docSnapshotScale = scale;
            _snapshotDocRef = Document;
            _docSnapshotValid = _docSnapshot != null;
        }
        catch
        {
            _docSnapshotValid = false;
        }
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
                ScheduleRender(interactive: false, preserveSnapshot: true);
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

        if (ActiveTool == EditorTool.Eyedropper)
        {
            SetOsCursorHidden(false);
            var col = SampleColorAtDocPoint(docPt);
            _eyedropperDocPt = null;
            _eyedropperColor = col.ToSKColor();
            ColorSampled?.Invoke(this, col);
            ScheduleRender(interactive: false, preserveSnapshot: true);
            return;
        }

        if (ActiveTool == EditorTool.MagicWand)
        {
            var imgHit = HitTestTopObject(docPt) as ImageObject;
            if (imgHit != null && !string.IsNullOrEmpty(imgHit.AssetId))
            {
                var local = ToLocal(imgHit, docPt);
                float nx = Math.Clamp((local.X + imgHit.Width * 0.5f) / Math.Max(1f, imgHit.Width), 0f, 1f);
                float ny = Math.Clamp((local.Y + imgHit.Height * 0.5f) / Math.Max(1f, imgHit.Height), 0f, 1f);
                if (Document.Assets.TryGetValue(imgHit.AssetId, out var raw))
                {
                    var b = SKBitmap.DecodeBounds(raw.Data);
                    if (b.Width > 0 && b.Height > 0)
                    {
                        int px = (int)Math.Clamp(nx * (b.Width - 1), 0, b.Width - 1);
                        int py = (int)Math.Clamp(ny * (b.Height - 1), 0, b.Height - 1);
                        MagicWandSeedClicked?.Invoke(this, (imgHit, px, py));
                    }
                }
            }
            return;
        }

        if (ActiveTool == EditorTool.Crop && _activeCropRect is SKRect cr)
        {
            float tol = 22f / Math.Max(0.15f, Zoom);
            _cropStartRect = cr;
            if (Dist(docPt, new SKPoint(cr.Left, cr.Top)) <= tol) _cropDragCorner = 0;
            else if (Dist(docPt, new SKPoint(cr.Right, cr.Top)) <= tol) _cropDragCorner = 1;
            else if (Dist(docPt, new SKPoint(cr.Right, cr.Bottom)) <= tol) _cropDragCorner = 2;
            else if (Dist(docPt, new SKPoint(cr.Left, cr.Bottom)) <= tol) _cropDragCorner = 3;
            else if (cr.Contains(docPt)) _cropDragCorner = 4;
            else _cropDragCorner = -1;
            if (_cropDragCorner >= 0) CapturePointer(e.Pointer);
            return;
        }

        if (ActiveTool == EditorTool.Pen)
        {
            if (_penNodes.Count >= 3 && Dist(docPt, new SKPoint(_penNodes[0].X, _penNodes[0].Y)) <= 16f / Math.Max(0.15f, Zoom))
            {
                FinishPenPath(closed: true);
                return;
            }
            _penNodes.Add(new BezierNode(docPt.X, docPt.Y));
            _penDraggingTangent = true;
            _penCursorDoc = docPt;
            CapturePointer(e.Pointer);
            ScheduleRender(interactive: true, preserveSnapshot: true);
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
                ScheduleRender(interactive: false, preserveSnapshot: true);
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
            ScheduleRender(interactive: false, preserveSnapshot: true);
        }
        else
        {
            if (!shift && SelectedIds.Count > 0)
            {
                SelectedIds.Clear();
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
            _marqueeRect = SKRect.Create(docPt.X, docPt.Y, 0, 0);
            CapturePointer(e.Pointer);
            ScheduleRender(interactive: true, preserveSnapshot: true);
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
        InvalidateDragSplitCache();
        EnsureDragSplitCache();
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
            DashLength = BrushDashLength,
            DashGap = BrushDashGap,
            Filled = BrushFilled,
            Opacity = BrushOpacity,
            Points = [new Point2D(docPt.X, docPt.Y)],
            Pressures = [pt.Properties.Pressure > 0 ? pt.Properties.Pressure : 1f]
        };
        _activeDrawingObj.SymmetryMode = BrushSymmetry;
        _activeDrawingObj.Strokes.Add(_activeStroke);
        _dirtyDuringDrag = true;
        ScheduleRender(interactive: true, preserveSnapshot: false);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(this);
        var docPt = ViewToDoc(pt.Position);

        int ix = (int)docPt.X;
        int iy = (int)docPt.Y;
        if (ix != _lastReportedX || iy != _lastReportedY)
        {
            _lastReportedX = ix;
            _lastReportedY = iy;
            PointerDocMoved?.Invoke(this, new Point2D(ix, iy));
        }

        if (_isPanning)
        {
            PanX += (float)(pt.Position.X - _lastPointerView.X);
            PanY += (float)(pt.Position.Y - _lastPointerView.Y);
            _lastPointerView = pt.Position;
            ViewportChanged?.Invoke(this, EventArgs.Empty);
            ScheduleRender(interactive: true, preserveSnapshot: true);
            return;
        }

        if (_activeStroke != null)
        {
            bool shiftLine = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (shiftLine)
            {
                if (_activeStroke.Points.Count == 1)
                    _activeStroke.Points.Add(new Point2D(docPt.X, docPt.Y));
                else
                    _activeStroke.Points[^1] = new Point2D(docPt.X, docPt.Y);
                _brushCursorDoc = docPt;
                ScheduleRender(interactive: true, preserveSnapshot: false);
                return;
            }
            var last = _activeStroke.Points[^1];
            if (MathFEx.hypot(docPt.X - last.X, docPt.Y - last.Y) >= 1.8f / Math.Max(0.2f, Zoom))
            {
                _activeStroke.Points.Add(new Point2D(docPt.X, docPt.Y));
                _activeStroke.Pressures.Add(pt.Properties.Pressure > 0 ? pt.Properties.Pressure : 1f);
                _brushCursorDoc = docPt;
                ScheduleRender(interactive: true, preserveSnapshot: false);
            }
            return;
        }

        if (ActiveTool == EditorTool.Draw && _dragObject == null && !_isPanning)
        {
            _brushCursorDoc = docPt;
            ScheduleRender(interactive: true, preserveSnapshot: true);
        }

        if (ActiveTool == EditorTool.Eyedropper)
        {
            SetOsCursorHidden(true);
            _eyedropperDocPt = docPt;
            var col = SampleColorAtDocPoint(docPt);
            _eyedropperColor = col.ToSKColor();
            EyedropperHovered?.Invoke(this, col);
            ScheduleRender(interactive: true, preserveSnapshot: true);
            return;
        }
        SetOsCursorHidden(false);

        if (ActiveTool == EditorTool.Pen)
        {
            _penCursorDoc = docPt;
            if (_penDraggingTangent && _penNodes.Count > 0)
            {
                var last = _penNodes[^1];
                last.OutX = docPt.X - last.X;
                last.OutY = docPt.Y - last.Y;
                last.InX = -last.OutX;
                last.InY = -last.OutY;
            }
            ScheduleRender(interactive: true, preserveSnapshot: true);
            return;
        }

        if (ActiveTool == EditorTool.Crop && _cropDragCorner >= 0 && _activeCropRect is SKRect curCr)
        {
            float dx = docPt.X - _startDocPt.X, dy = docPt.Y - _startDocPt.Y;
            float l = _cropStartRect.Left, t = _cropStartRect.Top, r = _cropStartRect.Right, b = _cropStartRect.Bottom;
            switch (_cropDragCorner)
            {
                case 0: l = Math.Min(r - 40, Math.Clamp(l + dx, 0, Document.Width)); t = Math.Min(b - 40, Math.Clamp(t + dy, 0, Document.Height)); break;
                case 1: r = Math.Max(l + 40, Math.Clamp(r + dx, 0, Document.Width)); t = Math.Min(b - 40, Math.Clamp(t + dy, 0, Document.Height)); break;
                case 2: r = Math.Max(l + 40, Math.Clamp(r + dx, 0, Document.Width)); b = Math.Max(t + 40, Math.Clamp(b + dy, 0, Document.Height)); break;
                case 3: l = Math.Min(r - 40, Math.Clamp(l + dx, 0, Document.Width)); b = Math.Max(t + 40, Math.Clamp(b + dy, 0, Document.Height)); break;
                case 4:
                    float w = r - l, h = b - t;
                    l = Math.Clamp(l + dx, 0, Math.Max(0, Document.Width - w));
                    t = Math.Clamp(t + dy, 0, Math.Max(0, Document.Height - h));
                    r = l + w; b = t + h;
                    break;
            }
            if (!string.IsNullOrEmpty(_cropAspectPreset) && _cropDragCorner is >= 0 and <= 3)
            {
                float ratio = _cropAspectPreset switch
                {
                    "1:1" => 1f, "4:5" => 0.8f, "16:9" => 16f / 9f, "9:16" => 9f / 16f, _ => 0f
                };
                if (ratio > 0f)
                {
                    float nw = Math.Max(40, r - l);
                    float nh = Math.Clamp(nw / ratio, 40, Document.Height - t);
                    b = t + nh;
                }
            }
            _activeCropRect = new SKRect(l, t, r, b);
            ScheduleRender(interactive: true, preserveSnapshot: true);
            return;
        }

        if (_marqueeRect is SKRect)
        {
            _marqueeRect = new SKRect(
                Math.Min(_startDocPt.X, docPt.X),
                Math.Min(_startDocPt.Y, docPt.Y),
                Math.Max(_startDocPt.X, docPt.X),
                Math.Max(_startDocPt.Y, docPt.Y));
            ScheduleRender(interactive: true, preserveSnapshot: true);
            return;
        }

        if (_dragObject != null && _dragHandle != HandleKind.None)
        {
            float dx = docPt.X - _startDocPt.X;
            float dy = docPt.Y - _startDocPt.Y;
            _activeGuides.Clear();
            _distanceBadges.Clear();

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

            ScheduleRender(interactive: true, preserveSnapshot: false);
        }
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        ReleasePointerCapture(e.Pointer);
        _activeGuides.Clear();
        _distanceBadges.Clear();
        _penDraggingTangent = false;
        _cropDragCorner = -1;

        if (_isPanning)
        {
            _isPanning = false;
            ScheduleRender(interactive: false, preserveSnapshot: true);
            return;
        }

        if (_activeStroke != null)
        {
            _activeStroke = null;
            DocumentMutated?.Invoke(this, "Draw stroke");
            ScheduleRender(interactive: false, preserveSnapshot: false);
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
            ScheduleRender(interactive: false, preserveSnapshot: true);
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
            InvalidateDragSplitCache();
            if (_dirtyDuringDrag)
            {
                _dirtyDuringDrag = false;
                DocumentMutated?.Invoke(this, reason);
            }
            ScheduleRender(interactive: false, preserveSnapshot: false);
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
        var candX = new List<float> { 0, Document.Width * 0.5f, Document.Width };
        var candY = new List<float> { 0, Document.Height * 0.5f, Document.Height };
        candX.AddRange(Document.VerticalGuides);
        candY.AddRange(Document.HorizontalGuides);

        SceneObject? nearestH = null;
        float bestHGap = float.MaxValue;
        SceneObject? nearestV = null;
        float bestVGap = float.MaxValue;

        for (int i = 0; i < Document.Objects.Count; i++)
        {
            var o = Document.Objects[i];
            if (o.Id == moving.Id || !o.Visible) continue;
            candX.Add(o.X);
            candY.Add(o.Y);

            float hGap = MathF.Abs(o.X - targetX) - (o.Width + moving.Width) * 0.5f;
            if (hGap > 4 && hGap < bestHGap && MathF.Abs(o.Y - targetY) < Math.Max(o.Height, moving.Height) * 0.7f)
            {
                bestHGap = hGap;
                nearestH = o;
            }
            float vGap = MathF.Abs(o.Y - targetY) - (o.Height + moving.Height) * 0.5f;
            if (vGap > 4 && vGap < bestVGap && MathF.Abs(o.X - targetX) < Math.Max(o.Width, moving.Width) * 0.7f)
            {
                bestVGap = vGap;
                nearestV = o;
            }
        }

        float sx = targetX, sy = targetY;
        for (int i = 0; i < candX.Count; i++)
        {
            if (MathF.Abs(targetX - candX[i]) < snapDist)
            {
                sx = candX[i];
                _activeGuides.Add(new SnapGuide(true, candX[i]));
                break;
            }
        }
        for (int i = 0; i < candY.Count; i++)
        {
            if (MathF.Abs(targetY - candY[i]) < snapDist)
            {
                sy = candY[i];
                _activeGuides.Add(new SnapGuide(false, candY[i]));
                break;
            }
        }

        if (nearestH != null && bestHGap < 420)
        {
            bool right = nearestH.X > sx;
            float x1 = right ? sx + moving.Width * 0.5f : nearestH.X + nearestH.Width * 0.5f;
            float x2 = right ? nearestH.X - nearestH.Width * 0.5f : sx - moving.Width * 0.5f;
            _distanceBadges.Add(new DistanceBadge(x1, sy, x2, sy, $"{(int)MathF.Round(MathF.Abs(x2 - x1))} px"));
        }
        if (nearestV != null && bestVGap < 420)
        {
            bool below = nearestV.Y > sy;
            float y1 = below ? sy + moving.Height * 0.5f : nearestV.Y + nearestV.Height * 0.5f;
            float y2 = below ? nearestV.Y - nearestV.Height * 0.5f : sy - moving.Height * 0.5f;
            _distanceBadges.Add(new DistanceBadge(sx, y1, sx, y2, $"{(int)MathF.Round(MathF.Abs(y2 - y1))} px"));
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

    public bool UndoLastDrawingStroke()
    {
        var target = _activeDrawingObj ?? Document.Objects.OfType<DrawingObject>().LastOrDefault(d => d.Strokes.Count > 0);
        if (target == null || target.Strokes.Count == 0) return false;
        target.Strokes.RemoveAt(target.Strokes.Count - 1);
        DocumentMutated?.Invoke(this, "Undo stroke");
        ScheduleRender(interactive: false, preserveSnapshot: false);
        return true;
    }

    public ColorRgba SampleColorAtDocPoint(SKPoint docPt)
    {
        try
        {
            if (_docSnapshot == null || !_docSnapshotValid) TryCaptureDocumentSnapshot();
            if (_docSnapshot != null)
            {
                int px = (int)Math.Clamp(docPt.X * (_docSnapshot.Width / (float)Math.Max(1, Document.Width)), 0, _docSnapshot.Width - 1);
                int py = (int)Math.Clamp(docPt.Y * (_docSnapshot.Height / (float)Math.Max(1, Document.Height)), 0, _docSnapshot.Height - 1);
                using var one = new SKBitmap(1, 1, SKColorType.Bgra8888, SKAlphaType.Premul);
                using (var c = new SKCanvas(one))
                {
                    c.Clear(SKColors.Transparent);
                    c.DrawImage(_docSnapshot, SKRect.Create(px, py, 1, 1), SKRect.Create(0, 0, 1, 1));
                }
                return ColorRgba.FromSKColor(one.GetPixel(0, 0));
            }
        }
        catch { }
        return ColorRgba.White;
    }

    public void BeginCrop(string? aspectPreset = null)
    {
        _cropAspectPreset = aspectPreset;
        if (SelectedIds.Count == 1 && Document.FindObjectById(SelectedIds.First()) is ImageObject img)
        {
            _activeCropRect = SKRect.Create(img.X - img.Width * 0.5f, img.Y - img.Height * 0.5f, img.Width, img.Height);
        }
        else
        {
            float padX = Document.Width * 0.08f, padY = Document.Height * 0.08f;
            _activeCropRect = SKRect.Create(padX, padY, Document.Width - padX * 2, Document.Height - padY * 2);
        }
        ScheduleRender(interactive: false, preserveSnapshot: true);
    }

    public void SetCropAspect(string? aspectPreset)
    {
        _cropAspectPreset = aspectPreset;
        if (_activeCropRect is SKRect r && !string.IsNullOrEmpty(aspectPreset) && aspectPreset != "Free")
        {
            float ratio = aspectPreset switch { "1:1" => 1f, "4:5" => 0.8f, "16:9" => 16f / 9f, "9:16" => 9f / 16f, _ => 0f };
            if (ratio > 0f)
            {
                float nh = Math.Clamp(r.Width / ratio, 40f, Document.Height);
                float nw = nh * ratio;
                _activeCropRect = SKRect.Create(Math.Clamp(r.MidX - nw * 0.5f, 0, Math.Max(0, Document.Width - nw)), Math.Clamp(r.MidY - nh * 0.5f, 0, Math.Max(0, Document.Height - nh)), Math.Min(nw, Document.Width), Math.Min(nh, Document.Height));
                ScheduleRender(interactive: false, preserveSnapshot: true);
            }
        }
    }

    public void ApplyCrop()
    {
        if (_activeCropRect is not SKRect cr || cr.Width < 16 || cr.Height < 16) return;
        if (SelectedIds.Count == 1 && Document.FindObjectById(SelectedIds.First()) is ImageObject img)
        {
            float ix = img.X - img.Width * 0.5f, iy = img.Y - img.Height * 0.5f;
            float nx = Math.Clamp((cr.Left - ix) / Math.Max(1f, img.Width), 0f, 0.95f);
            float ny = Math.Clamp((cr.Top - iy) / Math.Max(1f, img.Height), 0f, 0.95f);
            float nw = Math.Clamp(cr.Width / Math.Max(1f, img.Width), 0.05f, 1f - nx);
            float nh = Math.Clamp(cr.Height / Math.Max(1f, img.Height), 0.05f, 1f - ny);
            var old = img.CropNormalized;
            var merged = new Rect2D(old.X + nx * old.Width, old.Y + ny * old.Height, nw * old.Width, nh * old.Height);
            _activeCropRect = null;
            CropCommitted?.Invoke(this, (img, merged, false));
        }
        else
        {
            var norm = new Rect2D(cr.Left, cr.Top, cr.Width, cr.Height);
            _activeCropRect = null;
            CropCommitted?.Invoke(this, (null, norm, true));
        }
    }

    public void CancelCrop()
    {
        _activeCropRect = null;
        ScheduleRender(interactive: false, preserveSnapshot: true);
    }

    public void SetMagicWandOverlay(SKImage? overlay, SKRect? targetBounds)
    {
        _magicWandOverlay?.Dispose();
        _magicWandOverlay = overlay;
        _magicWandBounds = targetBounds;
        ScheduleRender(interactive: false, preserveSnapshot: true);
    }

    public void UndoPenPoint()
    {
        if (_penNodes.Count > 0)
        {
            _penNodes.RemoveAt(_penNodes.Count - 1);
            ScheduleRender(interactive: false, preserveSnapshot: true);
        }
    }

    public void FinishPenPath(bool closed)
    {
        if (_penNodes.Count >= 2)
        {
            var copy = _penNodes.Select(n => new BezierNode(n.X, n.Y, n.InX, n.InY, n.OutX, n.OutY)).ToList();
            _penNodes.Clear();
            _penCursorDoc = null;
            PenPathCompleted?.Invoke(this, (copy, closed));
        }
        else
        {
            CancelPenPath();
        }
    }

    public void CancelPenPath()
    {
        SetOsCursorHidden(false);
        _eyedropperDocPt = null;
        _penNodes.Clear();
        _penCursorDoc = null;
        ScheduleRender(interactive: false, preserveSnapshot: true);
    }
}

internal static class MathFEx
{
    public static float hypot(float dx, float dy) => MathF.Sqrt(dx * dx + dy * dy);
}
