using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace CEpWindows.Services;

public sealed class InstalledApp
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ShortcutPath { get; set; } = string.Empty;
    public BitmapSource? Icon { get; set; }
    public int LaunchCount { get; set; }
    public DateTime? LastLaunchedAt { get; set; }
}

public sealed class AppLauncherService
{
    private sealed class UsageEntry
    {
        public int Count { get; set; }
        public long LastUnix { get; set; }
    }

    private static readonly string[] IgnoredNameKeywords =
    {
        "uninstall", "kaldır", "kaldir", "readme", "benioku",
        "help", "yardım", "yardim", "manual", "license", "lisans",
        "website", "documentation", "release notes", "changelog"
    };

    private static readonly CultureInfo TrCulture = new("tr-TR");
    private static readonly Lazy<AppLauncherService> LazyInstance = new(() => new AppLauncherService());
    public static AppLauncherService Shared => LazyInstance.Value;

    private readonly string _usagePath;
    private readonly object _sync = new();
    private Dictionary<string, UsageEntry> _usage = new(StringComparer.OrdinalIgnoreCase);
    private List<InstalledApp> _allApps = new();
    private DateTime _lastScanUtc = DateTime.MinValue;
    private bool _isScanning;

    public event Action? AppsUpdated;

    public IReadOnlyList<InstalledApp> AllApps
    {
        get
        {
            lock (_sync) return _allApps.ToList();
        }
    }

    private AppLauncherService()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CEp");
        Directory.CreateDirectory(dir);
        _usagePath = Path.Combine(dir, "launcher_usage.json");
        LoadUsage();
        RefreshApps(force: true);
    }

    public void RefreshApps(bool force = false)
    {
        lock (_sync)
        {
            if (_isScanning) return;
            if (!force && (DateTime.UtcNow - _lastScanUtc).TotalSeconds < 60) return;
            _isScanning = true;
            _lastScanUtc = DateTime.UtcNow;
        }

        Dictionary<string, UsageEntry> usageSnapshot;
        lock (_sync)
        {
            usageSnapshot = _usage.ToDictionary(
                kv => kv.Key,
                kv => new UsageEntry { Count = kv.Value.Count, LastUnix = kv.Value.LastUnix },
                StringComparer.OrdinalIgnoreCase);
        }

        _ = Task.Run(() =>
        {
            var found = new List<InstalledApp>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var roots = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs")
            };

            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
                        .Where(f => f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                                 || f.EndsWith(".appref-ms", StringComparison.OrdinalIgnoreCase));
                }
                catch
                {
                    continue;
                }

                foreach (var file in files)
                {
                    try
                    {
                        var name = Path.GetFileNameWithoutExtension(file).Trim();
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        if (name.Equals("CEp", StringComparison.OrdinalIgnoreCase)) continue;
                        if (IgnoredNameKeywords.Any(kw => name.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        if (!seenNames.Add(name)) continue;

                        usageSnapshot.TryGetValue(file, out var usage);
                        var app = new InstalledApp
                        {
                            Id = file,
                            Name = name,
                            ShortcutPath = file,
                            Icon = ExtractIcon(file),
                            LaunchCount = usage?.Count ?? 0,
                            LastLaunchedAt = usage != null && usage.LastUnix > 0
                                ? DateTimeOffset.FromUnixTimeSeconds(usage.LastUnix).LocalDateTime
                                : null
                        };
                        found.Add(app);
                    }
                    catch
                    {
                        // Okunamayan kısayolları sessizce atla
                    }
                }
            }

            found.Sort((a, b) =>
            {
                int c = b.LaunchCount.CompareTo(a.LaunchCount);
                if (c != 0) return c;
                return string.Compare(a.Name, b.Name, TrCulture, CompareOptions.IgnoreCase);
            });

            lock (_sync)
            {
                _allApps = found;
                _isScanning = false;
            }

            AppsUpdated?.Invoke();
        });
    }

    public IReadOnlyList<InstalledApp> Search(string query)
    {
        var trimmed = (query ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed)) return Array.Empty<InstalledApp>();

        var foldedQuery = Fold(trimmed);
        if (string.IsNullOrEmpty(foldedQuery)) return Array.Empty<InstalledApp>();

        List<InstalledApp> snapshot;
        lock (_sync) snapshot = _allApps.ToList();

        var scored = new List<(InstalledApp App, int Score)>();
        foreach (var app in snapshot)
        {
            int baseScore = MatchScore(foldedQuery, Fold(app.Name));
            if (baseScore <= 0) continue;

            int freqBoost = Math.Min(app.LaunchCount * 24, 190);
            int recencyBoost = 0;
            if (app.LastLaunchedAt.HasValue)
            {
                var hours = (DateTime.Now - app.LastLaunchedAt.Value).TotalHours;
                if (hours < 6) recencyBoost = 55;
                else if (hours < 48) recencyBoost = 28;
                else if (hours < 168) recencyBoost = 12;
            }

            scored.Add((app, baseScore + freqBoost + recencyBoost));
        }

        return scored
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.App.Name, StringComparer.Create(TrCulture, true))
            .Take(10)
            .Select(x => x.App)
            .ToList();
    }

    public void Launch(InstalledApp app)
    {
        RecordLaunch(app);
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = app.ShortcutPath,
                UseShellExecute = true
            });
        }
        catch
        {
            // Başlatılamayan kısayol için uygulamayı düşürme
        }
    }

    public static void RevealInExplorer(InstalledApp app)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{app.ShortcutPath}\"",
                UseShellExecute = true
            });
        }
        catch
        {
            // Explorer açılamazsa sessizce geç
        }
    }

    private void RecordLaunch(InstalledApp app)
    {
        var now = DateTime.Now;
        var nowUnix = DateTimeOffset.Now.ToUnixTimeSeconds();
        lock (_sync)
        {
            if (!_usage.TryGetValue(app.Id, out var entry))
            {
                entry = new UsageEntry();
                _usage[app.Id] = entry;
            }
            entry.Count++;
            entry.LastUnix = nowUnix;
            app.LaunchCount = entry.Count;
            app.LastLaunchedAt = now;
            SaveUsageLocked();
        }
    }

    private void LoadUsage()
    {
        try
        {
            if (File.Exists(_usagePath))
            {
                var json = File.ReadAllText(_usagePath);
                var parsed = JsonSerializer.Deserialize<Dictionary<string, UsageEntry>>(json);
                if (parsed != null)
                {
                    _usage = new Dictionary<string, UsageEntry>(parsed, StringComparer.OrdinalIgnoreCase);
                }
            }
        }
        catch
        {
            _usage = new Dictionary<string, UsageEntry>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveUsageLocked()
    {
        try
        {
            var json = JsonSerializer.Serialize(_usage, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_usagePath, json);
        }
        catch
        {
            // Yazma hatasını sessizce yut
        }
    }

    private static BitmapSource? ExtractIcon(string filePath)
    {
        try
        {
            using var icon = Icon.ExtractAssociatedIcon(filePath);
            if (icon == null) return null;
            var bmp = Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(64, 64));
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static string Fold(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var replaced = input
            .Replace("İ", "i")
            .Replace("I", "i")
            .Replace("ı", "i")
            .Normalize(NormalizationForm.FormD);

        var sb = new StringBuilder(replaced.Length);
        foreach (var ch in replaced)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLower(ch, TrCulture));
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private static int MatchScore(string query, string target)
    {
        if (query.Length == 0 || target.Length == 0) return 0;
        if (target == query) return 1200;
        if (target.StartsWith(query, StringComparison.Ordinal))
            return 1000 - Math.Min(target.Length - query.Length, 40);

        // Kelime başı eşleşmesi (ör. "code" -> "Visual Studio Code")
        int wordStart = 0;
        for (int i = 0; i < target.Length; i++)
        {
            if (i == 0 || !char.IsLetterOrDigit(target[i - 1]))
            {
                wordStart = i;
                if (target.AsSpan(wordStart).StartsWith(query.AsSpan(), StringComparison.Ordinal))
                    return 840 - Math.Min(target.Length, 40);
            }
        }

        // Alt dize eşleşmesi
        int subIdx = target.IndexOf(query, StringComparison.Ordinal);
        if (subIdx >= 0) return 680 - Math.Min(subIdx * 8, 120);

        // Sıralı fuzzy eşleşme (ör. "vsc" -> "Visual Studio Code")
        int qi = 0;
        int prevMatch = -1;
        int consecutiveBonus = 0;
        int totalGap = 0;
        int wordStartHits = 0;

        for (int ti = 0; ti < target.Length && qi < query.Length; ti++)
        {
            if (target[ti] == query[qi])
            {
                if (prevMatch >= 0)
                {
                    int gap = ti - prevMatch - 1;
                    totalGap += gap;
                    if (gap == 0) consecutiveBonus += 24;
                }
                if (ti == 0 || !char.IsLetter(target[ti - 1]))
                    wordStartHits++;

                prevMatch = ti;
                qi++;
            }
        }

        if (qi != query.Length) return 0;
        return Math.Max(120, 440 + consecutiveBonus + (wordStartHits * 35) - (totalGap * 6));
    }
}
