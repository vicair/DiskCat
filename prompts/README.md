# DiskCat 7 席协作工作流总览（Playbooks Index）

> **定位**：统一索引 DiskCat 的 7 席 AI 协作分工、触发时机、**写入权限边界**与对应 `@prompts/...` 剧本，配合根目录 [AGENTS.md](../AGENTS.md) 使用。

---

## 一、7 席分工与权限边界

### A. 版本流水线 4 席

| 席位 | 角色 | 触发时机 | 写入权限边界 | 调用剧本 |
| :---: | :--- | :--- | :--- | :--- |
| **1** | **功能计划（Spec）** | 中大型新需求、跨模块或数据结构/护栏变更前 | 从 `main` 切出 `feat/<功能>`，**仅写** `docs/specs/<功能>.md`（`src/` 只读摸底） | [@prompts/feature-spec.md](./feature-spec.md) |
| **2** | **功能执行（Dev）** | Spec 拍板后在同一分支续写，或承接一轮 QA 勾选打回修复 | **专写 `src/`**（按需补记交接摘要） | [@prompts/dev-session.md](./dev-session.md) |
| **3** | **一轮测试（QA R1）** | 开发交付后首次独立验收 | **严格只读**，深度挑刺并输出证据勾选表（`R10`） | [@prompts/qa-acceptance.md](./qa-acceptance.md)（Mode A） |
| **4** | **二轮复验 + 发版（QA R2 & Ship）** | 一轮勾选缺陷回炉修复后 | 前半段**只读收敛复验**；开发者明确签收后解锁 `--no-ff` 合并 `main`、打包与发 Release | [@prompts/qa-acceptance.md](./qa-acceptance.md)（Mode B） + [@prompts/github-ops.md](./github-ops.md) |

### B. 总控与保障 3 席

| 席位 | 角色 | 触发时机 | 写入权限边界 | 调用剧本 |
| :---: | :--- | :--- | :--- | :--- |
| **5** | **项目外总顾问 & 随时答疑** | 方案比选、排障咨询、日常随时发问 | **常驻外部参谋，不改仓内代码** | 外部独立对话（无仓内剧本） |
| **6** | **推后文档同步（Docs Sync）** | 每次合并推送 `main` 或发布 Release 后**必跑** | **仅写事实账本**（`docs/`、`README.md`、`AGENTS.md` 修正案、CI 描述），不改 `src/` | [@prompts/post-push-docs.md](./post-push-docs.md) |
| **7** | **仓内规范与结构治理（Meta）** | 低频按需（流程演进、剧本/模板/结构重构） | **仅改非 `src/`** 的规范、剧本与模板 | [@prompts/repo-governance.md](./repo-governance.md) |

---

## 二、关键防错顺序与边界约定

1. **发版与文档同步顺序（防哈希失配 & 保留分支弧线）**：先由 **席位 4** **使用 `git merge --no-ff <分支名>`（或在 GitHub PR 选 `Create a merge commit`）将功能分支合并至 `main` → 在 `main` 干净 `HEAD` 上跑测试并打单文件包 → 在同一 `HEAD` 打 Tag 并发布 Release**（既在分支拓扑图如 Le Git Graph / Fork 中永久保留“分叉开发 → 合并回归 `main`”的清晰弧线，又防止 Merge Commit 导致产物 `ProductVersion` 哈希与 Tag 失配）；再由 **席位 6** 基于最终提交与 Release 元数据单独追加纯 `docs:` 提交补齐文档（不改 `src/`、不重打已发 Tag）。
2. **席位 6 vs 席位 7 边界**：**席位 6（事实账本同步）**高频跟随每次 Push / Release，记录“已发生的客观事实”（版本、SHA-256、测试数、进度与新坑修正案）；**席位 7（制度框架治理）**低频按需触发，维护“协作制度与目录结构”（剧本、模板、链接完整性与 `AGENTS.md` 轻量化）。
3. **小改动弹性规则**：轻量清理规则扩充、单文件微调或纯文案修补，可缩减为 **2–3 席**（如 `Dev → 单轮 QA → Docs Sync`），不必机械硬凑全套 7 席。

---

## 三、配套通用剧本与基线

- **GitHub 远端运维（巡检 / Issue / PR / 发版场景 D）**：[prompts/github-ops.md](./github-ops.md)
- **项目总规与红线**：[AGENTS.md](../AGENTS.md) · **通用验收清单**：[docs/ACCEPTANCE_CHECKLIST.md](../docs/ACCEPTANCE_CHECKLIST.md) · **交接账本**：[docs/HANDOFF.md](../docs/HANDOFF.md)
