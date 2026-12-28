---
name: release-publish
description: 在 ScreenManagement 包含功能/代码修改或上次发布失败后通过 PR 合并到 main 或直接推送到 main 时，根据提交自动计算三段式版本号（vMAJOR.MINOR.PATCH）、同步 Directory.Build.props 与 CHANGELOG.md、功能更新时同步更新 README（README.md/README.en.md）、生成发布报告并自动打 annotated tag 触发 GitHub Actions 发布流程（功能分支推 PR 期间不提前升版本，合入 main 后自动或按需发版；纯文档/规则改动且上次发布成功时跳过发版）。USE FOR：在本仓库通过 PR 合并到 main 自动发版、直接推送 main 发版、上次发布失败后重新发版、打 tag、生成版本报告、判断改动属于大/中/小版本。DO NOT USE FOR：只读版本历史查询、尚未准备合入/推送的本地开发修改、上次发布成功且仅修改文档/skills/规则的变更。
---

# ScreenManagement 版本发布与远程推送规则

本项目采用**条件强制打 tag 发版**机制，版本号统一以 `Directory.Build.props` 的 `<Version>` 为单一来源，同步到 `ScreenManagement.exe` 文件版本、程序内「关于」与「检查更新」版本显示以及 Git annotated tag `vMAJOR.MINOR.PATCH`。
支持 **PR 合并到 `main` 自动发版** 与 **本地 `Publish-Release.ps1` 直接推送 `main` 发版** 两种路径，最终均由 `.github/workflows/release.yml` 校验版本一致、运行单元测试、构建自包含与框架依赖两个单文件 zip、生成 `release-metadata.json`（含 SHA-256）、读取 tag 内附带的发布报告并通过 Draft 校验后正式发布 GitHub Release。

## 何时触发升版本与打 tag

- **功能分支 / PR 开发阶段不要提前升版本**：本地开发、连续修改、推送功能分支（`feat/*`、`fix/*` 等）并提交 PR 期间，**保持 `Directory.Build.props` 的 `<Version>` 不变，不要提前升版本，也不要手工打临时 tag**。
- 一批改动包含多次提交时，在合入或推送到 `main` 时按自上一个 tag 以来的**全部提交**一次性归类计算新版本，而不是每个小提交都发一版。
- **满足以下任一条件时，合入或推送到 `main` 必须触发发版并打 tag**（除非用户明确说明“只推送/合入，不发版/不打 tag”或 PR 带有 `skip-release` 标签）：
  1. **功能/代码修改**：自上次成功发布以来包含程序功能新增、交互/界面变更、缺陷修复、依赖或构建产物相关修改（由 `build/New-ReleasePlan.ps1` 的 `HasFunctionalChanges` 自动判定）；
  2. **上次发布失败**：最近一次 GitHub Actions 发布流程失败（例如最新 tag 对应的远程 Release 未成功发布），本次变更用于修复发布问题并重新触发发布。
- **无需打 tag 的情况**：若上次发布已成功，且本次变更仅包含纯文档（`README*.md`、`需求.md`、`实现方案.md`、`docs/` 等）、注释、agent skills（`.agents/`）、仓库规则（`AGENTS.md`）或辅助 CI/构建脚本（`.github/`、`build/`）等非功能改动，不需要升版本或打 tag（`release.yml` 也会自动跳过）。

## 版本格式与档位

三段式 `vMAJOR.MINOR.PATCH`，三段必须齐全（如 `v1.0.0`、`v0.6.0`、`v0.5.1`）；不再使用 `v0.5`、`v1.0` 这类两段式（旧两段 tag 如 `v0.5` 按 `0.5.0` 解析）。

| 改动类型 | 规则 | 示例 |
|---|---|---|
| **大更新**：破坏性变更、重大功能里程碑、架构重写（**须用户明确指示**或 PR 添加 `release:major` 标签） | 主版本号 +1，次、修订号归零 | `v0.6.3` → `v1.0.0` |
| **功能更新**：新增功能、行为变化、界面增强（`feat:` / 新增 / 支持，或 PR 添加 `release:minor` 标签） | 次版本号 +1，修订号归零 | `v0.5.0` → `v0.6.0` |
| **小 bug 修复与维护**：缺陷修复、发布流水线修复、重构（`fix:` / `refactor:` / `chore:`，或 PR 添加 `release:patch` 标签） | 修订号 +1 | `v0.5.0` → `v0.5.1` |

- 没有用户明确指示，**不得**擅自提升主版本号；不确定归入哪一档时先询问用户。
- 触发发版时必须递增版本并打新 tag，绝不覆盖已有 tag。

## 路径 A：PR 合并到 `main` 自动发版（推荐用于 PR 流程）

当开发工作在功能分支进行并通过 PR 合并到 `main` 时：

1. **PR 提交与合并前检查**：
   - 功能更新必同步 `README.md` 与 `README.en.md`；
   - 保持 `Directory.Build.props` 中的 `<Version>` 不变，**不要**在功能分支上运行 `Publish-Release.ps1`；
   - 提交信息或 PR 标题尽量使用 Conventional Commits 前缀（`feat:`、`fix:`、`refactor:`、`docs:` 等）；
   - 如需覆盖自动版本判定，可为 PR 添加标签：
     - `release:major` / `release:minor` / `release:patch`：显式指定版本递增档位；
     - `skip-release`：本次合并到 `main` 跳过自动发版。
   - 确保 PR 的 `Build and Test` CI 全部通过。
2. **合并 PR 到 `main`**（支持 Merge Commit、Squash and merge、Rebase and merge 三种方式）。
3. **自动触发 `.github/workflows/release.yml`**：
   - `prepare` 阶段自动拉取最新 `origin/main`，检测变更文件与上次 Release 状态、读取 PR 标签与标题并计算目标版本 `vX.Y.Z`；若为纯文档/规则/skills/CI 改动且上次发布成功，或已带有 `skip-release` 标签，则自动跳过发版。
   - `build-release` 阶段**先在 `windows-latest` 上运行全部单元测试**（测试失败不会产生脏提交或孤儿 tag），测试通过后在同一次流水线中执行 `./build/Publish-Release.ps1` 自动更新 `Directory.Build.props` 与 `CHANGELOG.md`、提交 `chore(release): publish vX.Y.Z`、创建带报告正文的 annotated tag `vX.Y.Z` 并推送回 `main`，紧接着构建双版本单文件、校验产物并发布 GitHub Release（因同流水线使用 `GITHUB_TOKEN` 推送，不会产生重复触发或循环）。
4. **本地同步与结果确认**：
   - 确认 GitHub Actions `Release` 运行成功且对应 Release 资产（双版本 zip + `release-metadata.json`）已发布；
   - 切回本地 `main` 后可执行 `git pull --tags origin main` 同步远程自动生成的发版提交与 tag。
   - 若未来对 `main` 启用了禁止 `GITHUB_TOKEN` 直接推送的分支保护规则，需在 Ruleset 中放行 GitHub Actions 绕过，或改用路径 B 手动发版。

## 路径 B：直接推送 `main`（本地一键发版标准步骤）

当直接在 `main` 分支工作并推送到远程，或需要手工润色自定义发布报告（`-ReportFile`）时使用本路径。
在 Windows PowerShell 下执行 git 命令前，始终先设置 UTF-8 输出编码，避免中文提交信息乱码：

```powershell
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
```

### 1. 检查工作区、同步 README 并提交本地改动

1. 运行 `git status -sb` 与 `git branch --show-current`，确认位于 `main` 分支且不在 detached HEAD 状态。
2. **功能更新必同步 README**：若自上次发布以来包含**功能更新**（新增功能、显著界面/交互变更、架构或发布流程变化），提交前**必须同步更新** `README.md` 与 `README.en.md` 中的对应功能特性或使用说明，确保文档与程序能力保持一致。
3. 确认本地 `dotnet test src/ScreenManagement.Test/ScreenManagement.Test.csproj` 全部通过。
4. 如果工作区仍有属于本次发布的未提交改动，先审查 `git diff --stat` 并提交到本地分支（推荐使用 Conventional Commits 前缀如 `feat:`、`fix:`、`refactor:`、`docs:`，严禁提交 `bin/`/`obj/`/`publish/`/`temp/` 产物）。
5. 执行 `git fetch origin --tags` 同步远端标签，防止 tag 冲突。

### 2. 预览版本计划与发布报告

执行只读预览脚本：

```powershell
& ./build/New-ReleasePlan.ps1 | Format-List PreviousTag, NextTag, BumpLevel, BumpReason, CommitCount, HasFunctionalChanges
(& ./build/New-ReleasePlan.ps1).ReportMarkdown
```

- 若 `CommitCount` 为 `0` 且本地分支未领先远端，停止并告知用户当前没有可发布的新提交。
- 检查 `NextTag` 和 `BumpLevel` 是否准确反映了全部本地提交的整体改动级别：
  - 若需要指定级别（例如提交信息未写 `feat:` 前缀，但实际包含新功能），使用 `-BumpOverride major|minor|patch`。
  - 若用户明确指定了目标版本（例如首次正式发布 `v1.0.0`），使用 `-OverrideVersion v1.0.0`。
- 若原始提交信息较零散，可整理一份精炼清晰的中文发布报告（保留 `## vX.Y.Z (YYYY-MM-DD)` 标题与分类要点）保存至临时文件（如 `obj/release-report.md`，UTF-8 无 BOM），通过 `-ReportFile` 传给发布脚本。

### 3. 一键更新版本、自动打 tag 并推送触发发布

先用 `-DryRun` 确认计划无误，再执行正式推送（除非用户已在指令中明确要求直接推送，否则遇到主版本升级或档位存疑时先向用户确认）：

```powershell
# 预览（不修改文件、不打 tag、不推送）
& ./build/Publish-Release.ps1 -DryRun

# 正式执行：更新 Directory.Build.props + CHANGELOG.md -> 提交 -> 自动打 annotated tag -> 推送分支与 tag
& ./build/Publish-Release.ps1
```

常用参数：
- `-BumpOverride major|minor|patch`：显式指定递增档位
- `-OverrideVersion v1.0.0`：显式指定目标版本（必须符合 `vMAJOR.MINOR.PATCH`）
- `-ReportFile obj/release-report.md`：使用润色后的 Markdown 发布报告作为 `CHANGELOG.md` 条目与 tag 正文
- `-SkipPush`：仅在本地完成版本更新、提交与打 tag，暂不推送远程

`Publish-Release.ps1` 会自动完成以下动作并逐项校验：
1. 同步修改 `Directory.Build.props` 的 `<Version>` 为 `MAJOR.MINOR.PATCH`，并通过 `dotnet msbuild src/ScreenManagement.UI/ScreenManagement.UI.csproj -getProperty:Version` 校验生效。
2. 将本次发布报告写入 `CHANGELOG.md` 顶部并创建发布提交：`chore(release): publish vX.Y.Z`。
3. 自动创建带完整报告正文的 annotated tag：`git tag -a vX.Y.Z -F ...`（绝不覆盖已有 tag）。
4. 自动执行 `git push origin HEAD` 与 `git push origin vX.Y.Z`，直接触发 GitHub Actions 的 `Release` 工作流（同时 `main` 分支自动发版检测会识别 `chore(release): publish vX.Y.Z` 并跳过重复执行）。

### 4. 输出发布结果

完成后向用户简明回报：
- 合并/推送的分支、PR 编号（若有）与提交 SHA
- 同步后的 `<Version>` 与推送的 tag（`vX.Y.Z`）
- 本次发布报告摘要
- `.github/workflows/release.yml` 的触发/执行状态与 GitHub Release 链接。
