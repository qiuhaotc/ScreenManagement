using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;

namespace ScreenManagement.UI.ViewModels;

public enum UpdateWindowState
{
    Checking,
    UpToDate,
    UpdateAvailable,
    Downloading,
    Installing,
    Error
}

/// <summary>
/// 检查更新与自动下载安装窗口 ViewModel
/// </summary>
public partial class UpdateViewModel : ObservableObject, IDisposable
{
    private readonly IAppUpdateService _updateService;
    private CancellationTokenSource? _activeCts;
    private AppUpdateInfo? _latestUpdateInfo;
    private AppUpdateDownloadResult? _lastDownloadResult;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChecking))]
    [NotifyPropertyChangedFor(nameof(IsUpToDate))]
    [NotifyPropertyChangedFor(nameof(IsUpdateAvailable))]
    [NotifyPropertyChangedFor(nameof(IsDownloading))]
    [NotifyPropertyChangedFor(nameof(IsInstalling))]
    [NotifyPropertyChangedFor(nameof(IsBusyProgress))]
    [NotifyPropertyChangedFor(nameof(IsError))]
    private UpdateWindowState _state = UpdateWindowState.Checking;

    [ObservableProperty] private string _currentVersionTag = string.Empty;
    [ObservableProperty] private string _latestVersionTag = string.Empty;
    [ObservableProperty] private string _distributionDisplayName = string.Empty;
    [ObservableProperty] private string _assetSizeText = string.Empty;
    [ObservableProperty] private string _publishedDateText = string.Empty;
    [ObservableProperty] private string _releaseNotesText = string.Empty;
    [ObservableProperty] private string _stageText = "正在连接 GitHub 检查最新版本...";
    [ObservableProperty] private int _progressPercentage;
    [ObservableProperty] private string _progressDetailText = string.Empty;
    [ObservableProperty] private bool _isProgressIndeterminate = true;
    [ObservableProperty] private string _errorMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreservedZip))]
    private string? _preservedZipPath;

    [ObservableProperty] private string _browserReleaseUrl = string.Empty;
    [ObservableProperty] private bool _canDownloadAndInstall;

    public bool IsChecking => State == UpdateWindowState.Checking;
    public bool IsUpToDate => State == UpdateWindowState.UpToDate;
    public bool IsUpdateAvailable => State == UpdateWindowState.UpdateAvailable;
    public bool IsDownloading => State == UpdateWindowState.Downloading;
    public bool IsInstalling => State == UpdateWindowState.Installing;
    public bool IsBusyProgress => State is UpdateWindowState.Downloading or UpdateWindowState.Installing;
    public bool IsError => State == UpdateWindowState.Error;
    public bool HasPreservedZip => !string.IsNullOrWhiteSpace(PreservedZipPath) && File.Exists(PreservedZipPath);

    /// <summary>更新脚本已成功启动，请求主程序立即退出以释放文件句柄</summary>
    public event EventHandler? ShutdownRequested;

    /// <summary>请求关闭更新窗口</summary>
    public event EventHandler? CloseRequested;

    public UpdateViewModel(IAppUpdateService updateService)
    {
        _updateService = updateService;
        CurrentVersionTag = _updateService.GetCurrentVersionTag();
        var flavor = _updateService.GetCurrentDistributionFlavor(out var isFallback);
        DistributionDisplayName = flavor.ToDisplayName(isFallback);
        BrowserReleaseUrl = _updateService.ReleasesPageUrl;
    }

    public async Task StartCheckAsync()
    {
        if (_disposed) return;

        CancelActiveOperation();
        _activeCts = new CancellationTokenSource();
        var token = _activeCts.Token;

        State = UpdateWindowState.Checking;
        StageText = "正在连接 GitHub 检查最新版本...";
        ErrorMessage = string.Empty;
        PreservedZipPath = null;
        _latestUpdateInfo = null;
        _lastDownloadResult = null;

        var result = await _updateService.CheckForUpdateAsync(token);
        if (_disposed) return;

        BrowserReleaseUrl = string.IsNullOrWhiteSpace(result.FallbackReleasePageUrl)
            ? _updateService.ReleasesPageUrl
            : result.FallbackReleasePageUrl;

        if (!result.Success || result.UpdateInfo == null)
        {
            if (token.IsCancellationRequested)
            {
                CloseRequested?.Invoke(this, EventArgs.Empty);
                return;
            }

            ErrorMessage = result.ErrorMessage ?? "检查更新失败，请稍后重试。";
            State = UpdateWindowState.Error;
            return;
        }

        var info = result.UpdateInfo;
        _latestUpdateInfo = info;
        LatestVersionTag = info.LatestTag;
        DistributionDisplayName = info.DistributionFlavor.ToDisplayName(info.IsFallbackFlavor);

        if (!info.HasUpdate)
        {
            State = UpdateWindowState.UpToDate;
            return;
        }

        AssetSizeText = info.AssetSize > 0 ? FormatFileSize(info.AssetSize) : "未知大小";
        PublishedDateText = info.PublishedAt.HasValue
            ? info.PublishedAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : string.Empty;
        ReleaseNotesText = string.IsNullOrWhiteSpace(info.ReleaseNotes)
            ? "（本次发布未提供更新说明）"
            : info.ReleaseNotes;
        CanDownloadAndInstall = !string.IsNullOrWhiteSpace(info.DownloadUrl);
        State = UpdateWindowState.UpdateAvailable;
    }

    [RelayCommand]
    private async Task DownloadAndInstallAsync()
    {
        if (_disposed || _latestUpdateInfo == null) return;

        if (!CanDownloadAndInstall)
        {
            ErrorMessage = "未找到适配当前版本类型的安装包，请点击「在浏览器打开」手动下载。";
            State = UpdateWindowState.Error;
            return;
        }

        CancelActiveOperation();
        _activeCts = new CancellationTokenSource();
        var token = _activeCts.Token;

        State = UpdateWindowState.Downloading;
        StageText = "正在准备下载更新包...";
        IsProgressIndeterminate = true;
        ProgressPercentage = 0;
        ProgressDetailText = string.Empty;
        ErrorMessage = string.Empty;
        PreservedZipPath = null;

        var progress = new Progress<AppUpdateDownloadProgress>(p =>
        {
            if (_disposed) return;

            StageText = p.StageText;
            if (p.IsIndeterminate || p.Percentage < 0)
            {
                IsProgressIndeterminate = true;
                ProgressDetailText = p.BytesDownloaded > 0
                    ? $"已下载 {FormatFileSize(p.BytesDownloaded)}"
                    : string.Empty;
            }
            else
            {
                IsProgressIndeterminate = false;
                ProgressPercentage = p.Percentage;
                ProgressDetailText = p.TotalBytes > 0
                    ? $"{FormatFileSize(p.BytesDownloaded)} / {FormatFileSize(p.TotalBytes)} ({p.Percentage}%)"
                    : FormatFileSize(p.BytesDownloaded);
            }
        });

        var downloadResult = await _updateService.DownloadAndExtractUpdateAsync(_latestUpdateInfo, progress, token);
        if (_disposed) return;

        if (!downloadResult.Success)
        {
            if (token.IsCancellationRequested)
            {
                // 取消下载后回到发现新版本界面，方便用户重新决定
                State = UpdateWindowState.UpdateAvailable;
                return;
            }

            ErrorMessage = downloadResult.ErrorMessage ?? "下载或解压更新包失败。";
            State = UpdateWindowState.Error;
            return;
        }

        _lastDownloadResult = downloadResult;
        LaunchInstaller(downloadResult);
    }

    private void LaunchInstaller(AppUpdateDownloadResult downloadResult)
    {
        State = UpdateWindowState.Installing;
        StageText = "正在启动更新安装程序，应用即将重启...";
        IsProgressIndeterminate = true;
        ProgressDetailText = string.Empty;

        var installResult = _updateService.LaunchInstallerScript(downloadResult);
        if (installResult.Success)
        {
            ShutdownRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        PreservedZipPath = installResult.PreservedZipPath;
        ErrorMessage = installResult.ErrorMessage ?? "启动更新安装程序失败。";
        State = UpdateWindowState.Error;
    }

    [RelayCommand]
    private async Task RetryAsync()
    {
        if (_disposed) return;

        // 若已经下载并解压成功（例如用户上次取消了 UAC），点击重试直接再次尝试启动安装脚本
        if (_lastDownloadResult is { Success: true } && File.Exists(_lastDownloadResult.ExtractedExePath))
        {
            LaunchInstaller(_lastDownloadResult);
            return;
        }

        if (_latestUpdateInfo is { HasUpdate: true } && CanDownloadAndInstall)
        {
            await DownloadAndInstallAsync();
            return;
        }

        await StartCheckAsync();
    }

    [RelayCommand]
    private void CancelOperation()
    {
        CancelActiveOperation();
        if (State == UpdateWindowState.Checking)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (State == UpdateWindowState.Downloading && _latestUpdateInfo != null)
        {
            State = UpdateWindowState.UpdateAvailable;
        }
    }

    [RelayCommand]
    private void OpenReleasePage()
    {
        var url = string.IsNullOrWhiteSpace(BrowserReleaseUrl)
            ? _updateService.ReleasesPageUrl
            : BrowserReleaseUrl;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch
        {
            // 忽略浏览器启动异常
        }
    }

    [RelayCommand]
    private void OpenPreservedZipFolder()
    {
        if (string.IsNullOrWhiteSpace(PreservedZipPath) || !File.Exists(PreservedZipPath))
            return;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{PreservedZipPath}\"",
                UseShellExecute = true
            });
        }
        catch
        {
            // 忽略资源管理器启动异常
        }
    }

    [RelayCommand]
    private void Close()
    {
        CancelActiveOperation();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    public void CancelActiveOperation()
    {
        try
        {
            _activeCts?.Cancel();
        }
        catch
        {
            // 忽略已释放异常
        }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelActiveOperation();
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F2} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }
}
