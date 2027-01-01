# Screen Management 🖥

[中文](./README.md) | [English](./README.en.md)

一个轻量级 Windows 屏幕管理工具，通过全局快捷键和系统托盘快速切换显示模式、HDR 状态与节律屏幕亮度。

## 📸 界面截图

### 主界面

![主界面](docs/screenshots/main-window.png)

实时显示当前显示模式与各显示器状态，可在显示器卡片上直接拖动滑块调节亮度或快捷切换亮度曲线。

### 亮度曲线与节律设置

![亮度曲线与节律设置](docs/screenshots/brightness-curve.png)

提供默认节律曲线与可复用的预设曲线库，支持在 24 小时画布上拖拽节点、精确编辑时间与亮度，并配置自动调节频率。

### 快捷键设置与编辑

![快捷键设置](docs/screenshots/hotkey-settings.png)

![组合动作编辑](docs/screenshots/hotkey-edit-composite.png)

![亮度设置编辑](docs/screenshots/hotkey-edit-brightness.png)

快捷键列表支持调整顺序与状态恢复；组合动作支持按顺序执行多个显示模式、HDR 与亮度子动作并调整执行顺序；亮度动作支持曲线或固定值、多显示器选择以及等待显示器开启的执行前延迟。

## ✨ 功能

- 🖥 **一键切换显示模式**: 仅电脑屏幕 / 复制 / 扩展 / 仅第二屏幕
- 🎨 **HDR 管理**: 支持 HDR 的显示器可一键开关 HDR
- ☀ **亮度管理与 24 小时节律亮度曲线**:
  - 支持通过 **HDR SDR 白电平 / WMI / DDC/CI** 自动适配内置与外接显示器，不支持亮度调节的显示器不可选且在执行时安全跳过
  - 提供内置默认节律曲线及独立可复用的预设曲线库，支持可视化 24 小时拖拽画布与节点精确编辑（单调保形平滑过渡）
  - 支持在快捷键与组合动作中为单台、多台或全部支持亮度的显示器配置共享同一条亮度曲线或固定亮度值，并完整支持状态恢复
  - 设置亮度支持配置执行前延迟（1–10 秒，默认 5 秒），等待显示器开启并被系统识别后再下发亮度；切换显示模式后会自动重试亮度能力探测，避免短暂探测失败导致显示器被误判为不支持亮度
  - 后台按可配置周期（1–60 分钟，默认 15 分钟）整点对齐自动调节，支持休眠唤醒、热插拔/HDR 切换自动重同步与重启恢复
  - 主界面显示器卡片支持实时手动滑块调节与快捷曲线切换
- ⌨ **全局快捷键**: 自定义快捷键组合，支持在设置界面调整已添加快捷键的顺序，随时切换
- 🔗 **组合动作**: 一次快捷键执行多个操作（如切换扩展模式 + 开启 HDR + 应用亮度曲线或固定亮度），支持在编辑界面调整子动作执行顺序
- 🪟 **窗口尺寸记忆**: 主界面、快捷键设置、快捷键编辑与亮度曲线设置窗口均可自由调整大小并记住上次尺寸，自动限制在当前屏幕工作区内（不会超过屏幕分辨率）
- 📌 **系统托盘**: 托盘图标实时反映当前状态，右键菜单快速操作
- 🚀 **开机自启**: 支持静默启动到系统托盘
- 🔄 **检查更新与自动安装**: 从托盘菜单或「关于」窗口检查 GitHub 最新版本，自动匹配当前版本类型（自包含 / 框架依赖）、校验 SHA-256 并通过后台脚本无占用原地更新重启

## 📋 系统要求

- Windows 10 2004+ / Windows 11
- .NET 10 Desktop Runtime（框架依赖版本）
- x64 架构

## 📥 安装

从 [Releases](https://github.com/qiuhaotc/ScreenManagement/releases) 页面下载最新版本：

| 文件 | 说明 |
|------|------|
| `ScreenManagement-vX.Y.Z-win-x64-full.zip` | 自包含版，无需安装 .NET Runtime，体积较大 |
| `ScreenManagement-vX.Y.Z-win-x64.zip` | 框架依赖版，体积小，需安装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) |

## ⌨ 默认快捷键

| 快捷键 | 动作 |
|--------|------|
| Ctrl+Shift+F1 | 切换到"仅电脑屏幕" |
| Ctrl+Shift+F2 | 切换到"扩展模式" |
| Ctrl+Shift+F3 | 切换到"仅第二屏幕" |

快捷键可在设置界面自定义。

## 🛠 开发

### 环境要求

- .NET 10 SDK
- Windows 10/11（开发与运行）
- Visual Studio 2026+ 或 VS Code（安装 C# 扩展）

### 构建

```bash
# 还原依赖
dotnet restore

# 构建
dotnet build

# 运行
dotnet run --project src/ScreenManagement.UI

# 测试
dotnet test src/ScreenManagement.Test/ScreenManagement.Test.csproj

# 发布单文件
dotnet publish src/ScreenManagement.UI/ScreenManagement.UI.csproj --configuration Release --runtime win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
```

### CI/CD 与版本发布

- Push 到 `main` 或向 `main` 提交 PR 时，自动执行构建、单元测试与发布脚本校验
- 采用三段式语义化版本 `vMAJOR.MINOR.PATCH`（以 `Directory.Build.props` 中的 `<Version>` 为单一来源），通过 `./build/Publish-Release.ps1` 自动计算版本号、更新 `CHANGELOG.md` 并推送 annotated tag，触发 `.github/workflows/release.yml` 校验版本一致性、测试、打包双版本单文件与 `release-metadata.json` 并发布 GitHub Release

### 项目结构

```
ScreenManagement/
├── src/
│   ├── ScreenManagement.Business/   # 业务逻辑层
│   ├── ScreenManagement.UI/         # WPF 界面层
│   └── ScreenManagement.Test/       # 测试层
├── build/                           # 版本计划与自动发布脚本
├── .github/workflows/               # CI/CD
├── docs/                            # 设计文档
├── CHANGELOG.md                     # 版本变更记录
└── README.md
```

## 📄 许可证

MIT License
