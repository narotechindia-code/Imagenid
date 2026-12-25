# Imagenid Installation Guide

**Developer**: NaroTech Studio  
**Version**: 1.0.0  
**Platform**: Windows 11 (64-bit, `win-x64`)

## Installing Setup Edition
1. Run `Imagenid-Setup.exe`.
2. Choose the installation directory (default: `C:\Program Files\NaroTech Studio\Imagenid`).
3. Optionally enable:
   - **Desktop Shortcut**
   - **Associate `.imagenid` Project Files** (opens double-clicked `.imagenid` files directly in Imagenid)
4. Click **Install**. No separate .NET Runtime or Windows App SDK installation is required — everything is self-contained.
5. Launch **Imagenid** from the Start Menu or Desktop shortcut.

## User Data Location
- Installed edition stores local settings, SQLite recent projects database, auto-saves, and logs in:  
  `%LocalAppData%\NaroTech\Imagenid\`

## Upgrading & Uninstalling
- To upgrade, run the newer `Imagenid-Setup.exe`; it upgrades in place cleanly.
- To uninstall, open **Windows Settings → Apps → Installed apps → Imagenid → Uninstall** (or run `Uninstall.exe` in the install folder). File associations, shortcuts, and program files are removed cleanly.
