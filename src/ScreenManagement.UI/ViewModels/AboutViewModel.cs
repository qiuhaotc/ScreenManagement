using CommunityToolkit.Mvvm.ComponentModel;
using ScreenManagement.Business.Interfaces;
using ScreenManagement.Business.Models;

namespace ScreenManagement.UI.ViewModels;

/// <summary>
/// 关于界面 ViewModel
/// </summary>
public partial class AboutViewModel : ObservableObject
{
    [ObservableProperty] private string _version;
    [ObservableProperty] private string _distributionFlavorName;
    [ObservableProperty] private string _developer = "qiuhaotc";
    [ObservableProperty] private string _githubUrl = "https://github.com/qiuhaotc/ScreenManagement";
    [ObservableProperty] private string _copyright = $"© {DateTime.Now.Year} qiuhaotc";

    public AboutViewModel(IAppUpdateService updateService)
    {
        _version = updateService.GetCurrentVersion();
        var flavor = updateService.GetCurrentDistributionFlavor(out var isFallback);
        _distributionFlavorName = flavor.ToDisplayName(isFallback);
    }

    /// <summary>获取运行环境信息</summary>
    public string RuntimeInfo =>
        $".NET {Environment.Version} | {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture} | {DistributionFlavorName}";
}
