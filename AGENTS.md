# ScreenManagement 仓库规则

## 版本发布与远程推送

- **只在合入或推送到 `main` 时提升版本并打 tag**：本地开发、连续修改、推送功能分支（如 `feat/*`、`fix/*`）及创建 PR 期间，**保持 `Directory.Build.props` 中的 `<Version>` 不变，不要提前升版本或手工打 tag**。
- **两条发版路径（均遵循相同条件规则，互不冲突）**：
  - **路径 A — PR 合并到 `main`（自动发版）**：PR 合并到 `main` 后，`.github/workflows/release.yml` 会自动检测自上一个 tag 以来是否满足发版条件，在通过单元测试后调用 `build/Publish-Release.ps1` 自动同步 `Directory.Build.props` 与 `CHANGELOG.md`、推送 `chore(release): publish vX.Y.Z` 与 annotated tag `vX.Y.Z` 回 `main`，并在同一流水线中构建双版本单文件、发布 GitHub Release。
    - 可选 PR 标签控制：`release:major`（大更新）、`release:minor`（功能更新）、`release:patch`（修复更新）、`skip-release`（跳过本次自动发版）。
    - 若未来对 `main` 开启分支保护禁止 `GITHUB_TOKEN` 直接推送，需在 Ruleset 中放行 GitHub Actions 绕过或改用路径 B。
  - **路径 B — 直接推送 `main`（本地一键发版）**：在 `main` 分支直接推送到远程（`git push`）时，满足下方任一条件则**必须**先执行 `.agents/skills/release-publish/SKILL.md`（`release-publish` skill）运行 `./build/Publish-Release.ps1` 升版本、生成报告并打 tag 推送（除非用户明确指示“仅推送代码，不要发版/不要打 tag”）。
- **条件强制规则**（满足以下任一条件才触发发版）：
  1. **包含程序功能/代码修改**：自上次成功发布以来存在影响应用功能、交互/界面、缺陷修复、依赖或构建产物的代码变更（如 `src/`、`Directory.Build.props`、`ScreenManagement.slnx` 等）；
  2. **上次远程发布失败**：最近一次 GitHub Actions 发布流水线失败（例如最新 tag 对应的远程 GitHub Release 未生成），本次变更用于修复发布流程并重新触发发版。
- **无需打 tag 的场景**：若本次合并/推送仅涉及纯文档（如 `README*.md`、`需求.md`、`实现方案.md`、`docs/`）、注释、skills（`.agents/`）、仓库规则（`AGENTS.md`）或未影响上次成功发布的 CI/脚本（`.github/`、`build/`）改动，且上一次发布已成功，则**无需升版本或打 tag**（PR 自动发版流水线也会自动跳过）。
- **功能更新同步 README**：只要本次 PR/提交包含新功能或显著界面交互变更，提交或创建 PR 前**必须同步更新** `README.md` 与 `README.en.md` 中对应的功能说明。
- 版本号采用三段式语义化版本 `vMAJOR.MINOR.PATCH`（如 `v1.0.0`、`v0.6.0`、`v0.5.1`），不再使用两段式（如 `v0.5`；历史两段 tag 按 `0.5.0` 解析）：
  - **大更新**（破坏性变更、重大架构重写、里程碑大版本；**须用户明确指示**或显式添加 `release:major` PR 标签）→ 主版本号 +1，次、修订号归零（`0.6.1` → `1.0.0`）。
  - **功能更新**（新增功能、交互/界面显著增强）→ 次版本号 +1，修订号归零（`0.5.0` → `0.6.0`）。
  - **小 bug 修复与维护**（缺陷修复、发布流水线修复、重构等）→ 修订号 +1（`0.5.0` → `0.5.1`）。
- 触发发版时，自动同步 `Directory.Build.props` 的 `<Version>`（程序集版本、关于界面、检查更新基准均与 tag 一致）、生成发布报告写入 `CHANGELOG.md`，并**自动创建附带报告正文的 annotated tag `vX.Y.Z`**，自动触发 `.github/workflows/release.yml` 构建双版本单文件并发布 GitHub Release。
- 不确定改动属于哪一档、或疑似需要提升主版本号时，先询问用户确认再执行推送或合入。
- 完整步骤见 `.agents/skills/release-publish/SKILL.md`。
