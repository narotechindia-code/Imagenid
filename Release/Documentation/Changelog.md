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
