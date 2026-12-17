# 项目状态与跨会话交接文档（HANDOFF）

> **定位**：无论你切换会话、切换本地 Agent Harness，还是有新协作者接手，读完本文件 + [AGENTS.md](../AGENTS.md) 即可立刻进入开发状态。  
> **维护约定**：每次阶段性开发或验收收尾时，直接覆盖更新本文件，保持内容精简准确（历史细节交给 Git Log 与 `docs/DECISIONS.md`）。

---

## 1. 基本信息

- **最后更新** 2026-12-17
- **当前阶段** v1.1 分支 2，席位 2 已修复 QA Round 1 勾选的 11 项，待席位 4 只读收敛复验（QA Round 2 · Mode B）。
- **分支与范围** `feat/chat-paths-mover-guard`，原规格 `c9323a5`，本轮源码基线 `0e252ce`（`2b03b97` 只更新文档），修复后源码 `656da02`。均为本地提交，未合并、推送或发布。
- **验收入口** [已确认规格 1B + 2A](./specs/chat-paths-mover-guard.md) · [独立验收剧本](../prompts/qa-acceptance.md) · [验收清单](./ACCEPTANCE_CHECKLIST.md)
- **目标平台与运行环境**：`Windows 10 (1809+) / Windows 11 x64（C# / .NET 11.0 WPF，零外部 NuGet 依赖；本机 SDK 11.0.100）`

---

## 2. 当前架构与核心模块

全部业务源码、解决方案与打包脚本收拢在 `src/` 内，与根目录 AI 协作规范物理隔离：

| 模块 / 路径 | 职责说明 | 当前状态 |
| :--- | :--- | :--- |
| `src/DiskCat.slnx` | 统一解决方案，串联 Core / App / Tests 三个工程 | 已完成 |
| `src/DiskCat.Core/` | 核心引擎：Win32 P/Invoke（NTFS Junction / 空间 / UAC / 唤起已有窗口）、`PathGuard` 安全护栏、`AppDataStore` 原子持久化、默认清理规则库与 7 大核心服务（空间扫描、隔离区、规则清理与 WSL `.vhdx` 压缩脚本、5 步无损搬家、快照对比、三级漏斗查重、磁盘与 SMART 健康） | 已完成 |
| `src/DiskCat.App/` | WPF 仪表盘桌面端（生成 `DiskCat.exe`）：9 功能视图（含【安全兜底 → 命中路径明细】）、双主题与 Win11 原生深色标题栏、主题持久化、单实例互斥锁与已开窗口唤回、未捕获异常 `crash.log` 兜底、矢量环形图/趋势图/0 延迟画布 Treemap 与零分配表格悬浮提示 `DataGridHoverTipController` | 已完成（v1.1 分支 1 已合入 `main`） |
| `src/DiskCat.Tests/` | 独立控制台回归，保留 #1–15，新增聊天规则与防护 #16–17、搬家目标盘 #18–19 | 本地 19/19 通过 |
| `src/build-release.ps1` | 一键发布轻量依赖版（`src/publish/`）与跨机零依赖单文件绿色版（`src/publish-standalone/DiskCat.exe`），可选 `-RunTests` | 已完成 |
| `.github/workflows/ci.yml` | Windows Release 构建与 E2E | 上次 main 通过 #49249424392，当前分支未跑远端 CI |

### 运行时持久化目录（位于 `%LOCALAPPDATA%\DiskCat\`，不入 Git）
- `rules.json`（外置清理规则）、`settings.json`（主题等偏好）、`quarantine.json` & `Quarantine\`（C 盘同卷隔离区；非 C 盘在 `<Drive>:\.DiskCat_Quarantine\`）
- `moved_junctions.json`（已托管无损搬家记录）、`dashboard_stats.json`（释放统计与 C 盘趋势）、`Snapshots\`（GZip 快照）、`audit.ndjson`（审计日志，支持轮转）、`crash.log`（崩溃兜底日志）

---

## 3. QA Round 1 勾选项与回归

| QA 编号 | 提交 | 修改及验收证据 |
| --- | --- | --- |
| #1、#2、#7、#8 | `e1646a0` | #16 验证微信 4 同根去重、多个有效根冲突只保留标准根，微信 3 `MyDocument:` 不读旧注册表，持写句柄仍可读配置。QQ 无关数字目录不干扰标准布局，真实双布局仍拦截。 |
| #6 | `e1646a0`、`656da02` | #17 验证原先忽略的文件不产生警告，新增、占用、变化和替换各有失败明细。账号标记消失时逐个报告已核验的临时文件。忽略路径仅随扫描结果保留在内存。 |
| #3、#11 | `49e392d` | #17 验证扩展名中的波浪号不能掩盖 8.3 别名，真实 `draft~1.tmp` / `notes~1` 可查重、隔离、还原。验证正斜杠下微信临时目录与祖先 Junction 保护，真实短路径通配符命中长路径。 |
| #4、#5、#9 | `296d9c8` | #18 覆盖残缺、带引号和未分配盘符的源输入、目标盘根目录提示、句柄选择和拒绝矩阵。#19 覆盖执行前拦截无效源，以及模拟 USB 目标拒绝新搬家但允许已有记录真实 NTFS 搬回。 |
| #10 | `296d9c8` | 隔离 WPF 窗口模拟任务失败及弹框消息循环，排队的进度回调不再覆盖搬家、搬回失败文案。候选扫描保留无盘提示，迟到结果不覆盖搬回状态，按钮和写锁均恢复。 |

## 4. 交给席位 4 · Mode B

**开发实测（2026-12-17，`656da02`）**

- 按 [A2](../AGENTS.md) 运行 `dotnet build src/DiskCat.slnx -c Release -warnaserror`，0 错误、0 警告。`dotnet format whitespace src/DiskCat.slnx --no-restore --verify-no-changes` 和 `git diff --check` 均通过。
- 普通 Windows 权限运行 `dotnet run --project src/DiskCat.Tests/DiskCat.Tests.csproj -c Release --no-build`，`PASSED: 19, FAILED: 0`。#17 输出 `real TEMP short alias and wildcard verified`，未跳过。输出目录 `_test_sandbox_*` 及系统 TEMP 的 `DiskCat_LongTemp_*`、`diskcat_qa2_*` 均为 0。
- 两块 NVMe、C/D/E/F 四卷只读复核。修复前沙盒打开两个物理盘均返回 Win32 5，四卷均为 Unknown。修复后普通非管理员权限直接查询成功。沙盒及附加受限令牌（`IsTokenRestricted=True`）下物理盘仍返回 5，单区段卷句柄查询成功。三种环境四卷均为 `Nvme`、不可移除、非热插拔，目标子目录检查通过。
- 本机隔离探针位于已忽略的 `.dotnet_home/qa-round1-probe/` 和 `.dotnet_home/qa-round1-ui/`。聊天配置为合成样本，注册表读值、USB 属性与 WPF 弹框均使用测试替身。未读取真实聊天库，未插拔实物 USB，未人工操作原生确认框。未打包或执行单文件冒烟。

**复验入口** 按 [QA 剧本 Mode B](../prompts/qa-acceptance.md) 只读核对 `git diff 0e252ce..656da02 -- src` 及上表 11 项。复跑构建与测试，重点确认短路径、拒绝访问回退的边界和模态期间的状态。按 R10 先列证据，未经开发者签收不合并、不发版。

## 5. 历史基线与后续

- v1.1 分支 1（命中路径明细、取消全选、隔离区定位）已合入 `main@ce269a4`。本分支对应 [Issue #1](https://github.com/vicair/DiskCat/issues/1) 的需求 4、5，保持现有持久化格式和零外部 NuGet 依赖。
- 签收后再由席位 4 根据授权合并、打包和发布，席位 6 统一同步 README、CI 标签和发布事实。候选后续工作包括扩充规则库、常见大目录说明、定期快照。
- **最近发布产物**：`v1.0.0 已正式发布 — https://github.com/vicair/DiskCat/releases/tag/v1.0.0（DiskCat.exe 64.54 MB，SHA-256: a5ac28fdafaefb75ce323c74f4b7d30561120c119f3f11f8b771d31df585e012，ProductVersion: 1.0.0+ba83fa9a，已通过隔离空目录冒烟；本轮无新 Release）`
