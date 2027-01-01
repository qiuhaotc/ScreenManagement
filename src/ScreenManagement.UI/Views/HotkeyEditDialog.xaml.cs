using System.Windows;
using System.Windows.Input;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;
using ScreenManagement.UI.Services;
using ScreenManagement.UI.ViewModels;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace ScreenManagement.UI.Views;

/// <summary>
/// 快捷键编辑弹窗
/// </summary>
public partial class HotkeyEditDialog : Window
{
    private readonly IConfigService _configService;
    private readonly double _defaultWidth;
    private readonly double _defaultHeight;
    private WindowSizeConfig? _closingSize;

    public HotkeyEditDialog(IConfigService configService)
    {
        _configService = configService;
        InitializeComponent();

        _defaultWidth = Width;
        _defaultHeight = Height;
        WindowSizePersistence.Apply(this, null, _defaultWidth, _defaultHeight);

        KeyDown += OnKeyDown;
        Loaded += async (s, e) =>
        {
            if (DataContext is HotkeyEditViewModel vm)
                await vm.LoadDisplaysCommand.ExecuteAsync(null);
        };
        Closing += (_, _) => _closingSize = WindowSizePersistence.Capture(this);
        Closed += async (_, _) => await SaveWindowSizeAsync();
    }

    /// <summary>在窗口显示前恢复上次窗口大小（无记录时使用默认大小，并限制在工作区内）</summary>
    public void ApplySavedSize(WindowSizeConfig? saved)
    {
        WindowSizePersistence.Apply(this, saved, _defaultWidth, _defaultHeight);
    }

    private async Task SaveWindowSizeAsync()
    {
        try
        {
            var size = _closingSize ?? WindowSizePersistence.Capture(this);
            if (size == null)
                return;

            var config = await _configService.LoadAsync();
            config.HotkeyEditWindowSize = size;
            await _configService.SaveAsync(config);
        }
        catch
        {
            // 窗口尺寸记忆失败不影响正常关闭
        }
    }

    private void OnKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (DataContext is not HotkeyEditViewModel vm || !vm.IsWaitingForKeyPress)
            return;

        // 捕获非修饰键
        var key = e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;

        var keyCode = (uint)System.Windows.Input.KeyInterop.VirtualKeyFromKey(key);
        vm.OnKeyPressed(keyCode, key.ToString());
        e.Handled = true;
    }
}
