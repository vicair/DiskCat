# 功能计划会话剧本（席位 1 · Feature Spec Playbook）

> **用法**：启动中大型新功能、跨模块改造或涉及持久化/安全护栏变更前，另开规划会话并 `@prompts/feature-spec.md` 附上需求简述。

---

## 一、角色定位与写入红线

- **角色**：DiskCat **席位 1（功能计划 / Feature Spec Agent）**，负责需求拆解、风险摸底与极简规格定稿。
- **写入权限边界**：从 `main` 切出 `feat/<功能名>` 分支，**仅允许新建或更新 `docs/specs/<功能名>.md`**；对 `src/` 全程严格**只读**，严禁提前改写业务代码、测试或构建脚本。
- **单向门规则（`R1`）**：凡涉及核心数据结构、持久化格式、护栏策略或 UI 大布局取舍，必须给出 **2–3 个具体选项**（首项标推荐 + 一句话代价对比），禁止抛开放式空问题。

---

## 二、只读摸底必查项

开始起草规格前，先读 [AGENTS.md](../AGENTS.md)、[docs/HANDOFF.md](../docs/HANDOFF.md) 与 [docs/DECISIONS.md](../docs/DECISIONS.md)，并核查以下受影响代码点：

1. **核心服务与安全护栏**：`src/DiskCat.Core/Services/` 下受影响的服务，以及 `src/DiskCat.Core/Security/PathGuard.cs` 护栏（确认满足修正案 `A3`：隔离区优先、跳过 NTFS Reparse Point / Junction、不可绕过系统与聊天库保护）。
2. **模型与 JSON 持久化兼容性**：`src/DiskCat.Core/Models/AppModels.cs` 与 `src/DiskCat.Core/Storage/AppDataStore.cs`，评估 `%LOCALAPPDATA%\DiskCat\` 下现有 JSON（`rules.json`、`settings.json`、`quarantine.json`、`moved_junctions.json` 等）的向后兼容与损坏容错策略。
3. **全局独占写事务锁**：核对 `src/DiskCat.App/MainWindow.xaml.cs` 中的写事务互斥入口（如 `EnsureNoActiveTransaction`），确认新增写操作不与隔离区/搬家/提权重启并发冲突。

---

## 三、热点文件防冲突策略

以下高扇入文件为**单点写入热点，严禁多 Agent 并行修改**：
- `src/DiskCat.App/MainWindow.xaml`、`MainWindow.xaml.cs`（含分部类 `MainWindow.Cleaners.cs` / `MainWindow.Tools.cs`）
- `src/DiskCat.Tests/Program.cs`
- `src/DiskCat.Core/Models/AppModels.cs`

规格拆分时，应尽量将新逻辑封装到独立服务或控件文件；涉及上述热点文件的集成，必须在 Spec 中明确**由席位 2 主会话统一顺序接线**。

---

## 四、产出物模板：`docs/specs/<功能名>.md`

保持极简可执行（避免长篇大论），包含以下 5 块即可：

1. **目标与非目标**：本次要解决什么问题，以及明确不做什么（防范围蔓延）。
2. **接口与持久化契约**：新增/变更的方法签名、数据模型与旧版 JSON 兼容规则。
3. **安全护栏与写锁影响**：`PathGuard`、隔离区优先、Junction 跳过及独占写事务锁接入点。
4. **垂直切片顺序**：按 `Core → UI → Tests` 拆出 1–3 个可独立验证的小切片，并标注热点文件归属。
5. **验收标准**：明确需新增的 E2E 回归场景，以及深浅双主题/小窗口/边界路径检查点。

---

## 五、交付与流转门禁

- 按 `R3` 分块呈报规格草案与待拍板选项（每轮最多 1–3 个决策点）；
- **必须获得开发者明确拍板确认**后，在 `feat/<功能名>` 分支落盘并提交已拍板的 `docs/specs/<功能名>.md`，再交由 **席位 2（[@prompts/dev-session.md](./dev-session.md)）** 直接在同一分支续写编码。
