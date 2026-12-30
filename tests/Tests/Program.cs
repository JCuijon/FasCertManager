using FasCertManager.Core;
using FasCertManager.Protocol;

int fails = 0, n = 0;
void Check(bool ok, string name) { n++; if (!ok) { fails++; Console.WriteLine("FAIL: " + name); } }

// --- MiniJson
var j = MiniJson.ParseObject("{\"a\":[1,2.5,\"x\\u0041\\n\"],\"b\":{\"c\":true,\"d\":null}}");
Check(MiniJson.List(j, "a").Count == 3 && (string)MiniJson.List(j, "a")[2]! == "xA\n", "json parse");
Check(MiniJson.Write(MiniJson.Parse(MiniJson.Write(j))) == MiniJson.Write(j), "json roundtrip");

// --- server names, export
Check(ServerName.Short("FAS1.corp.local") == "fas1" && ServerName.IsLoopback("localhost") && !ServerName.IsLoopback("fas1"), "server names");
var pem = CertExport.ToBase64Cer(new byte[100]);
Check(pem.StartsWith("-----BEGIN CERTIFICATE-----\r\n") && pem.EndsWith("-----END CERTIFICATE-----\r\n") && pem.Split("\r\n")[1].Length == 64, "pem");
Check(CertExport.SafeFileName("a@b.c", "12") == "a_b.c_12", "safe name");

// --- settings + history (in temp dir; reads PowerShell-style files)
var dir = Path.Combine(Path.GetTempPath(), "fascm-" + Guid.NewGuid().ToString("N"));
var paths = new AppPaths(dir); paths.EnsureDir();
File.WriteAllText(paths.SettingsFile, "{\"theme\":\"dark\",\"checkUpdatesOnStart\":false,\"keepRunningAfterClose\":true}");
var st = AppSettings.Load(paths);
Check(st.Theme == ThemeMode.Dark && !st.CheckUpdatesOnStart && st.KeepRunningAfterClose, "settings load");
st.Theme = ThemeMode.Light; st.Save(paths);
Check(AppSettings.Load(paths).Theme == ThemeMode.Light, "settings save");
var h = new ServerHistory(paths);
for (int i = 0; i < 25; i++) h.Add("s" + i);
h.Add("S5"); h.Add("localhost");
Check(h.Items.Count == 20 && h.Items[0] == "S5" && !h.Items.Contains("localhost"), "history");
Check(new ServerHistory(paths).Items.Count == 20, "history persisted");

// --- update check
var u = UpdateChecker.Parse("{\"tag_name\":\"v1.2.0\",\"html_url\":\"https://x\",\"name\":\"R\"}", new Version(1, 0, 0));
Check(u.IsNewer && u.Latest == new Version(1, 2, 0), "update newer");
Check(!UpdateChecker.Parse("{\"tag_name\":\"1.0\"}", new Version(1, 0, 0)).IsNewer, "update same");
{
    var cur = new Version(2026, 1217, 1);
    Check(UpdateChecker.ParseVersion("v2026.1217.2") is { } v2 && v2 > cur, "version: next build is newer");
    Check(UpdateChecker.ParseVersion("v2027.101.1") is { } v3 && v3 > cur, "version: next year is newer");
    Check(UpdateChecker.ParseVersion("2026.1217.1") is { } v4 && !(v4 > cur), "version: same is not newer");
    Check(UpdateChecker.ParseVersion("v2026.1216.9") is { } v5 && !(v5 > cur), "version: older is not newer");
    Check(cur.ToString(3) == "2026.1217.1", "version: display");
}
Check(!AppInfo.IsUpdateRepoConfigured() && AppInfo.IsUpdateRepoConfigured("me/repo"), "repo configured");

// --- controller against the fake helper
var fake = args.Length > 0 ? args[0] : "FakeHelper.dll";
await using var be = new HelperBackend("dotnet", fake);
var ctl = new FasController(be);
Check(await ctl.InitializeAsync(null), "init");
Check(ctl.Init!.Source == "bundled" && ctl.ResolveServer("localhost") == "me.corp.local", "init data / no localhost");
Check((await ctl.DiscoverServersAsync()).Count == 2, "discover");
var con = ctl.Connect("fas1.corp.local");
await ctl.RefreshAsync(con);
Check(con.State == ConsoleState.Loaded && con.Rows.Count == 3, "refresh");
Check(con.Rows[0].Matches("user1 default") && !con.Rows[0].Matches("nope"), "filter");
var fo = await ctl.GetFailoverServersAsync(con.Rows[0]);
Check(fo.Servers.Count == 1 && fo.Servers[0] == "fas2.corp.local", "failover excludes connected server");
var del = await ctl.DeleteAsync(new[] { con.Rows[0] }, new Dictionary<CertRow, List<string>> { [con.Rows[0]] = fo.Servers });
Check(del.Deleted == 1 && del.DeletedOnFailover == 1 && del.Failures.Count == 0, "delete + failover");
var empty = new CertRow("fas1", new CertDto());
var del2 = await ctl.DeleteAsync(new[] { empty }, new Dictionary<CertRow, List<string>>());
Check(del2.Deleted == 0 && del2.Failures.Count == 1, "refuses unfiltered delete");
var bad = ctl.Connect("denied"); await ctl.RefreshAsync(bad);
Check(bad.State == ConsoleState.Error && bad.ErrorCode == ErrorCode.AccessDenied, "access denied surfaced");

// --- remembered window + sort order
{
    var wa = new List<WinRect> { new(0, 0, 1920, 1040), new(1920, 0, 1280, 1000) };
    Check(WindowPlacement.Fit(new WinRect(100, 80, 1180, 720), wa) == new WinRect(100, 80, 1180, 720), "placement: normal stays");
    Check(WindowPlacement.Fit(new WinRect(2100, 50, 1000, 700), wa) == new WinRect(2100, 50, 1000, 700), "placement: second monitor stays");
    var single = new List<WinRect> { new(0, 0, 1920, 1040) };
    var moved = WindowPlacement.Fit(new WinRect(2100, 50, 1000, 700), single);   // monitor unplugged
    Check(moved.X >= 0 && moved.Right <= 1920 && moved.Y >= 0 && moved.Bottom <= 1040, "placement: unplugged monitor pulled back");
    var big = WindowPlacement.Fit(new WinRect(-500, -300, 5000, 4000), single);
    Check(big == new WinRect(0, 0, 1920, 1040), "placement: oversized window clamped");
    var tiny = WindowPlacement.Fit(new WinRect(10, 10, 50, 50), single);
    Check(tiny.Width == WindowPlacement.MinWidth && tiny.Height == WindowPlacement.MinHeight, "placement: minimum size");

    var sdir = Path.Combine(Path.GetTempPath(), "fascm-set-" + Guid.NewGuid().ToString("N"));
    var sp = new AppPaths(sdir);
    var a = new AppSettings { Theme = ThemeMode.Dark, HasWindowBounds = true, WindowX = 120, WindowY = 60, WindowWidth = 1300, WindowHeight = 800, WindowMaximized = true, SortColumn = SortColumn.Expiry, SortAscending = false };
    a.Save(sp);
    var b = AppSettings.Load(sp);
    Check(b.Theme == ThemeMode.Dark && b.HasWindowBounds && b.WindowX == 120 && b.WindowY == 60 && b.WindowWidth == 1300 && b.WindowHeight == 800 && b.WindowMaximized, "settings: window roundtrip");
    Check(b.SortColumn == SortColumn.Expiry && !b.SortAscending, "settings: sort roundtrip");
    File.WriteAllText(sp.SettingsFile, "{\"theme\":\"light\"}");
    var c = AppSettings.Load(sp);
    Check(c.Theme == ThemeMode.Light && !c.HasWindowBounds && c.SortColumn == SortColumn.None && c.SortAscending, "settings: old file without window/sort loads");
    File.WriteAllText(sp.SettingsFile, "{\"window\":{\"x\":1,\"y\":2},\"sort\":{\"column\":\"Nonsense\"}}");
    var d = AppSettings.Load(sp);
    Check(!d.HasWindowBounds && d.SortColumn == SortColumn.None, "settings: broken window/sort ignored");
    try { Directory.Delete(sdir, true); } catch { }
}

// --- history sort + failed filter
{
    var t0 = DateTimeOffset.Now;
    HistoryEntry H(string op, string user, string server, bool ok, int minutesAgo) => new() { Time = t0.AddMinutes(-minutesAgo), Operation = op, User = user, Server = server, Success = ok };
    var items = new List<HistoryEntry> { H("Delete", "b@x.y", "fas2", false, 5), H("Export", "a@x.y", "fas1", true, 30), H("Refresh", "", "fas1", true, 1), H("Delete", "c@x.y", "fas1", true, 90) };
    string U(List<HistoryEntry> l) => string.Join(",", l.Select(e => e.Operation + ":" + e.User.Split('@')[0]));
    Check(U(HistorySort.Apply(items, HistoryColumn.None, true, false)) == "Refresh:,Delete:b,Export:a,Delete:c", "history: default newest first");
    Check(U(HistorySort.Apply(items, HistoryColumn.Date, true, false)) == "Delete:c,Export:a,Delete:b,Refresh:", "history: date ascending");
    Check(U(HistorySort.Apply(items, HistoryColumn.User, true, false)) == "Export:a,Delete:b,Delete:c,Refresh:", "history: user asc, empty last");
    Check(U(HistorySort.Apply(items, HistoryColumn.User, false, false)) == "Delete:c,Delete:b,Export:a,Refresh:", "history: user desc, empty still last");
    Check(U(HistorySort.Apply(items, HistoryColumn.Operation, true, false)) == "Delete:b,Delete:c,Export:a,Refresh:", "history: operation asc, ties newest first");
    Check(U(HistorySort.Apply(items, HistoryColumn.Status, true, false)).StartsWith("Delete:b"), "history: status asc puts Failed first");
    Check(U(HistorySort.Apply(items, HistoryColumn.None, true, true)) == "Delete:b", "history: failed only");
    Check(HistorySort.Apply(items.Where(e => e.Success), HistoryColumn.Date, true, true).Count == 0, "history: failed only with no failures is empty");
}

// --- bulk delete guard
Check(!DeleteGuard.RequiresTypedConfirmation(1) && !DeleteGuard.RequiresTypedConfirmation(5) && DeleteGuard.RequiresTypedConfirmation(6), "guard threshold (more than 5)");
Check(DeleteGuard.IsConfirmed(3, "") && DeleteGuard.IsConfirmed(5, null), "guard: small delete needs no typing");
Check(!DeleteGuard.IsConfirmed(12, "") && !DeleteGuard.IsConfirmed(12, "11") && !DeleteGuard.IsConfirmed(12, "twelve") && DeleteGuard.IsConfirmed(12, "12") && DeleteGuard.IsConfirmed(12, " 12 "), "guard: must type the exact number");

// --- check boxes
{
    CertRow R(string u) => new CertRow("fas1", new CertDto { Upn = u });
    var rows = new List<CertRow> { R("a@x.y"), R("b@x.y"), R("c@x.y") };
    int fired = 0; rows[0].PropertyChanged += (_, e) => { if (e.PropertyName == "Checked") fired++; };
    rows[0].Checked = true; rows[0].Checked = true;   // second set changes nothing
    Check(fired == 1 && CertChecks.Count(rows) == 1 && !CertChecks.AllChecked(rows), "checks: counted, event fires once");
    CertChecks.SetAll(rows, true);
    Check(CertChecks.Count(rows) == 3 && CertChecks.AllChecked(rows), "checks: select all");
    var sorted = CertSort.Apply(rows, SortColumn.User, false);
    Check(CertChecks.Count(sorted) == 3, "checks: kept when sorting");
    CertChecks.SetAll(rows, false);
    Check(CertChecks.Count(rows) == 0 && !CertChecks.AllChecked(rows) && !CertChecks.AllChecked(new List<CertRow>()), "checks: cleared, empty list is not 'all checked'");
    rows[1].Checked = true;
    Check(CertChecks.Count(rows.Where(r => r.Matches("b@")).ToList()) == 1, "checks: filtering does not change flags (UI clears them on search)");
}

// --- sorting
{
    CertRow R(string u, string exp) => new CertRow("fas1", new CertDto { Upn = u, Expiry = exp });
    var rows = new List<CertRow> { R("carol@x.y", "2027-03-01 10:00"), R("Alice@x.y", ""), R("bob@x.y", "2026-12-24 09:30"), R("dave@x.y", "2026-01-05 00:00") };
    string Names(List<CertRow> l) => string.Join(",", l.Select(r => r.Upn.Split('@')[0].ToLowerInvariant()));
    Check(Names(CertSort.Apply(rows, SortColumn.User, true)) == "alice,bob,carol,dave", "sort user asc (case-insensitive)");
    Check(Names(CertSort.Apply(rows, SortColumn.User, false)) == "dave,carol,bob,alice", "sort user desc");
    Check(Names(CertSort.Apply(rows, SortColumn.Expiry, true)) == "dave,bob,carol,alice", "sort expiry asc, empty last");
    Check(Names(CertSort.Apply(rows, SortColumn.Expiry, false)) == "carol,bob,dave,alice", "sort expiry desc, empty still last");
    Check(Names(CertSort.Apply(rows, SortColumn.None, true)) == "carol,alice,bob,dave", "no sort keeps order");
}

// --- history
{
    var now = DateTimeOffset.Now;
    Check(HistoryEntry.RelativeTime(now.AddSeconds(-20), now) == "just now" && HistoryEntry.RelativeTime(now.AddMinutes(-3), now) == "3 min ago"
        && HistoryEntry.RelativeTime(now.AddHours(-5), now) == "5 h ago" && HistoryEntry.RelativeTime(now.AddDays(-4), now) == "4 d ago", "history relative time");
    var hdir = Path.Combine(Path.GetTempPath(), "fascm-hist-" + Guid.NewGuid().ToString("N"));
    var hp = new AppPaths(hdir);
    var hs = new HistoryStore(hp);
    var r1 = new CertRow("fas1", new CertDto { Upn = "a@x.y", Rule = "default" });
    var r2 = new CertRow("fas1", new CertDto { Upn = "b@x.y", Rule = "default" });
    var outcome = new DeleteOutcome(1, 0, new List<string> { "b@x.y on fas2: boom" }, new List<DeleteResult>
    {
        new(r1, "fas1", false, null), new(r1, "fas2", true, null), new(r2, "fas1", false, null), new(r2, "fas2", true, "boom"),
    });
    var delEntries = HistoryEntry.ForDelete(outcome, now).ToList();
    Check(delEntries.Count == 2 && delEntries[0].Success && delEntries[0].Detail == "Removed from fas1, fas2 (failover)" && !delEntries[1].Success && delEntries[1].Detail.Contains("Failed on fas2: boom"), "history delete entries");
    hs.AddRange(delEntries);
    hs.Add(HistoryEntry.ForRefresh("fas1", 42, null, now.AddMinutes(1)));
    hs.Add(HistoryEntry.ForConnect("fas2", "DOM\\adm", now.AddMinutes(2)));
    Check(hs.Items.Count == 4 && hs.Items[0].Operation == Op.Connect && hs.Items[0].Detail.Contains("DOM"), "history newest first");
    var hs2 = new HistoryStore(hp);
    Check(hs2.Items.Count == 4 && hs2.Items.Any(e => e.Operation == Op.Delete && !e.Success && e.User == "b@x.y"), "history persisted");
    Check(!File.ReadAllText(hp.HistoryFile).Contains("assword"), "history has no password field");
    for (int i = 0; i < 520; i++) hs2.Add(HistoryEntry.ForRefresh("fas1", i, null));
    Check(new HistoryStore(hp).Items.Count == HistoryStore.MaxEntries, "history capped");
    hs2.Clear();
    Check(!File.Exists(hp.HistoryFile) && new HistoryStore(hp).Items.Count == 0, "history cleared");
    try { Directory.Delete(hdir, true); } catch { }
}

Console.WriteLine($"{n - fails}/{n} passed");
return fails;
