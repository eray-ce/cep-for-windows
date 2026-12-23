using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using CEpWindows.Models;
using Microsoft.Data.Sqlite;

namespace CEpWindows.Services;

public sealed class DatabaseService
{
    public const int MaxUnpinnedItems = 300;

    private static readonly Lazy<DatabaseService> LazyInstance = new(() => new DatabaseService());
    public static DatabaseService Shared => LazyInstance.Value;

    public string AppDataDirectory { get; }
    public string ImagesDirectory { get; }
    private readonly string _connectionString;
    private readonly object _dbLock = new();
    private readonly Dictionary<string, BitmapImage> _thumbCache = new();

    private DatabaseService()
    {
        AppDataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CEp");
        ImagesDirectory = Path.Combine(AppDataDirectory, "images");
        Directory.CreateDirectory(AppDataDirectory);
        Directory.CreateDirectory(ImagesDirectory);

        var dbPath = Path.Combine(AppDataDirectory, "cep.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
    }

    private void InitializeSchema()
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS items (
                    id TEXT PRIMARY KEY,
                    kind TEXT NOT NULL,
                    text_content TEXT,
                    image_filename TEXT,
                    image_width INTEGER,
                    image_height INTEGER,
                    byte_size INTEGER NOT NULL DEFAULT 0,
                    source_app TEXT NOT NULL DEFAULT 'Windows',
                    created_at INTEGER NOT NULL,
                    updated_at INTEGER NOT NULL,
                    is_pinned INTEGER NOT NULL DEFAULT 0,
                    pin_order INTEGER NOT NULL DEFAULT 0,
                    custom_title TEXT,
                    content_hash TEXT NOT NULL,
                    shortcut_key TEXT,
                    shortcut_modifiers INTEGER,
                    shortcut_keycode INTEGER
                );
                CREATE INDEX IF NOT EXISTS idx_items_hash ON items(content_hash);
                CREATE INDEX IF NOT EXISTS idx_items_updated ON items(updated_at DESC);
                CREATE INDEX IF NOT EXISTS idx_items_pinned ON items(is_pinned, pin_order);

                CREATE TABLE IF NOT EXISTS snippets (
                    id TEXT PRIMARY KEY,
                    keyword TEXT NOT NULL UNIQUE,
                    title TEXT NOT NULL,
                    content TEXT NOT NULL,
                    is_enabled INTEGER NOT NULL DEFAULT 1,
                    created_at INTEGER NOT NULL
                );
            ";
            cmd.ExecuteNonQuery();
        }
    }

    public List<ClipboardItem> FetchAllItems()
    {
        var list = new List<ClipboardItem>();
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT id, kind, text_content, image_filename, image_width, image_height,
                       byte_size, source_app, created_at, updated_at, is_pinned, pin_order,
                       custom_title, content_hash, shortcut_key, shortcut_modifiers, shortcut_keycode
                FROM items
                ORDER BY updated_at DESC;
            ";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadItem(reader));
            }
        }
        return list;
    }

    public ClipboardItem UpsertTextItem(string text, string sourceApp)
    {
        var hash = ComputeSha256("text:" + text);
        var now = DateTime.Now;
        var nowUnix = new DateTimeOffset(now).ToUnixTimeMilliseconds();
        var bytes = Encoding.UTF8.GetByteCount(text);

        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            var existing = FindByHash(conn, hash);
            if (existing != null)
            {
                using var up = conn.CreateCommand();
                up.CommandText = "UPDATE items SET updated_at = $now, source_app = $app WHERE id = $id;";
                up.Parameters.AddWithValue("$now", nowUnix);
                up.Parameters.AddWithValue("$app", sourceApp);
                up.Parameters.AddWithValue("$id", existing.Id);
                up.ExecuteNonQuery();
                existing.UpdatedAt = now;
                existing.SourceAppName = sourceApp;
                return existing;
            }

            var item = new ClipboardItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = ClipboardItemKind.Text,
                TextContent = text,
                ByteSize = bytes,
                SourceAppName = sourceApp,
                CreatedAt = now,
                UpdatedAt = now,
                IsPinned = false,
                PinOrder = 0,
                ContentHash = hash
            };

            InsertItem(conn, item);
            PruneUnpinned(conn);
            return item;
        }
    }

    public ClipboardItem UpsertImageItem(byte[] pngBytes, int width, int height, string sourceApp)
    {
        var hash = ComputeSha256Bytes(pngBytes);
        var now = DateTime.Now;
        var nowUnix = new DateTimeOffset(now).ToUnixTimeMilliseconds();

        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            var existing = FindByHash(conn, hash);
            if (existing != null)
            {
                using var up = conn.CreateCommand();
                up.CommandText = "UPDATE items SET updated_at = $now, source_app = $app WHERE id = $id;";
                up.Parameters.AddWithValue("$now", nowUnix);
                up.Parameters.AddWithValue("$app", sourceApp);
                up.Parameters.AddWithValue("$id", existing.Id);
                up.ExecuteNonQuery();
                existing.UpdatedAt = now;
                existing.SourceAppName = sourceApp;
                return existing;
            }

            var id = Guid.NewGuid().ToString("N");
            var filename = $"{id}.png";
            var fullPath = Path.Combine(ImagesDirectory, filename);
            File.WriteAllBytes(fullPath, pngBytes);

            var item = new ClipboardItem
            {
                Id = id,
                Kind = ClipboardItemKind.Image,
                ImageFilename = filename,
                ImageWidth = width,
                ImageHeight = height,
                ByteSize = pngBytes.Length,
                SourceAppName = sourceApp,
                CreatedAt = now,
                UpdatedAt = now,
                IsPinned = false,
                PinOrder = 0,
                ContentHash = hash
            };

            InsertItem(conn, item);
            PruneUnpinned(conn);
            return item;
        }
    }

    public ClipboardItem CreateQuicklink(string title, string target, string? shortcutKey, uint? modifiers, uint? keyCode)
    {
        var now = DateTime.Now;
        var cleanedTarget = target.Trim();
        var cleanedTitle = string.IsNullOrWhiteSpace(title) ? cleanedTarget : title.Trim();

        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            var nextOrder = GetNextPinOrder(conn);
            var item = new ClipboardItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = ClipboardItemKind.Quicklink,
                TextContent = cleanedTarget,
                ByteSize = Encoding.UTF8.GetByteCount(cleanedTarget),
                SourceAppName = "Quicklink",
                CreatedAt = now,
                UpdatedAt = now,
                IsPinned = true,
                PinOrder = nextOrder,
                CustomTitle = cleanedTitle,
                ContentHash = ComputeSha256("quicklink:" + Guid.NewGuid()),
                ShortcutKey = string.IsNullOrWhiteSpace(shortcutKey) ? null : shortcutKey,
                ShortcutModifiers = modifiers,
                ShortcutKeyCode = keyCode
            };

            InsertItem(conn, item);
            return item;
        }
    }

    public void TogglePin(string id, bool pinned)
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            var pinOrder = pinned ? GetNextPinOrder(conn) : 0;

            using var cmd = conn.CreateCommand();
            cmd.CommandText = pinned
                ? "UPDATE items SET is_pinned = 1, pin_order = $order WHERE id = $id;"
                : "UPDATE items SET is_pinned = 0, pin_order = 0, shortcut_key = NULL, shortcut_modifiers = NULL, shortcut_keycode = NULL WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            if (pinned) cmd.Parameters.AddWithValue("$order", pinOrder);
            cmd.ExecuteNonQuery();

            if (!pinned) PruneUnpinned(conn);
        }
    }

    public void ConvertToQuicklink(string id)
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            var order = GetNextPinOrder(conn);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE items SET kind = 'Quicklink', is_pinned = 1, pin_order = CASE WHEN is_pinned = 1 THEN pin_order ELSE $order END WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$order", order);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdatePinMetadata(string id, string? customTitle, string? textContent, string? shortcutKey, uint? modifiers, uint? keyCode)
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                UPDATE items
                SET custom_title = $title,
                    text_content = COALESCE($text, text_content),
                    shortcut_key = $skey,
                    shortcut_modifiers = $smod,
                    shortcut_keycode = $scode
                WHERE id = $id;
            ";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$title", string.IsNullOrWhiteSpace(customTitle) ? DBNull.Value : customTitle.Trim());
            cmd.Parameters.AddWithValue("$text", string.IsNullOrWhiteSpace(textContent) ? DBNull.Value : textContent.Trim());
            cmd.Parameters.AddWithValue("$skey", string.IsNullOrWhiteSpace(shortcutKey) ? DBNull.Value : shortcutKey);
            cmd.Parameters.AddWithValue("$smod", modifiers.HasValue ? (object)(long)modifiers.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("$scode", keyCode.HasValue ? (object)(long)keyCode.Value : DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public void TouchItem(string id)
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE items SET updated_at = $now WHERE id = $id;";
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.Now.ToUnixTimeMilliseconds());
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteItem(ClipboardItem item)
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM items WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", item.Id);
            cmd.ExecuteNonQuery();
        }

        if (!string.IsNullOrWhiteSpace(item.ImageFilename))
        {
            RemoveImageFile(item.ImageFilename);
        }
    }

    public void ClearUnpinned()
    {
        var filesToDelete = new List<string>();
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using (var sel = conn.CreateCommand())
            {
                sel.CommandText = "SELECT image_filename FROM items WHERE is_pinned = 0 AND image_filename IS NOT NULL;";
                using var r = sel.ExecuteReader();
                while (r.Read())
                {
                    if (!r.IsDBNull(0)) filesToDelete.Add(r.GetString(0));
                }
            }

            using var del = conn.CreateCommand();
            del.CommandText = "DELETE FROM items WHERE is_pinned = 0;";
            del.ExecuteNonQuery();
        }

        foreach (var file in filesToDelete)
            RemoveImageFile(file);
    }

    public string? GetImageFullPath(string? filename)
    {
        if (string.IsNullOrWhiteSpace(filename)) return null;
        var path = Path.Combine(ImagesDirectory, filename);
        return File.Exists(path) ? path : null;
    }

    public BitmapImage? LoadBitmap(string? filename, int decodePixelWidth = 0)
    {
        var path = GetImageFullPath(filename);
        if (path == null) return null;

        var cacheKey = $"{filename}:{decodePixelWidth}";
        lock (_thumbCache)
        {
            if (_thumbCache.TryGetValue(cacheKey, out var cached))
                return cached;
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodePixelWidth > 0) bmp.DecodePixelWidth = decodePixelWidth;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();

            lock (_thumbCache)
            {
                if (_thumbCache.Count > 180) _thumbCache.Clear();
                _thumbCache[cacheKey] = bmp;
            }
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    // ---- Snippets CRUD ----

    public List<SnippetItem> FetchAllSnippets()
    {
        var list = new List<SnippetItem>();
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, keyword, title, content, is_enabled, created_at FROM snippets ORDER BY created_at DESC;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new SnippetItem
                {
                    Id = r.GetString(0),
                    Keyword = r.GetString(1),
                    Title = r.GetString(2),
                    Content = r.GetString(3),
                    IsEnabled = r.GetInt32(4) != 0,
                    CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(5)).LocalDateTime
                });
            }
        }
        return list;
    }

    public SnippetItem UpsertSnippet(string? id, string keyword, string title, string content, bool isEnabled = true)
    {
        var cleanKeyword = keyword.Trim();
        var cleanTitle = string.IsNullOrWhiteSpace(title) ? cleanKeyword : title.Trim();
        var now = DateTime.Now;
        var snippetId = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id;

        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO snippets (id, keyword, title, content, is_enabled, created_at)
                VALUES ($id, $kw, $title, $content, $en, $now)
                ON CONFLICT(id) DO UPDATE SET
                    keyword = excluded.keyword,
                    title = excluded.title,
                    content = excluded.content,
                    is_enabled = excluded.is_enabled;
            ";
            cmd.Parameters.AddWithValue("$id", snippetId);
            cmd.Parameters.AddWithValue("$kw", cleanKeyword);
            cmd.Parameters.AddWithValue("$title", cleanTitle);
            cmd.Parameters.AddWithValue("$content", content);
            cmd.Parameters.AddWithValue("$en", isEnabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$now", new DateTimeOffset(now).ToUnixTimeMilliseconds());
            cmd.ExecuteNonQuery();
        }

        return new SnippetItem
        {
            Id = snippetId,
            Keyword = cleanKeyword,
            Title = cleanTitle,
            Content = content,
            IsEnabled = isEnabled,
            CreatedAt = now
        };
    }

    public void ToggleSnippet(string id, bool enabled)
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE snippets SET is_enabled = $en WHERE id = $id;";
            cmd.Parameters.AddWithValue("$en", enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteSnippet(string id)
    {
        lock (_dbLock)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM snippets WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // ---- Internal Helpers ----

    private static ClipboardItem? FindByHash(SqliteConnection conn, string hash)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT id, kind, text_content, image_filename, image_width, image_height,
                   byte_size, source_app, created_at, updated_at, is_pinned, pin_order,
                   custom_title, content_hash, shortcut_key, shortcut_modifiers, shortcut_keycode
            FROM items
            WHERE content_hash = $hash
            LIMIT 1;
        ";
        cmd.Parameters.AddWithValue("$hash", hash);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadItem(r) : null;
    }

    private static void InsertItem(SqliteConnection conn, ClipboardItem item)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO items (
                id, kind, text_content, image_filename, image_width, image_height,
                byte_size, source_app, created_at, updated_at, is_pinned, pin_order,
                custom_title, content_hash, shortcut_key, shortcut_modifiers, shortcut_keycode
            ) VALUES (
                $id, $kind, $text, $img, $w, $h,
                $bytes, $app, $created, $updated, $pinned, $porder,
                $ctitle, $hash, $skey, $smod, $scode
            );
        ";
        cmd.Parameters.AddWithValue("$id", item.Id);
        cmd.Parameters.AddWithValue("$kind", item.Kind.ToString());
        cmd.Parameters.AddWithValue("$text", (object?)item.TextContent ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$img", (object?)item.ImageFilename ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$w", item.ImageWidth.HasValue ? (object)item.ImageWidth.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$h", item.ImageHeight.HasValue ? (object)item.ImageHeight.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$bytes", item.ByteSize);
        cmd.Parameters.AddWithValue("$app", item.SourceAppName);
        cmd.Parameters.AddWithValue("$created", new DateTimeOffset(item.CreatedAt).ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$updated", new DateTimeOffset(item.UpdatedAt).ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$pinned", item.IsPinned ? 1 : 0);
        cmd.Parameters.AddWithValue("$porder", item.PinOrder);
        cmd.Parameters.AddWithValue("$ctitle", (object?)item.CustomTitle ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$hash", item.ContentHash);
        cmd.Parameters.AddWithValue("$skey", (object?)item.ShortcutKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$smod", item.ShortcutModifiers.HasValue ? (object)(long)item.ShortcutModifiers.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$scode", item.ShortcutKeyCode.HasValue ? (object)(long)item.ShortcutKeyCode.Value : DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private void PruneUnpinned(SqliteConnection conn)
    {
        var filesToDelete = new List<string>();
        using (var sel = conn.CreateCommand())
        {
            sel.CommandText = @"
                SELECT id, image_filename FROM items
                WHERE is_pinned = 0
                ORDER BY updated_at DESC
                LIMIT -1 OFFSET $limit;
            ";
            sel.Parameters.AddWithValue("$limit", MaxUnpinnedItems);

            var ids = new List<string>();
            using (var r = sel.ExecuteReader())
            {
                while (r.Read())
                {
                    ids.Add(r.GetString(0));
                    if (!r.IsDBNull(1)) filesToDelete.Add(r.GetString(1));
                }
            }

            foreach (var id in ids)
            {
                using var del = conn.CreateCommand();
                del.CommandText = "DELETE FROM items WHERE id = $id;";
                del.Parameters.AddWithValue("$id", id);
                del.ExecuteNonQuery();
            }
        }

        foreach (var file in filesToDelete)
            RemoveImageFile(file);
    }

    private void RemoveImageFile(string filename)
    {
        try
        {
            var path = Path.Combine(ImagesDirectory, filename);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Dosya kullanımdaysa sessizce geç
        }
    }

    private static int GetNextPinOrder(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(MAX(pin_order), 0) + 1 FROM items WHERE is_pinned = 1;";
        var result = cmd.ExecuteScalar();
        return result != null && result != DBNull.Value ? Convert.ToInt32(result) : 1;
    }

    private static ClipboardItem ReadItem(SqliteDataReader r)
    {
        Enum.TryParse<ClipboardItemKind>(r.GetString(1), ignoreCase: true, out var kind);
        return new ClipboardItem
        {
            Id = r.GetString(0),
            Kind = kind,
            TextContent = r.IsDBNull(2) ? null : r.GetString(2),
            ImageFilename = r.IsDBNull(3) ? null : r.GetString(3),
            ImageWidth = r.IsDBNull(4) ? null : r.GetInt32(4),
            ImageHeight = r.IsDBNull(5) ? null : r.GetInt32(5),
            ByteSize = r.GetInt32(6),
            SourceAppName = r.IsDBNull(7) ? "Windows" : r.GetString(7),
            CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(8)).LocalDateTime,
            UpdatedAt = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(9)).LocalDateTime,
            IsPinned = r.GetInt32(10) != 0,
            PinOrder = r.GetInt32(11),
            CustomTitle = r.IsDBNull(12) ? null : r.GetString(12),
            ContentHash = r.GetString(13),
            ShortcutKey = r.IsDBNull(14) ? null : r.GetString(14),
            ShortcutModifiers = r.IsDBNull(15) ? null : (uint)r.GetInt64(15),
            ShortcutKeyCode = r.IsDBNull(16) ? null : (uint)r.GetInt64(16)
        };
    }

    private static string ComputeSha256(string input) =>
        ComputeSha256Bytes(Encoding.UTF8.GetBytes(input));

    private static string ComputeSha256Bytes(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
