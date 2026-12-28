using Microsoft.Extensions.Logging;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;
using ScreenManagement.Business.Services.Brightness;

namespace ScreenManagement.Business.Services;

/// <summary>
/// 显示器亮度控制服务实现。
/// 负责管理各活动显示器的底层亮度通道（HDR SDR 白电平 / WMI / DDC/CI）、线程安全访问、异常隔离与句柄回收。
/// </summary>
public sealed class BrightnessService : IBrightnessService
{
    public const string DefaultUnsupportedReason = "显示器不支持 DDC/CI 或 WMI 亮度调节";

    private readonly IBrightnessBackendProvider _backendProvider;
    private readonly ILogger<BrightnessService> _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly ReaderWriterLockSlim _channelsLock = new(LockRecursionPolicy.NoRecursion);

    private Dictionary<string, IBrightnessChannel> _channels = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public event EventHandler<(string DeviceId, int Brightness)>? BrightnessChanged;

    public BrightnessService(
        ILogger<BrightnessService> logger,
        ILoggerFactory loggerFactory)
        : this(new NativeBrightnessBackendProvider(loggerFactory.CreateLogger<NativeBrightnessBackendProvider>()), logger)
    {
    }

    internal BrightnessService(
        IBrightnessBackendProvider backendProvider,
        ILogger<BrightnessService> logger)
    {
        _backendProvider = backendProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task RefreshCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
            return;

        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            if (_disposed)
                return;

            var probed = await _backendProvider.ProbeActiveChannelsAsync(cancellationToken);
            var nextMap = new Dictionary<string, IBrightnessChannel>(probed, StringComparer.OrdinalIgnoreCase);

            Dictionary<string, IBrightnessChannel> oldChannels;
            _channelsLock.EnterWriteLock();
            try
            {
                if (_disposed)
                {
                    DisposeChannels(nextMap.Values);
                    return;
                }

                oldChannels = _channels;
                _channels = nextMap;
            }
            finally
            {
                _channelsLock.ExitWriteLock();
            }

            DisposeChannels(oldChannels.Values);

            _logger.LogInformation("Brightness capabilities refreshed: {Count} controllable display(s)", nextMap.Count);
        }
        catch (OperationCanceledException)
        {
            // ignore
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "RefreshCapabilitiesAsync failed, keeping existing brightness channels");
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <inheritdoc />
    public BrightnessCapability GetCapability(string deviceId)
    {
        if (_disposed || string.IsNullOrWhiteSpace(deviceId))
            return BrightnessCapability.Unsupported(DefaultUnsupportedReason);

        _channelsLock.EnterReadLock();
        try
        {
            if (_channels.TryGetValue(deviceId, out var channel))
            {
                return new BrightnessCapability(
                    IsSupported: true,
                    Method: channel.Method,
                    CurrentBrightness: channel.LastKnownBrightness);
            }

            return BrightnessCapability.Unsupported(DefaultUnsupportedReason);
        }
        finally
        {
            _channelsLock.ExitReadLock();
        }
    }

    /// <inheritdoc />
    public Task<int?> GetBrightnessAsync(string deviceId)
    {
        if (_disposed || string.IsNullOrWhiteSpace(deviceId))
            return Task.FromResult<int?>(null);

        return Task.Run<int?>(() =>
        {
            if (_disposed)
                return null;

            _channelsLock.EnterReadLock();
            try
            {
                if (!_channels.TryGetValue(deviceId, out var channel))
                    return null;

                return channel.TryGetBrightness(out int value)
                    ? Math.Clamp(value, 0, 100)
                    : channel.LastKnownBrightness;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "GetBrightnessAsync failed for {DeviceId}", deviceId);
                return null;
            }
            finally
            {
                _channelsLock.ExitReadLock();
            }
        });
    }

    /// <inheritdoc />
    public Task<bool> SetBrightnessAsync(string deviceId, int brightness)
    {
        if (_disposed || string.IsNullOrWhiteSpace(deviceId))
            return Task.FromResult(false);

        int clamped = Math.Clamp(brightness, 0, 100);

        return Task.Run(() =>
        {
            if (_disposed)
                return false;

            bool success = false;
            int appliedValue = clamped;

            _channelsLock.EnterReadLock();
            try
            {
                if (!_channels.TryGetValue(deviceId, out var channel))
                {
                    _logger.LogDebug("Skipping SetBrightness for unsupported/inactive display {DeviceId}", deviceId);
                    return false;
                }

                success = channel.TrySetBrightness(clamped);
                if (success)
                {
                    appliedValue = channel.LastKnownBrightness ?? clamped;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SetBrightnessAsync failed for {DeviceId}, safely skipped", deviceId);
                return false;
            }
            finally
            {
                _channelsLock.ExitReadLock();
            }

            if (success)
            {
                BrightnessChanged?.Invoke(this, (deviceId, appliedValue));
            }

            return success;
        });
    }

    private void DisposeChannels(IEnumerable<IBrightnessChannel> channels)
    {
        foreach (var ch in channels)
        {
            try
            {
                ch.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error disposing brightness channel for {DeviceId}", ch.DeviceId);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        Dictionary<string, IBrightnessChannel> oldChannels;
        _channelsLock.EnterWriteLock();
        try
        {
            if (_disposed) return;
            _disposed = true;
            oldChannels = _channels;
            _channels = new Dictionary<string, IBrightnessChannel>(StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            _channelsLock.ExitWriteLock();
        }

        DisposeChannels(oldChannels.Values);
        _channelsLock.Dispose();
        _refreshLock.Dispose();
    }
}
