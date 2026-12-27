using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;

namespace ScreenManagement.Business.Services;

/// <summary>
/// 基于 GitHub Releases 的应用检查更新、完整性校验与原地覆盖安装服务
/// </summary>
public sealed partial class GitHubAppUpdateService : IAppUpdateService
{
    private const string RepoOwner = "qiuhaotc";
    private const string RepoName = "ScreenManagement";
    private const string TargetExeFileName = "ScreenManagement.exe";
    private const string LatestReleaseApiUrl =
        $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    public const string DefaultReleasesPageUrl =
        $"https://github.com/{RepoOwner}/{RepoName}/releases";

    private const int ErrorCancelledByUser = 1223;

    private static readonly Lazy<HttpClient> DefaultHttpClient = new(() => CreateHttpClient(null));

    private readonly HttpClient _httpClient;
    private readonly ILogger<GitHubAppUpdateService> _logger;
    private readonly Func<string> _currentVersionProvider;
    private readonly Func<(AppDistributionFlavor Flavor, bool IsFallback)> _flavorProvider;
    private readonly Func<string?> _currentExePathProvider;
    private readonly Func<int> _currentPidProvider;
    private readonly Func<string, bool> _directoryWritableProbe;
    private readonly Func<ProcessStartInfo, bool> _processStarter;
    private readonly string _systemTempRoot;

    public string ReleasesPageUrl => DefaultReleasesPageUrl;

    public GitHubAppUpdateService(ILogger<GitHubAppUpdateService>? logger = null)
        : this(
            DefaultHttpClient.Value,
            logger ?? NullLogger<GitHubAppUpdateService>.Instance,
            ReadCurrentVersionFromAssembly,
            ReadDistributionFlavorFromAssembly,
            () => Environment.ProcessPath,
            () => Environment.ProcessId,
            CanWriteToDirectory,
            StartExternalProcess,
            Path.GetTempPath())
    {
    }

    internal GitHubAppUpdateService(
        HttpMessageHandler httpHandler,
        string currentVersion,
        AppDistributionFlavor flavor,
        bool isFallbackFlavor = false,
        string? currentExePath = null,
        int currentPid = 12345,
        Func<string, bool>? directoryWritableProbe = null,
        Func<ProcessStartInfo, bool>? processStarter = null,
        string? systemTempRoot = null,
        ILogger<GitHubAppUpdateService>? logger = null)
        : this(
            CreateHttpClient(httpHandler),
            logger ?? NullLogger<GitHubAppUpdateService>.Instance,
            () => NormalizeVersionString(currentVersion),
            () => (flavor, isFallbackFlavor),
            () => currentExePath ?? Environment.ProcessPath,
            () => currentPid,
            directoryWritableProbe ?? CanWriteToDirectory,
            processStarter ?? StartExternalProcess,
            systemTempRoot ?? Path.GetTempPath())
    {
    }

    private GitHubAppUpdateService(
        HttpClient httpClient,
        ILogger<GitHubAppUpdateService> logger,
        Func<string> currentVersionProvider,
        Func<(AppDistributionFlavor Flavor, bool IsFallback)> flavorProvider,
        Func<string?> currentExePathProvider,
        Func<int> currentPidProvider,
        Func<string, bool> directoryWritableProbe,
        Func<ProcessStartInfo, bool> processStarter,
        string systemTempRoot)
    {
        _httpClient = httpClient;
        _logger = logger;
        _currentVersionProvider = currentVersionProvider;
        _flavorProvider = flavorProvider;
        _currentExePathProvider = currentExePathProvider;
        _currentPidProvider = currentPidProvider;
        _directoryWritableProbe = directoryWritableProbe;
        _processStarter = processStarter;
        _systemTempRoot = systemTempRoot;
    }

    private static HttpClient CreateHttpClient(HttpMessageHandler? customHandler)
    {
        HttpMessageHandler handler = customHandler ?? new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            UseProxy = true
        };

        var client = new HttpClient(handler, disposeHandler: customHandler == null)
        {
            // 按请求通过独立 CancellationTokenSource 控制连接/检查超时，避免大文件下载中断
            Timeout = Timeout.InfiniteTimeSpan
        };

        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(RepoName, ReadCurrentVersionFromAssembly()));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    public string GetCurrentVersion() => _currentVersionProvider();

    public string GetCurrentVersionTag()
    {
        var version = GetCurrentVersion();
        return version.StartsWith('v') || version.StartsWith('V') ? version : $"v{version}";
    }

    public AppDistributionFlavor GetCurrentDistributionFlavor(out bool isFallback)
    {
        var (flavor, fallback) = _flavorProvider();
        isFallback = fallback;
        return flavor;
    }

    public async Task<AppUpdateCheckResult> CheckForUpdateAsync(CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return AppUpdateCheckResult.Fail("GitHub 上暂无已发布的正式版本。", DefaultReleasesPageUrl);
            }

            if (response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return AppUpdateCheckResult.Fail("GitHub API 请求频率受限，请稍后重试或在浏览器打开发布页手动下载。", DefaultReleasesPageUrl);
            }

            if (!response.IsSuccessStatusCode)
            {
                return AppUpdateCheckResult.Fail($"检查更新失败（HTTP {(int)response.StatusCode}）。", DefaultReleasesPageUrl);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeoutCts.Token).ConfigureAwait(false);
            var root = doc.RootElement;

            var tagName = GetStringProperty(root, "tag_name");
            if (string.IsNullOrWhiteSpace(tagName))
            {
                return AppUpdateCheckResult.Fail("远端发布信息缺少版本号标签（tag_name）。", DefaultReleasesPageUrl);
            }

            var releaseName = GetStringProperty(root, "name");
            var releaseNotes = CleanReleaseNotes(GetStringProperty(root, "body"));
            var htmlUrl = GetStringProperty(root, "html_url");
            if (string.IsNullOrWhiteSpace(htmlUrl))
            {
                htmlUrl = DefaultReleasesPageUrl;
            }

            DateTimeOffset? publishedAt = null;
            var publishedAtStr = GetStringProperty(root, "published_at");
            if (DateTimeOffset.TryParse(publishedAtStr, out var parsedDate))
            {
                publishedAt = parsedDate;
            }

            var flavor = GetCurrentDistributionFlavor(out var isFallbackFlavor);
            string? assetName = null;
            string? downloadUrl = null;
            long assetSize = 0;
            string? metadataUrl = null;

            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    var name = GetStringProperty(asset, "name");
                    var url = GetStringProperty(asset, "browser_download_url");
                    var size = GetInt64Property(asset, "size");

                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                        continue;

                    if (name.Equals("release-metadata.json", StringComparison.OrdinalIgnoreCase))
                    {
                        metadataUrl = url;
                        continue;
                    }

                    if (IsMatchingArchiveAsset(name, flavor))
                    {
                        assetName = name;
                        downloadUrl = url;
                        assetSize = size;
                    }
                }
            }

            var currentVersionStr = GetCurrentVersion();
            var latestVersionStr = NormalizeVersionString(tagName);
            var hasUpdate = CompareSemVer(latestVersionStr, currentVersionStr) > 0;

            string? expectedSha256 = null;
            if (hasUpdate && !string.IsNullOrWhiteSpace(metadataUrl))
            {
                expectedSha256 = await TryFetchExpectedSha256Async(metadataUrl, flavor, assetName, timeoutCts.Token)
                    .ConfigureAwait(false);
            }

            var normalizedTag = tagName.StartsWith('v') || tagName.StartsWith('V')
                ? tagName.Trim()
                : $"v{latestVersionStr}";

            var info = new AppUpdateInfo
            {
                CurrentVersion = currentVersionStr,
                LatestVersion = latestVersionStr,
                LatestTag = normalizedTag,
                ReleaseName = string.IsNullOrWhiteSpace(releaseName) ? normalizedTag : releaseName.Trim(),
                ReleaseNotes = releaseNotes,
                AssetName = assetName ?? string.Empty,
                DownloadUrl = downloadUrl ?? string.Empty,
                AssetSize = assetSize,
                ExpectedSha256 = expectedSha256,
                HtmlUrl = htmlUrl,
                PublishedAt = publishedAt,
                HasUpdate = hasUpdate,
                DistributionFlavor = flavor,
                IsFallbackFlavor = isFallbackFlavor
            };

            return AppUpdateCheckResult.Ok(info, htmlUrl);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return AppUpdateCheckResult.Fail("已取消检查更新。", DefaultReleasesPageUrl);
        }
        catch (OperationCanceledException)
        {
            return AppUpdateCheckResult.Fail("连接 GitHub 超时，请检查网络或代理设置后重试。", DefaultReleasesPageUrl);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "检查更新网络异常");
            return AppUpdateCheckResult.Fail($"网络请求失败：{ex.Message}", DefaultReleasesPageUrl);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "检查更新发生未预期异常");
            return AppUpdateCheckResult.Fail($"检查更新失败：{ex.Message}", DefaultReleasesPageUrl);
        }
    }

    public async Task<AppUpdateDownloadResult> DownloadAndExtractUpdateAsync(
        AppUpdateInfo updateInfo,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (updateInfo == null || string.IsNullOrWhiteSpace(updateInfo.DownloadUrl))
        {
            return AppUpdateDownloadResult.Fail("当前版本未找到匹配运行环境的安装包，请前往浏览器手动下载。");
        }

        var (workingUpdateDir, updateRootDir, appTempDir, usedSystemFallback) = ResolveUpdateDirectories(updateInfo);
        var zipFileName = ResolveSafeZipFileName(updateInfo);
        var zipPath = Path.Combine(workingUpdateDir, zipFileName);
        var partPath = zipPath + ".part";
        var extractedDir = Path.Combine(workingUpdateDir, "extracted");

        try
        {
            Directory.CreateDirectory(workingUpdateDir);

            bool reusedExisting = false;
            if (File.Exists(zipPath) && !string.IsNullOrWhiteSpace(updateInfo.ExpectedSha256))
            {
                progress?.Report(new AppUpdateDownloadProgress
                {
                    StageText = "检测到已下载的安装包，正在校验 SHA-256...",
                    IsIndeterminate = true
                });

                var existingHash = await ComputeFileSha256Async(zipPath, cancellationToken).ConfigureAwait(false);
                if (existingHash.Equals(updateInfo.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    var existingSize = new FileInfo(zipPath).Length;
                    progress?.Report(new AppUpdateDownloadProgress
                    {
                        BytesDownloaded = existingSize,
                        TotalBytes = existingSize,
                        StageText = "已复用本地校验通过的安装包"
                    });
                    reusedExisting = true;
                }
            }

            if (!reusedExisting)
            {
                TryDeleteFile(partPath);

                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectCts.CancelAfter(TimeSpan.FromSeconds(30));

                using var request = new HttpRequestMessage(HttpMethod.Get, updateInfo.DownloadUrl);
                using var response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    connectCts.Token).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    return AppUpdateDownloadResult.Fail($"下载更新包失败（HTTP {(int)response.StatusCode}）。");
                }

                var totalBytes = response.Content.Headers.ContentLength ?? updateInfo.AssetSize;
                long downloadedBytes = 0;
                var lastReportTick = Environment.TickCount64;
                int lastReportedPercent = -1;

                await using (var remoteStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                await using (var localStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                {
                    var buffer = new byte[65536];
                    int bytesRead;

                    progress?.Report(new AppUpdateDownloadProgress
                    {
                        BytesDownloaded = 0,
                        TotalBytes = totalBytes,
                        StageText = "正在下载更新包..."
                    });

                    while ((bytesRead = await remoteStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        await localStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                        downloadedBytes += bytesRead;

                        var now = Environment.TickCount64;
                        var percent = totalBytes > 0 ? (int)(downloadedBytes * 100L / totalBytes) : -1;
                        if (now - lastReportTick >= 150 || (percent >= 0 && percent != lastReportedPercent))
                        {
                            lastReportTick = now;
                            lastReportedPercent = percent;
                            progress?.Report(new AppUpdateDownloadProgress
                            {
                                BytesDownloaded = downloadedBytes,
                                TotalBytes = totalBytes,
                                StageText = "正在下载更新包..."
                            });
                        }
                    }

                    await localStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                if (totalBytes > 0 && downloadedBytes != totalBytes)
                {
                    TryDeleteFile(partPath);
                    return AppUpdateDownloadResult.Fail("下载文件不完整，请重试。");
                }

                if (!string.IsNullOrWhiteSpace(updateInfo.ExpectedSha256))
                {
                    progress?.Report(new AppUpdateDownloadProgress
                    {
                        BytesDownloaded = downloadedBytes,
                        TotalBytes = totalBytes > 0 ? totalBytes : downloadedBytes,
                        StageText = "正在校验 SHA-256 完整性...",
                        IsIndeterminate = true
                    });

                    var actualHash = await ComputeFileSha256Async(partPath, cancellationToken).ConfigureAwait(false);
                    if (!actualHash.Equals(updateInfo.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        TryDeleteFile(partPath);
                        return AppUpdateDownloadResult.Fail("安装包 SHA-256 校验失败，文件可能已损坏，请重试。");
                    }
                }

                File.Move(partPath, zipPath, overwrite: true);

                progress?.Report(new AppUpdateDownloadProgress
                {
                    BytesDownloaded = downloadedBytes,
                    TotalBytes = totalBytes > 0 ? totalBytes : downloadedBytes,
                    StageText = "下载完成，正在解压更新包...",
                    IsIndeterminate = true
                });
            }
            else
            {
                progress?.Report(new AppUpdateDownloadProgress
                {
                    StageText = "正在解压更新包...",
                    IsIndeterminate = true
                });
            }

            // 解压并验证 ScreenManagement.exe
            var extractedExePath = ExtractAndVerifyExecutable(zipPath, extractedDir, cancellationToken);

            return AppUpdateDownloadResult.Ok(
                zipFilePath: zipPath,
                extractedExePath: extractedExePath,
                workingUpdateDir: workingUpdateDir,
                updateRootDir: updateRootDir,
                appTempDir: appTempDir,
                usedSystemTempFallback: usedSystemFallback,
                reusedExistingFile: reusedExisting);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(partPath);
            return AppUpdateDownloadResult.Fail("已取消下载。");
        }
        catch (HttpRequestException ex)
        {
            TryDeleteFile(partPath);
            _logger.LogWarning(ex, "下载更新包网络失败");
            return AppUpdateDownloadResult.Fail($"下载更新包失败：{ex.Message}");
        }
        catch (InvalidDataException ex)
        {
            TryDeleteFile(partPath);
            TryDeleteFile(zipPath);
            TryDeleteDirectory(extractedDir);
            _logger.LogWarning(ex, "更新压缩包损坏");
            return AppUpdateDownloadResult.Fail($"更新压缩包损坏或格式无效：{ex.Message}");
        }
        catch (Exception ex)
        {
            TryDeleteFile(partPath);
            TryDeleteDirectory(extractedDir);
            _logger.LogError(ex, "下载或解压更新包失败");
            return AppUpdateDownloadResult.Fail($"准备更新包失败：{ex.Message}");
        }
    }

    public AppUpdateInstallResult LaunchInstallerScript(AppUpdateDownloadResult downloadResult)
    {
        if (downloadResult == null || !downloadResult.Success || !File.Exists(downloadResult.ExtractedExePath))
        {
            return AppUpdateInstallResult.Fail("未找到有效的更新可执行文件，无法继续安装。", downloadResult?.ZipFilePath);
        }

        var currentExePath = _currentExePathProvider();
        if (string.IsNullOrWhiteSpace(currentExePath) || !File.Exists(currentExePath))
        {
            return AppUpdateInstallResult.Fail("无法定位当前运行的程序路径，请手动替换安装包。", downloadResult.ZipFilePath);
        }

        var currentExeName = Path.GetFileName(currentExePath);
        if (currentExeName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return AppUpdateInstallResult.Fail(
                "当前进程通过 dotnet CLI 运行，不支持原地覆盖安装。请先发布独立 exe 后再更新。",
                downloadResult.ZipFilePath);
        }

        var appDir = Path.GetDirectoryName(currentExePath);
        if (string.IsNullOrWhiteSpace(appDir))
        {
            return AppUpdateInstallResult.Fail("无法解析当前程序目录。", downloadResult.ZipFilePath);
        }

        var scriptPath = Path.Combine(downloadResult.WorkingUpdateDir, "apply-update.ps1");
        try
        {
            Directory.CreateDirectory(downloadResult.WorkingUpdateDir);

            var scriptContent = BuildInstallerScriptContent(
                targetPid: _currentPidProvider(),
                targetExePath: currentExePath,
                newExePath: downloadResult.ExtractedExePath,
                workingUpdateDir: downloadResult.WorkingUpdateDir,
                updateRootDir: downloadResult.UpdateRootDir,
                appTempDir: downloadResult.AppTempDir);

            // Windows PowerShell 5.1 必须读取带 UTF-8 BOM 的脚本才能正确解析含中文路径或消息的文本
            File.WriteAllText(scriptPath, scriptContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var requiresElevation = downloadResult.UsedSystemTempFallback || !_directoryWritableProbe(appDir);
            var powershellExe = ResolveWindowsPowerShellPath();

            var psi = new ProcessStartInfo
            {
                FileName = powershellExe,
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                WorkingDirectory = _systemTempRoot,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };

            if (requiresElevation)
            {
                psi.Verb = "runas";
            }

            if (!_processStarter(psi))
            {
                return AppUpdateInstallResult.Fail("未能启动后台更新脚本，请手动替换下载的安装包。", downloadResult.ZipFilePath);
            }

            return AppUpdateInstallResult.Ok(scriptPath, requiresElevation);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelledByUser)
        {
            _logger.LogInformation("用户取消了更新提权（UAC）");
            return AppUpdateInstallResult.Cancelled(
                "您已取消管理员权限授权，未执行覆盖安装。已下载的安装包已保留，可重试或手动替换。",
                downloadResult.ZipFilePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "启动更新安装脚本失败");
            return AppUpdateInstallResult.Fail($"启动更新安装程序失败：{ex.Message}", downloadResult.ZipFilePath);
        }
    }

    public void CleanupStaleUpdateArtifacts()
    {
        try
        {
            var currentExePath = _currentExePathProvider();
            if (string.IsNullOrWhiteSpace(currentExePath))
                return;

            TryDeleteFile(currentExePath + ".bak");

            var appDir = Path.GetDirectoryName(currentExePath);
            if (string.IsNullOrWhiteSpace(appDir))
                return;

            var appTempDir = Path.Combine(appDir, "temp");
            var updateRootDir = Path.Combine(appTempDir, "update");

            if (Directory.Exists(updateRootDir))
            {
                TryDeleteDirectory(updateRootDir);
            }

            if (Directory.Exists(appTempDir) && !Directory.EnumerateFileSystemEntries(appTempDir).Any())
            {
                Directory.Delete(appTempDir, recursive: false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "兜底清理旧更新文件时忽略异常");
        }
    }

    internal (string WorkingUpdateDir, string UpdateRootDir, string? AppTempDir, bool UsedSystemTempFallback)
        ResolveUpdateDirectories(AppUpdateInfo updateInfo)
    {
        var cleanTag = SanitizePathSegment(
            string.IsNullOrWhiteSpace(updateInfo.LatestTag) ? $"v{updateInfo.LatestVersion}" : updateInfo.LatestTag);

        var currentExePath = _currentExePathProvider();
        var appDir = !string.IsNullOrWhiteSpace(currentExePath)
            ? Path.GetDirectoryName(currentExePath)
            : AppContext.BaseDirectory;

        if (!string.IsNullOrWhiteSpace(appDir) && _directoryWritableProbe(appDir))
        {
            var appTempDir = Path.Combine(appDir, "temp");
            var updateRootDir = Path.Combine(appTempDir, "update");
            return (Path.Combine(updateRootDir, cleanTag), updateRootDir, appTempDir, false);
        }

        var fallbackRoot = Path.Combine(_systemTempRoot, "ScreenManagement-Update");
        return (Path.Combine(fallbackRoot, cleanTag), fallbackRoot, null, true);
    }

    internal static string BuildInstallerScriptContent(
        int targetPid,
        string targetExePath,
        string newExePath,
        string workingUpdateDir,
        string updateRootDir,
        string? appTempDir)
    {
        var appDir = Path.GetDirectoryName(targetExePath) ?? string.Empty;
        var backupExePath = targetExePath + ".bak";

        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine("Set-Location -LiteralPath $env:TEMP");
        sb.AppendLine();
        sb.AppendLine($"$targetPid = {targetPid}");
        sb.AppendLine($"$targetExe = '{EscapePowerShellSingleQuoted(targetExePath)}'");
        sb.AppendLine($"$backupExe = '{EscapePowerShellSingleQuoted(backupExePath)}'");
        sb.AppendLine($"$newExe = '{EscapePowerShellSingleQuoted(newExePath)}'");
        sb.AppendLine($"$appDir = '{EscapePowerShellSingleQuoted(appDir)}'");
        sb.AppendLine($"$workingUpdateDir = '{EscapePowerShellSingleQuoted(workingUpdateDir)}'");
        sb.AppendLine($"$updateRootDir = '{EscapePowerShellSingleQuoted(updateRootDir)}'");
        sb.AppendLine($"$appTempDir = '{EscapePowerShellSingleQuoted(appTempDir ?? string.Empty)}'");
        sb.AppendLine("$errorLog = Join-Path $env:TEMP 'ScreenManagement-update-error.log'");
        sb.AppendLine();
        sb.AppendLine("function Remove-DirectoryIfEmpty([string]$dirPath) {");
        sb.AppendLine("    if ([string]::IsNullOrWhiteSpace($dirPath) -or -not (Test-Path -LiteralPath $dirPath)) { return }");
        sb.AppendLine("    try {");
        sb.AppendLine("        $items = @(Get-ChildItem -LiteralPath $dirPath -Force -ErrorAction SilentlyContinue)");
        sb.AppendLine("        if ($items.Count -eq 0) {");
        sb.AppendLine("            Remove-Item -LiteralPath $dirPath -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("        }");
        sb.AppendLine("    } catch { }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("# 1. 等待原进程完全退出并释放可执行文件句柄与单实例互斥锁");
        sb.AppendLine("$deadline = (Get-Date).AddSeconds(30)");
        sb.AppendLine("$forceKillAt = (Get-Date).AddSeconds(15)");
        sb.AppendLine("while ((Get-Date) -lt $deadline) {");
        sb.AppendLine("    $proc = Get-Process -Id $targetPid -ErrorAction SilentlyContinue");
        sb.AppendLine("    if ($null -eq $proc) { break }");
        sb.AppendLine("    if ((Get-Date) -ge $forceKillAt) {");
        sb.AppendLine("        Stop-Process -Id $targetPid -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("    }");
        sb.AppendLine("    Start-Sleep -Milliseconds 200");
        sb.AppendLine("}");
        sb.AppendLine("Start-Sleep -Milliseconds 300");
        sb.AppendLine();
        sb.AppendLine("# 2. 备份旧程序并原地覆盖新程序，失败时自动回滚");
        sb.AppendLine("$backedUp = $false");
        sb.AppendLine("$replaced = $false");
        sb.AppendLine("try {");
        sb.AppendLine("    if (-not (Test-Path -LiteralPath $newExe)) {");
        sb.AppendLine("        throw \"New executable not found: $newExe\"");
        sb.AppendLine("    }");
        sb.AppendLine("    if (Test-Path -LiteralPath $backupExe) {");
        sb.AppendLine("        Remove-Item -LiteralPath $backupExe -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    $moveOk = $false");
        sb.AppendLine("    for ($attempt = 1; $attempt -le 25; $attempt++) {");
        sb.AppendLine("        try {");
        sb.AppendLine("            if (Test-Path -LiteralPath $targetExe) {");
        sb.AppendLine("                [System.IO.File]::Move($targetExe, $backupExe)");
        sb.AppendLine("                $backedUp = $true");
        sb.AppendLine("            }");
        sb.AppendLine("            $moveOk = $true");
        sb.AppendLine("            break");
        sb.AppendLine("        } catch {");
        sb.AppendLine("            if ($attempt -eq 25) { throw }");
        sb.AppendLine("            Start-Sleep -Milliseconds 300");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("    if (-not $moveOk) { throw 'Failed to back up existing executable.' }");
        sb.AppendLine();
        sb.AppendLine("    [System.IO.File]::Copy($newExe, $targetExe, $true)");
        sb.AppendLine("    $expectedLen = (Get-Item -LiteralPath $newExe).Length");
        sb.AppendLine("    $actualLen = (Get-Item -LiteralPath $targetExe).Length");
        sb.AppendLine("    if ($actualLen -le 0 -or $actualLen -ne $expectedLen) {");
        sb.AppendLine("        throw \"Copied executable size mismatch ($actualLen vs $expectedLen).\"");
        sb.AppendLine("    }");
        sb.AppendLine("    $replaced = $true");
        sb.AppendLine("} catch {");
        sb.AppendLine("    $errText = \"[$(Get-Date -Format 's')] Update failed: $($_.Exception.Message)\"");
        sb.AppendLine("    try { Set-Content -LiteralPath $errorLog -Value $errText -Encoding UTF8 } catch { }");
        sb.AppendLine("    if ($backedUp -and (Test-Path -LiteralPath $backupExe)) {");
        sb.AppendLine("        try {");
        sb.AppendLine("            if (Test-Path -LiteralPath $targetExe) {");
        sb.AppendLine("                Remove-Item -LiteralPath $targetExe -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("            }");
        sb.AppendLine("            [System.IO.File]::Move($backupExe, $targetExe)");
        sb.AppendLine("        } catch { }");
        sb.AppendLine("    }");
        sb.AppendLine("    if (Test-Path -LiteralPath $targetExe) {");
        sb.AppendLine("        try { Start-Process -FilePath $targetExe -WorkingDirectory $appDir } catch { }");
        sb.AppendLine("    }");
        sb.AppendLine("    exit 1");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("# 3. 清理旧备份、拉起新版本并清理临时更新目录");
        sb.AppendLine("if ($replaced) {");
        sb.AppendLine("    if (Test-Path -LiteralPath $backupExe) {");
        sb.AppendLine("        Remove-Item -LiteralPath $backupExe -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("    }");
        sb.AppendLine("    Start-Process -FilePath $targetExe -ArgumentList '--updated' -WorkingDirectory $appDir");
        sb.AppendLine("    for ($cleanupAttempt = 1; $cleanupAttempt -le 5; $cleanupAttempt++) {");
        sb.AppendLine("        try {");
        sb.AppendLine("            if (Test-Path -LiteralPath $workingUpdateDir) {");
        sb.AppendLine("                Remove-Item -LiteralPath $workingUpdateDir -Recurse -Force -ErrorAction Stop");
        sb.AppendLine("            }");
        sb.AppendLine("            break");
        sb.AppendLine("        } catch {");
        sb.AppendLine("            Start-Sleep -Milliseconds 300");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("    Remove-DirectoryIfEmpty $updateRootDir");
        sb.AppendLine("    Remove-DirectoryIfEmpty $appTempDir");
        sb.AppendLine("}");

        return sb.ToString();
    }

    internal static string ExtractAndVerifyExecutable(
        string zipPath,
        string extractedDir,
        CancellationToken cancellationToken)
    {
        TryDeleteDirectory(extractedDir);
        Directory.CreateDirectory(extractedDir);

        var fullExtractRoot = Path.GetFullPath(extractedDir);
        if (!fullExtractRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullExtractRoot += Path.DirectorySeparatorChar;
        }

        string? foundExePath = null;

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 跳过目录条目
            if (string.IsNullOrEmpty(entry.Name))
                continue;

            var destinationPath = Path.GetFullPath(Path.Combine(extractedDir, entry.FullName));
            if (!destinationPath.StartsWith(fullExtractRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"压缩包包含非法路径：{entry.FullName}");
            }

            var destinationDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(destinationDir))
            {
                Directory.CreateDirectory(destinationDir);
            }

            entry.ExtractToFile(destinationPath, overwrite: true);

            if (entry.Name.Equals(TargetExeFileName, StringComparison.OrdinalIgnoreCase) && foundExePath == null)
            {
                foundExePath = destinationPath;
            }
        }

        if (string.IsNullOrWhiteSpace(foundExePath) || !File.Exists(foundExePath))
        {
            throw new InvalidDataException($"更新包中未找到 {TargetExeFileName}。");
        }

        // 校验 PE 文件头（MZ），防止损坏文件覆盖原程序
        var fileInfo = new FileInfo(foundExePath);
        if (fileInfo.Length < 2)
        {
            throw new InvalidDataException($"解压后的 {TargetExeFileName} 文件无效。");
        }

        Span<byte> header = stackalloc byte[2];
        using (var fs = new FileStream(foundExePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (fs.Read(header) < 2 || header[0] != 0x4D || header[1] != 0x5A)
            {
                throw new InvalidDataException($"解压后的 {TargetExeFileName} 不是有效的 Windows 可执行文件。");
            }
        }

        return foundExePath;
    }

    internal static bool IsMatchingArchiveAsset(string assetName, AppDistributionFlavor flavor)
    {
        if (string.IsNullOrWhiteSpace(assetName))
            return false;

        return flavor switch
        {
            AppDistributionFlavor.Full =>
                assetName.EndsWith("-win-x64-full.zip", StringComparison.OrdinalIgnoreCase),
            AppDistributionFlavor.FrameworkDependent =>
                assetName.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase) &&
                !assetName.EndsWith("-win-x64-full.zip", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private async Task<string?> TryFetchExpectedSha256Async(
        string metadataUrl,
        AppDistributionFlavor flavor,
        string? matchedAssetName,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, metadataUrl);
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            return ParseExpectedSha256FromMetadata(doc.RootElement, flavor, matchedAssetName);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "读取 release-metadata.json 失败，将降级为仅校验文件大小");
            return null;
        }
    }

    internal static string? ParseExpectedSha256FromMetadata(
        JsonElement root,
        AppDistributionFlavor flavor,
        string? matchedAssetName)
    {
        if (!root.TryGetProperty("assets", out var assetsEl) || assetsEl.ValueKind != JsonValueKind.Object)
            return null;

        var flavorKey = flavor.ToMetadataKey();
        if (assetsEl.TryGetProperty(flavorKey, out var flavorNode) && flavorNode.ValueKind == JsonValueKind.Object)
        {
            var sha = GetStringProperty(flavorNode, "sha256").Trim();
            if (IsValidSha256(sha))
                return sha.ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(matchedAssetName))
        {
            foreach (var prop in assetsEl.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object)
                    continue;
                var fileName = GetStringProperty(prop.Value, "fileName");
                if (fileName.Equals(matchedAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    var sha = GetStringProperty(prop.Value, "sha256").Trim();
                    if (IsValidSha256(sha))
                        return sha.ToLowerInvariant();
                }
            }
        }

        return null;
    }

    internal static string ReadCurrentVersionFromAssembly()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            return NormalizeVersionString(infoVer);
        }

        var ver = asm.GetName().Version;
        return ver != null
            ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}"
            : "0.1.0";
    }

    internal static (AppDistributionFlavor Flavor, bool IsFallback) ReadDistributionFlavorFromAssembly()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var raw = asm.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, "DistributionFlavor", StringComparison.OrdinalIgnoreCase))
            ?.Value?.Trim();

        return ParseDistributionFlavor(raw);
    }

    internal static (AppDistributionFlavor Flavor, bool IsFallback) ParseDistributionFlavor(string? raw)
    {
        if (string.Equals(raw, "framework-dependent", StringComparison.OrdinalIgnoreCase))
        {
            return (AppDistributionFlavor.FrameworkDependent, false);
        }

        if (string.Equals(raw, "full", StringComparison.OrdinalIgnoreCase))
        {
            return (AppDistributionFlavor.Full, false);
        }

        // 本地开发调试构建或未注入元数据时默认回退至自包含版
        return (AppDistributionFlavor.Full, true);
    }

    internal static string NormalizeVersionString(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "0.0.0";

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        var separatorIndex = trimmed.IndexOfAny(['-', '+']);
        if (separatorIndex > 0)
        {
            trimmed = trimmed[..separatorIndex];
        }

        return string.IsNullOrWhiteSpace(trimmed) ? "0.0.0" : trimmed;
    }

    internal static int CompareSemVer(string left, string right)
    {
        var l = ParseVersionParts(left);
        var r = ParseVersionParts(right);

        var cmp = l.Major.CompareTo(r.Major);
        if (cmp != 0) return cmp;

        cmp = l.Minor.CompareTo(r.Minor);
        if (cmp != 0) return cmp;

        return l.Patch.CompareTo(r.Patch);
    }

    private static (int Major, int Minor, int Patch) ParseVersionParts(string version)
    {
        var normalized = NormalizeVersionString(version);
        var parts = normalized.Split('.', StringSplitOptions.RemoveEmptyEntries);

        int major = parts.Length > 0 && int.TryParse(parts[0], out var m) ? m : 0;
        int minor = parts.Length > 1 && int.TryParse(parts[1], out var n) ? n : 0;
        int patch = parts.Length > 2 && int.TryParse(parts[2], out var p) ? p : 0;
        return (major, minor, patch);
    }

    internal static string CleanReleaseNotes(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var stripped = HtmlCommentRegex().Replace(raw, string.Empty);
        return stripped.Trim();
    }

    private static bool IsValidSha256(string value)
    {
        if (value.Length != 64)
            return false;

        foreach (var c in value)
        {
            bool isHex = (c >= '0' && c <= '9') ||
                         (c >= 'a' && c <= 'f') ||
                         (c >= 'A' && c <= 'F');
            if (!isHex)
                return false;
        }
        return true;
    }

    private static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        var hashBytes = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    private static string ResolveSafeZipFileName(AppUpdateInfo updateInfo)
    {
        if (!string.IsNullOrWhiteSpace(updateInfo.AssetName))
        {
            var safe = SanitizePathSegment(Path.GetFileName(updateInfo.AssetName));
            if (safe.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return safe;
        }

        var tag = SanitizePathSegment(
            string.IsNullOrWhiteSpace(updateInfo.LatestTag) ? $"v{updateInfo.LatestVersion}" : updateInfo.LatestTag);
        var suffix = updateInfo.DistributionFlavor == AppDistributionFlavor.FrameworkDependent
            ? "win-x64"
            : "win-x64-full";
        return $"ScreenManagement-{tag}-{suffix}.zip";
    }

    private static string SanitizePathSegment(string raw)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Trim().Where(c => !invalid.Contains(c)).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "latest" : cleaned;
    }

    private static string EscapePowerShellSingleQuoted(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);

    private static string ResolveWindowsPowerShellPath()
    {
        var systemDir = Environment.SystemDirectory;
        if (!string.IsNullOrWhiteSpace(systemDir))
        {
            var candidate = Path.Combine(systemDir, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (File.Exists(candidate))
                return candidate;
        }
        return "powershell.exe";
    }

    private static bool CanWriteToDirectory(string dirPath)
    {
        try
        {
            if (!Directory.Exists(dirPath))
                return false;

            var probePath = Path.Combine(dirPath, $".sm_write_probe_{Guid.NewGuid():N}");
            using (File.Create(probePath)) { }
            File.Delete(probePath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool StartExternalProcess(ProcessStartInfo psi) => Process.Start(psi) != null;

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 忽略临时文件清理异常
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // 忽略临时目录清理异常
        }
    }

    private static string GetStringProperty(JsonElement element, string propertyName)
    {
        if (element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
            return prop.GetString() ?? string.Empty;
        return string.Empty;
    }

    private static long GetInt64Property(JsonElement element, string propertyName)
    {
        if (element.TryGetProperty(propertyName, out var prop) &&
            prop.ValueKind == JsonValueKind.Number &&
            prop.TryGetInt64(out var val))
        {
            return val;
        }
        return 0;
    }

    [GeneratedRegex(@"<!--[\s\S]*?-->", RegexOptions.Compiled)]
    private static partial Regex HtmlCommentRegex();
}
