# Imagenid Portable Guide

**Developer**: NaroTech Studio  
**Version**: 1.0.0  
**Platform**: Windows 11 (64-bit, `win-x64`)

## Contents
Keep these items together in the same folder (USB drive, external SSD, or any writable folder):
- `Imagenid-Portable.exe` — Native Windows portable launcher
- `Runtime\` — Complete self-contained Imagenid application, graphics engine, and Windows App SDK runtime
- `portable.flag` — Marker file enabling Portable Mode

## Running
1. Double-click **`Imagenid-Portable.exe`**.
2. No installation, no administrator rights, and no global .NET or Windows App SDK runtime required.
3. No installer registry entries are written.

## Portable Data Storage
All settings, SQLite recent projects index, auto-save recovery snapshots, and logs are automatically saved in:
`<PortableFolder>\Data\`

Move the entire Portable folder to another Windows 11 PC and your settings and workspace travel with it.

## Opening Project Files
You can drag any `.imagenid` file or image directly onto the Imagenid window, or pass a file path to `Imagenid-Portable.exe "path\to\project.imagenid"`.
