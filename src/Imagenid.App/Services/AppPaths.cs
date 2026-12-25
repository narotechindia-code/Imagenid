using System.IO;

namespace Imagenid.App.Services;

public static class AppPaths
{
    public static bool IsPortable { get; }
    public static string DataRoot { get; }
    public static string DatabasePath { get; }
    public static string AutoSaveDir { get; }
    public static string LogsDir { get; }
    public static string CustomFontsDir { get; }
    public static string CustomStickersDir { get; }

    static AppPaths()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var envPortable = Environment.GetEnvironmentVariable("IMAGENID_PORTABLE") == "1";
        var envPortableDir = Environment.GetEnvironmentVariable("IMAGENID_PORTABLE_DIR");
        var flagHere = File.Exists(Path.Combine(baseDir, "portable.flag"));
        var parentDir = Directory.GetParent(baseDir)?.FullName;
        var flagParent = parentDir != null && File.Exists(Path.Combine(parentDir, "portable.flag"));

        IsPortable = envPortable || flagHere || flagParent;

        if (IsPortable)
        {
            var root = !string.IsNullOrWhiteSpace(envPortableDir)
                ? envPortableDir
                : (flagParent && !flagHere && parentDir != null ? parentDir : baseDir);
            DataRoot = Path.Combine(root, "Data");
        }
        else
        {
            DataRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NaroTech", "Imagenid");
        }

        DatabasePath = Path.Combine(DataRoot, "imagenid.db");
        AutoSaveDir = Path.Combine(DataRoot, "AutoSave");
        LogsDir = Path.Combine(DataRoot, "Logs");
        CustomFontsDir = Path.Combine(DataRoot, "Fonts");
        CustomStickersDir = Path.Combine(DataRoot, "Stickers");

        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(AutoSaveDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(CustomFontsDir);
        Directory.CreateDirectory(CustomStickersDir);
    }
}
