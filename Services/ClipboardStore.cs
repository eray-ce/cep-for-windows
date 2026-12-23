using System;
using System.Collections.Generic;
using System.Linq;
using CEpWindows.Models;

namespace CEpWindows.Services;

/// <summary>
/// Tüm pencere ve servislerin paylaştığı tek kaynaklı (single source of truth) pano ve snippet deposu.
/// </summary>
public sealed class ClipboardStore
{
    private List<ClipboardItem> _allItems = new();
    private List<SnippetItem> _snippets = new();

    public event Action? ItemsChanged;
    public event Action? SnippetsChanged;
    public event Action<string>? ToastRequested;

    public IReadOnlyList<ClipboardItem> AllItems => _allItems;
    public IReadOnlyList<SnippetItem> Snippets => _snippets;

    public int UnpinnedCount => _allItems.Count(i => !i.IsPinned);

    public IReadOnlyList<ClipboardItem> PinnedItems(string query = "") =>
        Filter(_allItems.Where(i => i.IsPinned).OrderBy(i => i.PinOrder), query);

    public IReadOnlyList<ClipboardItem> RecentImages(string query = "") =>
        Filter(_allItems.Where(i => !i.IsPinned && i.Kind == ClipboardItemKind.Image).OrderByDescending(i => i.UpdatedAt), query);

    public IReadOnlyList<ClipboardItem> RecentTexts(string query = "") =>
        Filter(_allItems.Where(i => !i.IsPinned && i.Kind != ClipboardItemKind.Image).OrderByDescending(i => i.UpdatedAt), query);

    public IReadOnlyList<ClipboardItem> RecentDockItems(string filter)
    {
        IEnumerable<ClipboardItem> baseSeq = _allItems.Where(i => !i.IsPinned);
        baseSeq = filter switch
        {
            "Görsel" => baseSeq.Where(i => i.Kind == ClipboardItemKind.Image),
            "Yazı" => baseSeq.Where(i => i.Kind != ClipboardItemKind.Image),
            _ => baseSeq
        };
        return baseSeq.OrderByDescending(i => i.UpdatedAt).Take(40).ToList();
    }

    public ClipboardItem? FindById(string id) => _allItems.FirstOrDefault(i => i.Id == id);

    public void ReloadAll()
    {
        _allItems = DatabaseService.Shared.FetchAllItems();
        _snippets = DatabaseService.Shared.FetchAllSnippets();
        ItemsChanged?.Invoke();
        SnippetsChanged?.Invoke();
    }

    public void ReloadItems()
    {
        _allItems = DatabaseService.Shared.FetchAllItems();
        ItemsChanged?.Invoke();
    }

    public void ReloadSnippets()
    {
        _snippets = DatabaseService.Shared.FetchAllSnippets();
        SnippetsChanged?.Invoke();
    }

    public void TogglePin(ClipboardItem item)
    {
        DatabaseService.Shared.TogglePin(item.Id, !item.IsPinned);
        ReloadItems();
        ToastRequested?.Invoke(item.IsPinned ? "Pinden çıkarıldı" : "Pinlere sabitlendi");
    }

    public void ConvertToQuicklink(ClipboardItem item)
    {
        DatabaseService.Shared.ConvertToQuicklink(item.Id);
        ReloadItems();
        ToastRequested?.Invoke("Quicklink olarak pinlendi");
    }

    public void CreateQuicklink(string title, string target, string? shortcutKey, uint? mods, uint? vk)
    {
        if (string.IsNullOrWhiteSpace(target)) return;
        DatabaseService.Shared.CreateQuicklink(title, target, shortcutKey, mods, vk);
        ReloadItems();
        ToastRequested?.Invoke("Quicklink eklendi");
    }

    public void UpdatePinMetadata(string id, string? customTitle, string? textContent, string? shortcutKey, uint? mods, uint? vk)
    {
        DatabaseService.Shared.UpdatePinMetadata(id, customTitle, textContent, shortcutKey, mods, vk);
        ReloadItems();
        ToastRequested?.Invoke("Pin güncellendi");
    }

    public void DeleteItem(ClipboardItem item)
    {
        DatabaseService.Shared.DeleteItem(item);
        ReloadItems();
        ToastRequested?.Invoke("Öğe silindi");
    }

    public void ClearUnpinned()
    {
        DatabaseService.Shared.ClearUnpinned();
        ReloadItems();
        ToastRequested?.Invoke("Pinlenmemiş geçmiş temizlendi");
    }

    public void SaveSnippet(string? id, string keyword, string title, string content)
    {
        if (string.IsNullOrWhiteSpace(keyword) || string.IsNullOrWhiteSpace(content)) return;
        DatabaseService.Shared.UpsertSnippet(id, keyword, title, content, true);
        ReloadSnippets();
        ToastRequested?.Invoke($"Snippet kaydedildi: {keyword.Trim()}");
    }

    public void ToggleSnippet(SnippetItem item)
    {
        DatabaseService.Shared.ToggleSnippet(item.Id, !item.IsEnabled);
        ReloadSnippets();
    }

    public void DeleteSnippet(SnippetItem item)
    {
        DatabaseService.Shared.DeleteSnippet(item.Id);
        ReloadSnippets();
        ToastRequested?.Invoke("Snippet silindi");
    }

    public void ShowToast(string message) => ToastRequested?.Invoke(message);

    private static List<ClipboardItem> Filter(IEnumerable<ClipboardItem> source, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return source.ToList();
        var q = query.Trim();
        return source.Where(item =>
            item.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            (item.TextContent?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
            item.SourceAppName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            (item.ShortcutKey?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
        ).ToList();
    }
}
