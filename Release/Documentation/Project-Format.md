# Imagenid Project Format (`.imagenid` v1.0)

`.imagenid` is a versioned, non-flattened ZIP container format designed for lossless project round-tripping.

## Archive Structure
```text
project.imagenid (ZIP)
├── manifest.json          # Format version, app version, title, dimensions, DPI, SHA-256 asset map
├── document.json          # Complete editable scene graph (camelCase JSON, polymorphic "$type")
├── thumbnail.png          # Rendered 320px preview thumbnail (PNG)
└── assets/
    └── <sha256_24>.<ext>  # Content-addressed embedded images, erase masks, textures, custom fonts
```

## Polymorphic Scene Object Types (`$type`)
- `text` — Text content, font family / embedded custom font asset, spacing, curve, fill/gradient/texture, background pill, reflection, shadow, inner shadow, stroke, emboss, 3D extrusion/lighting/tilt, ground shadow, perspective quad, bezier mask.
- `shape` — 27 shape kinds (rectangle, rounded rectangle, circle, ellipse, triangle, right triangle, diamond, pentagon, hexagon, octagon, polygon, star, heart, drop, lightning, arc, line, arrow, double arrow, vertical arrow, 3 speech bubbles, post, curved post, banner exit, custom bezier) + full effects & 3D.
- `image` — Embedded asset ID, crop rect, circular/rounded crop, color adjustments (brightness, contrast, saturation, hue, temperature, exposure, blur, sharpen, vignette, color overlay, preset), chroma-key settings, non-destructive erase mask PNG asset ID.
- `sticker` — Built-in procedural SVG ID, raw SVG markup, Unicode emoji, or embedded PNG asset ID + tint & effects.
- `drawing` — List of smooth vector strokes (`pen`, `brush`, `neon`, `dashed`, `eraser`) with pressure data.
- `group` — Nested child objects preserving transform & layer hierarchy.
