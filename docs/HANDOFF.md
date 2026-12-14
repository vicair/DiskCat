# 项目状态与跨会话交接文档（HANDOFF）

> **定位**：无论你切换会话、切换本地 Agent Harness，还是有新协作者接手，读完本文件 + [AGENTS.md](../AGENTS.md) 即可立刻进入开发状态。  
> **维护约定**：每次阶段性开发或验收收尾时，直接覆盖更新本文件，保持内容精简准确（历史细节交给 Git Log 与 `docs/DECISIONS.md`）。

---

## 1. 基本信息

- **最后更新**：`2026-12-14`
- **当前阶段**：`v1.1 分支 1（feat/cleaner-quarantine-ux）已通过 QA Round 2（Mode B）收敛复验并按 --no-ff 合入 main（ce269a4），main CI（Run #49249424392，55s）全绿；本轮未发布新 Tag/Release，待基于最新 main 推进 v1.1 分支 2（需求 4–5）`
- **当前版本 / 分支**：`v1.0.0 基线（v1.1 分支 1 已合入） / main（ce269a4）`
- **目标平台与运行环境**：`Windows 10 (1809+) / Windows 11 x64（C# / .NET 11.0 WPF，零外部 NuGet 依赖；本机 SDK 11.0.100）`

---

## 2. 当前架构与核心模块

全部业务源码、解决方案与打包脚本收拢在 `src/` 内，与根目录 AI 协作规范物理隔离：

| 模块 / 路径 | 职责说明 | 当前状态 |
| :--- | :--- | :--- |
| `src/DiskCat.slnx` | 统一解决方案，串联 Core / App / Tests 三个工程 | 已完成 |
| `src/DiskCat.Core/` | 核心引擎：Win32 P/Invoke（NTFS Junction / 空间 / UAC / 唤起已有窗口）、`PathGuard` 安全护栏、`AppDataStore` 原子持久化、默认清理规则库与 7 大核心服务（空间扫描、隔离区、规则清理与 WSL `.vhdx` 压缩脚本、5 步无损搬家、快照对比、三级漏斗查重、磁盘与 SMART 健康） | 已完成 |
| `src/DiskCat.App/` | WPF 仪表盘桌面端（生成 `DiskCat.exe`）：9 功能视图（含【安全兜底 → 命中路径明细】）、双主题与 Win11 原生深色标题栏、主题持久化、单实例互斥锁与已开窗口唤回、未捕获异常 `crash.log` 兜底、矢量环形图/趋势图/0 延迟画布 Treemap 与零分配表格悬浮提示 `DataGridHoverTipController` | 已完成（v1.1 分支 1 已合入 `main`） |
| `src/DiskCat.Tests/` | 独立控制台端到端自动化验证程序，覆盖 15 大真实 NTFS 沙盒场景（含批处理原子换壳、并发清单一致性、PathGuard 盲区、嵌套 Junction 拦截、跨盘还原半成品清理、WSL 脚本 PowerShell 实测、存储损坏容错及 v1.1 规则逐路径计数与资源管理器路径解析） | 已完成（15/15 通过） |
| `src/build-release.ps1` | 一键发布轻量依赖版（`src/publish/`）与跨机零依赖单文件绿色版（`src/publish-standalone/DiskCat.exe`），可选 `-RunTests` | 已完成 |
| `.github/workflows/ci.yml` | GitHub Actions `windows-latest` 自动构建（`-warnaserror`）与 15 项 E2E 测试 | 已验证全绿（Run `#49249424392`） |

### 运行时持久化目录（位于 `%LOCALAPPDATA%\DiskCat\`，不入 Git）
- `rules.json`（外置清理规则）、`settings.json`（主题等偏好）、`quarantine.json` & `Quarantine\`（C 盘同卷隔离区；非 C 盘在 `<Drive>:\.DiskCat_Quarantine\`）
- `moved_junctions.json`（已托管无损搬家记录）、`dashboard_stats.json`（释放统计与 C 盘趋势）、`Snapshots\`（GZip 快照）、`audit.ndjson`（审计日志，支持轮转）、`crash.log`（崩溃兜底日志）

---

## 3. 最近一次验证与发布记录

- **编译检查**：`2026-12-14 main CI 全绿（Run #49249424392，ce269a4，耗时 55s）— dotnet build src/DiskCat.slnx -c Release -warnaserror（0 Error / 0 Warning）`
- **自动化测试**：`2026-12-14 main CI（Run #49249424392，ce269a4）与本地普通 Windows 权限真实 NTFS 沙盒均实测通过 — DiskCat.Tests 15 / 15 PASSED（含第 15 项规则逐路径计数、资源管理器定位与 QA Round 1 悬空 Junction / 字面环境变量文件名 / 未根与含 NUL 路径回归，测试沙盒与宿主机盘符根零残留）`
- **独立验收与最新 CI 状态**：`v1.0.0 已全绿签收并发布；v1.1 分支 1（feat/cleaner-quarantine-ux）已通过 QA Round 2（Mode B）收敛复验并按 --no-ff 合入 main（ce269a4），main CI（Run #49249424392，55s）全绿`
- **最近发布产物**：`v1.0.0 已正式发布 — https://github.com/vicair/DiskCat/releases/tag/v1.0.0（DiskCat.exe 64.54 MB，SHA-256: a5ac28fdafaefb75ce323c74f4b7d30561120c119f3f11f8b771d31df585e012，ProductVersion: 1.0.0+ba83fa9a，已通过隔离空目录冒烟；本轮无新 Release）`

---

## 4. 本轮改动摘要与待办事项

### 已完成：v1.1 分支 1 QA Round 1 全部 5 项修复与回归加固（已通过 QA Round 2 签收并合入 `main`，`ce269a4`，含提交 `c64ace9` / `e495bfc`）
- [x] **#1 侧边栏切换自动滚入可视区**：`MainWindow.SwitchPage` 在同步 `navs[index].IsChecked = true` 后调用 `navs[index].BringIntoView()`，防止最小窗口或 150% DPI 跳至第 9 项 `NavRulePaths` 时高亮项落出可视区。
- [x] **#2 过滤悬空 NTFS Junction / 失效重解析目录**：`Win32Native` 新增 `IsAccessibleDirectory`（普通目录零额外开销，重解析目录经无 `FILE_FLAG_OPEN_REPARSE_POINT` 的 `CreateFileW` 校验可达性），替换 `ResolveExplorerTarget` 中的裸 `Directory.Exists`。
- [x] **#3 实体路径专用规范化**：`Win32Native` 新增 `NormalizeExplorerEntityPath`（不修改 `PathGuard.Normalize`），仅做 `Trim()` + Win32 设备前缀剥离，不做环境变量二次展开，并先校验 `Path.IsPathFullyQualified` 且拒绝含 `'\0'` 输入，杜绝相对/非法路径误回退。
- [x] **#4 隔离区批量期禁用表格**：`MainWindow.SetQuarantineControlsEnabled` 同步设置 `QuarantineGrid.IsEnabled = enabled`，与 `Junk` / `DevAi` 防呆一致。
- [x] **#5 [P3] 自定义空 Id 规则重扫刷新/清空明细页**：`MainWindow.Cleaners.cs` 新增 `_hasActiveRulePathsRule` 与 `_activeRulePathsRuleName`，`SyncRulePathsAfterCleanerScan` 优先按 `Id`、缺失 `Id` 时回退按 `Name` 匹配，均缺失或未命中时调用 `ClearRuleMatchedPathsState` 清空过期路径并保留来源页返回状态。
- [x] **回归测试补强（R7）**：`src/DiskCat.Tests/Program.cs` 第 15 项补充悬空 NTFS Junction、含字面 `%USERNAME%` 文件名 + `\\?\` 前缀、及相对/盘符相对/含 `\0` 路径回归断言；15/15 PASSED。

### 已完成：v1.1 分支 1 清理命中路径透明化、一键取消全选与隔离区定位（已合入 `main`，`ce269a4`，含提交 `6547d7c` / `13a92e3`，对应 Spec [docs/specs/cleaner-quarantine-ux.md](./specs/cleaner-quarantine-ux.md)）
- [x] **切片 1（Core 引擎与路径解析）**：`RuleScanMatch` 新增仅内存属性 `PathItemCounts`，`RuleCleanerService.EvaluateRule` 零额外 I/O 填充逐路径条目数；`Win32Native` 新增 `ExplorerLocateStatus`、`ResolveExplorerTarget` 与 `TryOpenInExplorer`（支持文件 `/select`、目录直开、缺失目标向上回退最近祖先目录，保留 `OpenInExplorer` 兼容）。
- [x] **切片 2（UI 接线与交互）**：左侧【安全兜底】新增「🔎 命中路径明细」页面（`NavRulePaths` / `ViewRulePaths` / `RuleMatchedPathRow`）；「常见垃圾清理」与「开发与 AI 专清」顶栏新增「取消全选」与「📂 查看命中路径」（`ViewDevAi` 顶栏改为与 `ViewJunk` 对齐的 `WrapPanel` 防小窗裁切）；「专属隔离区」顶栏新增「📂 查看隔离区实体」与「📁 定位原目录」（悬停提示同步展示 `QuarantinePath`）；四张表统一接入公共右键同步选中行处理器；补齐扫描/清理/隔离区批量操作期间的控件防呆与清理重扫自动刷新/清空明细页联动；「仪表盘总览」「空间占用分析」与 `DataGridHoverTipController` 保持零改动。
- [x] **切片 3（E2E 回归测试）**：`src/DiskCat.Tests/Program.cs` 新增第 15 项自动化用例，覆盖多目录/单文件/排除/保护/软链逐路径计数与含中文空格路径的 4 类资源管理器定位解析；全量构建 0 Error / 0 Warning，普通权限实测 15/15 PASSED。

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

### v1.1 规划待办（汇总 Issue：[#1](https://github.com/vicair/DiskCat/issues/1)）
- [x] **命中路径与明细透明化**：已实现独立【安全兜底 → 命中路径明细】页、两清理页「📂 查看命中路径」及顶部「📂 查看完整路径」/「⬅ 返回」（已通过 QA R2 签收并合入 `main`，`ce269a4`）。
- [x] **一键取消全选**：已为「常见垃圾清理」与「开发与 AI 专清」补充顶部「取消全选」按钮及运行期禁用防呆（已通过 QA R2 签收并合入 `main`，`ce269a4`）。
- [x] **隔离区资源管理器定位**：已为「专属隔离区」补充「📂 查看隔离区实体」与「📁 定位原目录」（原目标移走自动回退最近存在父目录；已通过 QA R2 签收并合入 `main`，`ce269a4`）。
- [ ] **QQ / 微信迁移路径自动识别**（分支 2 待开工）：保持现有规则不拆分，运行期动态镜像派生并覆盖微信 4.0（`PathGuard` 补齐 `\db_storage\` 硬保护），自动读取 `UserDataInfo.ini`（QQ）与微信配置/注册表的自定义迁移路径。
- [ ] **无损搬家目标盘防呆**（分支 2 待开工）：默认目标盘仅选本地固定磁盘（优先 NTFS，避开 U 盘/移动硬盘与不存在的 `D:\`），搬家前校验目标盘存在性与类型。

### P2 / P3（体验打磨与后续迭代）
- [x] 产出 `v1.0.0` 单文件绿色版并创建首个 GitHub Release（`v1.0.0`）。
- [ ] 规则库持续扩充（国产常用软件、游戏启动器着色器、更多 AI 工具缓存）。
- [ ] 为常见 Windows / AppData 陌生大目录补充内置中文用途与安全建议说明库。
- [ ] 可选定期静默快照机制（让仪表盘趋势图与暴涨对比自动累积历史点）。

---

## 5. 下一会话接手建议

1. **优先推进（基于最新 `main` 启动 v1.1 分支 2：需求 4–5）**：
   - 开启新会话加载席位 1（[@prompts/feature-spec.md](../prompts/feature-spec.md)），基于最新 `main` 制定 v1.1 分支 2 功能规格书，覆盖 Issue [#1](https://github.com/vicair/DiskCat/issues/1) 剩余两项需求：
     - **需求 4（QQ / 微信迁移路径自动识别）**：保持现有规则不拆分，运行期动态镜像派生并覆盖微信 4.0（`PathGuard` 补齐 `\db_storage\` 硬保护），自动读取 `UserDataInfo.ini`（QQ）与微信配置/注册表的自定义迁移路径；
     - **需求 5（无损搬家目标盘防呆）**：默认目标盘仅选本地固定磁盘（优先 NTFS，避开 U 盘/移动硬盘与不存在的 `D:\`），搬家前校验目标盘存在性与类型。
   - Spec 拍板后切出新功能分支并移交席位 2（[@prompts/dev-session.md](../prompts/dev-session.md)）实现，再经席位 3/4 验收并按 `--no-ff` 合入 `main`（届时统一评估 `v1.1.0` 单文件打包与发版）。
2. **特别注意（防踩坑）**：
   - **受限终端沙盒**：`dotnet build` 须按 `AGENTS.md` 修正案 `A2` 禁用 Telemetry、MSBuild Server 与 SharedCompilation 并重定向 NuGet/AppData；`DiskCat.Tests` 中的第 2、5、11、15 项测试会创建 NTFS Junction，受限沙盒下会触发 `Win32=5`，完整 15/15 回归须在非沙盒普通 Windows 权限下执行。
   - **单文件打包**：切勿移除 `DiskCat.App.csproj` 中 `PublishSingleFile=true` 对应的 `IncludeAllContentForSelfExtract=true`，否则 `.NET 11` WPF 混合程序集 `DirectWriteForwarder.dll` 会在跨机启动时抛出 `BadImageFormatException`。
