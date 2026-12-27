using ScreenManagement.Business.Models;

namespace ScreenManagement.Business.Interfaces;

/// <summary>
/// 应用检查更新、下载校验与原地覆盖安装服务
/// </summary>
public interface IAppUpdateService
{
    /// <summary>GitHub Releases 主页链接</summary>
    string ReleasesPageUrl { get; }

    /// <summary>获取当前应用版本号（不带 v 前缀，如 0.5.0）</summary>
    string GetCurrentVersion();

    /// <summary>获取当前应用版本标签（带 v 前缀，如 v0.5.0）</summary>
    string GetCurrentVersionTag();

    /// <summary>获取当前运行实例的发布包类型（自包含或框架依赖）</summary>
    AppDistributionFlavor GetCurrentDistributionFlavor(out bool isFallback);

    /// <summary>查询 GitHub 最新 Release 并判断是否需要更新</summary>
    Task<AppUpdateCheckResult> CheckForUpdateAsync(CancellationToken cancellationToken = default);

    /// <summary>下载、校验（大小与 SHA-256）并解压更新包到程序 temp 目录（无权限时回退系统临时目录）</summary>
    Task<AppUpdateDownloadResult> DownloadAndExtractUpdateAsync(
        AppUpdateInfo updateInfo,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>生成并启动独立的后台 PowerShell 替换脚本（按需触发 UAC 提权）</summary>
    AppUpdateInstallResult LaunchInstallerScript(AppUpdateDownloadResult downloadResult);

    /// <summary>更新重启后兜底清理可能残留的 .bak 备份或空临时更新目录</summary>
    void CleanupStaleUpdateArtifacts();
}
