using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace CEpWindows.Models;

public enum ClipboardItemKind
{
    Text,
    Image,
    Quicklink
}

public sealed class ClipboardItem
{
    private static readonly CultureInfo TrCulture = new("tr-TR");

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ClipboardItemKind Kind { get; set; } = ClipboardItemKind.Text;
    public string? TextContent { get; set; }
    public string? ImageFilename { get; set; }
    public int? ImageWidth { get; set; }
    public int? ImageHeight { get; set; }
    public int ByteSize { get; set; }
    public string SourceAppName { get; set; } = "Windows";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public bool IsPinned { get; set; }
    public int PinOrder { get; set; }
    public string? CustomTitle { get; set; }
    public string ContentHash { get; set; } = string.Empty;

    /// <summary>Görünen kısayol etiketi (ör. "Alt+Shift+1")</summary>
    public string? ShortcutKey { get; set; }

    /// <summary>Win32 MOD_* bayrakları (MOD_ALT=1, MOD_CONTROL=2, MOD_SHIFT=4, MOD_WIN=8)</summary>
    public uint? ShortcutModifiers { get; set; }

    /// <summary>Win32 Virtual-Key kodu (VK_*)</summary>
    public uint? ShortcutKeyCode { get; set; }

    public bool HasGlobalShortcut =>
        ShortcutKeyCode.HasValue && ShortcutModifiers.HasValue && !string.IsNullOrWhiteSpace(ShortcutKey);

    public string DisplayTitle
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(CustomTitle))
                return CustomTitle.Trim();

            if (Kind == ClipboardItemKind.Image)
            {
                return ImageWidth.HasValue && ImageHeight.HasValue
                    ? $"Görsel {ImageWidth}×{ImageHeight}"
                    : "Görsel";
            }

            var cleaned = Regex.Replace((TextContent ?? string.Empty).Trim(), @"\s+", " ");
            return string.IsNullOrEmpty(cleaned) ? "(Boş Metin)" : cleaned;
        }
    }

    public bool IsUrl
    {
        get
        {
            if (Kind == ClipboardItemKind.Image || string.IsNullOrWhiteSpace(TextContent))
                return false;

            var raw = TextContent.Trim();
            if (Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            {
                return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
                       !string.IsNullOrWhiteSpace(uri.Host);
            }
            return false;
        }
    }

    public bool IsLocalPath
    {
        get
        {
            if (Kind != ClipboardItemKind.Quicklink || string.IsNullOrWhiteSpace(TextContent))
                return false;

            var raw = TextContent.Trim().Trim('"');
            return Path.IsPathRooted(raw) || raw.StartsWith(@"\\") || raw.StartsWith("%");
        }
    }

    public string? DimensionsText =>
        ImageWidth.HasValue && ImageHeight.HasValue ? $"{ImageWidth}×{ImageHeight}" : null;

    public string FormattedByteSize
    {
        get
        {
            if (ByteSize < 1024) return $"{ByteSize} B";
            if (ByteSize < 1024 * 1024) return $"{ByteSize / 1024.0:0.0} KB";
            return $"{ByteSize / (1024.0 * 1024.0):0.00} MB";
        }
    }

    public string MetaSummary
    {
        get
        {
            return Kind switch
            {
                ClipboardItemKind.Image => $"{DimensionsText ?? "Görsel"} • {FormattedByteSize}",
                ClipboardItemKind.Quicklink => IsLocalPath ? "Klasör / Dosya Quicklink" : "Web Quicklink",
                _ => BuildTextSummary()
            };
        }
    }

    private string BuildTextSummary()
    {
        var text = TextContent ?? string.Empty;
        var chars = text.Length;
        var words = string.IsNullOrWhiteSpace(text)
            ? 0
            : Regex.Matches(text, @"\S+").Count;
        return $"{chars} karakter • {words} kelime";
    }

    public string RelativeTimeString
    {
        get
        {
            var diff = DateTime.Now - UpdatedAt;
            if (diff.TotalSeconds < 45) return "Şimdi";
            if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes} dk";
            if (diff.TotalHours < 24) return $"{(int)diff.TotalHours} sa";
            return UpdatedAt.ToString("d MMM", TrCulture);
        }
    }

    public string FullTimestampString => UpdatedAt.ToString("d MMM yyyy, HH:mm:ss", TrCulture);

    public ClipboardItem Clone() => (ClipboardItem)MemberwiseClone();
}
