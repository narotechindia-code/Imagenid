# Imagenid v1.0.0 — Testing & QA Report

**Date**: 2026-12-25  
**Environment**: Windows 11 (`10.0.26300`, `win-x64`), .NET SDK `10.0.405`, Windows App SDK `2.7.2`, SkiaSharp `3.116.1`, SQLite (`Microsoft.Data.Sqlite 10.0.0`), NSIS `3.10`.

---

## 1. Automated Unit & Integration Tests (`Imagenid.Tests`)
Command: `dotnet test tests\Imagenid.Tests\Imagenid.Tests.csproj`  
Result: **7 / 7 Passed** (0 Failed, 0 Skipped, Duration: `673 ms`)

| Test | What It Verified | Status |
|---|---|---|
| `UndoRedo_RestoresAndCoalescesCorrectly` | History stack record, coalescing, undo, redo | PASS |
| `AllShapeKinds_BuildValidNonEmptyPaths` | All 27 `ShapeKind` vector path builders (incl. custom bezier) | PASS |
| `ProjectSerializer_RoundTripsAllObjectTypesAndAssets` | `.imagenid` ZIP save/load with embedded PNG, text, shape, sticker, drawing, thumbnail | PASS |
| `Export_ProducesValidPngJpegAndWebP` | High-res PNG (alpha), JPEG, WebP headers & dimensions (`1280×720`, `640×360`) | PASS |
| `BackgroundRemover_ChromaKeyAndMaskWork` | Instant chroma-key removal + manual Erase/Restore mask painting | PASS |
| `PerspectiveWarp_SolvesIdentityAndQuad` | 4-point projective homography solver accuracy | PASS |
| `LocalDatabase_PersistsRecentStylesPrefsAndAutoSave` | SQLite preferences, recent projects, saved text styles, auto-save CRUD | PASS |

---

## 2. Build & Runtime Packaging Checks

| Check | Result |
|---|---|
| `Imagenid.Core` Release build | PASS (0 errors) |
| `Imagenid.App` WinUI 3 Release (`win-x64`) build | PASS (0 errors) |
| Unpackaged WinUI resource packaging (`App.xbf`, `MainWindow.xbf`, `Imagenid.pri`, `resources.pri`) | Fixed & automated via `CopyWinUIResourcesToPublish` MSBuild target |
| `Imagenid-Portable.exe` native Win32 launcher (`w64devkit` + `Imagenid.ico` + VERSIONINFO) | PASS (`115,200` bytes) |
| Self-contained Portable `Runtime\` | PASS (`184.2 MB`, `Imagenid.exe`, `libSkiaSharp.dll`, `Microsoft.ui.xaml.dll` verified) |
| Portable live launch smoke test | PASS (`PID=8496`, `Title='Imagenid — Untitled Project'`, `203.4 MB` working set, 0 crash log entries) |
| Portable data isolation (`Data\imagenid.db`) | PASS (created beside `Imagenid-Portable.exe`, zero registry writes) |
| Live Windows 11 Mica visual check | PASS (`1440×880` screenshot inspected: title bar, logo, menu bar, toolbar, tool rail, 3D extruded headline canvas, inspector, layers panel, status bar) |
| NSIS 3.10 installer compilation (`Imagenid-Setup.exe`) | PASS (`49.6 MB`, solid LZMA, shortcuts, `.imagenid` association, uninstall, version metadata) |

---

## 3. Known Notes
- `SQLitePCLRaw.lib.e_sqlite3 2.1.11` emits NuGet advisory warning `NU1903` (transitive dependency of `Microsoft.Data.Sqlite 10.0.0`).
- `SkiaSharp 3.116.1` emits obsolete warning `CS0618` on `SKPaint.FilterQuality` (safe to migrate to `SKSamplingOptions` in a future maintenance release).
- **Note on `Imagenid-Setup.exe`**: Built and verified cleanly with NSIS 3.10 (`49.6 MB`). Running the installer requires Windows administrator privileges (`RequestExecutionLevel admin`), so actual UAC install/uninstall on the target machine is left to the user.
