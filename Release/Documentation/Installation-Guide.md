# Imagenz Installation Guide

**Developer**: NaroTech Studio  
**Version**: 1.0.0  
**Platform**: Windows 11 (64-bit, `win-x64`)

## Installing Setup Edition
1. Run `Imagenz-Setup.exe`.
2. Choose the installation directory (default: `C:\Program Files\NaroTech Studio\Imagenz`).
3. Optionally enable:
   - **Desktop Shortcut**
   - **Associate `.imagenz` Project Files** (opens double-clicked `.imagenz` files directly in Imagenz)
4. Click **Install**. No separate .NET Runtime or Windows App SDK installation is required — everything is self-contained.
5. Launch **Imagenz** from the Start Menu or Desktop shortcut.

## User Data Location
- Installed edition stores local settings, SQLite recent projects database, auto-saves, and logs in:  
  `%LocalAppData%\NaroTech\Imagenz\`

## Upgrading & Uninstalling
- To upgrade, run the newer `Imagenz-Setup.exe`; it upgrades in place cleanly.
- To uninstall, open **Windows Settings → Apps → Installed apps → Imagenz → Uninstall** (or run `Uninstall.exe` in the install folder). File associations, shortcuts, and program files are removed cleanly.
