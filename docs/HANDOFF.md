# 项目状态与跨会话交接文档（HANDOFF）

> **定位**：无论你切换会话、切换本地 Agent Harness，还是有新协作者接手，读完本文件 + [AGENTS.md](../AGENTS.md) 即可立刻进入开发状态。  
> **维护约定**：每次阶段性开发或验收收尾时，直接覆盖更新本文件，保持内容精简准确（历史细节交给 Git Log 与 `docs/DECISIONS.md`）。

---

## 1. 基本信息

- **最后更新**：`2026-12-11`
- **当前阶段**：`v1.0.0 已正式发布首个 GitHub Release，已完成「7 席协作工作流剧本体系与 ADR-005」治理落地且 main CI 全绿（可按 7 席流程进入 v1.1 体验打磨与规则扩充阶段）`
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
| `.github/workflows/ci.yml` | GitHub Actions `windows-latest` 自动构建（`-warnaserror`）与 14 项 E2E 测试 | 已验证全绿（Run `#48644425475`） |

### 运行时持久化目录（位于 `%LOCALAPPDATA%\DiskCat\`，不入 Git）
- `rules.json`（外置清理规则）、`settings.json`（主题等偏好）、`quarantine.json` & `Quarantine\`（C 盘同卷隔离区；非 C 盘在 `<Drive>:\.DiskCat_Quarantine\`）
- `moved_junctions.json`（已托管无损搬家记录）、`dashboard_stats.json`（释放统计与 C 盘趋势）、`Snapshots\`（GZip 快照）、`audit.ndjson`（审计日志，支持轮转）、`crash.log`（崩溃兜底日志）

---

## 3. 最近一次验证与发布记录

- **编译检查**：`2026-12-06 本地实测通过 — dotnet build src/DiskCat.slnx -c Release -warnaserror（0 Error / 0 Warning）；2026-12-11 main CI（Run #48644425475，f19446e）构建复验全绿`
- **自动化测试**：`2026-12-06 本地实测通过 — DiskCat.Tests.exe 14 / 14 PASSED（普通 Windows 权限真实 NTFS 沙盒，含 QA Round 1 #1–#6 与 Round 2 \\?\ / \\.\ 护栏回归，宿主机 C:\ 根零 .DiskCat_Quarantine 泄漏）；2026-12-11 main CI（Run #48644425475）14 / 14 通过`
- **独立验收与最新 CI 状态**：`✅ v1.0.0 Round 1（#1–#6）与 Round 2（R2-1 至 R2-5 + ElevateButton 加固）已全部独立复验签收；本轮治理提交 f19446e（248fd85..f19446e，无 src/ 改动）已推送 main，GitHub Actions CI（Run #48644425475，1m55s）全绿`
- **最近发布产物**：`v1.0.0 已正式发布 — https://github.com/vicair/DiskCat/releases/tag/v1.0.0（DiskCat.exe 64.54 MB，SHA-256: a5ac28fdafaefb75ce323c74f4b7d30561120c119f3f11f8b771d31df585e012，ProductVersion: 1.0.0+ba83fa9a，已通过隔离空目录冒烟；本轮无新 Release）`

---

## 4. 本轮改动摘要与待办事项

### 已完成：7 席协作工作流剧本体系与 ADR-005 治理落地（`248fd85..f19446e`，无 `src/` 变动）
- [x] **建立 7 席分工总览与边界规范**：新增 [prompts/README.md](../prompts/README.md)，明确「版本流水线 4 席（Spec / Dev / QA R1 / QA R2 & Ship）+ 总控与保障 3 席（项目外总顾问 / Docs Sync / Repo Governance）」的触发时机、写入权限边界与小改动 2–3 席弹性规则。
- [x] **补齐并升级全套协作剧本**：新增 [prompts/feature-spec.md](../prompts/feature-spec.md)（席位 1）、[prompts/post-push-docs.md](../prompts/post-push-docs.md)（席位 6）与 [prompts/repo-governance.md](../prompts/repo-governance.md)（席位 7），同步升级 [prompts/dev-session.md](../prompts/dev-session.md)、[prompts/qa-acceptance.md](../prompts/qa-acceptance.md)（Mode A / Mode B）及 [prompts/github-ops.md](../prompts/github-ops.md)，对齐 `feat/<主题>` 分支交接与「先合 `main` → 同 `HEAD` 打包发 Tag → 再跑推后文档同步」防哈希失配顺序（提交 `e4c1f06`、`f19446e`）。
- [x] **沉淀架构决策并同步入口导航**：在 [docs/DECISIONS.md](./DECISIONS.md) 新增 `ADR-005`，并同步更新 [AGENTS.md](../AGENTS.md) 与 [README.md](../README.md) 的 7 席剧本总览入口。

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
- 无（`v1.0.0` 已全部闭环并发布；已合并旧分支 `fix/qa-round1-hardening` 已清理）。

### v1.1 规划待办（已确认需求，暂未开工；汇总 Issue：[#1](https://github.com/vicair/DiskCat/issues/1)）
- [ ] **命中路径与明细透明化**：「常见垃圾清理」与「开发与 AI 缓存」点击某条规则后，下方展示完整命中路径/文件明细，并支持一键在资源管理器定位。
- [ ] **一键取消全选**：「常见垃圾清理」与「开发与 AI 缓存」顶部工具栏补充「取消全选」快捷按钮。
- [ ] **隔离区资源管理器定位**：「专属隔离区」增加在资源管理器中查看实际位置的能力（查看隔离区实体文件 / 定位原目录）。
- [ ] **QQ / 微信迁移路径自动识别**：保持现有规则不拆分，自动读取 `UserDataInfo.ini`（QQ）与微信配置/注册表的自定义迁移路径，继续硬保护核心聊天数据库。
- [ ] **无损搬家目标盘防呆**：默认目标盘仅选本地固定磁盘（优先 NTFS，避开 U 盘/移动硬盘与不存在的 `D:\`），搬家前校验目标盘存在性与类型。

### P2 / P3（体验打磨与后续迭代）
- [x] 产出 `v1.0.0` 单文件绿色版并创建首个 GitHub Release（`v1.0.0`）。
- [ ] 规则库持续扩充（国产常用软件、游戏启动器着色器、更多 AI 工具缓存）。
- [ ] 为常见 Windows / AppData 陌生大目录补充内置中文用途与安全建议说明库。
- [ ] 可选定期静默快照机制（让仪表盘趋势图与暴涨对比自动累积历史点）。

---

## 5. 下一会话接手建议

1. **优先推进（按 7 席工作流起手）**：
   - `v1.0.0` 已稳定发版且 7 席协作剧本已落地；下一阶段优先推进上述 **5 项 v1.1 已确认需求**（命中路径与明细透明化、一键取消全选、隔离区资源管理器定位、QQ / 微信迁移路径自动识别、无损搬家目标盘防呆；详见汇总 Issue [#1](https://github.com/vicair/DiskCat/issues/1)）。涉及跨模块、护栏或 UI 交互调整的中大型需求（含上述 v1.1 需求及后续陌生大目录中文说明库、定期静默快照、`quarantine.json` 损坏备份容错等）**优先按 [prompts/README.md](../prompts/README.md) 从席位 1（[@prompts/feature-spec.md](../prompts/feature-spec.md)）起手**，从 `main` 切出 `feat/<主题>` 先完成方案 Spec 与摸底，再移交席位 2（[@prompts/dev-session.md](../prompts/dev-session.md)）实现；轻量清理规则扩充（国产常用软件/游戏/AI 工具缓存规则）或单文件微调可按弹性规则缩减为 2–3 席（`Dev → 单轮 QA → Docs Sync`）。
2. **特别注意（防踩坑）**：
   - **受限终端沙盒**：`dotnet build` 须按 `AGENTS.md` 修正案 `A2` 禁用 Telemetry、MSBuild Server 与 SharedCompilation 并重定向 NuGet/AppData；`DiskCat.Tests` 中的第 2、5、11 项测试会创建 NTFS Junction，受限沙盒下会触发 `Win32=5`，完整 14/14 回归须在非沙盒普通 Windows 权限下执行。
   - **单文件打包**：切勿移除 `DiskCat.App.csproj` 中 `PublishSingleFile=true` 对应的 `IncludeAllContentForSelfExtract=true`，否则 `.NET 11` WPF 混合程序集 `DirectWriteForwarder.dll` 会在跨机启动时抛出 `BadImageFormatException`。
