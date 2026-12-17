# 项目状态与跨会话交接文档（HANDOFF）

> **定位**：无论你切换会话、切换本地 Agent Harness，还是有新协作者接手，读完本文件 + [AGENTS.md](../AGENTS.md) 即可立刻进入开发状态。  
> **维护约定**：每次阶段性开发或验收收尾时，直接覆盖更新本文件，保持内容精简准确（历史细节交给 Git Log 与 `docs/DECISIONS.md`）。

---

## 1. 基本信息

- **最后更新** 2026-12-17
- **当前阶段** v1.1 分支 2，席位 2 开发完成，待席位 3 独立 QA Round 1（Mode A）。
- **分支与范围** `feat/chat-paths-mover-guard`，基线 `main@96736b8`，规格 `c9323a5`，最后源码提交 `0e252ce`。本轮仅本地提交，未合并、推送或发版。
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

## 3. 本轮切片与复验

| 提交 | 改动 | 实测 |
| --- | --- | --- |
| `b70b524` | `ChatCachePathResolver` 按扫描读取 QQ、微信 3 / 4 配置，复用两条规则及明细页。隔离、查重、搬家共同保护聊天库。微信 4 临时文件独占核验并按句柄同卷隔离。 | 17/17 |
| `002b6a6` | `MoverTargetPolicy` 统一推荐、手选和 Core 判断。`MoverVolumeProbe` 只读核对卷 GUID、物理映射、总线和热插拔。WPF 保护手填路径，同卷提示，确认后锁内复核。 | 19/19 |
| `0e252ce` | 清理前复核账号标记，拦截可疑短路径。整目录换壳遇清单写入失败先还原，禁止逐项重试。补测嵌套聊天库、清单锁定和同卷同名目录被替换。 | 19/19 |

**本地实测（2026-12-17，源码 `0e252ce`）**

- 按 [A2](../AGENTS.md) 运行 `dotnet build src/DiskCat.slnx -c Release -warnaserror`，0 错误、0 警告。`dotnet format whitespace src/DiskCat.slnx --no-restore --verify-no-changes` 与 `git diff --check` 通过。
- 普通 Windows 权限执行 `dotnet run --project src/DiskCat.Tests/DiskCat.Tests.csproj -c Release --no-build`，`PASSED: 19, FAILED: 0`，输出目录无测试沙盒残留。#5、#11 使用模拟硬件属性和真实 NTFS 文件、锁、Junction 与搬回。#16、#17 仅用合成样本和注入的注册表读值，不读取真实聊天库。#18、#19 模拟 USB、网络、不可用、证据不全、空间不足、确认后掉盘、复制前后换卷和同卷目录替换。
- 普通权限实机只读探测 C、D、E、F，对照 `Get-Partition` 与 `Get-Disk` 确认为两块 NVMe。以 F 盘为源时推荐 E 盘。未执行真实用户目录搬家。
- 隔离 WPF 窗口验证了迟到推荐不覆盖手填、同卷提示文案、取消和忙碌控件、明细选择、定位解析、重扫空态。最小窗口 1020×680 下按 125% / 150% 离屏渲染深浅主题，12 张图保存在本地 `.dotnet_home/guard-checks/`，不入 Git。确认框使用测试替身返回取消。

## 4. 交给席位 3

1. 在独立会话按 [Mode A](../prompts/qa-acceptance.md) 只读审查 `git diff 96736b8..HEAD -- src`，复跑上面的构建与 19 项测试。重点核对用户删改模板、账号归属与临时文件变化、祖先 Junction、原地还原和换盘失败的副作用。按 R10 先交证据清单。
2. **实现取舍** 微信 4 仅认有普通 `db_storage` 标记的账号。直属 `temp` 下只取文件名主体由字母、数字、下划线或短横线组成的单扩展名 `.tmp`，排除附件等可疑文件，要求单硬链接、可独占和同卷隔离。配置上限为单文件 16 KiB、微信 4 顶层 32 个 ini、每根 512 个账号候选。特殊内置设备证据不足时也会被拒绝。
3. **未实测** 真实客户端脱敏配置、USB 实物和实际热插拔、系统级 DPI 切换、原生确认框和资源管理器真实点击。请在具备条件时补验，继续使用脱敏样本和隔离目录。独立 QA 尚未签收，未运行发版打包或单文件冒烟。

## 5. 历史基线与后续

- v1.1 分支 1（命中路径明细、取消全选、隔离区定位）已合入 `main@ce269a4`。本分支对应 [Issue #1](https://github.com/vicair/DiskCat/issues/1) 的需求 4、5，保持现有持久化格式和零外部 NuGet 依赖。
- 签收后再由席位 4 根据授权合并、打包和发布，席位 6 统一同步 README、CI 标签和发布事实。候选后续工作包括扩充规则库、常见大目录说明、定期快照。
- **最近发布产物**：`v1.0.0 已正式发布 — https://github.com/vicair/DiskCat/releases/tag/v1.0.0（DiskCat.exe 64.54 MB，SHA-256: a5ac28fdafaefb75ce323c74f4b7d30561120c119f3f11f8b771d31df585e012，ProductVersion: 1.0.0+ba83fa9a，已通过隔离空目录冒烟；本轮无新 Release）`
