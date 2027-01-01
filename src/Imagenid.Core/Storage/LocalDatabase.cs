using System.IO;
using Microsoft.Data.Sqlite;

namespace Imagenid.Core.Storage;

public sealed record RecentProjectItem(
    string FilePath,
    string Title,
    int Width,
    int Height,
    byte[]? ThumbnailPng,
    DateTime LastOpenedUtc);

public sealed record SavedTextStyleItem(
    string Id,
    string Name,
    string StyleJson,
    DateTime CreatedUtc);

public sealed record AutoSaveEntry(
    string DocId,
    string Title,
    string? OriginalPath,
    string RecoveryPath,
    DateTime SavedUtc);

public sealed record CustomGradientItem(
    string Id,
    string Name,
    string BrushJson,
    DateTime CreatedUtc);

public sealed record BrandPaletteItem(
    string Id,
    string Name,
    string ColorsCsv,
    DateTime CreatedUtc);

public sealed record BrandFontItem(
    string Id,
    string FamilyName,
    DateTime CreatedUtc);

public sealed class LocalDatabase : IDisposable
{
    private readonly string _connectionString;

    public LocalDatabase(string dbPath)
    {
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _connectionString = $"Data Source={dbPath}";
        InitializeSchema();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void InitializeSchema()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS recent_projects (
                file_path TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                width INTEGER NOT NULL,
                height INTEGER NOT NULL,
                thumbnail BLOB,
                last_opened_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS saved_text_styles (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                style_json TEXT NOT NULL,
                created_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS preferences (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS auto_saves (
                doc_id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                original_path TEXT,
                recovery_path TEXT NOT NULL,
                saved_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS recent_colors (
                hex TEXT PRIMARY KEY,
                used_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS custom_gradients (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                brush_json TEXT NOT NULL,
                created_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS brand_palettes (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                colors_csv TEXT NOT NULL,
                created_utc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS brand_fonts (
                id TEXT PRIMARY KEY,
                family_name TEXT NOT NULL,
                created_utc TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public void UpsertRecentProject(RecentProjectItem item)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO recent_projects (file_path, title, width, height, thumbnail, last_opened_utc)
            VALUES ($path, $title, $w, $h, $thumb, $dt)
            ON CONFLICT(file_path) DO UPDATE SET
                title = excluded.title,
                width = excluded.width,
                height = excluded.height,
                thumbnail = COALESCE(excluded.thumbnail, recent_projects.thumbnail),
                last_opened_utc = excluded.last_opened_utc;
            """;
        cmd.Parameters.AddWithValue("$path", item.FilePath);
        cmd.Parameters.AddWithValue("$title", item.Title);
        cmd.Parameters.AddWithValue("$w", item.Width);
        cmd.Parameters.AddWithValue("$h", item.Height);
        cmd.Parameters.AddWithValue("$thumb", (object?)item.ThumbnailPng ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$dt", item.LastOpenedUtc.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public List<RecentProjectItem> GetRecentProjects(int limit = 20)
    {
        var list = new List<RecentProjectItem>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT file_path, title, width, height, thumbnail, last_opened_utc
            FROM recent_projects
            ORDER BY last_opened_utc DESC
            LIMIT $lim;
            """;
        cmd.Parameters.AddWithValue("$lim", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new RecentProjectItem(
                r.GetString(0),
                r.GetString(1),
                r.GetInt32(2),
                r.GetInt32(3),
                r.IsDBNull(4) ? null : (byte[])r[4],
                DateTime.Parse(r.GetString(5)).ToUniversalTime()));
        }
        return list;
    }

    public void RemoveRecentProject(string filePath)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM recent_projects WHERE file_path = $path;";
        cmd.Parameters.AddWithValue("$path", filePath);
        cmd.ExecuteNonQuery();
    }

    public void SetPreference(string key, string value)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO preferences (key, value) VALUES ($k, $v)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    public string? GetPreference(string key, string? defaultValue = null)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM preferences WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string ?? defaultValue;
    }

    public void SaveTextStyle(SavedTextStyleItem item)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO saved_text_styles (id, name, style_json, created_utc)
            VALUES ($id, $name, $json, $dt)
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, style_json = excluded.style_json;
            """;
        cmd.Parameters.AddWithValue("$id", item.Id);
        cmd.Parameters.AddWithValue("$name", item.Name);
        cmd.Parameters.AddWithValue("$json", item.StyleJson);
        cmd.Parameters.AddWithValue("$dt", item.CreatedUtc.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public List<SavedTextStyleItem> GetSavedTextStyles()
    {
        var list = new List<SavedTextStyleItem>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, style_json, created_utc FROM saved_text_styles ORDER BY created_utc DESC;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new SavedTextStyleItem(
                r.GetString(0), r.GetString(1), r.GetString(2),
                DateTime.Parse(r.GetString(3)).ToUniversalTime()));
        }
        return list;
    }

    public void UpsertAutoSave(AutoSaveEntry entry)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO auto_saves (doc_id, title, original_path, recovery_path, saved_utc)
            VALUES ($id, $title, $orig, $rec, $dt)
            ON CONFLICT(doc_id) DO UPDATE SET
                title = excluded.title,
                original_path = excluded.original_path,
                recovery_path = excluded.recovery_path,
                saved_utc = excluded.saved_utc;
            """;
        cmd.Parameters.AddWithValue("$id", entry.DocId);
        cmd.Parameters.AddWithValue("$title", entry.Title);
        cmd.Parameters.AddWithValue("$orig", (object?)entry.OriginalPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$rec", entry.RecoveryPath);
        cmd.Parameters.AddWithValue("$dt", entry.SavedUtc.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public List<AutoSaveEntry> GetAutoSaves()
    {
        var list = new List<AutoSaveEntry>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT doc_id, title, original_path, recovery_path, saved_utc FROM auto_saves ORDER BY saved_utc DESC;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new AutoSaveEntry(
                r.GetString(0),
                r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.GetString(3),
                DateTime.Parse(r.GetString(4)).ToUniversalTime()));
        }
        return list;
    }

    public void DeleteAutoSave(string docId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM auto_saves WHERE doc_id = $id;";
        cmd.Parameters.AddWithValue("$id", docId);
        cmd.ExecuteNonQuery();
    }

    public void DeleteTextStyle(string id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM saved_text_styles WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void AddRecentColor(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO recent_colors (hex, used_utc) VALUES ($hex, $dt)
            ON CONFLICT(hex) DO UPDATE SET used_utc = excluded.used_utc;
            DELETE FROM recent_colors WHERE hex NOT IN (
                SELECT hex FROM recent_colors ORDER BY used_utc DESC LIMIT 16
            );
            """;
        cmd.Parameters.AddWithValue("$hex", hex.Trim().ToUpperInvariant());
        cmd.Parameters.AddWithValue("$dt", DateTime.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public List<string> GetRecentColors(int limit = 16)
    {
        var list = new List<string>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT hex FROM recent_colors ORDER BY used_utc DESC LIMIT $lim;";
        cmd.Parameters.AddWithValue("$lim", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    public void SaveCustomGradient(CustomGradientItem item)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO custom_gradients (id, name, brush_json, created_utc)
            VALUES ($id, $name, $json, $dt)
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, brush_json = excluded.brush_json;
            """;
        cmd.Parameters.AddWithValue("$id", item.Id);
        cmd.Parameters.AddWithValue("$name", item.Name);
        cmd.Parameters.AddWithValue("$json", item.BrushJson);
        cmd.Parameters.AddWithValue("$dt", item.CreatedUtc.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public List<CustomGradientItem> GetCustomGradients()
    {
        var list = new List<CustomGradientItem>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, brush_json, created_utc FROM custom_gradients ORDER BY created_utc DESC;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new CustomGradientItem(
                r.GetString(0), r.GetString(1), r.GetString(2),
                DateTime.Parse(r.GetString(3)).ToUniversalTime()));
        }
        return list;
    }

    public void DeleteCustomGradient(string id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM custom_gradients WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void SaveBrandPalette(BrandPaletteItem item)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO brand_palettes (id, name, colors_csv, created_utc)
            VALUES ($id, $name, $csv, $dt)
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, colors_csv = excluded.colors_csv;
            """;
        cmd.Parameters.AddWithValue("$id", item.Id);
        cmd.Parameters.AddWithValue("$name", item.Name);
        cmd.Parameters.AddWithValue("$csv", item.ColorsCsv);
        cmd.Parameters.AddWithValue("$dt", item.CreatedUtc.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public List<BrandPaletteItem> GetBrandPalettes()
    {
        var list = new List<BrandPaletteItem>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, colors_csv, created_utc FROM brand_palettes ORDER BY created_utc DESC;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new BrandPaletteItem(r.GetString(0), r.GetString(1), r.GetString(2), DateTime.Parse(r.GetString(3)).ToUniversalTime()));
        return list;
    }

    public void DeleteBrandPalette(string id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM brand_palettes WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void SaveBrandFont(BrandFontItem item)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO brand_fonts (id, family_name, created_utc)
            VALUES ($id, $fam, $dt)
            ON CONFLICT(id) DO UPDATE SET family_name = excluded.family_name;
            """;
        cmd.Parameters.AddWithValue("$id", item.Id);
        cmd.Parameters.AddWithValue("$fam", item.FamilyName);
        cmd.Parameters.AddWithValue("$dt", item.CreatedUtc.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public List<BrandFontItem> GetBrandFonts()
    {
        var list = new List<BrandFontItem>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, family_name, created_utc FROM brand_fonts ORDER BY created_utc DESC;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new BrandFontItem(r.GetString(0), r.GetString(1), DateTime.Parse(r.GetString(2)).ToUniversalTime()));
        return list;
    }

    public void DeleteBrandFont(string id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM brand_fonts WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
    }
}
