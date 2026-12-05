# 项目状态与跨会话交接文档（HANDOFF）

> **定位**：无论你切换会话、切换本地 Agent Harness，还是有新协作者接手，读完本文件 + [AGENTS.md](../AGENTS.md) 即可立刻进入开发状态。  
> **维护约定**：每次阶段性开发或验收收尾时，直接覆盖更新本文件，保持内容精简准确（历史细节交给 Git Log 与 `docs/DECISIONS.md`）。

---

## 1. 基本信息

- **最后更新**：`2026-12-05`
- **当前阶段**：`已完成旧项目迁移、src/ 目录收拢与规范/CI 初始化（v1.0.0 代码基线，待独立验收与首个 Release）`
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
| `src/DiskCat.Tests/` | 独立控制台端到端自动化验证程序，覆盖 8 大真实 NTFS 沙盒场景（含批处理原子换壳与中途安全停止一致性） | 已完成 |
| `src/build-release.ps1` | 一键发布轻量依赖版（`src/publish/`）与跨机零依赖单文件绿色版（`src/publish-standalone/DiskCat.exe`），可选 `-RunTests` | 已完成 |
| `.github/workflows/ci.yml` | GitHub Actions `windows-latest` 自动构建（`-warnaserror`）与 8 项 E2E 测试 | 已启用（待首次 push 云端验证） |

### 运行时持久化目录（位于 `%LOCALAPPDATA%\DiskCat\`，不入 Git）
- `rules.json`（外置清理规则）、`settings.json`（主题等偏好）、`quarantine.json` & `Quarantine\`（C 盘同卷隔离区；非 C 盘在 `<Drive>:\.DiskCat_Quarantine\`）
- `moved_junctions.json`（已托管无损搬家记录）、`dashboard_stats.json`（释放统计与 C 盘趋势）、`Snapshots\`（GZip 快照）、`audit.ndjson`（审计日志，支持轮转）、`crash.log`（崩溃兜底日志）

---

## 3. 最近一次验证与发布记录

- **编译检查**：`2026-12-05 实测通过 — dotnet build src/DiskCat.slnx -c Release -warnaserror（0 Error / 0 Warning）`
- **自动化测试**：`2026-12-05 实测通过 — DiskCat.Tests.exe 8 / 8 PASSED（普通 Windows 权限真实 NTFS 沙盒）`
- **独立验收状态**：`未验收（待开独立 QA 会话按 prompts/qa-acceptance.md 执行 Round 1）`
- **最近发布产物**：`暂无 GitHub Release（本地旧产物已清理，可随时由 src/build-release.ps1 重新产出）`

---

## 4. 已知问题与待办事项

### P0 / P1（优先阻塞项）
- [ ] 暂无已知代码阻塞项；推送后需确认 `.github/workflows/ci.yml` 在 GitHub Actions `windows-latest` runner 上首次跑绿。

### P2 / P3（体验打磨与后续迭代）
- [ ] 使用 `@prompts/qa-acceptance.md` 开展一次独立 QA 验收（含深浅主题、最小窗口尺寸、单文件版隔离空目录冒烟）。
- [ ] 产出 `v1.0.0` 单文件绿色版并完成隔离目录冒烟后，创建首个 GitHub Release。
- [ ] 规则库持续扩充（国产常用软件、游戏启动器着色器、更多 AI 工具缓存）。
- [ ] 为常见 Windows / AppData 陌生大目录补充内置中文用途与安全建议说明库。
- [ ] 可选定期静默快照机制（让仪表盘趋势图与暴涨对比自动累积历史点）。

---

## 5. 下一会话接手建议

1. **优先推进**：
   - 将当前初始化改动检查并提交推送至 GitHub，观察首个 CI workflow 执行结果；
   - 新开独立验收会话（`@prompts/qa-acceptance.md`）对现有 `v1.0.0` 代码库做一轮静态审计 + 实机/视觉验收。
2. **特别注意（防踩坑）**：
   - **受限终端沙盒**：`dotnet build` 须按 `AGENTS.md` 修正案 `A2` 禁用 Telemetry、MSBuild Server 与 SharedCompilation；`DiskCat.Tests` 中的第 2、5 项测试会创建 NTFS Junction，受限沙盒下会触发 `Win32=5`，完整 8/8 回归须在非沙盒普通 Windows 权限下执行。
   - **单文件打包**：切勿移除 `DiskCat.App.csproj` 中 `PublishSingleFile=true` 对应的 `IncludeAllContentForSelfExtract=true`，否则 `.NET 11` WPF 混合程序集 `DirectWriteForwarder.dll` 会在跨机启动时抛出 `BadImageFormatException`。
