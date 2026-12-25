# Imagenid â€” Design Specification

**Developer**: NaroTech Studio  
**Platform**: Windows 11 (`win-x64`)  
**Version**: `1.0.0`  
**Date**: 2026-12-25

---

## 1. Intent & Goals

Imagenid is a genuine, native Windows 11 desktop graphics and text composition application by NaroTech Studio.

**Core Goals**:
- Native Windows 11 Fluent UI with Mica backdrop, native title bar, Segoe UI Variable, Light/Dark themes, DPI scaling, menus, tooltips, drag-and-drop, clipboard integration, and keyboard shortcuts.
- High-performance, non-destructive SkiaSharp scene graph rendering editable objects at arbitrary export resolutions (never flattened screen captures).
- Full feature set for poster design, thumbnails, typography, logos, and social graphics:
  - Text + 12+ editable effects (shadow, inner shadow, glow, stroke, background box, reflection, emboss, curve, blur, bezier mask, gradient, texture).
  - Editable 3D text (oblique & perspective extrusion, depth, angle, darken, solid/gradient depth fill, directional/specular lighting, X/Y tilt, ground 3D shadow).
  - 22 vector shapes + customizable arrows + freehand/bezier vector paths + original procedural sticker library & Unicode emoji picker.
  - Drawing tools (pen, brush, neon glow, dashed, eraser, stroke smoothing, pointer pressure).
  - Background editing (solid, linear/radial gradient, transparent checkerboard, original procedural presets, custom image, resize/crop).
  - Image effects (brightness, contrast, saturation, hue, temperature, exposure, vignette, noise, stripes, blur, sharpen, color overlay, filters).
  - Background removal **local & non-destructive**: instant **chroma-key / color removal** (eyedropper/color, tolerance, edge smoothness/blur) + interactive **manual Erase / Restore brush** (size, feather, zoom/pan, non-destructive mask/layer).
  - Interactive 4-point **Perspective** editing with Apply/Cancel and Undo/Redo.
  - Full Layers panel (rename, reorder, show/hide, lock/unlock, duplicate, delete, group/ungroup, multi-select, align/distribute).
  - Versioned **`.imagenid`** ZIP project format (embedded assets, SHA-256 references, non-flattened JSON scene graph, thumbnail) + SQLite local index (recent projects, auto-save/recovery, saved text styles, preferences).
  - High-resolution **PNG, JPEG, WebP** export with custom dimensions, scale multiplier, quality, transparency, and live preview.
  - Production-ready **`Imagenid-Setup.exe`** (NSIS) and **`Imagenid-Portable.exe`** (with `/Runtime` folder and `Data\` beside the executable).

**Non-Goals & Legal Boundaries**:
- Zero proprietary third-party source code, fonts, stickers, presets, or assets copied or redistributed.
- Zero cloud API requirement for core editing or background removal.
- Zero Electron, WebView, or browser-based primary UI.
- No fake/placeholder buttons: every visible control maps to working code.

---

## 2. Approaches Considered

| Approach | Summary | Trade-offs | Decision |
|---|---|---|---|
| **A. WinUI 3 (Unpackaged, Self-Contained) + SkiaSharp Scene Graph** | `Imagenid.Core` (engine, renderer, format, SQLite) + `Imagenid.App` (native WinUI 3 Mica UI) + `Imagenid.Tests` (xUnit). Published `win-x64` self-contained. | Native Windows 11 Mica, deterministic high-res rendering, testable headless engine. 3D text uses genuine path-based multi-layer perspective extrusion & shading. | **Selected** |
| **B. WinUI 3 + Win2D / Direct3D** | Deep D3D shaders for canvas & 3D. | Fragile native deployment, slow SVG/HarfBuzz/WebP parity, hard to unit-test without GPU. | Rejected |
| **C. WPF / Avalonia + SkiaSharp** | Simpler single-file packaging. | Loses native WinUI 3 Fluent controls and Windows 11 Mica integration required by spec. | Rejected |

---

## 3. Architecture

```text
Imagenid.sln
â”œâ”€â”€ src/
â”‚   â”œâ”€â”€ Imagenid.Core/           # Pure .NET 10 library (zero UI dependencies)
â”‚   â”‚   â”œâ”€â”€ Model/              # Scene graph: ProjectDocument, CanvasLayer, TextObject,
â”‚   â”‚   â”‚                       #   ShapeObject, ImageObject, StickerObject, DrawingObject,
â”‚   â”‚   â”‚                       #   GroupObject, BrushDefinition, Effects, PerspectiveQuad
â”‚   â”‚   â”œâ”€â”€ Rendering/          # SkiaSharp scene renderer, 3D extrusion/lighting engine,
â”‚   â”‚   â”‚                       #   text curve/emboss/mask/reflection, ColorMatrix filters,
â”‚   â”‚   â”‚                       #   vignette/noise/stripes, perspective homography, grid/guides
â”‚   â”‚   â”œâ”€â”€ BackgroundRemoval/  # Chroma-key color remover + erase/restore feathered mask ops
â”‚   â”‚   â”œâ”€â”€ History/            # Undo/Redo command/snapshot stack with coalescing
â”‚   â”‚   â”œâ”€â”€ Serialization/      # Versioned .imagenid ZIP container reader/writer + asset store
â”‚   â”‚   â”œâ”€â”€ Storage/            # SQLite store (recent projects, auto-save, saved styles, prefs)
â”‚   â”‚   â”œâ”€â”€ Export/             # High-res PNG/JPEG/WebP renderer & estimator
â”‚   â”‚   â”œâ”€â”€ Assets/             # Procedural sticker shapes, gradient presets, text style presets
â”‚   â”‚   â””â”€â”€ Geometry/           # 22 BoundedShape paths, Arrow builder, Bezier/smoothing helpers
â”‚   â”‚
â”‚   â”œâ”€â”€ Imagenid.App/            # Native WinUI 3 Windows 11 Desktop App
â”‚   â”‚   â”œâ”€â”€ App.xaml / App.cs   # Startup, theme, portable mode detection, exception guard
â”‚   â”‚   â”œâ”€â”€ Services/           # AppPaths (Installed vs Portable Data\), DialogService,
â”‚   â”‚   â”‚                       #   ClipboardService, ShortcutService, FontService, AutoSaveService
â”‚   â”‚   â”œâ”€â”€ Controls/           # Interactive CanvasControl (SkiaSharp), ColorGradientPicker,
â”‚   â”‚   â”‚                       #   MaskEraserControl, PerspectiveOverlay, TransformHandles
â”‚   â”‚   â”œâ”€â”€ ViewModels/         # MVVM state connecting UI â†” Imagenid.Core
â”‚   â”‚   â”œâ”€â”€ Dialogs/            # New/Resize Canvas, Export, Text Editor, Cutout/Eraser,
â”‚   â”‚   â”‚                       #   Gradient Builder, Color Picker, Perspective, About, Shortcuts
â”‚   â”‚   â””â”€â”€ MainWindow.xaml     # Native TitleBar + Mica, MenuBar, Quick Toolbar, Left Tool Rail,
â”‚   â”‚                           #   Central Canvas, Right Inspector, Layers Panel, StatusBar
â”‚   â”‚
â”‚   â””â”€â”€ Imagenid.Launcher/       # Lightweight native launcher / Portable mode bootstrapper
â”‚                               #   (Imagenid-Portable.exe placed beside /Runtime for clean UX)
â”œâ”€â”€ tests/
â”‚   â””â”€â”€ Imagenid.Tests/          # xUnit tests covering model, undo/redo, .imagenid round-trip,
â”‚                               #   shapes, 3D/text rendering, effects, bg removal, export
â”œâ”€â”€ installer/
â”‚   â””â”€â”€ Imagenid.nsi             # NSIS 3.10 installer script (Setup, shortcuts, .imagenid assoc,
â”‚                               #   uninstall, upgrade, version metadata)
â””â”€â”€ Release/
    â”œâ”€â”€ Setup/Imagenid-Setup.exe
    â”œâ”€â”€ Portable/
    â”‚   â”œâ”€â”€ Imagenid-Portable.exe
    â”‚   â””â”€â”€ Runtime/
    â””â”€â”€ Documentation/
```

---

## 4. Key Engineering Decisions

1. **Unpackaged Self-Contained Deployment**: `WindowsPackageType=None`, `WindowsAppSDKSelfContained=true`, `SelfContained=true`, `RuntimeIdentifier=win-x64`. Both Setup and Portable share the exact same published binaries.
2. **Portable Mode Detection**: If `portable.flag` exists next to the executable (or launched via `Imagenid-Portable.exe` which sets `IMAGENID_PORTABLE=1` and launches `Runtime\Imagenid.App.exe`), **all** settings, SQLite DB, auto-saves, imported fonts, recent list, and logs are stored in `<PortableRoot>\Data\`. Zero registry writes.
3. **Interactive Canvas Rendering**: SkiaSharp `SKXamlCanvas` (or WinUI `SwapChainPanel`/Software+GPU `WriteableBitmap` fallback) renders the document scene graph directly with crisp vector zoom/pan, selection bounds, resize/width/rotate handles, alignment guides, snapping, grid, and checkerboard transparency. Wait: using a dedicated `SwapChainPanel`/`WriteableBitmap` backed by `SKSurface` guarantees rock-solid compatibility on every Windows 11 GPU and headless/software environment with zero `SkiaSharp.Views.WinUI` package version mismatch against Windows App SDK 2.x!
4. **Non-Destructive Scene Graph**: Every mutation (text, effects, 3D, shapes, image filters, chroma-key, erase mask, perspective quad, layers, groups) is stored as structured editable state in `ProjectDocument`. Eraser/restore masks are stored as embedded PNG alpha masks inside `.imagenid`.
5. **High-Res Export**: `ProjectExporter` creates a fresh offscreen `SKSurface` at the target output pixel dimensions and invokes the exact same `SceneRenderer` with `isExport: true` (no selection chrome/handles/grid).
6. **File Format (`.imagenid` v1)**: ZIP archive containing `manifest.json`, `document.json`, `assets/<sha256>.<ext>`, and `thumbnail.png`.
7. **Brand Icon**: Multi-resolution `Imagenid.ico` generated from [Logo/logo.png](../../../Logo/logo.png) (`16, 24, 32, 48, 64, 128, 256` px).
8. **Fonts**: Enumerate installed Windows system fonts via `SKFontManager.Default` + allow importing user `.ttf`/`.otf` files (embedded in `.imagenid` when saved). Bundle zero third-party copyrighted fonts.

---

## 5. Verification Strategy

- Automated unit & integration tests (`dotnet test`) verifying:
  - Scene graph CRUD, grouping, locking, visibility, z-order, alignment/distribution
  - Undo/Redo stack + slider coalescing + redo invalidation
  - `.imagenid` ZIP save/load round-trip including embedded images, masks, gradients, 3D params, perspective quads
  - SQLite persistence (recent projects, auto-save recovery, saved text styles)
  - Rendering non-blank pixel verification for text, effects, curved text, 3D extruded text, all 22 shapes, gradients, texture fills, image adjustments, chroma-key, mask erase/restore, perspective homography, drawing strokes
  - PNG (with alpha), JPEG, and WebP high-resolution export dimensions and valid encoded headers
- Manual/automated smoke launch of both **installed** (`Imagenid-Setup.exe` installed build) and **portable** (`Imagenid-Portable.exe`) editions confirming startup, Mica window, portable `Data\` isolation, and clean NSIS script compilation.

