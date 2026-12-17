# v1.1 分支 2 · 识别 QQ / 微信迁移路径与校验搬家目标盘

2026-12-17 · [Issue #1](https://github.com/vicair/DiskCat/issues/1) 需求 4、5 · 基线 `main@96736b8` · 分支 `feat/chat-paths-mover-guard`

开发者已确认 **1B + 2A**。微信 4 识别账号下的 `cache` 和 `temp`，临时文件须核验归属与占用。自动推荐和手动输入都只接受可确认的本地固定盘。本文为席位 1 的开发规格，以下验收项待执行。

## 1. 目标与非目标

- 用户迁移聊天数据后，仍在「常见垃圾清理」的原两条规则中看到缓存。复用「命中路径明细」逐路径核查、定位和重扫刷新。不增加勾选项，不自动勾选新发现的内容。
- 搬家页推荐合适的 `<盘符>:\DiskCat_Moved`。无合适盘时留空并说明原因。手填、浏览选择和直接调用 Core 都要在写入前验证目标。
- 不迁移聊天记录，不扫描全盘找账号，不修改腾讯配置、注册表或用户规则。不改仪表盘、空间分析、开发与 AI 专清的盘符范围，不重做页面或引入外部依赖。

## 2. 接口与持久化契约

### 2.1 需求 4 · 在本次扫描中派生路径

[默认规则](../../src/DiskCat.Core/Storage/DefaultRulesProvider.cs#L149)把账号目录写在 `%USERPROFILE%\Documents` 下。[LoadRules](../../src/DiskCat.Core/Storage/AppDataStore.cs#L56)直接返回用户保存的有效规则。只改默认模板无法覆盖已有安装。

在 [ScanRulesAsync](../../src/DiskCat.Core/Services/RuleCleanerService.cs#L21) 过滤分类和启用状态后，按需调用 Core 内部 `ChatCachePathResolver.Resolve(CleanupRule rule, CancellationToken ct)`，返回实际缓存目录及其类型。每轮共享一次只读配置快照，下一轮重读。配置来源可注入测试。仅对 `ChatAppCache` 下唯一匹配的 `chat-qq-cache`、`chat-wechat-cache` 生效。空 ID、重名自定义规则、重复 ID、被禁用或已删除的模板均不触发额外派生。

| 客户端 | 本轮读取的候选来源 | 允许派生的账号相对路径 |
| --- | --- | --- |
| QQ / TIM | 系统公共文档目录下 `Tencent\QQ\UserDataInfo.ini` 的 `[UserDataSet]`，仅采用 `UserDataSavePathType=2` 对应的 `UserDataSavePath`。识别直接包含数字账号的自定义目录或其 `Tencent Files` 子目录。[格式样例](https://www.cnblogs.com/igin/p/16919892.html) | 仅镜像仍存在的 `Image\C2C`、`Image\Group2`、`nt_qq\nt_data\Pic` |
| 微信 3 | 先读 `%APPDATA%\Tencent\WeChat\All Users\config\3ebffe94.ini`，无有效配置再取 `HKCU\Software\Tencent\WeChat` 的 `FileSavePath`。识别 `WeChat Files` 本身或其父目录。[配置线索](https://stack.chaitin.com/techblog/detail/228) | 仅镜像仍存在的 `FileStorage\Cache`、`FileStorage\Temp`、`FileStorage\General\Data` |
| 微信 4 | 只读 `%APPDATA%\Tencent\xwechat\config` 顶层路径型 `*.ini`，识别 `xwechat_files` 本身或其父目录。兼顾系统文档目录和用户主目录下的 `xwechat_files`。[配置样例](https://github.com/ScoopInstaller/Extras/blob/master/bucket/wechat.json)与[账号结构观察](https://www.wener.me/notes/platform/wechat/inside) | 与旧版 `FileStorage\Cache`、`FileStorage\Temp` 分别对应，仅保留用户未移除的 `cache`、`temp`。不映射 `General\Data` |

以上格式来自公开样例，需用脱敏样本验证。保留原路径及系统实际「文档」目录下对应的标准根。父级为 `D:\` 时只拼接已知数据目录，禁止枚举卷根或把 `D:` 当绝对路径。路径缺失、配置损坏、格式不明、拒绝访问或同一来源存在歧义时跳过该候选，保留其余扫描结果。限制配置文件大小和枚举数量，支持中文、空格、带 BOM 文本及常见 UTF-8 / GBK 路径。不得把配置内容当通配符或命令。

- 仅替换内置账号模板的根目录。`%APPDATA%` 下的固定缓存和任意自定义路径仍按原规则处理。确认账号结构后才取固定子目录。微信 4 要求 `xwechat_files\<账号>\db_storage` 是普通目录，仅查属性，不进入数据库。排除共享目录、备份、附件、消息、配置和登录目录。
- [EvaluateRule](../../src/DiskCat.Core/Services/RuleCleanerService.cs#L49) 合并原路径与派生路径，忽略大小写去重并防止父子重复统计。沿用 `ExcludeSubstrings` 和 `CleanContentsOnly`，只对可安全处理的内容汇总 `MatchedPaths`、`PathSizes`、`PathItemCounts`。有新增命中时维持至少 `Moderate` 风险、默认未选，「勾选安全项」不能选中。原规则未保留仅清内容语义时跳过自动派生。
- 不改 [CleanupRule、RuleScanMatch、MovedJunctionEntry](../../src/DiskCat.Core/Models/AppModels.cs#L100) 的持久化契约。路径来源、临时文件候选和卷标识仅在内存中保留。有效 `rules.json` 不回写，原有缺失初始化与损坏备份逻辑保持。沿用现有隔离区、搬家清单、设置和审计格式，不额外落盘账号或配置内容。

### 2.2 需求 5 · 复用一套目标盘判定

[PopulateDefaultPaths](../../src/DiskCat.App/MainWindow.xaml.cs#L220) 当前从[含可移动盘的列表](../../src/DiskCat.Core/Services/DiskHealthService.cs#L22)按剩余空间选盘，空列表回填 `D:\DiskCat_Moved`。[MoveInternal](../../src/DiskCat.Core/Services/JunctionMoverService.cs#L108) 当前先创建目标父目录再查空间。把设备探测与判定放入独立的 Core 服务 `MoverTargetPolicy`，避免解析中文展示字段或按容量猜测物理盘。

| 调用位置 | 契约与反馈 |
| --- | --- |
| 自动推荐 | `SuggestTargetAsync(string? source, CancellationToken ct)` 返回候选或空。只取已就绪、能确认本地固定且非系统卷、非源卷的磁盘。先 NTFS，再按可用空间降序、盘符升序。无候选则显示「未找到可用的本地固定盘，请选择目标目录」。去掉 XAML 中固定 D 盘示例。 |
| 浏览、手填、执行 | `CheckTargetAsync(string? source, string targetParent, CancellationToken ct)` 返回允许状态、规范路径、卷标识和中文原因。尚未选源目录时仅校验目标，执行前须补齐源目录。手选同卷须在原确认框提示无法释放该卷空间。NTFS 是推荐排序条件。已知外接、不可用或身份不明的设备一律拦截，禁止通过确认框绕过。 |
| Core 执行 | 保留 `MoveWithJunctionAsync` 原签名并在内部强制预检。UI 通过独立重载传入确认时的卷标识，仅用于比对。设备状态必须重新读取。保留已有记录的 `MoveBackAsync` 恢复能力，不用推荐条件拦截搬回。 |

Windows 的[固定介质标记](https://learn.microsoft.com/zh-cn/windows/win32/api/fileapi/nf-fileapi-getdrivetypew)也可能出现在外接盘上。按目标卷读取[设备总线与可移除属性](https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ns-winioctl-storage_device_descriptor)和[热插拔信息](https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ns-winioctl-storage_hotplug_info)，以[卷 GUID](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getvolumenameforvolumemountpointw)识别盘符被换用。USB、可移除或热插拔设备不得通过。证据缺失、冲突或查不到映射时明确提示「无法确认是本地固定盘」，部分特殊内置盘也可能被拦截。普通权限后台探测，避免阻塞启动或要求提权。

## 3. 安全护栏与写锁

1. **逐级验证路径**。配置派生和手填目标只接受本地盘符绝对路径。访问前排除相对路径、UNC、映射网络盘、设备路径、通配符、路径穿越、NUL 和二次变量展开。逐级检查已存在的目录，遇重解析点或属性不可读即停止。原规则的变量与通配符展开语义保留。拒绝系统保护区、聊天库、DiskCat 数据与隔离区、源目标互相嵌套。
2. **保护聊天库**。在 [PathGuard.IsProtectedChatData](../../src/DiskCat.Core/Security/PathGuard.cs#L283) 按完整路径段、不分大小写拦截 `db_storage` 本体和所有后代，兼顾尾斜杠和规范化后的设备前缀，保留 `Msg`、QQ 数据库等原保护。扫描、清理、整目录换壳和批量隔离均须覆盖。直接隔离、去重和搬家不得通过整目录或 `bypassNonSystemChecks` 连带移走受保护数据。复用目录预检，发现受保护后代时清理只收集安全兄弟项，搬家在复制前中止。
3. **逐文件核验微信 4 临时文件**。只取已确认账号直属的 `temp`，以账号标记、实际路径和可识别的临时文件类型共同判断归属。跳过不明文件、数据库及伴随文件、附件、链接、不可读或无法独占打开的文件。清理前复核扫描时的文件身份、大小、修改时间、路径边界与占用。新增、被替换、已变化或仍在写入的文件留在原处并计入跳过。禁止整目录换壳或通过父路径打包移走这类目录。其他清理也只针对用户确认过的命中路径，不因配置变化追加目标。所有清理均先入隔离区。
4. **先校验再写入**。在 [MoverExecute_Click](../../src/DiskCat.App/MainWindow.Tools.cs#L67) 确认前做只读校验。Core 第 1 步在创建任何目录前复核盘符、卷身份、类型、目标路径和可用空间，保留现有余量。查不到空间也中止。允许合规盘下尚不存在的父目录。复制后、重命名源目录前再核卷身份，异常时保持源目录和清单不变，仅在确认同卷且由本次创建时回收半成品。不得清理换盘后的同名目录。原有五步事务、失败回滚与备份隔离保留。
5. **保留用户输入与写事务互斥**。源目录改变时只更新自动推荐值，异步结果不得覆盖手动输入。预检失败显示具体原因，避免误报「已回滚」。只读扫描和推荐无需写锁。清理、搬家和搬回仍走 [EnsureNoActiveTransaction / TryBeginExclusiveTransaction](../../src/DiskCat.App/MainWindow.xaml.cs#L107)，确认后锁内复核，执行中禁用相关操作，退出路径释放锁并恢复控件。

## 4. 席位 2 实施顺序

1. **Core 清理**。新增配置解析器，在 `RuleCleanerService` 接入，补齐 `PathGuard` 与 `QuarantineService` 的聊天库防护。用隔离样本验证识别、过滤、计数与还原。
2. **Core 搬家与 WPF**。新增可替换的磁盘探测和判定服务，接入 `JunctionMoverService`。在 `MainWindow.xaml.cs`、`MainWindow.Tools.cs` 和 `MainWindow.xaml` 完成推荐、手选校验和提示。验证无盘、换盘与手填路径。
3. **回归与交接**。前两步随功能补测试，最后在 `DiskCat.Tests/Program.cs` 跑全量回归并记录结果。`MainWindow` 各分部、`AppModels.cs` 和 `Program.cs` 由席位 2 主会话顺序修改。每步独立构建与提交。

## 5. 验收标准

使用已有 `InternalsVisibleTo` 注入配置根、注册表读值和设备探测结果。全程使用沙盒文件，不读取真实聊天库、不写宿主注册表、不要求第二块物理盘。保留原 15 项，计划新增以下 4 项。

- [ ] **#16 配置识别与计数**。覆盖 QQ 自定义根、微信 3 配置与注册表回退、微信 4 默认与迁移目录、多账号、中文空格、重复路径、坏配置、删除单个模板和禁用规则。每条规则只有一行，明细之和等于总量，有效规则文件字节不变，重扫不残留过期路径。
- [ ] **#17 聊天保护与隔离**。覆盖 `db_storage` 本体、大小写、嵌套、扩展前缀及 `db_storage_old` 反例。测试直达与祖先 Junction、越界输入、占用及扫描后新增或替换的临时文件。安全样本可隔离并还原，受保护样本内容、位置和清单均不变。验证直接隔离、批量、换壳和搬家入口。
- [ ] **#18 推荐与手选矩阵**。模拟仅系统盘、无 D 盘、源盘改变、NTFS 与更大非 NTFS 盘、同容量、未就绪、网络、可移动、报告 Fixed 的 USB、探测失败。断言排序稳定、无候选留空、未知与外接盘无法手选绕过。手工验证迟到的推荐不覆盖用户输入。
- [ ] **#19 搬家预检与状态变化**。直接调用 Core，模拟目标祖先为 Junction、空间未知或不足、确认后掉盘、复制后同盘符换卷。断言预检失败零目录写入、源未改名、无新增清单、不删替换卷哨兵文件。原 #5、#11 继续使用真实 NTFS 同卷目录和联接，必要时只替换硬件探测输入，保留锁定、回滚、嵌套联接、成功搬回断言。
- [ ] **全量与人工**。按 [A2](../../AGENTS.md) 执行 Release 构建，目标 0 错误、0 警告，普通 Windows 权限下实跑全部 19 项。深浅主题、1020×680、125% / 150% DPI 核查明细定位、重扫、空态、确认与忙碌态。用脱敏样本核对各版配置，用普通权限实机交叉核验内置盘和 USB 盘的只读判定，缺少设备或样本时单列未验证项。
