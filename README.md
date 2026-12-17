# DiskCat 喵盘管家

一款面向 Windows 10/11 x64 的原生轻量仪表盘磁盘管理工具（C# / .NET 11 WPF，零外部 NuGet 依赖，全流程隔离区优先安全护栏）。

## 核心特性

1. **轻量化仪表盘总览**：各逻辑盘环形容量卡片、物理盘 SMART 健康指标、C 盘可用空间变化趋势图、隔离区与累计释放统计，支持浅色/深色双主题（含 Win11 原生深色标题栏，重启持久化）。
2. **空间占用分析**：基于 Win32 原生枚举的多线程高速扫描（严格跳过 NTFS Reparse Point / Junction 防止死循环与体积重复统计），支持交互式矩形树图（Treemap）0 延迟悬浮卡片点击下钻及全盘 Top 200 大目录/大文件排行。
3. **常见垃圾清理（外置 `rules.json`）**：覆盖系统临时目录、显卡着色器缓存、崩溃转储、主流浏览器缓存及微信/QQ/飞书/钉钉缓存（运行期自动识别迁移后的 QQ / TIM 与微信 3/4 缓存路径，全入口硬编码保护 `Msg` / `db_storage` 等聊天记录数据库并拦截 8.3 短名绕过），支持一键**取消全选**与跳转**「命中路径明细」**逐路径核查并在资源管理器中打开定位；规则存放于 `%LOCALAPPDATA%\DiskCat\rules.json`，随时可扩展或重置。
4. **开发与 AI 缓存专清**：集中识别 `pip / uv / conda / npm / pnpm / yarn / NuGet / Cargo / Gradle / Maven`、HuggingFace / PyTorch / Whisper / Ollama 模型及 VS Code / Cursor / Windsurf / JetBrains 缓存，支持一键**取消全选**与**命中路径明细**透明核查，并提供 Docker / WSL2 `.vhdx` 虚拟磁盘体积检测与安全压缩脚本。
5. **C 盘大目录无损搬家（NTFS Junction）**：内置本地固定盘识别与目标盘防呆（优先推荐非系统 NTFS 本地固定盘，拦截外接 USB/可移除/热插拔/网络盘及不明设备，全程复核卷标识），执行 5 步事务化流程（空间与安全预检 → 完整复制并校验文件数/字节数 → 重命名原目录检测进程占用 → 原位建立 NTFS Junction 联接 → 旧原目录归档至隔离区），失败自动回滚，随时支持一键无损搬回原位。
6. **体积快照对比**：GZip 轻量压缩记录目录树体积快照，任选两次快照按净增长倒序对比，精准定位最近暴涨的文件夹。
7. **重复文件扫描与清理**：三级漏斗（精确文件大小 → 首/中/尾 4KB 局部哈希 → 流式全量 SHA-256），支持按「保留最新 / 保留最早 / 保留最短路径」自动勾选副本。
8. **全局安全核心 — 专属隔离区（Quarantine Vault）**：
   - 所有清理、去重、搬家旧备份均默认先移入隔离区暂存（同盘毫秒级原子移动，支持整目录原子换壳与中途安全取消），绝不直接硬删。
   - 支持随时单条/批量**一键还原回原路径**（存在重名冲突时自动安全重命名避免覆盖），并可在顶栏一键**查看隔离区实体**或**定位原目录**（原文件已移走时自动回退打开最近存在的父目录）。
   - 确认软件运行无异常后，再手动按条、按超期天数或一键彻底清空释放空间。
   - 全操作审计日志记录于 `%LOCALAPPDATA%\DiskCat\audit.ndjson`，单实例互斥保护防止并发修改清单，未捕获异常兜底写入 `crash.log`。

## 运行环境与下载使用

> 可执行文件请从右侧 **Releases** 页面下载（源码仓库不直接存放大体积二进制产物）。

| 版本 / 形态 | 适用场景 | 体积参考 | 目标环境依赖 |
| :--- | :--- | :--- | :--- |
| **独立单文件绿色版（推荐跨机分发）** | 通过 `.zip` 分发，解压即用，适合直接发给其他 Win10/Win11 电脑 | 压缩包约 **58.8 MB**（`DiskCat-v<版本>-win-x64.zip`，解压后单个 `DiskCat.exe` 约 **64.6 MB**） | **零外部依赖**（Windows 10 1809+ / Windows 11 x64，无需 .NET / VC++ / WebView2） |
| **轻量依赖版** | 本机自用或已安装 .NET 11 的开发机 | 约 **452 KB**（5 个文件） | 需预装 **`.NET 11 Windows Desktop Runtime (x64)`** |

- **单文件版首次启动提示**：首次启动会自动向 `%TEMP%\.net\DiskCat\` 解包内置运行时组件（约 1~2 秒），后续直接复用缓存秒开。
- **轻量依赖版运行时下载**：前往 [Microsoft .NET 11 官方下载页](https://dotnet.microsoft.com/download/dotnet/11.0) 安装 **Windows Desktop Runtime — x64**（或执行 `winget install Microsoft.DotNet.DesktopRuntime.11`）。

### 首次运行、权限与干净卸载

- **Windows SmartScreen 提示**：未附加商业代码签名证书的发布包首次在陌生电脑双击可能触发系统提示，点击「更多信息 → 仍要运行」（或右键文件「属性 → 解除锁定」）即可。
- **管理员权限按需可选**：默认以普通用户权限启动即可完成绝大多数扫描、清理、查重、隔离区管理与用户目录搬家；仅清理系统级目录（如 `C:\Windows\Temp`、`SoftwareDistribution\Download`）或读取部分硬盘 SMART 指标时，可点击界面左下角 **「以管理员重启」** 按需提权。
- **数据与日志位置**：`%LOCALAPPDATA%\DiskCat\`（非 C 盘清理的隔离暂存文件位于同卷隐藏目录 `<盘符>:\.DiskCat_Quarantine\`）。
- **干净卸载方式**：本软件不写开机启动项、无常驻后台服务。卸载前请先在软件内确认：
  1. **「隔离区」** 中无待还原文件，并清空残留暂存项；
  2. **「C 盘无损搬家」** 中按需将已联接目录「搬回原位」或确认保留；
  3. 退出程序后，删除 `DiskCat.exe`（或发布目录）、`%LOCALAPPDATA%\DiskCat\` 以及（单文件版）`%TEMP%\.net\` 下的临时解包缓存即可。

## 目录结构

纯项目源码与打包脚本统一收拢于 `src/` 目录，与根目录的文档及 AI 协作规范物理隔离：

```text
DiskCat/
├── src/                        # 纯项目源码与构建脚本（可独立拷贝编译打包）
│   ├── DiskCat.slnx            # 解决方案文件
│   ├── DiskCat.Core/           # 核心引擎、安全护栏、Win32 P/Invoke 与原子持久化
│   ├── DiskCat.App/            # WPF 仪表盘桌面端（生成 DiskCat.exe）
│   ├── DiskCat.Tests/          # 19 项真实 NTFS 沙盒端到端回归测试
│   ├── build-release.ps1       # 一键构建与双形态打包脚本
│   └── NuGet.config            # NuGet 源配置
├── docs/                       # 交接状态、架构决策、功能规格书与通用验收清单
├── prompts/                    # 7 席协作工作流与角色剧本索引（详见 prompts/README.md）
└── AGENTS.md                   # 项目协作与质量总规（Single Source of Truth）
```

## 本地开发、测试与打包

需本机安装 **`.NET 11 SDK`（Windows x64）**：

```powershell
# 1. 克隆仓库
git clone https://github.com/vicair/DiskCat.git
cd DiskCat

# 2. 全量构建（0 Error / 0 Warning）
dotnet build src/DiskCat.slnx -c Release -warnaserror

# 3. 运行自动化端到端测试（19 项全覆盖，需普通 Windows 权限以允许创建 NTFS Junction）
dotnet run --project src/DiskCat.Tests/DiskCat.Tests.csproj -c Release

# 4. 一键打包（输出至 src/publish/ 与 src/publish-standalone/，已被 .gitignore 忽略）
powershell -NoProfile -ExecutionPolicy Bypass -File .\src\build-release.ps1 -Mode All -RunTests

# 仅打轻量依赖版 / 仅打跨机单文件绿色版
powershell -NoProfile -ExecutionPolicy Bypass -File .\src\build-release.ps1 -Mode FrameworkDependent
powershell -NoProfile -ExecutionPolicy Bypass -File .\src\build-release.ps1 -Mode Standalone

# 5. 发布产物通过 GitHub Releases 分发
gh release create v1.1.0 .\src\publish-standalone\DiskCat-v1.1.0-win-x64.zip --generate-notes
```

## AI 辅助开发与协作说明

本仓库采用**规范入仓 + 7 席分离协作与独立验收**的协作工作流：

- **通用开发规范**：[AGENTS.md](./AGENTS.md)（同时被 `CLAUDE.md`、`GEMINI.md` 与 `.github/copilot-instructions.md` 引用）
- **当前状态与交接**：[docs/HANDOFF.md](./docs/HANDOFF.md)
- **关键架构决策**：[docs/DECISIONS.md](./docs/DECISIONS.md)
- **软件验收清单**：[docs/ACCEPTANCE_CHECKLIST.md](./docs/ACCEPTANCE_CHECKLIST.md)
- **可复用 Agent 剧本（7 席总览入口）**：[prompts/README.md](./prompts/README.md)（涵盖功能计划 Spec、编码实现、一轮/二轮独立验收、GitHub 发版、推后文档同步与仓内规范治理）

欢迎通过 Issue 反馈 Bug 或提出建议，提交 PR 前请先确认本地构建与 19 项 E2E 测试全部通过，并勾选 PR 模板检查项。

## License

详见 [LICENSE](./LICENSE)。
