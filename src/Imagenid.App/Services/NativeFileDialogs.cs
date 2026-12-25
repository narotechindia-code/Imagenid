using System.IO;
using System.Runtime.InteropServices;

namespace Imagenid.App.Services;

/// <summary>
/// Native Win32 file dialogs (comdlg32 GetOpenFileNameW / GetSaveFileNameW).
/// Unlike WinRT FileOpenPicker/FileSavePicker, these work reliably in unpackaged
/// WinUI 3 apps under BOTH standard and elevated (Administrator) processes.
/// </summary>
public static class NativeFileDialogs
{
    private const int OFN_PATHMUSTEXIST = 0x00000800;
    private const int OFN_FILEMUSTEXIST = 0x00001000;
    private const int OFN_OVERWRITEPROMPT = 0x00000002;
    private const int OFN_NOCHANGEDIR = 0x00000008;
    private const int OFN_EXPLORER = 0x00080000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENFILENAME
    {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public string? lpstrFilter;
        public string? lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public string lpstrFile;
        public int nMaxFile;
        public string? lpstrFileTitle;
        public int nMaxFileTitle;
        public string? lpstrInitialDir;
        public string? lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        public string? lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public string? lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved;
        public int FlagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetOpenFileNameW(ref OPENFILENAME ofn);

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetSaveFileNameW(ref OPENFILENAME ofn);

    /// <summary>
    /// Filter format: pairs separated by '|', e.g. "Images|*.png;*.jpg;*.webp|All Files|*.*"
    /// </summary>
    public static string? OpenFile(IntPtr ownerHwnd, string title, string filter)
    {
        var buffer = new string('\0', 1024);
        var ofn = new OPENFILENAME
        {
            lStructSize = Marshal.SizeOf<OPENFILENAME>(),
            hwndOwner = ownerHwnd,
            lpstrFilter = filter.Replace('|', '\0') + "\0\0",
            nFilterIndex = 1,
            lpstrFile = buffer,
            nMaxFile = buffer.Length,
            lpstrTitle = title,
            Flags = OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR
        };

        if (!GetOpenFileNameW(ref ofn)) return null;
        var path = ofn.lpstrFile.TrimEnd('\0');
        return string.IsNullOrWhiteSpace(path) ? null : path;
    }

    public static string? SaveFile(IntPtr ownerHwnd, string title, string filter, string suggestedFileName, string defaultExt)
    {
        var safeName = string.IsNullOrWhiteSpace(suggestedFileName) ? "untitled" : suggestedFileName;
        foreach (var ch in Path.GetInvalidFileNameChars()) safeName = safeName.Replace(ch, '_');

        var buffer = safeName + new string('\0', Math.Max(256, 1024 - safeName.Length));
        var ofn = new OPENFILENAME
        {
            lStructSize = Marshal.SizeOf<OPENFILENAME>(),
            hwndOwner = ownerHwnd,
            lpstrFilter = filter.Replace('|', '\0') + "\0\0",
            nFilterIndex = 1,
            lpstrFile = buffer,
            nMaxFile = buffer.Length,
            lpstrTitle = title,
            lpstrDefExt = defaultExt.TrimStart('.'),
            Flags = OFN_EXPLORER | OFN_OVERWRITEPROMPT | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR
        };

        if (!GetSaveFileNameW(ref ofn)) return null;
        var path = ofn.lpstrFile.TrimEnd('\0');
        return string.IsNullOrWhiteSpace(path) ? null : path;
    }
}
