namespace ScreenManagement.Business.Models;

/// <summary>
/// 应用发布包类型
/// </summary>
public enum AppDistributionFlavor
{
    /// <summary>自包含单文件版（win-x64-full）</summary>
    Full,

    /// <summary>框架依赖单文件版（win-x64）</summary>
    FrameworkDependent
}

/// <summary>
/// 发布包类型辅助扩展
/// </summary>
public static class AppDistributionFlavorExtensions
{
    public static string ToMetadataKey(this AppDistributionFlavor flavor) => flavor switch
    {
        AppDistributionFlavor.FrameworkDependent => "framework-dependent",
        _ => "full"
    };

    public static string ToDisplayName(this AppDistributionFlavor flavor, bool isFallback = false)
    {
        var baseName = flavor switch
        {
            AppDistributionFlavor.FrameworkDependent => "框架依赖版 (win-x64)",
            _ => "自包含版 (win-x64-full)"
        };
        return isFallback ? $"{baseName} [默认]" : baseName;
    }
}

/// <summary>
/// GitHub Release 远端版本信息
/// </summary>
public sealed class AppUpdateInfo
{
    public string CurrentVersion { get; init; } = string.Empty;
    public string LatestVersion { get; init; } = string.Empty;
    public string LatestTag { get; init; } = string.Empty;
    public string ReleaseName { get; init; } = string.Empty;
    public string ReleaseNotes { get; init; } = string.Empty;
    public string AssetName { get; init; } = string.Empty;
    public string DownloadUrl { get; init; } = string.Empty;
    public long AssetSize { get; init; }
    public string? ExpectedSha256 { get; init; }
    public string HtmlUrl { get; init; } = string.Empty;
    public DateTimeOffset? PublishedAt { get; init; }
    public bool HasUpdate { get; init; }
    public AppDistributionFlavor DistributionFlavor { get; init; } = AppDistributionFlavor.Full;
    public bool IsFallbackFlavor { get; init; }
}

/// <summary>
/// 检查更新结果
/// </summary>
public sealed class AppUpdateCheckResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }
    public AppUpdateInfo? UpdateInfo { get; init; }
    public string FallbackReleasePageUrl { get; init; } = string.Empty;

    public static AppUpdateCheckResult Ok(AppUpdateInfo info, string fallbackUrl) => new()
    {
        Success = true,
        UpdateInfo = info,
        FallbackReleasePageUrl = string.IsNullOrWhiteSpace(info.HtmlUrl) ? fallbackUrl : info.HtmlUrl
    };

    public static AppUpdateCheckResult Fail(string errorMessage, string fallbackUrl) => new()
    {
        Success = false,
        ErrorMessage = errorMessage,
        FallbackReleasePageUrl = fallbackUrl
    };
}

/// <summary>
/// 下载与解压阶段进度
/// </summary>
public sealed class AppUpdateDownloadProgress
{
    public long BytesDownloaded { get; init; }
    public long TotalBytes { get; init; }
    public string StageText { get; init; } = "正在下载更新包...";
    public bool IsIndeterminate { get; init; }

    public int Percentage =>
        !IsIndeterminate && TotalBytes > 0
            ? Math.Clamp((int)(BytesDownloaded * 100L / TotalBytes), 0, 100)
            : -1;
}

/// <summary>
/// 下载与解压更新包结果
/// </summary>
public sealed class AppUpdateDownloadResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }
    public string ZipFilePath { get; init; } = string.Empty;
    public string ExtractedExePath { get; init; } = string.Empty;
    public string WorkingUpdateDir { get; init; } = string.Empty;
    public string UpdateRootDir { get; init; } = string.Empty;
    public string? AppTempDir { get; init; }
    public bool UsedSystemTempFallback { get; init; }
    public bool ReusedExistingFile { get; init; }

    public static AppUpdateDownloadResult Ok(
        string zipFilePath,
        string extractedExePath,
        string workingUpdateDir,
        string updateRootDir,
        string? appTempDir,
        bool usedSystemTempFallback,
        bool reusedExistingFile = false) => new()
    {
        Success = true,
        ZipFilePath = zipFilePath,
        ExtractedExePath = extractedExePath,
        WorkingUpdateDir = workingUpdateDir,
        UpdateRootDir = updateRootDir,
        AppTempDir = appTempDir,
        UsedSystemTempFallback = usedSystemTempFallback,
        ReusedExistingFile = reusedExistingFile
    };

    public static AppUpdateDownloadResult Fail(string errorMessage) => new()
    {
        Success = false,
        ErrorMessage = errorMessage
    };
}

/// <summary>
/// 启动外部覆盖安装脚本的结果
/// </summary>
public sealed class AppUpdateInstallResult
{
    public bool Success { get; init; }
    public bool CancelledByUser { get; init; }
    public string? ErrorMessage { get; init; }
    public string? PreservedZipPath { get; init; }
    public bool Elevated { get; init; }
    public string? ScriptPath { get; init; }

    public static AppUpdateInstallResult Ok(string scriptPath, bool elevated) => new()
    {
        Success = true,
        ScriptPath = scriptPath,
        Elevated = elevated
    };

    public static AppUpdateInstallResult Cancelled(string errorMessage, string? preservedZipPath) => new()
    {
        Success = false,
        CancelledByUser = true,
        ErrorMessage = errorMessage,
        PreservedZipPath = preservedZipPath
    };

    public static AppUpdateInstallResult Fail(string errorMessage, string? preservedZipPath = null) => new()
    {
        Success = false,
        ErrorMessage = errorMessage,
        PreservedZipPath = preservedZipPath
    };
}
