# `<ProjectName>`

> **基于 `Agent-Starter-Template` 初始化检查清单**（用本模板新建具体项目后，完成以下 5 步即可删除本提示块）：
> 1. 更新 [AGENTS.md](./AGENTS.md) 中的项目概览、技术栈与真实构建/测试命令；
> 2. 更新 [docs/HANDOFF.md](./docs/HANDOFF.md) 记录初始需求与目标；
> 3. 按需修改 `.github/workflows/ci.yml.template` 并重命名为 `ci.yml` 启用自动 CI；
> 4. 若仓库未来开放多人协作，在 GitHub `Settings → Rules → Rulesets` 为 `main` 开启 PR + CI 合并保护；
> 5. 替换下方正文为你新项目的真实说明。

---

一句话介绍本项目解决的核心痛点、适用平台与核心特点。

## 核心特性

- **特性 1**：简要说明功能与价值。
- **特性 2**：简要说明功能与价值。
- **安全与体验**：例如隔离区/撤销机制、本地配置存储路径、零额外运行库等。

## 运行环境与下载使用

> 可执行文件与安装包请从右侧 **Releases** 页面下载（源码仓库不直接存放大体积二进制产物）。

| 版本 / 形态 | 适用场景 | 目标环境依赖 |
| :--- | :--- | :--- |
| **独立绿色版（推荐）** | 直接在普通电脑开箱即用 | `<例如：Windows 10/11 x64，零外部依赖>` |
| **源码 / 轻量版** | 开发者本机编译或二次开发 | `<例如：.NET SDK / Python 3.12 / Node.js 22>` |

### 首次运行与卸载说明（桌面/本地工具适用，非桌面项目可删）

- **系统安全提示**：若发布包未附带商业代码签名，首次运行可能触发系统拦截提示（如 Windows SmartScreen，点击「更多信息 → 仍要运行」即可）。
- **数据与日志位置**：`<例如：%LOCALAPPDATA%\<ProjectName>\>`
- **干净卸载方式**：退出程序后删除主程序目录及上述本地配置目录即可。

## 本地开发、测试与打包

```powershell
# 1. 克隆仓库
git clone https://github.com/<owner>/<repo>.git
cd <repo>

# 2. 构建与运行
# <填写具体命令>

# 3. 运行自动化测试
# <填写具体命令>

# 4. 打包发布并通过 GitHub Releases 分发
# gh release create v0.1.0 <产物路径> --generate-notes
```

## AI 辅助开发与协作说明

本仓库采用**规范入仓 + 独立验收**的协作工作流：

- **通用开发规范**：[AGENTS.md](./AGENTS.md)（同时被 `CLAUDE.md`、`GEMINI.md` 与 `.github/copilot-instructions.md` 引用）
- **当前状态与交接**：[docs/HANDOFF.md](./docs/HANDOFF.md)
- **软件验收清单**：[docs/ACCEPTANCE_CHECKLIST.md](./docs/ACCEPTANCE_CHECKLIST.md)
- **可复用 Agent 剧本**：[prompts/](./prompts)（包含开发会话、独立验收会话、GitHub 维护指令）

欢迎通过 Issue 反馈 Bug 或提出建议，提交 PR 前请先确认本地测试通过并勾选 PR 模板检查项。

## License

详见 [LICENSE](./LICENSE)。
