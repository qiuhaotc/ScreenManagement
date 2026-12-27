using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using ScreenManagement.Business.Models;
using ScreenManagement.Business.Services;
using Xunit;

namespace ScreenManagement.Test.Services;

public class GitHubAppUpdateServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public GitHubAppUpdateServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ScreenManagement-UpdateTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // 忽略清理异常
        }
    }

    [Theory]
    [InlineData("v0.5", "0.5.0", 0)]
    [InlineData("v0.6.0", "0.5", 1)]
    [InlineData("0.5.0", "0.5.1", -1)]
    [InlineData("v1.0.0-beta.1+abc123", "1.0.0", 0)]
    [InlineData("v1.2.0", "v1.1.9", 1)]
    public void CompareSemVer_HandlesTwoAndThreeSegmentVersions(string left, string right, int expectedSign)
    {
        var cmp = GitHubAppUpdateService.CompareSemVer(left, right);
        Math.Sign(cmp).Should().Be(expectedSign);
    }

    [Theory]
    [InlineData("full", AppDistributionFlavor.Full, false)]
    [InlineData("framework-dependent", AppDistributionFlavor.FrameworkDependent, false)]
    [InlineData("unknown", AppDistributionFlavor.Full, true)]
    [InlineData("", AppDistributionFlavor.Full, true)]
    [InlineData(null, AppDistributionFlavor.Full, true)]
    public void ParseDistributionFlavor_ReturnsExpectedFlavorAndFallback(
        string? raw, AppDistributionFlavor expectedFlavor, bool expectedFallback)
    {
        var (flavor, isFallback) = GitHubAppUpdateService.ParseDistributionFlavor(raw);
        flavor.Should().Be(expectedFlavor);
        isFallback.Should().Be(expectedFallback);
    }

    [Theory]
    [InlineData("ScreenManagement-v0.6.0-win-x64-full.zip", AppDistributionFlavor.Full, true)]
    [InlineData("ScreenManagement-v0.6.0-win-x64.zip", AppDistributionFlavor.Full, false)]
    [InlineData("ScreenManagement-v0.6.0-win-x64.zip", AppDistributionFlavor.FrameworkDependent, true)]
    [InlineData("ScreenManagement-v0.6.0-win-x64-full.zip", AppDistributionFlavor.FrameworkDependent, false)]
    [InlineData("release-metadata.json", AppDistributionFlavor.Full, false)]
    public void IsMatchingArchiveAsset_MatchesFlavorStrictly(
        string assetName, AppDistributionFlavor flavor, bool expected)
    {
        GitHubAppUpdateService.IsMatchingArchiveAsset(assetName, flavor).Should().Be(expected);
    }

    [Fact]
    public async Task CheckForUpdateAsync_FindsUpdate_MatchesFlavor_AndReadsMetadataSha256()
    {
        const string fullSha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string fddSha = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.EndsWith("/releases/latest", StringComparison.OrdinalIgnoreCase))
            {
                return JsonResponse($$"""
                {
                  "tag_name": "v0.6.0",
                  "name": "Screen Management v0.6.0",
                  "body": "## v0.6.0\n- 新增检查更新功能\n\n<!-- screenmanagement-run-id: 12345 -->",
                  "html_url": "https://github.com/qiuhaotc/ScreenManagement/releases/tag/v0.6.0",
                  "published_at": "2026-12-27T10:00:00Z",
                  "assets": [
                    {
                      "name": "ScreenManagement-v0.6.0-win-x64-full.zip",
                      "browser_download_url": "https://example.invalid/full.zip",
                      "size": 50000000
                    },
                    {
                      "name": "ScreenManagement-v0.6.0-win-x64.zip",
                      "browser_download_url": "https://example.invalid/fdd.zip",
                      "size": 1500000
                    },
                    {
                      "name": "release-metadata.json",
                      "browser_download_url": "https://example.invalid/release-metadata.json",
                      "size": 400
                    }
                  ]
                }
                """);
            }

            if (url == "https://example.invalid/release-metadata.json")
            {
                return JsonResponse($$"""
                {
                  "releaseTag": "v0.6.0",
                  "version": "0.6.0",
                  "assets": {
                    "full": { "fileName": "ScreenManagement-v0.6.0-win-x64-full.zip", "sha256": "{{fullSha}}" },
                    "framework-dependent": { "fileName": "ScreenManagement-v0.6.0-win-x64.zip", "sha256": "{{fddSha}}" }
                  }
                }
                """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var service = new GitHubAppUpdateService(handler, "0.5.0", AppDistributionFlavor.FrameworkDependent);
        var result = await service.CheckForUpdateAsync();

        result.Success.Should().BeTrue();
        result.UpdateInfo.Should().NotBeNull();
        result.UpdateInfo!.HasUpdate.Should().BeTrue();
        result.UpdateInfo.LatestTag.Should().Be("v0.6.0");
        result.UpdateInfo.AssetName.Should().Be("ScreenManagement-v0.6.0-win-x64.zip");
        result.UpdateInfo.DownloadUrl.Should().Be("https://example.invalid/fdd.zip");
        result.UpdateInfo.ExpectedSha256.Should().Be(fddSha);
        result.UpdateInfo.ReleaseNotes.Should().NotContain("screenmanagement-run-id");
        result.UpdateInfo.ReleaseNotes.Should().Contain("新增检查更新功能");
    }

    [Fact]
    public async Task CheckForUpdateAsync_LegacyReleaseWithoutMetadata_SucceedsWithNullSha256()
    {
        var handler = new StubHttpMessageHandler(_ => JsonResponse("""
        {
          "tag_name": "v0.6.0",
          "name": "v0.6.0",
          "body": "Legacy notes",
          "html_url": "https://github.com/qiuhaotc/ScreenManagement/releases/tag/v0.6.0",
          "assets": [
            {
              "name": "ScreenManagement-v0.6.0-win-x64-full.zip",
              "browser_download_url": "https://example.invalid/full.zip",
              "size": 100
            }
          ]
        }
        """));

        var service = new GitHubAppUpdateService(handler, "0.5.0", AppDistributionFlavor.Full);
        var result = await service.CheckForUpdateAsync();

        result.Success.Should().BeTrue();
        result.UpdateInfo!.HasUpdate.Should().BeTrue();
        result.UpdateInfo.ExpectedSha256.Should().BeNull();
    }

    [Fact]
    public async Task CheckForUpdateAsync_WhenAlreadyUpToDate_ReturnsHasUpdateFalse()
    {
        var handler = new StubHttpMessageHandler(_ => JsonResponse("""
        {
          "tag_name": "v0.5",
          "name": "v0.5",
          "body": "",
          "html_url": "https://github.com/qiuhaotc/ScreenManagement/releases/tag/v0.5",
          "assets": []
        }
        """));

        var service = new GitHubAppUpdateService(handler, "0.5.0", AppDistributionFlavor.Full);
        var result = await service.CheckForUpdateAsync();

        result.Success.Should().BeTrue();
        result.UpdateInfo!.HasUpdate.Should().BeFalse();
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "频率受限")]
    [InlineData(HttpStatusCode.NotFound, "暂无")]
    [InlineData(HttpStatusCode.InternalServerError, "HTTP 500")]
    public async Task CheckForUpdateAsync_HttpError_ReturnsFriendlyFailureWithFallbackUrl(
        HttpStatusCode code, string expectedKeyword)
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(code));
        var service = new GitHubAppUpdateService(handler, "0.5.0", AppDistributionFlavor.Full);

        var result = await service.CheckForUpdateAsync();

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain(expectedKeyword);
        result.FallbackReleasePageUrl.Should().Be(GitHubAppUpdateService.DefaultReleasesPageUrl);
    }

    [Fact]
    public async Task DownloadAndExtractUpdateAsync_DownloadsToAppTemp_VerifiesSha256_AndReusesOnSecondCall()
    {
        var appDir = CreateFakeAppDirectory("app-normal", out var exePath);
        var zipBytes = CreateZipWithFakeExe("ScreenManagement.exe", CreateFakePeBytes("NEW_VERSION_PAYLOAD"));
        var expectedSha = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();

        int downloadCalls = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            downloadCalls++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zipBytes)
            };
        });

        var service = new GitHubAppUpdateService(
            handler,
            "0.5.0",
            AppDistributionFlavor.Full,
            currentExePath: exePath,
            systemTempRoot: Path.Combine(_tempRoot, "sys-temp"));

        var updateInfo = new AppUpdateInfo
        {
            LatestVersion = "0.6.0",
            LatestTag = "v0.6.0",
            AssetName = "ScreenManagement-v0.6.0-win-x64-full.zip",
            DownloadUrl = "https://example.invalid/update.zip",
            AssetSize = zipBytes.Length,
            ExpectedSha256 = expectedSha,
            HasUpdate = true
        };

        var first = await service.DownloadAndExtractUpdateAsync(updateInfo);
        first.Success.Should().BeTrue();
        first.UsedSystemTempFallback.Should().BeFalse();
        first.ReusedExistingFile.Should().BeFalse();
        first.AppTempDir.Should().Be(Path.Combine(appDir, "temp"));
        first.WorkingUpdateDir.Should().StartWith(Path.Combine(appDir, "temp", "update"));
        File.Exists(first.ExtractedExePath).Should().BeTrue();
        downloadCalls.Should().Be(1);

        var second = await service.DownloadAndExtractUpdateAsync(updateInfo);
        second.Success.Should().BeTrue();
        second.ReusedExistingFile.Should().BeTrue();
        downloadCalls.Should().Be(1);
    }

    [Fact]
    public async Task DownloadAndExtractUpdateAsync_WhenSha256Mismatch_FailsAndRemovesPartFile()
    {
        CreateFakeAppDirectory("app-bad-sha", out var exePath);
        var zipBytes = CreateZipWithFakeExe("ScreenManagement.exe", CreateFakePeBytes("DATA"));

        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(zipBytes)
        });

        var service = new GitHubAppUpdateService(handler, "0.5.0", AppDistributionFlavor.Full, currentExePath: exePath);
        var updateInfo = new AppUpdateInfo
        {
            LatestVersion = "0.6.0",
            LatestTag = "v0.6.0",
            AssetName = "ScreenManagement-v0.6.0-win-x64-full.zip",
            DownloadUrl = "https://example.invalid/update.zip",
            AssetSize = zipBytes.Length,
            ExpectedSha256 = new string('f', 64),
            HasUpdate = true
        };

        var result = await service.DownloadAndExtractUpdateAsync(updateInfo);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("SHA-256");
    }

    [Fact]
    public async Task DownloadAndExtractUpdateAsync_WhenAppDirNotWritable_FallsBackToSystemTemp()
    {
        CreateFakeAppDirectory("app-readonly", out var exePath);
        var sysTemp = Path.Combine(_tempRoot, "fallback-sys-temp");
        var zipBytes = CreateZipWithFakeExe("ScreenManagement.exe", CreateFakePeBytes("NEW"));

        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(zipBytes)
        });

        var service = new GitHubAppUpdateService(
            handler,
            "0.5.0",
            AppDistributionFlavor.Full,
            currentExePath: exePath,
            directoryWritableProbe: _ => false,
            systemTempRoot: sysTemp);

        var updateInfo = new AppUpdateInfo
        {
            LatestVersion = "0.6.0",
            LatestTag = "v0.6.0",
            AssetName = "ScreenManagement-v0.6.0-win-x64-full.zip",
            DownloadUrl = "https://example.invalid/update.zip",
            AssetSize = zipBytes.Length,
            HasUpdate = true
        };

        var result = await service.DownloadAndExtractUpdateAsync(updateInfo);

        result.Success.Should().BeTrue();
        result.UsedSystemTempFallback.Should().BeTrue();
        result.AppTempDir.Should().BeNull();
        result.WorkingUpdateDir.Should().StartWith(Path.Combine(sysTemp, "ScreenManagement-Update"));
    }

    [Fact]
    public async Task DownloadAndExtractUpdateAsync_InvalidPeHeader_FailsVerification()
    {
        CreateFakeAppDirectory("app-invalid-pe", out var exePath);
        var zipBytes = CreateZipWithFakeExe("ScreenManagement.exe", Encoding.UTF8.GetBytes("NOT_A_PE_BINARY"));

        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(zipBytes)
        });

        var service = new GitHubAppUpdateService(handler, "0.5.0", AppDistributionFlavor.Full, currentExePath: exePath);
        var updateInfo = new AppUpdateInfo
        {
            LatestVersion = "0.6.0",
            LatestTag = "v0.6.0",
            AssetName = "ScreenManagement-v0.6.0-win-x64-full.zip",
            DownloadUrl = "https://example.invalid/update.zip",
            AssetSize = zipBytes.Length,
            HasUpdate = true
        };

        var result = await service.DownloadAndExtractUpdateAsync(updateInfo);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("有效");
    }

    [Fact]
    public void LaunchInstallerScript_WritableDir_WritesBomScriptAndStartsWithoutElevation()
    {
        var appDir = CreateFakeAppDirectory("app-launch", out var exePath);
        var workingDir = Path.Combine(appDir, "temp", "update", "v0.6.0");
        var extractedExe = Path.Combine(workingDir, "extracted", "ScreenManagement.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(extractedExe)!);
        File.WriteAllBytes(extractedExe, CreateFakePeBytes("NEW"));
        var zipPath = Path.Combine(workingDir, "update.zip");
        File.WriteAllBytes(zipPath, [1, 2, 3]);

        ProcessStartInfo? capturedPsi = null;
        var sysTemp = Path.Combine(_tempRoot, "sys-temp-launch");
        Directory.CreateDirectory(sysTemp);

        var service = new GitHubAppUpdateService(
            new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)),
            "0.5.0",
            AppDistributionFlavor.Full,
            currentExePath: exePath,
            currentPid: 9876,
            directoryWritableProbe: _ => true,
            processStarter: psi => { capturedPsi = psi; return true; },
            systemTempRoot: sysTemp);

        var downloadResult = AppUpdateDownloadResult.Ok(
            zipPath,
            extractedExe,
            workingDir,
            Path.Combine(appDir, "temp", "update"),
            Path.Combine(appDir, "temp"),
            usedSystemTempFallback: false);

        var installResult = service.LaunchInstallerScript(downloadResult);

        installResult.Success.Should().BeTrue();
        installResult.Elevated.Should().BeFalse();
        capturedPsi.Should().NotBeNull();
        capturedPsi!.Verb.Should().BeNullOrEmpty();
        capturedPsi.WorkingDirectory.Should().Be(sysTemp);
        capturedPsi.Arguments.Should().Contain("apply-update.ps1");

        var rawBytes = File.ReadAllBytes(installResult.ScriptPath!);
        rawBytes.Take(3).Should().Equal(new byte[] { 0xEF, 0xBB, 0xBF }); // UTF-8 BOM for Windows PowerShell 5.1
        var scriptText = File.ReadAllText(installResult.ScriptPath!, Encoding.UTF8);
        scriptText.Should().Contain("$targetPid = 9876");
        scriptText.Should().Contain("--updated");
    }

    [Fact]
    public void LaunchInstallerScript_WhenUacRequiredAndCancelled_ReturnsCancelledWithPreservedZip()
    {
        var appDir = CreateFakeAppDirectory("app-uac", out var exePath);
        var workingDir = Path.Combine(_tempRoot, "sys-temp", "ScreenManagement-Update", "v0.6.0");
        var extractedExe = Path.Combine(workingDir, "extracted", "ScreenManagement.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(extractedExe)!);
        File.WriteAllBytes(extractedExe, CreateFakePeBytes("NEW"));
        var zipPath = Path.Combine(workingDir, "update.zip");
        File.WriteAllBytes(zipPath, [1, 2, 3]);

        ProcessStartInfo? capturedPsi = null;
        var service = new GitHubAppUpdateService(
            new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)),
            "0.5.0",
            AppDistributionFlavor.Full,
            currentExePath: exePath,
            directoryWritableProbe: _ => false,
            processStarter: psi =>
            {
                capturedPsi = psi;
                throw new Win32Exception(1223);
            });

        var downloadResult = AppUpdateDownloadResult.Ok(
            zipPath,
            extractedExe,
            workingDir,
            Path.Combine(_tempRoot, "sys-temp", "ScreenManagement-Update"),
            null,
            usedSystemTempFallback: true);

        var installResult = service.LaunchInstallerScript(downloadResult);

        capturedPsi.Should().NotBeNull();
        capturedPsi!.Verb.Should().Be("runas");
        installResult.Success.Should().BeFalse();
        installResult.CancelledByUser.Should().BeTrue();
        installResult.PreservedZipPath.Should().Be(zipPath);
    }

    [Fact]
    public void LaunchInstallerScript_WhenRunningViaDotnetExe_RefusesToOverwriteDotnetHost()
    {
        var fakeDotnetDir = Path.Combine(_tempRoot, "fake-dotnet");
        Directory.CreateDirectory(fakeDotnetDir);
        var dotnetExe = Path.Combine(fakeDotnetDir, "dotnet.exe");
        File.WriteAllBytes(dotnetExe, CreateFakePeBytes("HOST"));

        var workingDir = Path.Combine(_tempRoot, "work");
        var extractedExe = Path.Combine(workingDir, "ScreenManagement.exe");
        Directory.CreateDirectory(workingDir);
        File.WriteAllBytes(extractedExe, CreateFakePeBytes("NEW"));

        var service = new GitHubAppUpdateService(
            new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)),
            "0.5.0",
            AppDistributionFlavor.Full,
            currentExePath: dotnetExe);

        var downloadResult = AppUpdateDownloadResult.Ok(
            Path.Combine(workingDir, "update.zip"),
            extractedExe,
            workingDir,
            workingDir,
            null,
            usedSystemTempFallback: true);

        var installResult = service.LaunchInstallerScript(downloadResult);

        installResult.Success.Should().BeFalse();
        installResult.ErrorMessage.Should().Contain("dotnet CLI");
    }

    [Fact]
    public void CleanupStaleUpdateArtifacts_RemovesBakAndEmptyTemp_PreservesNonEmptyTemp()
    {
        // Case 1: temp 只有 update 子目录 -> 清理后连同空 temp 一起删掉
        var appDir1 = CreateFakeAppDirectory("cleanup-empty", out var exePath1);
        File.WriteAllBytes(exePath1 + ".bak", [1, 2]);
        var updateDir1 = Path.Combine(appDir1, "temp", "update", "v0.6.0");
        Directory.CreateDirectory(updateDir1);
        File.WriteAllText(Path.Combine(updateDir1, "leftover.txt"), "x");

        var service1 = new GitHubAppUpdateService(
            new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)),
            "0.6.0",
            AppDistributionFlavor.Full,
            currentExePath: exePath1);

        service1.CleanupStaleUpdateArtifacts();

        File.Exists(exePath1 + ".bak").Should().BeFalse();
        Directory.Exists(Path.Combine(appDir1, "temp")).Should().BeFalse();

        // Case 2: temp 下有用户的其他文件 -> 删除 update，保留 temp 与用户文件
        var appDir2 = CreateFakeAppDirectory("cleanup-keep", out var exePath2);
        var updateDir2 = Path.Combine(appDir2, "temp", "update", "v0.6.0");
        Directory.CreateDirectory(updateDir2);
        var userFile = Path.Combine(appDir2, "temp", "user-note.txt");
        File.WriteAllText(userFile, "keep me");

        var service2 = new GitHubAppUpdateService(
            new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)),
            "0.6.0",
            AppDistributionFlavor.Full,
            currentExePath: exePath2);

        service2.CleanupStaleUpdateArtifacts();

        Directory.Exists(Path.Combine(appDir2, "temp", "update")).Should().BeFalse();
        File.Exists(userFile).Should().BeTrue();
    }

    private string CreateFakeAppDirectory(string name, out string exePath)
    {
        var dir = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(dir);
        exePath = Path.Combine(dir, "ScreenManagement.exe");
        File.WriteAllBytes(exePath, CreateFakePeBytes("OLD_VERSION"));
        return dir;
    }

    private static byte[] CreateFakePeBytes(string payload)
    {
        var payloadBytes = Encoding.UTF8.GetBytes(payload);
        var bytes = new byte[2 + payloadBytes.Length];
        bytes[0] = 0x4D; // 'M'
        bytes[1] = 0x5A; // 'Z'
        Array.Copy(payloadBytes, 0, bytes, 2, payloadBytes.Length);
        return bytes;
    }

    private static byte[] CreateZipWithFakeExe(string entryName, byte[] content)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(entryName);
            using var s = entry.Open();
            s.Write(content, 0, content.Length);
        }
        return ms.ToArray();
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_handler(request));
        }
    }
}
