# 项目状态与跨会话交接文档（HANDOFF）

> **定位**：无论你切换会话、切换本地 Agent Harness，还是有新协作者接手，读完本文件 + [AGENTS.md](../AGENTS.md) 即可立刻进入开发状态。  
> **维护约定**：每次阶段性开发或验收收尾时，直接覆盖更新本文件，保持内容精简准确（历史细节交给 Git Log 与 `docs/DECISIONS.md`）。

---

## 1. 基本信息

- **最后更新**：`2026-12-06`
- **当前阶段**：`QA Round 1 + Round 2 已全部复验签收并合并至 main，最终双形态发布产物已就绪（待推送 main、观察 CI 全绿并发布 v1.0.0 GitHub Release）`
- **当前版本 / 分支**：`v1.0.0 / main`
- **目标平台与运行环境**：`Windows 10 (1809+) / Windows 11 x64（C# / .NET 11.0 WPF，零外部 NuGet 依赖；本机 SDK 11.0.100）`

---

## 2. 当前架构与核心模块

全部业务源码、解决方案与打包脚本收拢在 `src/` 内，与根目录 AI 协作规范物理隔离：

| 模块 / 路径 | 职责说明 | 当前状态 |
| :--- | :--- | :--- |
| `src/DiskCat.slnx` | 统一解决方案，串联 Core / App / Tests 三个工程 | 已完成 |
| `src/DiskCat.Core/` | 核心引擎：Win32 P/Invoke（NTFS Junction / 空间 / UAC / 唤起已有窗口）、`PathGuard` 安全护栏、`AppDataStore` 原子持久化、默认清理规则库与 7 大核心服务（空间扫描、隔离区、规则清理与 WSL `.vhdx` 压缩脚本、5 步无损搬家、快照对比、三级漏斗查重、磁盘与 SMART 健康） | 已完成 |
| `src/DiskCat.App/` | WPF 仪表盘桌面端（生成 `DiskCat.exe`）：8 功能视图、双主题与 Win11 原生深色标题栏、主题持久化、单实例互斥锁与已开窗口唤回、未捕获异常 `crash.log` 兜底、矢量环形图/趋势图/0 延迟画布 Treemap 与零分配表格悬浮提示 `DataGridHoverTipController` | 已完成 |
| `src/DiskCat.Tests/` | 独立控制台端到端自动化验证程序，覆盖 14 大真实 NTFS 沙盒场景（含批处理原子换壳、并发清单一致性、PathGuard 盲区、嵌套 Junction 拦截、跨盘还原半成品清理、WSL 脚本 PowerShell 实测与存储损坏容错） | 已完成 |
| `src/build-release.ps1` | 一键发布轻量依赖版（`src/publish/`）与跨机零依赖单文件绿色版（`src/publish-standalone/DiskCat.exe`），可选 `-RunTests` | 已完成 |
| `.github/workflows/ci.yml` | GitHub Actions `windows-latest` 自动构建（`-warnaserror`）与 14 项 E2E 测试 | 已启用（待合并/PR 云端验证） |

### 运行时持久化目录（位于 `%LOCALAPPDATA%\DiskCat\`，不入 Git）
- `rules.json`（外置清理规则）、`settings.json`（主题等偏好）、`quarantine.json` & `Quarantine\`（C 盘同卷隔离区；非 C 盘在 `<Drive>:\.DiskCat_Quarantine\`）
- `moved_junctions.json`（已托管无损搬家记录）、`dashboard_stats.json`（释放统计与 C 盘趋势）、`Snapshots\`（GZip 快照）、`audit.ndjson`（审计日志，支持轮转）、`crash.log`（崩溃兜底日志）

---

## 3. 最近一次验证与发布记录

- **编译检查**：`2026-12-06 实测通过 — dotnet build src/DiskCat.slnx -c Release -warnaserror（0 Error / 0 Warning）`
- **自动化测试**：`2026-12-06 实测通过 — DiskCat.Tests.exe 14 / 14 PASSED（普通 Windows 权限真实 NTFS 沙盒，含 QA Round 1 #1–#6 与 Round 2 \\?\ / \\.\ 护栏回归，宿主机 C:\ 根零 .DiskCat_Quarantine 泄漏）`
- **独立验收状态**：`✅ Round 1（#1–#6）与 Round 2（R2-1 至 R2-5 + ElevateButton 加固）已全部独立复验签收并快进合并至 main`
- **最近发布产物**：`暂无 GitHub Release（基于 main 最新提交由 src/build-release.ps1 -Mode All -RunTests 产出 src/publish/ 与 src/publish-standalone/DiskCat.exe，已完成独立隔离冒烟，产物已被 .gitignore 忽略）`

---

## 4. 本轮改动摘要与待办事项

### 已完成：QA Round 2 勾选缺陷闭环（分支 `fix/qa-round1-hardening`）
- [x] **R2-1 [P1] `PathGuard.Normalize` 剥离 Win32 扩展长度前缀**：新增 `StripWin32DevicePrefix`，统一还原 `\\?\` / `\\.\` / `\\?\UNC\` / `\\.\UNC\` 并二次 `Path.GetFullPath` 折叠 `..`，防止 `\\?\C:\Windows\System32`、`\\?\C:\Windows\Temp`、`\\.\D:\$Recycle.Bin`、`\\?\...\Msg` 等路径绕过护栏，并补齐回归断言。
- [x] **防并发加固（`ElevateButton`）**：`MainWindow.ElevateButton_Click` 首行接入 `EnsureNoActiveTransaction("以管理员重启")`，防止写事务期间释放单实例互斥锁并拉起第二实例。
- [x] **R2-2 [P2] 侧边栏隔离区角标裁切修复**：`NavButtonStyle` 启用 `HorizontalContentAlignment="Stretch"` 并绑定模板 `ContentPresenter`，`NavQuarantine` 移除硬编码 `Width="178"` 改为自适应双列 `<Grid>`，在最小窗口高度出现滚动条时仍完整显示 5 位数角标。
- [x] **R2-3 [P2] 消除 E2E Test #10 宿主机 `C:\` 目录泄漏**：将 `%TEMP%` 测试用临时 `AppDataStore` 建于 `%TEMP%` 同卷专属目录并在 `finally` 中彻底清理，运行后宿主机 `C:\` 根不再生成 `.DiskCat_Quarantine`。
- [x] **R2-5 [P3] 同步测试数量**：`.github/workflows/ci.yml`、`README.md` 与本文件统一更新为 `14` 项 E2E 测试。
- [x] **R2-4 [P2] 先提交后重打**：确保最新修复先提交入 Git，再基于最新 `HEAD` 运行 `src/build-release.ps1 -Mode All -RunTests`，使产物 `ProductVersion` 哈希与 `HEAD` 严格一致。

### 已完成：QA Round 1 #1–#6 修复（同分支前序提交 `cb175dd`）
- [x] **#1 [P0] 隔离区清单并发丢账**：`AppDataStore.UpdateQuarantineEntries` 原子读-改-写；`QuarantineService` 改为原子追加与 `removedIds` 按 ID 移除；`MainWindow` 全部写入口接入全局独占写事务互斥及中文提示。
- [x] **#2 [P1] PathGuard 三处护栏盲区**：全盘符卷根拦截 `$Recycle.Bin` / `System Volume Information` / `Recovery`、`Users` 根由 `UserProfile` 推导；区分白名单缓存目录本体与子项；`IsProtectedChatData` 补判无尾随反斜杠 `\msg`。
- [x] **#3 [P1] 无损搬家防静默丢嵌套软链**：`JunctionMoverService` 在 `MoveInternal` 与 `MoveBackAsync` Step 1 递归预检嵌套 `ReparsePoint`。
- [x] **#4 [P1] 跨盘隔离还原遇异常清理半成品**：`QuarantineService` 双分支调用 `TryCleanupPartialRestoreTarget`，`CopyFileCancellable` 任意异常清理未完目标文件。
- [x] **#5 [P1] WSL2 / Docker 压缩脚本转义修复**：`BuildWslCompactScript` 改用单引号 here-string `@' ... '@`。
- [x] **#6 [P2] 存储容错增强**：`LoadRules` 损坏前备份 `rules.json.corrupt.<时间戳>` 并写 Warning 审计日志；`LoadAuditLogs` 异常捕获下沉至逐行反序列化。

### P0 / P1（优先阻塞项）
- [x] 将 `fix/qa-round1-hardening` 在 QA 最终签收后快进合并至本地 `main`。
- [ ] 将本地 `main` 推送至 `origin/main`，确认 GitHub Actions CI（14 项 E2E）全绿。

### P2 / P3（体验打磨与后续迭代）
- [ ] 合并后产出 `v1.0.0` 单文件绿色版并创建首个 GitHub Release。
- [ ] 规则库持续扩充（国产常用软件、游戏启动器着色器、更多 AI 工具缓存）。
- [ ] 为常见 Windows / AppData 陌生大目录补充内置中文用途与安全建议说明库。
- [ ] 可选定期静默快照机制（让仪表盘趋势图与暴涨对比自动累积历史点）。

---

## 5. 下一会话接手建议

1. **优先推进**：
   - 推送本地 `main`（`git push origin main`）并确认 GitHub Actions CI（14 项 E2E）全绿；
   - 基于最新 `src/publish-standalone/DiskCat.exe` 创建 `v1.0.0` GitHub Release（`gh release create v1.0.0 .\src\publish-standalone\DiskCat.exe --generate-notes`），并按需清理已合并分支 `fix/qa-round1-hardening`。
2. **特别注意（防踩坑）**：
   - **受限终端沙盒**：`dotnet build` 须按 `AGENTS.md` 修正案 `A2` 禁用 Telemetry、MSBuild Server 与 SharedCompilation 并重定向 NuGet/AppData；`DiskCat.Tests` 中的第 2、5、11 项测试会创建 NTFS Junction，受限沙盒下会触发 `Win32=5`，完整 14/14 回归须在非沙盒普通 Windows 权限下执行。
   - **单文件打包**：切勿移除 `DiskCat.App.csproj` 中 `PublishSingleFile=true` 对应的 `IncludeAllContentForSelfExtract=true`，否则 `.NET 11` WPF 混合程序集 `DirectWriteForwarder.dll` 会在跨机启动时抛出 `BadImageFormatException`。
