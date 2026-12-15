> **ID**: ARCH-001
> **性质**: 权威规范
> **状态**: 已确认
> **更新**: 2026-12-15
> **适用范围**: 分层、备份双轨、事务与恢复、零写入约束、构建链、仓库边界
> **前提**: net48 + WinForms；构建需 MSBuild 15+ / .NET SDK（已实测，旧 MSBuild 4.0 不可用）
> **依据**: [REQ-001](PRD.md) · [SPEC-001](STATES.md)
> **关联**: [TEST-001](TEST.md) · [INV-001](INVENTORY.md)
> **冲突裁决**: 实现细节与其它文档冲突时以本文为准；需求边界以 REQ-001 为准

# ARCHITECTURE — 技术架构（v2）

> 修订要点：① 备份体系拆成"恢复备份"与"脱敏报告"两套，互不为来源；② 事务记录与操作日志分离；③ 补全恢复失败矩阵；④ 快照强制、UI 不再提供取消；⑤ 修正构建与兼容性事实；⑥ 删除隔离度评分；⑦ 明确仓库根 = `box\`，运行数据全部在仓库外。

---

## 1. 不变量（违反即缺陷）

1. **诊断零写入**：诊断路径只读，不创建任何临时/锁/测试文件。
2. **写前必快照**：任何写操作先落一份可恢复快照；快照失败即放弃操作，磁盘零变化。UI 无"跳过快照"选项。
3. **单一写入者**：`%STEAM_ROOT%` 与 `%DATA_ROOT%` 的写操作全部经 `WriteService`，进程内全局互斥 + 单实例锁。
4. **事实优先于缓存**：`state.json` 是期望值与历史，不参与"当前实际状态"判定。
5. **失败不静默**：任何一步失败都要落到事务记录，并给出可执行的人工恢复指引。
6. **删除类操作不在 v1 范围**：只允许移动/替换，均保留原件。

## 2. 技术选型（已核实）

| 项 | 结论 | 依据 |
|---|---|---|
| 语言/UI | C# + WinForms，`net48` | 用户指定 |
| 工程格式 | SDK 风格 `.csproj`（`<TargetFramework>net48</TargetFramework>`） | 单工程、无 NuGet 运行时依赖 |
| 构建 | **需要 MSBuild 15+ 或 .NET SDK**；`dotnet build` 可直接产出 net48（需 Windows Desktop targeting pack） | 实测：系统自带 `csc.exe 4.8.9232.0` **仅支持 C# 5**，`MSBuild.exe 4.0` 不支持 SDK 工程 → v1「零 SDK 离线构建」不成立 |
| 本机环境 | `dotnet 10.0.203`、VS 2022、.NET Framework Release `533320` | 实测 |
| 最低系统 | **Win10 1903+ / Win11**（net48 内建） | 1809 自带为 4.7.2，需另装 4.8 运行时 → 兼容性声明已修正 |
| CI | GitHub Actions `windows-2025` | 用户指定 |
| 分发 | **单 EXE 免安装**：单工程单程序集，无外部 DLL 依赖 | net48 不提供 `PublishSingleFile`，但单程序集无需打包 |

> **诚实口径**：单工程、单程序集、无第三方运行时 DLL 时，net48 WinForms 的编译产物天然就是**一个 EXE**（`PublishSingleFile` 是 .NET Core 特性，这里用不上也不需要）。只有将来引入多程序集时才涉及合并工具。体积以实际编译产物为准。

## 3. 分层

```
App (WinForms)
 ├─ Pages     控制台 / 资源管理 / 环境诊断 / 备份恢复 / 操作日志 / 设置
 ├─ ViewModels 只读投影，不含业务判断
Core
 ├─ Diag      探测器集合（22 项，只读）
 ├─ State     期望状态模型 + state.json 读写（缓存/历史）
 ├─ Write     唯一写入口：快照 → staging → 替换 → 校验 → commit
 ├─ Txn       事务记录（journal + 校验和 + 状态机）
 ├─ Backup    恢复备份（完整保真）
 ├─ Report    脱敏诊断报告（不可恢复）
 └─ Log       oplog.jsonl（人读，脱敏）
Infra
 └─ Win32    进程/模块/ACL/DriveInfo 读取封装
```

## 4. 目录与仓库边界

```
box\                      ← Git 仓库根（只有这里进仓库）
 ├─ src\ docs\ tests\
 └─ .gitignore
archive\                  ← 仓库外：内核二进制、旧脚本归档（保真，可执行前手动部署）
private\                  ← 仓库外：账号清单、真实路径映射、敏感备注
data\                     ← 仓库外：state.json、backups\、txn\
logs\                     ← 仓库外：oplog.jsonl、diag-*.log、report\*.md
```

`.gitignore` 只作**兜底**，不作为唯一防线：仓库根内不放置任何运行数据目录。
> 依据：用户决策"只将 box 目录作为 Git 仓库根；archive、private、data、logs 全部在仓库外部；.gitignore 作为额外防护"。

## 5. 备份体系：两套东西，绝不互用

| | **恢复备份** | **脱敏诊断报告** |
|---|---|---|
| 路径 | `data\backups\<对象>\<ts>\` | `logs\report\<ts>.md` |
| 内容 | `payload`（原始字节，完整保真）+ `manifest.json` | 人类可读摘要 + 检测结论 + 结构描述 |
| 是否含敏感值 | 含（原始文件，含账号名与令牌） | **不含**（账号名→`ACCOUNT_A`，路径→占位符） |
| 校验 | `payload` 的 SHA-256 与字节数写入 `manifest`，还原前强制比对 | 无 |
| 能否作为还原来源 | **能**，且是唯一来源 | **绝对不能** |
| 用途 | 回滚、导出、故障恢复 | 送审、贴 GitHub、发给外部 |

**硬规则**：还原流程只接受 `data\backups\` 下的目录且 `manifest` 校验通过；UI 不提供"从报告还原"，代码层面 `Backup.Restore()` 只接受 `BackupRef`（由 `BackupStore` 签发，报告路径无法构造）。
> 修正 v1 第 128 行的矛盾：v1 写"脱敏备份"，那是自相矛盾的词——脱敏必然丢信息，丢信息就无法保证原始哈希一致。

## 6. 事务模型（含恢复失败矩阵）

**记录分离**

| 文件 | 性质 | 内容 | 可见性 |
|---|---|---|---|
| `logs\oplog.jsonl` | 人类操作流水 | 谁在何时做了什么、结果摘要、脱敏 | 可导出、可贴出 |
| `data\txn\<txnid>\plan.json` | 计划 | 步骤清单、目标路径、预期哈希 | 仅本地 |
| `data\txn\<txnid>\journal.jsonl` | 追加式进度 | 每步 before/after 状态、实际哈希、错误码 | 仅本地 |
| `data\txn\<txnid>\checksums.txt` | 完整性 | 上述文件的哈希，防篡改/防截断 | 仅本地 |

**状态机**：`planned → snapshotting → applying → verifying → committed` / `rollback → rolled_back` / `safe_halt`

**恢复流程（每步失败都有出口）**

| 步骤 | 动作 | 失败处理 |
|---|---|---|
| 1 | 校验 `manifest`（payload 哈希 + 字节数 + manifest 自身 checksum） | **拒绝还原**，文案「备份已损坏，不能作为恢复来源」，不提供"强制还原" |
| 2 | 预检：空间 ≥ 2×目标大小、`WriteService` 锁可用、目标目录 ACL 可写（**这一步才验证可写性**） | 中止，磁盘零变化 |
| 3 | 对当前文件做 pre-restore 快照 | 中止，磁盘零变化 |
| 4 | 写入 `*.staging` → 校验 staging 哈希 → `File.Replace(staging, target, *.orig)`（签名 `Replace(source, destination, backup)`：source=新文件，destination=被替换的旧文件） | 删除 staging，磁盘零变化 |
| 5 | 校验结果（VDF 可解析 + 账号数/条目数符合预期） | 回滚：`File.Replace` 从 `*.orig` 恢复 |
| 5a | 若回滚也失败 | **SAFE_HALT**：进入只读锁态，UI 显示 staging / orig / target 三个绝对路径与两条可手工执行的命令，禁一切写操作 |
| 6 | 写 `journal: committed` | 记录失败 → 保留 orig，视为未完成，提示人工确认 |

**崩溃与损坏**

- **恢复过程中再次崩溃**：重启时扫描 `txn\*`，若 `state ∈ {applying, rolling_back}` 且存在 `*.orig`，UI 提供两个显式选项：「从 orig 回滚」「丢弃事务并保留现场」。**默认不自动执行任何一项**。
- **事务记录损坏**（JSON 解析失败 / checksums 不匹配 / journal 被截断）：不猜测、不猜测性修复 → `SAFE_HALT`，展示原始文件路径与前 2 KB 内容，要求人工确认后再解除。
- **备份损坏**：见步骤 1。
- **磁盘写满**：写入前空间检查 + 写入中 `IOException` 视为步骤 4 失败；`*.orig` 必须与目标同卷，避免跨卷替换失败。
- **SAFE_HALT 的解除**：只接受显式确认（输入确认词），解除后仍然只允许读操作，直到用户手动完成还原或选择「放弃」。

## 7. 快照：强制、不可取消

- `WriteService` 的每个写操作都先调 `Snapshot.Take()`；返回失败即 `throw`，操作不进入 applying。
- **UI 不提供"取消快照"复选框**（v1 的架构要求"强制快照"与 UI 允许"跳过快照"矛盾，已统一为强制）。
- 快照对象按粒度分级：单个配置文件 vs 整个 `config\` 目录。切换模式时取目录级（因为涉及多文件一致性）。
- 快照保留策略：最近 10 次 + 手动标记的"里程碑"永久；超出按时间淘汰，但**永不停用"还原前 pre-restore 快照"**。

## 8. 零写入诊断的实现约束

- `Diag` 层不引用 `System.IO.File.Write*`（编译期用代码评审 + 测试断言双保险）。
- 唯一写路径：`Log.Diag` → `logs\diag-<ts>.log`（`%DATA_ROOT%` 内）。
- `S1 可写性` 用 ACL + 只读属性推断，标记 `Inferred`；真实可写性只在步骤 2 的写前预检验证。
- 测试 A28：诊断前后对 `%STEAM_ROOT%` 做 mtime+size 快照 diff，断言 0 变更。

## 9. 环境隔离的局限（不做评分，只列共享项）

这是一份**共享安装目录**，不是隔离环境。共享的 7 项：

1. `steam.exe` 与全部 `bin\` 客户端二进制
2. `config\config.vdf`（账号、令牌、CM 接点、库路径都在里面）
3. `userdata\<accountId>\`（多个账号的本地配置并存）
4. `steamapps\`（appmanifest、depotcache、已装游戏）
5. Windows 用户级状态（注册表 `HKCU\Software\Valve\Steam`、`%LOCALAPPDATA%\Steam`）
6. 系统级共享：Defender 排除项、防火墙规则、代理设置
7. 磁盘配额与文件锁（同时只有一个进程能拿到写入权）

**共享项数量 = 7**，逐条在诊断页展开依据。移除 IsolationScore 的理由：权重无实验依据，百分制会把"配置差异"误读为"隔离程度"。

**真正的隔离至少需要**：独立 Windows 用户账户或独立虚拟机/容器 + 独立 Steam 安装根 + 独立注册表配置单元 + 独立库目录。这是产品外的工程，v1 不做，评估见交付说明。

## 10. 单实例与并发

- 命名互斥体 `Local\SteamToolbox.SingleInstance`（**实测改口径**：`Global\` 需要 `SeCreateGlobalPrivilege`，普通用户持有时可能失败，故使用 `Local\`）；第二个实例直接提示"已在运行"后退出（W1 不做只读并存）。
- `%STEAM_ROOT%` 的写操作在进程内串行；跨进程靠互斥体。
- 异步任务（C2 全量正则、K4 目录比对）在后台线程，结果回主线程合并；取消令牌只在**未进入写阶段**有效。

## 11. 不预埋抽象

v1 明令不做：插件系统、脚本引擎、多后端抽象层、DI 容器、通用"任务编排框架"。每一个都只会让 22 个检测项与 6 个页面变重。
