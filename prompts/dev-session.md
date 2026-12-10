# 开发会话启动与收尾剧本（席位 2 · Dev Agent Playbook）

> **用法**：开启新的开发会话或承接 QA 回炉修复时，直接 `@prompts/dev-session.md` 并附上对应 `docs/specs/<功能>.md`、本轮需求或开发者拍板的验收修复清单。

---

## 一、开场接手步骤

1. 先完整阅读根目录 [AGENTS.md](../AGENTS.md) 与 [docs/HANDOFF.md](../docs/HANDOFF.md)（如有需要再查阅 [docs/DECISIONS.md](../docs/DECISIONS.md)）。
2. 检查当前 Git 状态与分支（`git status` / `git branch`）：若席位 1 已从 `main` 切出 `feat/<功能名>` 并提交已拍板的 `docs/specs/<功能名>.md`，**直接在同一分支续写**；若未走席位 1 且当前在 `main`（非微小文档修补），先切出语义化功能/修复分支（如 `feat/...` 或 `fix/...`）。
3. 若存在对应规格文档 `docs/specs/<功能名>.md`，严格按 Spec 契约与 **`Core → UI → Tests`** 顺序分切片实现；动手改代码前先列出清晰的实现与验证计划，关键歧义按 `R1` 先确认再编码。
4. 若启用子 Agent 并行开发，热点文件（`src/DiskCat.App/MainWindow.xaml`、`MainWindow.xaml.cs` 及其分部类、`src/DiskCat.Tests/Program.cs`、`src/DiskCat.Core/Models/AppModels.cs`）**严禁并行写**，统一由主开发会话集中接线。

---

## 二、编码与验证要求

1. 严格遵守 `AGENTS.md` 中的红线清单与编码风格。
2. 每修复一个 Bug 或新增核心逻辑，**同步补充对应的自动化测试 / 回归测试**。
3. 修改完成后，必须实际运行 `AGENTS.md` 中列出的构建、测试与格式化检查，确保：
   - **0 Error / 0 Warning**；
   - 全部既有测试及新增回归测试 **100% 通过**；
   - 若涉及可执行程序打包，对产出物执行一次隔离目录冒烟启动验证。

---

## 三、QA 回炉修复约定

1. 承接一轮 QA（席位 3）经开发者拍板勾选的缺陷清单时，**严格按勾选项定点修复**，不夹带未批准的大重构。
2. 每修复一条 P0/P1 缺陷，必须补充能复现原问题并断言修复生效的自动化回归测试（遵循 `R7`）。
3. 同一问题连续尝试 **2 轮**仍未解决时，**必须按 `R9` 熔断停手**，输出 5 行排障线索与开发者决策。

---

## 四、会话收尾交接（重要）

当本轮开发告一段落（或我提示准备交接/结束会话）时，顺手完成：

1. 更新 [docs/HANDOFF.md](../docs/HANDOFF.md)：写清本轮改动、实测验证结果、已知未完成项和下一轮建议（合并推送 `main` 或发 Release 后的全局事实账本核对由席位 6 [@prompts/post-push-docs.md](./post-push-docs.md) 统一收口）；
2. 若本轮踩到可复发的技术坑（如特定 SDK 特性、环境兼容坑），在 `AGENTS.md` 的「项目修正案」按 `R12` 补一条简短规则；
3. 核对 `git status`，确保没有把大体积二进制、临时沙盒目录或敏感文件带入暂存区；
4. 汇总改动文件清单、验证结果和建议的 Commit Message 供我确认提交。
