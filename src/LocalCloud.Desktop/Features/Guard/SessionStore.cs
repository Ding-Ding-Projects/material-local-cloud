using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using LocalCloud.Client.Guard;

namespace LocalCloud.Desktop.Features.Guard;

/// <summary>The part of the session the workspace layout does not already hold: the active tab and scroll positions.</summary>
public sealed class SessionStore(string folder)
{
    public sealed record Snapshot(string? ActiveId, List<string> OpenIds, Dictionary<string, double> Scroll, string SavedAt);

    private readonly string _file = Path.Combine(Directory.CreateDirectory(folder).FullName, "session.json");
    private readonly Dictionary<string, WeakReference<ScrollViewer>> _viewers = new();
    private Snapshot? _loaded;

    /// <summary>A page calls this once for each scrolling area. The saved position is restored at once and recorded on every save.</summary>
    public void Track(string pageId, ScrollViewer viewer)
    {
        _viewers[pageId] = new WeakReference<ScrollViewer>(viewer);
        _loaded ??= Load();
        if (_loaded?.Scroll.TryGetValue(pageId, out var offset) == true) viewer.Loaded += (_, _) => viewer.ScrollToVerticalOffset(offset);
    }

    public Snapshot? Load()
    {
        try { return File.Exists(_file) ? JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(_file), GuardFiles.Json) : null; }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    public void Save(string? activeId, IEnumerable<string> openIds)
    {
        var scroll = new Dictionary<string, double>();
        foreach (var (id, weak) in _viewers) if (weak.TryGetTarget(out var v)) scroll[id] = v.VerticalOffset;
        try { GuardFiles.WriteJson(_file, new Snapshot(activeId, [.. openIds], scroll, DateTime.UtcNow.ToString("o"))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
