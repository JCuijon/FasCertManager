using FasCertManager.Protocol;

namespace FasCertManager.Core;

public enum ThemeMode { System, Light, Dark }

/// <summary>settings.json - same file and keys as the PowerShell version of the app.</summary>
public sealed class AppSettings
{
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    public bool CheckUpdatesOnStart { get; set; } = true;
    public bool KeepRunningAfterClose { get; set; } = false;

    // window placement (normal, i.e. not maximized, bounds in physical pixels) and the certificate table's sort order
    public bool HasWindowBounds { get; set; }
    public int WindowX { get; set; }
    public int WindowY { get; set; }
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public SortColumn SortColumn { get; set; } = SortColumn.None;
    public bool SortAscending { get; set; } = true;

    public static string ThemeToString(ThemeMode m) => m switch { ThemeMode.Light => "light", ThemeMode.Dark => "dark", _ => "system" };
    public static ThemeMode ThemeFromString(string? s) => s?.ToLowerInvariant() switch { "light" => ThemeMode.Light, "dark" => ThemeMode.Dark, _ => ThemeMode.System };

    public static AppSettings Load(AppPaths paths)
    {
        var s = new AppSettings();
        try
        {
            if (!File.Exists(paths.SettingsFile)) return s;
            var d = MiniJson.ParseObject(File.ReadAllText(paths.SettingsFile));
            s.Theme = ThemeFromString(MiniJson.Str(d, "theme"));
            if (d.ContainsKey("checkUpdatesOnStart")) s.CheckUpdatesOnStart = MiniJson.Bool(d, "checkUpdatesOnStart", true);
            if (d.ContainsKey("keepRunningAfterClose")) s.KeepRunningAfterClose = MiniJson.Bool(d, "keepRunningAfterClose", false);
            if (d.ContainsKey("window") && MiniJson.Obj(d, "window") is { } w && w.ContainsKey("width") && w.ContainsKey("height"))
            {
                s.WindowX = MiniJson.Int(w, "x"); s.WindowY = MiniJson.Int(w, "y");
                s.WindowWidth = MiniJson.Int(w, "width"); s.WindowHeight = MiniJson.Int(w, "height");
                s.WindowMaximized = MiniJson.Bool(w, "maximized", false);
                s.HasWindowBounds = s.WindowWidth > 0 && s.WindowHeight > 0;
            }
            if (d.ContainsKey("sort") && MiniJson.Obj(d, "sort") is { } so)
            {
                if (Enum.TryParse<SortColumn>(MiniJson.Str(so, "column"), true, out var col)) s.SortColumn = col;
                s.SortAscending = MiniJson.Bool(so, "ascending", true);
            }
        }
        catch { /* unreadable settings file: use defaults */ }
        return s;
    }

    public void Save(AppPaths paths)
    {
        try
        {
            paths.EnsureDir();
            var d = new Dictionary<string, object?>
            {
                ["theme"] = ThemeToString(Theme),
                ["checkUpdatesOnStart"] = CheckUpdatesOnStart,
                ["keepRunningAfterClose"] = KeepRunningAfterClose,
            };
            if (HasWindowBounds)
                d["window"] = new Dictionary<string, object?> { ["x"] = WindowX, ["y"] = WindowY, ["width"] = WindowWidth, ["height"] = WindowHeight, ["maximized"] = WindowMaximized };
            d["sort"] = new Dictionary<string, object?> { ["column"] = SortColumn.ToString(), ["ascending"] = SortAscending };
            File.WriteAllText(paths.SettingsFile, MiniJson.Write(d, indented: true));
        }
        catch { /* best effort */ }
    }
}

/// <summary>servers.json - the last 20 servers connected to (names only, no credentials).</summary>
public sealed class ServerHistory
{
    public const int MaxEntries = 20;
    private readonly AppPaths _paths;
    private readonly List<string> _items = new();

    public IReadOnlyList<string> Items => _items;

    public ServerHistory(AppPaths paths)
    {
        _paths = paths;
        try
        {
            if (File.Exists(paths.ServersFile))
            {
                // PowerShell wrote either an array of strings or a single string
                var v = MiniJson.Parse(File.ReadAllText(paths.ServersFile));
                if (v is List<object> l) foreach (var o in l) { if (o is string s && s.Trim().Length > 0) Add(s, save: false); }
                else if (v is string one && one.Trim().Length > 0) Add(one, save: false);
            }
        }
        catch { }
    }

    public void Add(string server, bool save = true)
    {
        server = (server ?? "").Trim();
        if (server.Length == 0 || ServerName.IsLoopback(server)) return;
        _items.RemoveAll(x => string.Equals(x, server, StringComparison.OrdinalIgnoreCase));
        _items.Insert(0, server);
        if (_items.Count > MaxEntries) _items.RemoveRange(MaxEntries, _items.Count - MaxEntries);
        if (save) Save();
    }

    public void Clear()
    {
        _items.Clear();
        Save();
    }

    /// <summary>History first, then any extra names (e.g. from Get-FasServer) that are not in it yet.</summary>
    public List<string> Combined(IEnumerable<string>? extra)
    {
        var all = new List<string>(_items);
        if (extra != null)
            foreach (var e in extra)
                if (!string.IsNullOrWhiteSpace(e) && !all.Any(x => string.Equals(x, e, StringComparison.OrdinalIgnoreCase))) all.Add(e.Trim());
        return all;
    }

    private void Save()
    {
        try
        {
            _paths.EnsureDir();
            File.WriteAllText(_paths.ServersFile, MiniJson.Write(_items, indented: true));
        }
        catch { }
    }
}
