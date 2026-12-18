namespace FasCertManager.Core;

/// <summary>Where the app keeps its (non-secret) data: %APPDATA%\FasCertManager\</summary>
public sealed class AppPaths
{
    public string DataDir { get; }
    public string SettingsFile => Path.Combine(DataDir, "settings.json");
    public string ServersFile => Path.Combine(DataDir, "servers.json");
    public string HistoryFile => Path.Combine(DataDir, "history.json");

    public AppPaths(string? dataDir = null)
    {
        DataDir = dataDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppInfo.DataFolderName);
    }

    public void EnsureDir() => Directory.CreateDirectory(DataDir);
}
