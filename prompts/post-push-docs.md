# 推后文档同步会话剧本（席位 6 · Post-Push Docs Sync Playbook）

> **用法**：每次合并推送 `main` 或发布 GitHub Release 后，直接 `@prompts/post-push-docs.md` 核对并补齐仓内事实账本，防止版本号、测试数与状态记录失步。

---

## 一、触发时机与权限红线

- **触发时机**：每次 Push 至 `main` 或执行 `gh release create` **之后必跑**（严格排在席位 4 打完单文件包并发完 Tag 之后）。
- **绝对红线**：
  - **严禁修改 `src/` 下任何源码、测试或构建脚本**；
  - **严禁删除、覆盖或重打已发布的 Git Tag / Release 资产**；
  - 仅同步「客观事实账本」，不借机重做协作制度或目录治理（该职责归席位 7 [@prompts/repo-governance.md](./repo-governance.md)）。

---

## 二、采集最新事实基线（只读）

执行只读命令，以仓库真实状态为准，禁止凭记忆估算：

1. `git log -n 10 --oneline` 与 `git diff <上次同步提交>..HEAD --stat`：确认本轮实际落地的改动、分支合并与测试数量变化。
2. 若本轮已发版：执行 `gh release view <tag>`（或核对本地发版记录），确认 Release URL、附件体积、`SHA-256` 与 `ProductVersion` 哈希。
3. 执行 `gh run list --limit 3`：核实最新 `main` 上的 GitHub Actions CI 运行编号与全绿状态。

---

## 三、5 项事实账本逐项核对清点

逐文件检查，有偏差即精确更新，无偏差则明确标「无需变更」：

1. **[docs/HANDOFF.md](../docs/HANDOFF.md)**：最后更新日期、当前阶段与分支、最新编译/E2E 验证记录、最新 Release 链接/体积/SHA-256、已完成项清单与下一轮接手建议。
2. **[README.md](../README.md)**：核心特性清单、自动化测试项数量、目录结构说明、运行环境/下载与干净卸载说明是否与最新代码一致。
3. **[docs/DECISIONS.md](../docs/DECISIONS.md)**：本轮是否引入了新的架构、安全模型、持久化格式或打包策略决策，需要补充 `ADR-XXX`。
4. **[AGENTS.md](../AGENTS.md)**：本轮是否踩到可复发的技术坑，需按 `R12` 在第 5 节追加简短修正案 `A4+`（严禁借机堆砌细则导致主法典膨胀）。
5. **[.github/workflows/ci.yml](../.github/workflows/ci.yml)**：仅核对工作流步骤的描述文本（例如 `Run E2E verification tests (14 scenarios)` 中的测试场景数量）是否与 `DiskCat.Tests` 实测总数一致，不改动构建逻辑。

---

## 四、自检与交付确认

1. 运行 `git diff --stat`，确认改动范围干净且 **零修改 `src/`**；
2. 抽查新增或修改的 Markdown 相对链接路径有效；
3. 向开发者输出逐项核对汇总表（标注「已更新 / 无需变更」）、改动文件清单与建议的纯 `docs:` Commit Message；
4. 按 `R8` **经开发者明确确认后再执行提交与推送**。
