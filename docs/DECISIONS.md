# 关键架构与技术决策记录（DECISIONS）

> 用最轻量的格式记录“**为什么这么选**”，避免后续新会话或新协作者在不知情的情况下推翻已权衡好的设计。

---

## 模板条目（新增决策时复制下方结构）

### ADR-XXX：`<决策标题>`
- **日期**：`YYYY-MM-DD`
- **状态**：`已采纳` / `已废弃` / `待讨论`
- **背景**：遇到了什么问题或限制？
- **决策**：最终选择了什么方案？
- **权衡与后果**：带来了什么好处？接受了哪些代价？

---

## 已采纳架构决策

### ADR-000：采用 `AGENTS.md` 单点真相 + 双会话分离验收工作流
- **日期**：`2026-12-04`
- **状态**：`已采纳`
- **背景**：项目可能交替使用多种本地 AI Harness（Antigravity、Gemini CLI、Claude Code、Codex、OpenCode 等），且未来可能引入外部协作者。
- **决策**：
  1. 以根目录 `AGENTS.md` 作为唯一项目规范来源，`CLAUDE.md`、`GEMINI.md` 与 `.github/copilot-instructions.md` 仅做轻量指向；
  2. 写代码与软件验收拆分为独立角色（`prompts/dev-session.md` 与 `prompts/qa-acceptance.md`）；
  3. 源码仓严格忽略编译产物与大体积二进制，分发产物统一走 GitHub Releases。
- **权衡与后果**：多维护少量 Markdown 交接与清单文件，换来跨工具/跨会话极低切换成本，以及面向多人协作的平滑演进能力。

### ADR-001：采用 `.NET 11` 纯 WPF + Win32 P/Invoke（零外部 NuGet 依赖）
- **日期**：`2026-12-04`
- **状态**：`已采纳`
- **背景**：DiskCat 面向 Windows 10/11 桌面用户，需要直接调用 Win32 文件枚举、NTFS Junction 重解析点与窗口原生深色标题栏，并希望保持极速编译、低内存占用与可控的体积。
- **决策**：选用 `C# / .NET 11.0 (net11.0-windows)` 纯 WPF 桌面架构，UI 控件（环形图、趋势图、画布内 Treemap、零分配表格悬浮提示）与系统调用全部自研零第三方 NuGet 依赖；`DiskCat.Tests` 亦采用无框架依赖的独立控制台 E2E 验证程序。
- **权衡与后果**：轻量依赖版发布产物仅约 452 KB、零供应链风险、离线可秒级编译；代价是图表和部分 WPF 控件模板需自行维护，且不支持跨平台（仅 Windows）。

### ADR-002：全局「隔离区优先」安全模型与 `PathGuard` 硬编码护栏
- **日期**：`2026-12-04`
- **状态**：`已采纳`
- **背景**：磁盘清理工具一旦误删系统核心文件或即时通讯软件聊天记录数据库，将造成不可逆数据损失。
- **决策**：
  1. 除「专属隔离区」手动二次确认永久清空外，所有规则清理、重复文件清理、无损搬家旧目录备份均默认先移入同卷隔离区暂存（支持一键还原、冲突自动安全重命名与整目录原子换壳）；
  2. 在 `PathGuard` 中硬编码系统核心目录、用户敏感根目录与微信/QQ 聊天记录数据库拦截；
  3. 扫描、清理、清空全程严格跳过 NTFS Reparse Point / Junction，避免软链接环死循环或连带误删目标目录。
- **权衡与后果**：清理后需用户确认无异常再于隔离区彻底释放空间，多了一步确认动作，但换来了接近零误删风险的回退安全网。

### ADR-003：.NET 11 WPF 单文件自包含发布启用全内容自解包
- **日期**：`2026-12-04`
- **状态**：`已采纳`
- **背景**：跨机分发需要“单个 `.exe` 开箱即用、不要求目标电脑安装 .NET 11 Desktop Runtime”，但 `.NET 11` WPF 包含 C++/CLI 混合模式程序集 `DirectWriteForwarder.dll`，无法从内存单文件包直接加载，否则启动抛出 `BadImageFormatException`。
- **决策**：在 `src/DiskCat.App/DiskCat.App.csproj` 与 `src/build-release.ps1` 中，当 `PublishSingleFile=true` 时启用 `IncludeNativeLibrariesForSelfExtract=true`、`IncludeAllContentForSelfExtract=true` 与 `EnableCompressionInSingleFile=true`，并仅在单文件发布条件下抑制 `NETSDK1244`。
- **权衡与后果**：跨机零依赖单文件体积约 64.5 MB，首次运行会向 `%TEMP%\.net\DiskCat\` 解包耗时约 1~2 秒，换来完全无需安装任何运行库的开箱体验。

### ADR-004：纯项目源码收拢于 `src/`，与根目录 AI 协作规范物理隔离
- **日期**：`2026-12-05`
- **状态**：`已采纳`
- **背景**：项目从旧工作区迁入模板仓库后，希望在保留仓库根级 `AGENTS.md`、`docs/`、`prompts/` 与 `.github/` 工程治理能力的同时，开发者能够随时清晰区分并单独拷贝/打包不含 AI 文档的纯项目源码与构建脚本。
- **决策**：将 `DiskCat.Core`、`DiskCat.App`、`DiskCat.Tests`、`DiskCat.slnx`、`build-release.ps1` 与 `NuGet.config` 统一放置于 `src/` 下；旧 `README.md` 与 `SESSION_SUMMARY.md` 合并归位至根目录 `README.md`、`docs/HANDOFF.md` 与 `docs/DECISIONS.md` 后删除重复副本。
- **权衡与后果**：开发命令路径多了一层 `src/` 前缀，但纯项目边界极度清晰，且彻底避免了双份文档维护失步。

### ADR-005：从双会话分离验收演进为「7 席协作工作流」剧本体系
- **日期**：`2026-12-11`
- **状态**：`已采纳`
- **背景**：在完成 `v1.0.0` 两轮独立 QA 验收、CI 联调与发版后，原有「开发 + 验收」双剧本虽已实现编码与挑刺隔离，但在复杂功能前置摸底（避免热点文件并行写冲突与持久化不兼容）、一轮深度挑刺与二轮收敛签收分离、先在干净 `HEAD` 发 Tag 再补齐文档的防错顺序，以及高频事实同步与低频规范治理的职责边界上仍缺少显式约束。
- **决策**：保持 `AGENTS.md` 轻量化总规（`R12`）不膨胀，在 `prompts/` 下扩展为「版本流水线 4 席（Spec / Dev / QA R1 / QA R2 & Ship）+ 总控与保障 3 席（项目外总顾问 / Docs Sync / Repo Governance）」的 7 席剧本体系，并以 `prompts/README.md` 作为总览索引；明确各席位写入权限边界、热点文件单点接线策略、先发 Release 再跑 Docs Sync 的顺序门禁，以及小改动可缩减至 2–3 席的弹性规则。
- **权衡与后果**：新增 4 份轻量剧本（每份 40–55 行），略微增加 `prompts/` 文件数，但各会话按需加载对应剧本不会稀释常驻上下文，同时有效消除了多 Agent 写冲突、二轮 QA 发散与发版文档失步风险。

### ADR-006：聊天迁移路径采用运行期只读派生，并对微信 4 `temp` 与 `db_storage` 实施纵深保护
- **日期**：`2026-12-17`
- **状态**：`已采纳`
- **背景**：默认规则模板固定写在 `%USERPROFILE%\Documents` 下且 `AppDataStore.LoadRules` 直接保留用户已保存的有效 `rules.json`；若改写持久化规则会破坏已有配置或将个人账号路径落盘，而微信 4 的 `xwechat_files\<账号>\temp` 紧邻 `db_storage` 数据库目录且可能包含活跃或非临时文件。
- **决策**：保持 `rules.json` 持久化契约不变，在 `RuleCleanerService` 扫描阶段由 `ChatCachePathResolver` 运行期按需只读读取 QQ / TIM（`UserDataInfo.ini`）、微信 3（`3ebffe94.ini` 及注册表回退，遵循 `MyDocument:`）与微信 4（`xwechat\config\*.ini`）配置并派生存在且安全的缓存目录；在 `PathGuard` 与扫描、清理、隔离、查重、搬家全入口硬保护 `db_storage` 本体及后代并拦截 8.3 短名别名绕过（放行硬盘真实 `~1` 长文件名）；对微信 4 `temp` 禁用整目录换壳，改为清理前逐文件复核身份、大小、修改时间、路径边界与独占可用性。
- **权衡与后果**：不污染或回写用户 `rules.json`、不扫描全盘、无额外持久化文件；代价是每次扫描需轻量读取客户端配置，且配置歧义或正在写入的临时文件会保守跳过。

### ADR-007：C 盘无损搬家目标盘采用基于 Win32 硬件属性与卷 GUID 的默认拒绝（Fail-Closed）策略
- **日期**：`2026-12-17`
- **状态**：`已采纳`
- **背景**：Windows 的 `GetDriveTypeW` 常将部分外接 USB 硬盘报告为 `DRIVE_FIXED`，仅靠盘符类型无法阻止将目录通过 NTFS Junction 搬至可拔插设备；同时在普通权限或受限令牌下打开 `\\.\PhysicalDriveN` 可能返回 `ERROR_ACCESS_DENIED`。
- **决策**：引入独立 Core 服务 `MoverTargetPolicy` 与 `WindowsMoverVolumeProbe`，按卷 GUID（`\\?\Volume{...}`）查询 `STORAGE_DEVICE_DESCRIPTOR` 总线类型（仅放行 `Ata / Sata / Nvme / Sas / Raid / Ufs`）与 `STORAGE_HOTPLUG_INFO`，仅在确认单区段映射且物理盘打开返回 `ERROR_ACCESS_DENIED` 时回退至该卷句柄查询；对新搬家（自动推荐、手选及 Core 直接调用）一律默认拒绝外接 USB、可移除、热插拔、网络盘、盘符根目录及属性缺失/截断/冲突设备，并在搬家全流程持续复核卷 GUID 与新建目录文件标识；同时保留已有记录的 `MoveBackAsync` 搬回恢复能力。
- **权衡与后果**：彻底防止跨盘换卷误清半成品及外接盘拔出导致联接失效，支持普通权限后台探测无需提权；代价是不回报标准总线或热插拔属性的虚拟盘与部分特殊内置盘会被保守拦截。
