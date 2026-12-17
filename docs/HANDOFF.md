# 项目状态与跨会话交接文档（HANDOFF）

> **定位**：无论你切换会话、切换本地 Agent Harness，还是有新协作者接手，读完本文件 + [AGENTS.md](../AGENTS.md) 即可立刻进入开发状态。  
> **维护约定**：每次阶段性开发或验收收尾时，直接覆盖更新本文件，保持内容精简准确（历史细节交给 Git Log 与 `docs/DECISIONS.md`）。

---

## 1. 基本信息

- **最后更新**：`2026-12-17`
- **当前阶段**：`v1.1.0` 已发布（GitHub Release 已托管 `.zip` 分发包）；`.zip` 发版规范（`c31b402`）与 `build-release.ps1` 自动打版本化 `.zip` 及双 `SHA-256`（`b33867f`）均已验收合入 `main`，`main` CI（Run `#50024570993`，`59s`）全绿。
- **当前版本 / 分支**：`v1.1.0 / main`（当前 `main` 基线 `b33867f`，`v1.1.0` 正式发布基线 `1bb7dd0`）
- **目标平台与运行环境**：`Windows 10 (1809+) / Windows 11 x64（C# / .NET 11.0 WPF，零外部 NuGet 依赖；本机 SDK 11.0.100）`

---

## 2. 当前架构与核心模块

全部业务源码、解决方案与打包脚本收拢在 `src/` 内，与根目录 AI 协作规范物理隔离：

| 模块 / 路径 | 职责说明 | 当前状态 |
| :--- | :--- | :--- |
| `src/DiskCat.slnx` | 统一解决方案，串联 Core / App / Tests 三个工程 | 已完成 |
| `src/DiskCat.Core/` | 核心引擎：Win32 P/Invoke（NTFS Junction / 空间 / UAC / 唤起已有窗口 / 卷 GUID 与存储属性探测）、`PathGuard` 安全护栏（含微信 4 `db_storage` 与 8.3 短名绕过拦截）、`MoverVolumeProbe` / `MoverTargetPolicy` 本地固定盘校验、`ChatCachePathResolver` 聊天迁移路径运行期派生、`AppDataStore` 原子持久化、默认清理规则库与 7 大核心服务 | 已完成 |
| `src/DiskCat.App/` | WPF 仪表盘桌面端（生成 `DiskCat.exe`）：9 功能视图（含【安全兜底 → 命中路径明细】）、双主题与 Win11 原生深色标题栏、主题持久化、搬家目标盘动态推荐/校验与写事务互斥、单实例互斥锁与已开窗口唤回、`crash.log` 兜底、矢量环形图/趋势图/0 延迟画布 Treemap 与零分配表格悬浮提示 `DataGridHoverTipController` | 已完成（`v1.1.0` 已发布） |
| `src/DiskCat.Tests/` | 独立控制台端到端自动化验证程序，覆盖 19 项真实 NTFS 沙盒场景（保留 #1–15，新增 #16–19 聊天迁移配置与防护、搬家目标盘策略与换卷保护） | 已完成（19/19 通过） |
| `src/build-release.ps1` | 轻量依赖版输出到 `src/publish/`，`Standalone` / `All` 在 `src/publish-standalone/` 保留 `DiskCat.exe`，生成仅含该文件的 `DiskCat-v<版本>-win-x64.zip` 并分别输出体积与 SHA-256 | 已完成 |
| `.github/workflows/ci.yml` | GitHub Actions `windows-latest` 自动构建（`-warnaserror`）与 19 项 E2E 测试 | 已验证全绿（Run `#50024570993`） |

### 运行时持久化目录（位于 `%LOCALAPPDATA%\DiskCat\`，不入 Git）
- `rules.json`（外置清理规则）、`settings.json`（主题等偏好）、`quarantine.json` & `Quarantine\`（C 盘同卷隔离区；非 C 盘在 `<Drive>:\.DiskCat_Quarantine\`）
- `moved_junctions.json`（已托管无损搬家记录）、`dashboard_stats.json`（释放统计与 C 盘趋势）、`Snapshots\`（GZip 快照）、`audit.ndjson`（审计日志，支持轮转）、`crash.log`（崩溃兜底日志）

---

## 3. 最近一次验证与发布记录

- **编译检查**：`2026-12-17 main CI 全绿（Run #50024570993，b33867f，耗时 59s）— dotnet build src/DiskCat.slnx -c Release -warnaserror（0 Error / 0 Warning）`
- **自动化测试**：`2026-12-17 main CI（Run #50024570993，b33867f）与本地普通 Windows 权限真实 NTFS 沙盒均实测通过 — DiskCat.Tests 19 / 19 PASSED（覆盖 #16 聊天迁移配置、#17 聊天库/8.3 短名/微信 4 临时文件隔离还原、#18 搬家推荐与手选矩阵、#19 搬家预检/掉盘/换卷保护，沙盒与 TEMP 零残留）`
- **打包规范与脚本合入**：`2026-12-17 .zip 发版规范（c31b402，main CI Run #50008747773，1m6s）与 src/build-release.ps1 自动打版本化 .zip 并输出双 SHA-256（b33867f，main CI Run #50024570993，59s）均已合入 main；合入前本地实测 -Mode All -RunTests（19/19）与 -Mode Standalone 均产出仅含根目录 DiskCat.exe 的 .zip，解压哈希一致，隔离首次启动与 WM_CLOSE 退出码 0 冒烟通过、零 crash.log`
- **独立验收记录**：`v1.1.0（分支 1 feat/cleaner-quarantine-ux 合入 ce269a4 + 分支 2 feat/chat-paths-mover-guard 合入 0b11580，升版 1bb7dd0，main CI Run #49995983523 耗时 1m21s）已完成两轮独立 QA 验收并签收`
- **最近发布产物**：`v1.1.0 已正式发布 — https://github.com/vicair/DiskCat/releases/tag/v1.1.0`
  - **托管附件**：`DiskCat-v1.1.0-win-x64.zip`（`58.82 MB` / `61,677,958` 字节，`SHA-256: 27cbf6542ee2a6c348930a925ebb238ce4ab3d0169354b4f14a876b87a36461c`）
  - **解压后主程序**：`DiskCat.exe`（`64.56 MB` / `67,695,590` 字节，`ProductVersion: 1.1.0+1bb7dd0098b36b7bb3a4ff907b262ebaafda6241`，`SHA-256: c9abf57c01c35bb39b6d3491583463e826be357991ff451410132d0b8a3a7d44`；已在隔离空目录完成首次解包启动与 `WM_CLOSE` 退出码 0 冒烟、零 `crash.log`）
- **测试边界说明**：实机普通权限与受限令牌已核验本机 NVMe 四卷探测；聊天配置、注册表读值、外接 USB 属性与部分 WPF 弹框使用脱敏合成样本与接口替身覆盖，未读取宿主机真实聊天库、未插拔实物 USB 盘（详见规格书 [docs/specs/chat-paths-mover-guard.md](./specs/chat-paths-mover-guard.md)）。

---

## 4. 本轮改动摘要与待办事项

### 已完成：v1.1.0 全部 5 项规划需求落地并发布（汇总 Issue：[#1](https://github.com/vicair/DiskCat/issues/1)，已关闭）
- [x] **命中路径与明细透明化**（分支 1，`ce269a4`）：独立【安全兜底 → 命中路径明细】页、逐路径体积/条目数核查、资源管理器定位与清理后重扫同步。
- [x] **一键取消全选**（分支 1，`ce269a4`）：「常见垃圾清理」与「开发与 AI 专清」顶部新增「取消全选」与运行期禁用防呆。
- [x] **隔离区资源管理器定位**（分支 1，`ce269a4`）：「专属隔离区」支持「查看隔离区实体」与「定位原目录」（原目标缺失时回退最近存在父目录）。
- [x] **QQ / 微信迁移路径识别与安全护栏**（分支 2，`0b11580`）：运行期按需识别迁移后的 QQ / TIM（`UserDataInfo.ini`）、微信 3（`3ebffe94.ini` 与注册表回退，遵循 `MyDocument:`）与微信 4（`xwechat_files` 的 `cache` 与逐文件身份/占用核验的 `temp`），不改写有效 `rules.json`；全入口硬保护 `db_storage` 本体及后代，拦截 8.3 短名绕过并放行真实 `~1` 长文件名。
- [x] **C 盘无损搬家目标盘校验与状态稳定**（分支 2，`0b11580`）：`MoverTargetPolicy` / `MoverVolumeProbe` 基于 Win32 卷 GUID、存储总线与热插拔属性校验本地固定盘（支持普通权限与受限令牌单区段卷句柄回退），拦截外接 USB/可移除/热插拔/网络盘/盘符根目录与不明设备，全程复核卷与新建目录标识，保留已有记录搬回能力并修复异步状态竞态。
- [x] **正式发布 `v1.1.0` 单文件绿色版**（`1bb7dd0` / Tag `v1.1.0`）：双形态构建验证，跨机单文件 `DiskCat.exe` 隔离空目录冒烟通过并发布 GitHub Release（现托管 `DiskCat-v1.1.0-win-x64.zip` 压缩包分发）。

### P0 / P1（优先阻塞项）
- 无（`v1.1.0` 已全部闭环并发布）。

### 后续收尾与迭代候选
- [x] **`.zip` 发版规范与自动打包双 `SHA-256`**（`c31b402`、`b33867f` 已合入 `main`）：`src/build-release.ps1` 自动读取应用工程版本（缺失/空白回退 `0.0.0`），生成 `DiskCat-v<版本>-win-x64.zip` 并输出 `.zip`/`.exe` 双体积与双 `SHA-256`；正式发版按 [场景 D](../prompts/github-ops.md) 在干净 `main` 上重建并核对哈希。
- [x] 关闭汇总 [Issue #1](https://github.com/vicair/DiskCat/issues/1)（状态 `CLOSED / COMPLETED`，v1.1 规划 5 项需求已全部落地发版）。
- [ ] 按需清理本地已合入 `main` 的旧分支：`feat/cleaner-quarantine-ux`、`feat/chat-paths-mover-guard`、`chore/build-release-zip`。
- [ ] 规则库持续扩充（国产常用软件、游戏启动器着色器、更多 AI 工具缓存）。
- [ ] 为常见 Windows / AppData 陌生大目录补充内置中文用途与安全建议说明库。
- [ ] 可选定期静默快照机制（让仪表盘趋势图与暴涨对比自动累积历史点）。

---

## 5. 下一会话接手建议

1. **优先推进（基于最新 `main` 规划下一阶段）**：
   - 如开启 `v1.2` 新需求或跨模块改动，按 7 席流程先从席位 1（[@prompts/feature-spec.md](../prompts/feature-spec.md)）冻结规格书再切分支开发；
   - 如需定期清理协作规则或历史交接/分支，可独立运行席位 7（[@prompts/repo-governance.md](../prompts/repo-governance.md)）。
2. **特别注意（防踩坑）**：
   - **受限终端沙盒**：`dotnet build` 须按 [AGENTS.md](../AGENTS.md) 修正案 `A2` 配置环境变量与参数；`DiskCat.Tests` 中第 2、5、11、15、17、19 项测试会创建 NTFS Junction（受限沙盒返回 `Win32=5`），完整 19/19 回归须在非沙盒普通 Windows 权限下执行。
   - **安全护栏与设备探测**：任何改动不得削弱 `A3`、`A4`、`A5` 与 [docs/DECISIONS.md](./DECISIONS.md) 中的 `ADR-002`、`ADR-006`、`ADR-007`。
   - **单文件打包**：严格遵循 `A1` 与 `ADR-003`，每次发版前须将跨机单文件 `DiskCat.exe` 拷贝至隔离空目录冒烟验证。
