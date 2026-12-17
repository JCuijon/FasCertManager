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

Console.WriteLine($"{n - fails}/{n} passed");
return fails;
