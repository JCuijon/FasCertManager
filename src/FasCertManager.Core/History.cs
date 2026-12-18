using System.Globalization;
using FasCertManager.Protocol;

namespace FasCertManager.Core;

public static class Op
{
    public const string Delete = "Delete", Export = "Export", Refresh = "Refresh", Connect = "Connect";
}

/// <summary>One line of the history table. Never contains passwords or certificate bodies.</summary>
public sealed class HistoryEntry
{
    public DateTimeOffset Time { get; set; } = DateTimeOffset.Now;
    public string Operation { get; set; } = "";
    public string User { get; set; } = "";      // certificate owner (UPN); empty for Connect/Refresh
    public string Detail { get; set; } = "";    // e.g. "Removed from fas1, fas2 (failover)" or the error text
    public string Server { get; set; } = "";
    public bool Success { get; set; } = true;

    // ---- display helpers (bound by the UI)
    public bool Failed => !Success;
    public string ResultText => Success ? "Succeeded" : "Failed";
    public string Glyph => Operation switch { Op.Delete => "\uE74D", Op.Export => "\uE74E", Op.Refresh => "\uE72C", Op.Connect => "\uE839", _ => "\uE946" };
    public string DateText => RelativeTime(Time, DateTimeOffset.Now);

    /// <summary>"just now", "3 min ago", "5 h ago", "4 d ago" (up to a week), then the date.</summary>
    public static string RelativeTime(DateTimeOffset time, DateTimeOffset now)
    {
        var d = now - time;
        if (d < TimeSpan.Zero) d = TimeSpan.Zero;
        if (d.TotalSeconds < 60) return "just now";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalHours < 24) return $"{(int)d.TotalHours} h ago";
        if (d.TotalDays < 7) return $"{(int)d.TotalDays} d ago";
        return time.LocalDateTime.ToString("d", CultureInfo.CurrentCulture);
    }

    // ---- builders
    public static IEnumerable<HistoryEntry> ForDelete(DeleteOutcome outcome, DateTimeOffset? now = null)
    {
        var t = now ?? DateTimeOffset.Now;
        foreach (var g in (outcome.Results ?? new List<DeleteResult>()).GroupBy(r => r.Row))
        {
            var failed = g.Where(r => r.Error != null).ToList();
            var okServers = g.Where(r => r.Error == null).Select(r => r.IsFailover ? r.Server + " (failover)" : r.Server).ToList();
            string detail = failed.Count == 0
                ? "Removed from " + string.Join(", ", okServers)
                : (okServers.Count > 0 ? "Removed from " + string.Join(", ", okServers) + ". " : "") +
                  "Failed on " + string.Join("; ", failed.Select(r => $"{r.Server}: {r.Error}"));
            yield return new HistoryEntry { Time = t, Operation = Op.Delete, User = g.Key.Upn, Server = g.Key.Server, Detail = detail, Success = failed.Count == 0 };
        }
    }

    public static HistoryEntry ForExport(CertRow row, string? path, string? error, DateTimeOffset? now = null) => new()
    {
        Time = now ?? DateTimeOffset.Now, Operation = Op.Export, User = row.Upn, Server = row.Server,
        Detail = error == null ? (path ?? "") : error, Success = error == null,
    };

    public static HistoryEntry ForRefresh(string server, int count, string? error, DateTimeOffset? now = null) => new()
    {
        Time = now ?? DateTimeOffset.Now, Operation = Op.Refresh, Server = server,
        Detail = error == null ? $"{count} certificate(s) loaded" : error, Success = error == null,
    };

    public static HistoryEntry ForConnect(string server, string? alternateUser, DateTimeOffset? now = null) => new()
    {
        Time = now ?? DateTimeOffset.Now, Operation = Op.Connect, Server = server,
        Detail = string.IsNullOrWhiteSpace(alternateUser) ? "Current account" : "Alternate account " + alternateUser, Success = true,
    };
}

/// <summary>history.json - the last 500 operations, newest first. No passwords, no certificates.</summary>
public sealed class HistoryStore
{
    public const int MaxEntries = 500;
    private readonly AppPaths _paths;
    private readonly List<HistoryEntry> _items = new();

    public IReadOnlyList<HistoryEntry> Items => _items;

    public HistoryStore(AppPaths paths)
    {
        _paths = paths;
        try
        {
            if (!File.Exists(paths.HistoryFile)) return;
            if (MiniJson.Parse(File.ReadAllText(paths.HistoryFile)) is not List<object> list) return;
            foreach (var o in list)
            {
                if (o is not Dictionary<string, object> d) continue;
                if (!DateTimeOffset.TryParse(MiniJson.Str(d, "time"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)) continue;
                _items.Add(new HistoryEntry
                {
                    Time = t, Operation = MiniJson.Str(d, "operation"), User = MiniJson.Str(d, "user"), Detail = MiniJson.Str(d, "detail"),
                    Server = MiniJson.Str(d, "server"), Success = MiniJson.Bool(d, "success", true),
                });
            }
            _items.Sort((a, b) => b.Time.CompareTo(a.Time));
            Trim();
        }
        catch { /* a damaged history file just starts empty */ }
    }

    public void Add(HistoryEntry e) => AddRange(new[] { e });

    public void AddRange(IEnumerable<HistoryEntry> entries)
    {
        var list = entries.ToList();
        if (list.Count == 0) return;
        _items.InsertRange(0, list.OrderByDescending(x => x.Time));
        Trim();
        Save();
    }

    public void Clear()
    {
        _items.Clear();
        try { if (File.Exists(_paths.HistoryFile)) File.Delete(_paths.HistoryFile); } catch { }
    }

    private void Trim() { if (_items.Count > MaxEntries) _items.RemoveRange(MaxEntries, _items.Count - MaxEntries); }

    private void Save()
    {
        try
        {
            _paths.EnsureDir();
            var arr = _items.Select(e => (object)new Dictionary<string, object>
            {
                ["time"] = e.Time.ToString("o", CultureInfo.InvariantCulture), ["operation"] = e.Operation, ["user"] = e.User,
                ["detail"] = e.Detail, ["server"] = e.Server, ["success"] = e.Success,
            }).ToList();
            File.WriteAllText(_paths.HistoryFile, MiniJson.Write(arr, indented: true));
        }
        catch { /* best effort */ }
    }
}
