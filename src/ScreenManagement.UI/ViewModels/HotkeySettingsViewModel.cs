using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;
using ScreenManagement.UI.Views;

namespace ScreenManagement.UI.ViewModels;

/// <summary>
/// 快捷键设置 ViewModel
/// </summary>
public partial class HotkeySettingsViewModel : ObservableObject
{
    [ObservableProperty]
    private ObservableCollection<HotkeyBindingViewModel> _bindings = new();

    [ObservableProperty] private string _conflictStatus = string.Empty;
    [ObservableProperty] private bool _hasConflicts;
    [ObservableProperty] private bool _enableStateRestore = true;

    private readonly IHotkeyService _hotkeyService;
    private readonly IConfigService _configService;
    private readonly IMonitorEnumerationService _monitorService;
    private List<BrightnessCurve> _cachedCurves = new();

    public HotkeySettingsViewModel(
        IHotkeyService hotkeyService,
        IConfigService configService,
        IMonitorEnumerationService monitorService)
    {
        _hotkeyService = hotkeyService;
        _configService = configService;
        _monitorService = monitorService;
    }

    [RelayCommand]
    private async Task AddBindingAsync()
    {
        var editVm = new HotkeyEditViewModel(_monitorService, _configService);
        var config = await _configService.LoadAsync();
        var dialog = new HotkeyEditDialog(_configService)
        {
            DataContext = editVm,
            Owner = System.Windows.Application.Current.Windows
                .OfType<HotkeySettingsWindow>()
                .FirstOrDefault() ?? System.Windows.Application.Current.MainWindow
        };
        dialog.ApplySavedSize(config.HotkeyEditWindowSize);

        if (dialog.ShowDialog() == true)
        {
            var latestConfig = await _configService.LoadAsync();
            _cachedCurves = latestConfig.BrightnessCurves;
            Bindings.Add(HotkeyBindingViewModel.FromModel(editVm.ToModel(), _cachedCurves));
            NotifyBindingMoveCommands();
        }
    }

    [RelayCommand]
    private async Task EditBindingAsync(HotkeyBindingViewModel? binding)
    {
        if (binding == null) return;

        var model = binding.ToModel();
        var editVm = new HotkeyEditViewModel(_monitorService, _configService, model);
        var config = await _configService.LoadAsync();
        var dialog = new HotkeyEditDialog(_configService)
        {
            DataContext = editVm,
            Owner = System.Windows.Application.Current.Windows
                .OfType<HotkeySettingsWindow>()
                .FirstOrDefault() ?? System.Windows.Application.Current.MainWindow
        };
        dialog.ApplySavedSize(config.HotkeyEditWindowSize);

        if (dialog.ShowDialog() == true)
        {
            var latestConfig = await _configService.LoadAsync();
            _cachedCurves = latestConfig.BrightnessCurves;
            var idx = Bindings.IndexOf(binding);
            if (idx >= 0)
                Bindings[idx] = HotkeyBindingViewModel.FromModel(editVm.ToModel(), _cachedCurves);
            NotifyBindingMoveCommands();
        }
    }

    [RelayCommand]
    private void DeleteBinding(HotkeyBindingViewModel? binding)
    {
        if (binding != null)
        {
            Bindings.Remove(binding);
            NotifyBindingMoveCommands();
        }
    }

    [RelayCommand(CanExecute = nameof(CanMoveBindingUp))]
    private void MoveBindingUp(HotkeyBindingViewModel? binding) => MoveBinding(binding, -1);

    [RelayCommand(CanExecute = nameof(CanMoveBindingDown))]
    private void MoveBindingDown(HotkeyBindingViewModel? binding) => MoveBinding(binding, 1);

    private bool CanMoveBindingUp(HotkeyBindingViewModel? binding) =>
        binding != null && Bindings.IndexOf(binding) > 0;

    private bool CanMoveBindingDown(HotkeyBindingViewModel? binding)
    {
        if (binding == null)
            return false;

        int index = Bindings.IndexOf(binding);
        return index >= 0 && index < Bindings.Count - 1;
    }

    private void MoveBinding(HotkeyBindingViewModel? binding, int offset)
    {
        if (binding == null)
            return;

        int index = Bindings.IndexOf(binding);
        int newIndex = index + offset;
        if (index < 0 || newIndex < 0 || newIndex >= Bindings.Count)
            return;

        Bindings.Move(index, newIndex);
        NotifyBindingMoveCommands();
    }

    private void NotifyBindingMoveCommands()
    {
        MoveBindingUpCommand.NotifyCanExecuteChanged();
        MoveBindingDownCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var config = await _configService.LoadAsync();
        config.HotkeyBindings = Bindings
            .Select(b => b.ToModel())
            .ToList();
        config.EnableStateRestore = EnableStateRestore;

        await _configService.SaveAsync(config);

        // 重新注册快捷键
        _hotkeyService.UnregisterAll();
        var mainWindow = System.Windows.Application.Current.MainWindow;
        if (mainWindow != null)
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(mainWindow).Handle;
            await _hotkeyService.RegisterAllAsync(config.HotkeyBindings, hwnd);
        }

        ConflictStatus = "✅ 已保存";
        Close();
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        var config = await _configService.LoadAsync();
        _cachedCurves = config.BrightnessCurves;
        Bindings = new ObservableCollection<HotkeyBindingViewModel>(
            config.HotkeyBindings.Select(b => HotkeyBindingViewModel.FromModel(b, _cachedCurves)));

        EnableStateRestore = config.EnableStateRestore;
        ConflictStatus = "✅ 所有快捷键可用";
        NotifyBindingMoveCommands();
    }

    [RelayCommand]
    private void Close()
    {
        // 关闭窗口
        System.Windows.Application.Current.Windows
            .OfType<HotkeySettingsWindow>()
            .FirstOrDefault()?.Close();
    }
}
