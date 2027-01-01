# Imagenid Changelog

## v1.0.0 — 2026-12-25 (Initial Release)
- **Native Windows 11 App**: Built with WinUI 3, Windows App SDK, Mica backdrop, integrated title bar, Light/Dark themes, DPI awareness, menus, tooltips, drag-and-drop, and OS clipboard image pasting.
- **Graphics Engine (`Imagenid.Core`)**: High-performance SkiaSharp scene graph renderer with zoom/pan, marquee multi-select, smart alignment snap guides, grid overlay, layer reordering, grouping, lock, visibility, and coalescing Undo/Redo stack.
- **Text & 3D Text Engine**: Editable text layers with system & custom `.ttf`/`.otf` font import, curved text, letter/line spacing, alignment, background box, reflection, outer shadow/glow, inner shadow, stroke, blur, emboss/bevel, and multi-layer perspective/oblique 3D extrusion with lighting, X/Y tilt, and ground shadow.
- **Shapes, Stickers & Drawing**: 27 vector shapes, original geometric SVG sticker library, Unicode emoji picker, and smooth vector drawing tools (`Pen`, `Brush`, `Neon`, `Dashed`, `Eraser`) with stylus pressure support.
- **Image Effects & Background Removal**: ColorMatrix adjustments (`Brightness`, `Contrast`, `Saturation`, `Hue`, `Temperature`, `Exposure`), presets (`Vivid`, `Noir`, `Vintage`, `Warm`, `Cool`, `Dramatic`, `Fade`, `Sepia`, `Invert`), blur, sharpen, vignette, noise, diagonal stripes, color overlay, instant chroma-key removal with spill suppression, and interactive feathered Erase/Restore mask brush.
- **Perspective Editing**: Interactive 4-point projective homography warp with live green handle overlay.
- **Project Format & Storage**: Versioned `.imagenid` ZIP container with SHA-256 deduplicated assets + SQLite recent projects, auto-save recovery, saved text styles, and preferences.
- **Export**: High-resolution offscreen PNG (alpha), JPEG (quality), and WebP (alpha/quality) with live preview and custom resolution/scale.
- **Distribution**: Self-contained NSIS `Imagenid-Setup.exe` and `Imagenid-Portable.exe` (with `/Runtime` and portable `Data\`).

## v1.1.0 — 2026-12-25
- **Multi-Tab Documents**: Added document tab strip next to the menu bar (separated by a divider) with `+` New Tab button (`Ctrl+T`), Close Tab (`Ctrl+W`), independent per-tab undo/redo and zoom/pan, and inline rename by clicking the active tab name.
- **Drag-and-Drop & Clipboard Paste Fix**: Blank tabs now start clean (never resetting to the starter template on drag/drop or paste), and import handles File Explorer files, extensionless temp images, clipboard bitmaps (decoded via `BitmapDecoder`), HTML `<img>` drags, data URIs, and image URLs.
- **Custom Right-Click Context Menu**: Right-clicking any canvas element selects it and opens a contextual menu (Edit Text / Remove Background, Perspective, Cut/Copy/Paste/Duplicate, Arrange, Align, Group/Ungroup, Lock/Hide, Delete); right-clicking empty canvas shows quick creation actions.
- **Settings Menu & Built-in MCP Server**: Added `Settings` right before `Help` with General, MCP Server, and Image Search tabs. Built-in `imagenid-mcp` HTTP JSON-RPC 2.0 server (`http://127.0.0.1:3847/mcp/`) exposes **32 full-permission live tools** (tabs, document, export, screenshot, text/3D/shape/sticker/image/drawing CRUD, background removal, undo/redo, image search), optional Bearer token auth, auto-start toggle, one-click client config JSON copy, and live activity log.
- **Top Image Search Bar & Modal**: Added search bar in the top title bar opening an image search modal with thumbnails, Google Custom Search API support (plus zero-key Wikimedia Commons fallback and "Open Google Images" link), and targeted tab import (`Import` into any open tab or `+ Tab`).
- **Branding Cleanup**: Removed all remaining third-party reference app text and research files from source and documentation.

## v27.01.01 — 2027-01-01
- **Major Performance Overhaul (Zero-Stutter & 50+ Layer Speed)**:
  - Zero-copy direct `WriteableBitmap.PixelBuffer` rendering (`IBufferByteAccess`) with automatic pinned fallback buffer and VSync frame pacing (`CompositionTarget.Rendering`).
  - **3-tier split-layer drag caching** (`_dragBelowSnap` / `_dragAboveSnap`) makes dragging, rotating, and resizing any layer O(1) constant time even in 30–100+ layer projects.
  - Per-layer cached fast thumbnails (skips heavy 3D/shadow/blur/emboss passes for 24×24 layer icons) and cached document drop shadow / eyedropper loupe bitmaps.
  - Debounced undo/history (`CommitPreview`), lazy font list caching, in-place tab header & layer rename updates, and new Preview Quality selector (`Auto`, `Balanced`, `High Quality`) in Settings.
- **6 New Left-Rail Creative Tools**:
  - **Frames (`F`)**: Circle, Rounded Arch, Hexagon, Star, Heart, Diamond, Polaroid, Phone, Laptop & Film Strip frames with photo clipping, inner zoom/pan, corner radius, and borders.
  - **Eyedropper (`I`) & Centered Pixel-Grid Loupe**: Centered 11×11 nearest-neighbor magnified pixel grid circle with hidden OS cursor, cell lines, double-bordered center pixel highlight, live swatch dot + `#RRGGBB` pill, and Eyedropper button right beside every color control.
  - **Crop (`C`)**: Interactive rule-of-thirds overlay with draggable corners and aspect ratio locks (`Free`, `1:1`, `4:5`, `16:9`, `9:16`) for images or canvas.
  - **Magic Wand (`W`)**: Fast span-based flood selection with Tolerance, Contiguous toggle, Erase, and Extract to new layer.
  - **Templates & Brand Kit (`B`)**: 8 built-in original multi-layer templates + SQLite-persisted Brand Kit color palettes and fonts.
  - **Pen / Bezier Path (`P`)**: Interactive cubic Bezier path builder with sharp corners, smooth tangent handles, and close-on-first-node.
- **Google Fonts Installer (Left Rail)**: Search, preview, download/install, and uninstall Google Fonts directly (no API key required) + local `.ttf`/`.otf` import; installed fonts appear at the top of the Inspector font dropdown (`★`).
- **Live Smooth Color & Gradient Editing**: Non-modal native WinUI 3 `Flyout` color picker updates the canvas live while dragging (with Recent Colors, Color Harmonies, and WCAG AA/AAA contrast badge). Gradients add **Sweep (Conic)** mode, stop Reverse/Distribute/Randomize, SQLite custom presets, and live canvas preview.
- **Existing Subsystem Upgrades**:
  - **Text**: Strikethrough, Superscript/Subscript, Auto-fit width, Text Warp (`Arc`, `Wave`, `Arch`, `Flag`, `Bulge`), stroke `Join`/`Cap`/`Dashed`, Copy/Paste Style, saved SQLite text styles, and Find & Replace (`Ctrl+H`).
  - **Shapes**: Per-corner rounded radii, hollow ring cutouts, arrow/arc sliders, and Boolean ops (`Union`, `Subtract`, `Intersect`, `XOR`).
  - **Images & BG Removal**: `Highlights`, `Shadows`, `Clarity`, `Grain`, `Pixelate`, `ChromaticAberration`, `Duotone`, `Halftone`, 6 new filter presets (`Cyberpunk`, `GoldenHour`, `Matte`, `Polaroid`, `DuotoneNeon`, `Sketch`), auto-detect corner color, mask Undo/Redo, backdrop switcher, and Before/After split slider.
  - **Transform & Layers**: Numeric `X`/`Y`/`W`/`H` + Lock Aspect Ratio, `+90°` rotate, smart spacing badges, Step & Repeat pattern array, layer search filter, drag-reorder, color tags, double-click rename, Solo (`Alt+Click` eye), Clip to layer below, Group Inspector (`Flatten`), Merge Layers, and Paste in Place (`Ctrl+Shift+V`).
  - **Drawing**: `Calligraphy`, `Marker`, `Spray`, `Dotted` modes, Symmetry (`Horizontal`, `Vertical`, `Quad`, `Radial6`), `Shift` straight-line snap, live brush cursor ring, and Undo Last Stroke.
  - **Export & Workflow**: Multi-size **ICO** (`16–256`) and **PDF** export, off-UI-thread live file-size estimator, `0.5×–4×` scale chips, DPI, JPEG matte color, Copy PNG to clipboard, Magic Resize, persistent center guides, tab context menu, Batch Export (4 social sizes or all open tabs), startup Auto-Save Recovery prompt, and `Ctrl+K` Command Palette.
  - **MCP Server**: Expanded from 32 → **38 live tools** (`object_boolean_op`, `object_copy_style`, `document_magic_resize`, `document_find_replace_text`, `document_batch_export`, `text_style_save`).
