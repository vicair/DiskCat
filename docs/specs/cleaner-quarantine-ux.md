# 功能规格：清理命中路径透明化、一键取消全选与隔离区定位（v1.1 分支 1）

> **分支**：`feat/cleaner-quarantine-ux`（基于 `main` 切出）  
> **来源**：Issue #1 & `docs/HANDOFF.md` v1.1 需求 1–3（经开发者拍板按 `1B` 拆为两个分支，本分支专注 UI 透明化与定位；需求 4–5 待本分支合入 `main` 后另切分支 2 推进，其中需求 4 已定调为运行期动态镜像派生并覆盖微信 4.0 与 `PathGuard` 补齐 `\db_storage\` 硬保护）。

---

## 1. 目标与非目标

### 目标
1. **命中路径明细透明化（需求 1）**：
   - 在左侧导航 **【安全兜底】** 栏下新增独立子页面 **「🔎 命中路径明细」**（与「🛡️ 专属隔离区」同组）。
   - 在 **「常见垃圾清理」** 与 **「开发与 AI 专清」** 顶部工具栏新增 **「📂 查看命中路径」** 按钮；两页规则表均支持**鼠标左键或右键**点选任意行同步设为当前选中项。
   - 选中规则后点击顶部「查看命中路径」，跳转至「命中路径明细」页，按 **一行一路径** 展示该规则全部实际命中路径（类型、完整路径、占用体积、条目数）。
   - 在「命中路径明细」页左/右键选中某条路径后，点击顶部 **「📂 查看完整路径」** 在 Windows 资源管理器中打开实际目录/选中文件；顶部同步提供 **「⬅ 返回」** 一键返回来源清理页。
2. **一键取消全选（需求 2）**：
   - 在 **「常见垃圾清理」** 与 **「开发与 AI 专清」** 顶部工具栏补充 **「取消全选」** 快捷按钮，点击后一键取消当前页全部规则勾选并即时刷新底部统计摘要。
3. **隔离区资源管理器定位（需求 3）**：
   - 在 **「专属隔离区」** 顶部工具栏新增 **「📂 查看隔离区实体」** 与 **「📁 定位原目录」** 两个按钮，作用于 `QuarantineGrid` 当前选中行（同样支持左/右键选中）。
   - 「查看隔离区实体」打开或高亮 `QuarantinePath` 实体；「定位原目录」优先定位 `OriginalPath`，若原文件/目录已被移走则自动向上回退打开其**最近存在的父目录**；目标失效或盘符不存在时弹出明确中文提示。

### 非目标（红线边界）
- **「仪表盘总览」与「空间占用分析」零改动**：保留 Treemap 逐层下钻、盘符卡片与原有按钮逻辑，不修改这两个页面的任何代码。
- **现有悬停浮窗零改动**：保留 `DataGridHoverTipController` 及各表格现有悬停提示行为，本轮不移除也不重做。
- **表格内一律不新增操作按钮列**：本次改造涉及的规则表、命中路径明细表与隔离区表格均不增加行内按钮列，所有新操作统一收拢至页面顶部工具栏。
- **明细页不做目录内子文件下钻扫描**：新建的「命中路径明细」页只展示规则实际命中的路径条目，查看目录内具体文件统一通过顶部「查看完整路径」跳转资源管理器。
- **零持久化格式变更**：不修改 `rules.json`、`quarantine.json`、`settings.json`、`moved_junctions.json`、`dashboard_stats.json` 结构。
- **不包含需求 4、5**：QQ / 微信迁移路径自动识别与无损搬家目标盘防呆留待分支 2 独立规划实现。

---

## 2. 接口与持久化契约

### 持久化兼容性
- `%LOCALAPPDATA%\DiskCat\` 下所有既有 JSON / NDJSON / GZip 文件 **100% 向后兼容，零结构改动**。
- `QuarantineEntry` 已持久化 `OriginalPath` 与 `QuarantinePath`，需求 3 直接复用现有字段。

### Core 层新增 / 扩展签名
1. **`src/DiskCat.Core/Models/AppModels.cs`**（仅内存模型，不入 JSON）：
   - `RuleScanMatch` 新增属性：
     ```csharp
     public Dictionary<string, int> PathItemCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
     ```
2. **`src/DiskCat.Core/Services/RuleCleanerService.cs`**：
   - `EvaluateRule` 在现有 `MeasureDirectoryForRule` 与文件统计循环中同步写入 `PathItemCounts[path]`（目录写入有效条目数 `count`，单文件写入 `1`），零额外磁盘 I/O。
3. **`src/DiskCat.Core/Security/Win32Native.cs`**：
   - 保留原有 `OpenInExplorer(string path)` 兼容，新增：
     ```csharp
     public enum ExplorerLocateStatus
     {
         OpenedTarget,
         OpenedAncestor,
         NotFound,
         Failed
     }

     public static (ExplorerLocateStatus Status, string? ResolvedPath, bool SelectTarget)
         ResolveExplorerTarget(string path, bool fallbackToExistingAncestor = false);

     public static ExplorerLocateStatus TryOpenInExplorer(
         string path,
         bool fallbackToExistingAncestor,
         out string? resolvedPath);
     ```
   - 约定：
     - `File.Exists(norm)` → `(OpenedTarget, norm, SelectTarget: true)`，启动 `explorer.exe /select,"<norm>"`；
     - `Directory.Exists(norm)` → `(OpenedTarget, norm, SelectTarget: false)`，启动 `explorer.exe "<norm>"`；
     - `fallbackToExistingAncestor == true` 且目标不存在时，沿 `Path.GetDirectoryName` 逐级向上寻找首个 `Directory.Exists` 的祖先目录，找到返回 `(OpenedAncestor, ancestor, SelectTarget: false)`；若盘符/祖先均不存在则返回 `(NotFound, null, false)`。

### App 层 ViewModel 与 UI 契约
1. **`src/DiskCat.App/ViewModels/UiRowModels.cs`**：
   - 新增 `RuleMatchedPathRow : IHoverTipProvider`：包含 `FullPath`、`IsDirectory`、`Icon`、`TypeText`、`SizeBytes`、`SizeText`、`ItemCount`、`ItemCountText`。
   - `QuarantineRow` 补充公开只读属性 `QuarantinePath => Entry.QuarantinePath`，并在 `GetHoverTipText()` 中补充展示隔离区实体路径。
2. **页面与交互契约**：
   - `MainWindow.xaml`：
     - 左侧【安全兜底】新增 `NavRulePaths`（`Tag="8"`）与对应 `ViewRulePaths`；
     - `ViewJunk` 顶部 `WrapPanel` 补充 `取消全选`、`📂 查看命中路径`；
     - `ViewDevAi` 顶部按钮改为 `WrapPanel` 并与 `DevAiStatusText` 分行排布（与 `ViewJunk` 对齐，防止小窗口裁切），补充 `取消全选`、`📂 查看命中路径`；
     - `ViewQuarantine` 顶部 `WrapPanel` 补充 `📂 查看隔离区实体`、`📁 定位原目录`。
   - `MainWindow.xaml.cs` / `MainWindow.Cleaners.cs`：
     - `SwitchPage` 与 `PageHeaders` 扩展至 9 个视图（索引 `0..8`，`8` 为「命中路径明细」）；
     - 抽取公共 `DataGrid` 右键同步选中行处理器（挂载至 `JunkGrid`、`DevAiGrid`、`RulePathsGrid`、`QuarantineGrid`），解决 WPF `DataGrid` 默认右键不切换 `SelectedItem` 的问题；
     - 「命中路径明细」页直接点击左侧导航进入且尚未传入规则时，显示明确空态引导，顶部「查看完整路径」不可点击或提示先选中路径；
     - 任一清理页重新扫描或清理完重扫后，若「命中路径明细」正展示同一来源页规则，自动按规则 ID 刷新最新路径或清空失效明细，避免保留已清理的过期路径。

---

## 3. 安全护栏与写锁影响

- **`PathGuard` 与修正案 `A3`**：本分支不新增任何删除/移动/改写逻辑，全程严格维持隔离区优先、NTFS ReparsePoint 跳过及系统/聊天库硬保护不变。
- **全局独占写事务锁（`TryBeginExclusiveTransaction`）**：
  - 本次全部新增功能均为**只读展示与资源管理器定位**，无需申请写事务锁。
- **并发与句柄防呆**：
  - 清理页扫描/清理期间（`_isJunkBusy` / `_isDevAiBusy`），禁用对应页「勾选安全项」「取消全选」等勾选操作（清理开始前已快照选中列表，禁用可避免界面状态误导）。
  - 隔离区批量还原/清空期间（`_isQuarantineBusy`），通过 `SetQuarantineControlsEnabled(false)` 同步禁用「查看隔离区实体」与「定位原目录」，防止用户用资源管理器打开隔离目录锁住句柄导致彻底删除失败。

---

## 4. 垂直切片顺序与热点归属

> **热点文件防冲突声明**：`src/DiskCat.Core/Models/AppModels.cs`、`src/DiskCat.App/MainWindow.xaml`、`src/DiskCat.App/MainWindow.xaml.cs`、`src/DiskCat.App/MainWindow.Cleaners.cs`、`src/DiskCat.Tests/Program.cs` 均为单点写入热点，**严禁多 Agent 并行修改，统一由席位 2 主会话按以下顺序逐步接线并小步提交**。

1. **切片 1（Core 引擎与路径解析）**：
   - 改动：`AppModels.cs`、`RuleCleanerService.cs`、`Win32Native.cs`。
   - 目标：`RuleScanMatch.PathItemCounts` 精确填充；`Win32Native.ResolveExplorerTarget` / `TryOpenInExplorer` 就绪且 `dotnet build -warnaserror` 全绿。
2. **切片 2（UI 接线与交互）**：
   - 改动：`UiRowModels.cs`、`MainWindow.xaml`、`MainWindow.xaml.cs`、`MainWindow.Cleaners.cs`。
   - 目标：完成【安全兜底 → 命中路径明细】新页、两清理页「取消全选」+「查看命中路径」、隔离区顶栏双定位、四张表左/右键同步选中与运行期防呆；确认「仪表盘总览」「空间占用分析」「悬停浮窗」零改动。
3. **切片 3（E2E 回归测试与全量验证）**：
   - 改动：`src/DiskCat.Tests/Program.cs`（新增第 15 项自动化用例）。
   - 目标：`dotnet build src/DiskCat.slnx -c Release -warnaserror`（0 Error / 0 Warning）+ 普通 Windows 权限下 `DiskCat.Tests` 15/15 PASSED。

---

## 5. 验收标准

### 自动化 E2E 回归（新增第 15 项）
- **规则单路径计数**：验证 `RuleCleanerService.ScanRulesAsync` 命中多目录与单文件规则时，`RuleScanMatch.PathItemCounts` 逐路径计数与排除规则（含受保护路径/软链接）后实际条目数完全一致，且各路径之和等于 `ItemCount`。
- **资源管理器定位路径解析（无头可测）**：验证 `Win32Native.ResolveExplorerTarget` 覆盖以下 4 类场景（含中文与空格路径）：
  1. 现有实体文件 → `OpenedTarget` + `SelectTarget == true`；
  2. 现有实体目录 → `OpenedTarget` + `SelectTarget == false`；
  3. 原路径文件已移走（模拟隔离区「定位原目录」）且 `fallbackToExistingAncestor == true` → `OpenedAncestor` 并准确命中最近存在的父目录；
  4. 不存在盘符或 `fallbackToExistingAncestor == false` 时的缺失路径 → `NotFound`。

### 人工与视觉检查点
- **命中路径明细流程**：在「常见垃圾清理」与「开发与 AI 专清」分别用左键、右键点选规则行 → 点顶栏「查看命中路径」跳至【安全兜底 → 命中路径明细】→ 逐条查看命中路径 → 左/右键选路径点顶栏「查看完整路径」准确打开资源管理器 → 点「返回」回到原清理页；直接点左侧导航进入空态提示友好；清理或重扫后明细页不残留失效路径。
- **一键取消全选**：两清理页点「取消全选」后所有勾选清空、底部统计即时归零；扫描/清理过程中按钮不可误触。
- **隔离区顶栏双定位**：左/右键选中隔离项后，点「查看隔离区实体」准确定位隔离区文件/目录；点「定位原目录」在原文件已被移走时准确打开最近存在的父目录；外部删除实体后点击给出明确中文提示；批量还原/清空执行期间两按钮呈禁用态。
- **视觉与边界回归**：深浅双主题对比度正常；`1020×680` 最小窗口与 125%/150% DPI 下顶部工具栏换行自然、无按钮截断重叠；「仪表盘总览」「空间占用分析」及既有悬停浮窗行为与 v1.0.0 完全一致。
