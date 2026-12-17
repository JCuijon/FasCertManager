using System.Text.RegularExpressions;

namespace FasCertManager.Core;

public static class AppInfo
{
    public const string Name = "FAS Certificate Manager";
    public const string DataFolderName = "FasCertManager";

    /// <summary>GitHub repository ("owner/repo") that publishes the releases. Set this before you build.</summary>
    public const string UpdateRepo = "YOUR-GITHUB-USER/FasCertManager";

    public const string License = "MIT";

    public static bool IsUpdateRepoConfigured(string repo = UpdateRepo)
        => Regex.IsMatch(repo ?? "", @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$") && !repo!.StartsWith("YOUR-", StringComparison.OrdinalIgnoreCase);
}
