# Imagenid — Implementation Plan

1. **Bootstrap Solution & Assets**
   - Generate multi-resolution `Imagenid.ico` and app PNG assets from `Logo/logo.png`.
   - Create `Imagenid.sln`, `src/Imagenid.Core`, `src/Imagenid.App`, `src/Imagenid.PortableLauncher`, and `tests/Imagenid.Tests`.
   - Configure `NUGET_PACKAGES=X:\NaroLibSpace\nuget`, `DOTNET_CLI_HOME=X:\NaroLibSpace\.dotnet`, and restore `SkiaSharp`, `SkiaSharp.HarfBuzz`, `Svg.Skia`, `Microsoft.Data.Sqlite`, `Microsoft.WindowsAppSDK.WinUI`, `xunit`.

2. **Core Domain Model & History (`Imagenid.Core`)**
   - Implement `ProjectDocument`, `CanvasBackground`, `CanvasEffects`, `SceneObject` hierarchy (`TextObject`, `ShapeObject`, `ImageObject`, `StickerObject`, `DrawingObject`, `GroupObject`), `BrushDefinition` (solid, linear/radial gradient, texture), `ShadowEffect`, `InnerShadowEffect`, `StrokeEffect`, `EmbossEffect`, `TextBackgroundEffect`, `ReflectionEffect`, `ThreeDSettings`, `BezierMask`, `PerspectiveQuad`, `ImageAdjustments`, `ChromaKeySettings`.
   - Implement `UndoRedoManager` with snapshot/command coalescing and clean change events.

3. **Geometry, Procedural Assets & Background Removal (`Imagenid.Core`)**
   - Implement all 22 `BoundedShape` vector paths + custom Polygon/Star + Arrow builder + Bezier path smoothing.
   - Build original procedural sticker library (badges, ribbons, frames, icons, callouts, social markers), gradient presets, background presets, and text style presets.
   - Implement `BackgroundRemover`: chroma-key color removal (RGB/Lab tolerance + feather blur) and feathered Erase/Restore mask painting.

4. **SkiaSharp Scene Graph Renderer & High-Res Exporter (`Imagenid.Core`)**
   - Build `SceneRenderer` with full transform hierarchy, grouping, opacity, clipping, grid/guides, checkerboard transparency, selection handles, and smart snap guide computation.
   - Implement text shaping/wrapping/alignment/letter+line spacing/curve, plus all text effects (outer shadow/glow, inner shadow, stroke, background box, reflection, emboss, bezier mask, gradient, texture fill, blur).
   - Implement **3D Text Engine**: multi-layer oblique & perspective extrusion, X/Y/Z rotation, solid/gradient/auto-darkened side material, directional/specular lighting, bevel simulation, ground 3D shadow.
   - Implement image adjustments (`SKColorFilter` matrix for brightness/contrast/saturation/hue/exposure/temperature, blur, sharpen, vignette, noise, stripes, color overlay, filter presets).
   - Implement 4-point **Perspective Homography** rendering (subdivided mesh homography for crisp distortion).
   - Implement `ProjectExporter` for PNG (lossless + alpha), JPEG (quality + bg), and WebP (lossy/lossless + alpha) at custom resolution/scale.

5. **Project Format & Local Storage (`Imagenid.Core`)**
   - Implement `.imagenid` versioned ZIP container serializer/deserializer with SHA-256 deduplicated asset storage, custom font embedding, and embedded `thumbnail.png`.
   - Implement `LocalDatabase` (SQLite) for recent projects, auto-save/recovery registry, saved text styles, and preferences, supporting both Installed (`%LocalAppData%\NaroTech\Imagenid`) and Portable (`<PortableRoot>\Data`) modes.

6. **Automated Test Suite (`Imagenid.Tests`)**
   - Write comprehensive xUnit tests covering model operations, Undo/Redo, `.imagenid` round-trip, SQLite storage, all 22 shapes, text/3D rendering, image effects, chroma-key/mask removal, perspective homography, and PNG/JPEG/WebP export.
   - Verify `dotnet test` passes 100%.

7. **Native Windows 11 WinUI 3 Application (`Imagenid.App`)**
   - Build `MainWindow.xaml` with native TitleBar + Mica backdrop, MenuBar (File, Edit, Image, Object, View, Help), Quick Access Toolbar, Left Tool Rail, Central interactive SkiaSharp Canvas, Right Contextual Properties Inspector, Layers Panel, Bottom Status Bar & Zoom controls.
   - Wire full interactivity: selection, marquee multi-select, drag/resize/max-width/rotate handles, smart snapping, Space+Pan, wheel zoom, drag-and-drop image import, clipboard image/object copy/paste, inline text editing, live freehand/pen/brush/eraser/neon/dashed drawing with stylus pressure, interactive 4-point perspective editing, interactive Erase/Restore + Chroma-key cutout dialog, gradient stop editor, font browser + custom font import, sticker & emoji picker, resize/crop canvas dialog, export preview dialog, recent projects/templates start panel, keyboard shortcuts dialog.
   - Generate and wire `Imagenid.ico` across Window, EXE, and installer.

8. **Packaging & Distribution (`Release/`)**
   - Publish `Imagenid.App` self-contained (`win-x64`, `WindowsPackageType=None`, `WindowsAppSDKSelfContained=true`).
   - Build `Imagenid-Portable.exe` native launcher + `Release/Portable/Runtime/` (with `portable.flag` and zero installer/registry dependencies) + ZIP archive.
   - Compile `installer/Imagenid.nsi` with NSIS 3.10 into `Release/Setup/Imagenid-Setup.exe` (wizard, dir select, Start Menu + optional desktop shortcut, `.imagenid` file association, upgrade handling, clean uninstall, version metadata).
   - Write complete `Release/Documentation/` set (`Installation-Guide.md`, `Portable-Guide.md`, `Feature-Research.md`, `Project-Format.md`, `Keyboard-Shortcuts.md`, `Changelog.md`, `Testing-Report.md`).

9. **End-to-End QA & Cleanup**
   - Execute full build + test suite + smoke-test both `Imagenid-Portable.exe` and `Imagenid-Setup.exe` (install check, binary parity, portable `Data\` creation, real exported PNG/JPEG/WebP visual sanity checks).
   - Clean up temporary scratch files and report final deliverables.
