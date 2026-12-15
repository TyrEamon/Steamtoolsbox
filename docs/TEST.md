> **ID**: VERIFY-001
> **性质**: 权威规范
> **状态**: 已确认（用例已核对，尚未执行）
> **更新**: 2026-12-15
> **适用范围**: 38 条验收用例、故障注入矩阵、模拟目录门槛
> **前提**: D 组与写类用例一律在 `tests\fixtures\steam-mock\` 上执行
> **依据**: [SPEC-001](STATES.md) · [ARCH-001](ARCHITECTURE.md)
> **关联**: [REQ-001](PRD.md) · [UI-001](UI.md)
> **验证状态**: `未验证`（用例已定稿，代码未实现）

# TEST — 验证计划（v2）

> 修订要点：① 修正「交替 20 次后与第 1 次比较」的断言错误；② 计数核对为 **22 个检测项 / 9 个 ★ 关键项 / 38 条测试**；③ 补「回滚失败」「恢复中再崩」「记录损坏」「备份损坏」四类故障注入；④ 补诊断零写入的强断言；⑤ 补脱敏与仓库卫生门禁；⑥ 补构建链实测门禁（撤回"零 SDK 离线构建"）。

---

## 1. 计数基线（核对过的真实数字）

| 项 | 数量 | 说明 |
|---|---|---|
| 检测项 | **22** | P1–P3(3) + K1–K4(4) + E1–E3(3) + C1–C6(6) + A1–A3(3) + S1–S3(3) |
| ★ 关键项 | **9** | P1、K1、K2、K3、E1、E2、C1、C2、C4（C5 已移出，见 STATES v2） |
| 测试用例 | **38** | T01–T38，分组见下 |
| 需故障注入 | **11** | T19–T24（6）、T13（快照失败）、T14（空间不足）、T16（校验失败）、T17（回滚失败）、T25（写锁竞争） |

> 断言与数量必须能对着 STATES.md 逐条数出来；数字改动时三份文档（STATES / TEST / UI）同批更新。

## 2. 交替切换测试的正确断言（修正 v1）

**v1 的错误**：写成「A→B 交替 20 次后，与第 1 次的结果比较一致」。
错在两处：第 1 次是**首次建立**（含创建目录、写入初始快照），它不是"稳定态"；且"第 1 次"是可变的中间产物，不是基线。

**v2 断言**：

1. 先跑 `A→B→A` 一轮，使 A 达到**稳定态**，采集基线：`%STEAM_ROOT%` 全量 `(相对路径, size, sha256)` 清单 + 两处 depotcache 条目数 + lua 文件数 → 存 `baselineA.json`。
2. 再交替 `A→B→A→B…` 共 **20 次切换**（= 10 个完整往返），每轮结束记录 `txn` 结果。
3. 最终停在 A，与 `baselineA.json` 做 diff：**文件集合相同、逐文件 sha256 相同、条目数相同**，diff 必须为空集。
4. 同时断言：`data\txn\` 下 20 条事务全部 `committed`；`logs\oplog.jsonl` 新增 20 条；`data\backups\` 快照数 = 20 × 每轮快照数（无遗漏）。
5. 任一 diff 非空 → 失败，并输出差异文件清单。**不允许"容忍少量差异"**。

## 3. 用例表

### A. 诊断只读（5）

| ID | 用例 | 断言 |
|---|---|---|
| T01 | 默认诊断对 `%STEAM_ROOT%` 零写入 | 诊断前后全量 `(path,size,mtime)` diff 为空；`Process Monitor` 过滤 `WriteFile/CreateFile(desired=write)` 结果为空 |
| T02 | 全面诊断零写入 | 同 T01，另加：被测目录内无新增 `*.tmp`/`*.lock`/`*.test` 文件（`Get-ChildItem -Recurse` 排除） |
| T03 | 诊断在只读介质/只读 ACL 目录上仍能完成 | 对 `%STEAM_ROOT%` 施加只读 ACL 后跑全面诊断：不抛 `UnauthorizedAccessException`，相关项落 `Unknown` |
| T04 | 代码层门禁 | `rg "File\.(Write|Append|Create|Delete|Move|Copy)|Directory\.(Create|Delete)" src/Core/Diag` 结果为空 |
| T05 | 诊断日志落在 `%DATA_ROOT%` | `logs\diag-*.log` 生成且路径在 data 根内；`%STEAM_ROOT%` 无新文件 |

### B. 状态模型与结论（7）

| ID | 用例 | 断言 |
|---|---|---|
| T06 | 不存在 ≠ 检测失败 | 删除某 lua 文件 → 该项 `Absent`；把该目录设为拒绝访问 → 该项 `Unknown`，二者 UI 文案与图标不同 |
| T07 | NotApplicable 生效 | 未安装 SteamTools 时 `K2` 判为 `NotApplicable`，不计入"通过/失败"分母 |
| T08 | 完整结论需 9 个 ★ 全 Verified | 构造 8 Verified + 1 Inferred → 结论为 **L2 有条件**，不得 L1 |
| T09 | C5 不再阻断完整结论 | C5 为 `Inferred`（存在性 Verified、有效性 Inferred）时，若 9 个 ★ 全为 Verified → 仍可 L1；且 UI 必须并列显示"有效性未验证" |
| T10 | A2 不得越过 A1 | A1 = `Inferred` 时 A2 强制 `Inferred`；把 A1 改 Verified 后 A2 才可 Verified |
| T11 | 最近登录 ≠ 当前身份 | `loginusers.vdf` 中 `MostRecent=1` 的账号 与 当前进程已登录账号不一致时，UI 显示"当前身份未知"，不采用 MostRecent 作为身份结论 |
| T38 | 完整性 ≠ 符合性 | 构造 9 个 ★ 全 Verified，但 K1=Present（大号 profile 期望 Absent）→ 结论必须为 **L4 偏离**，文案含「发现偏离」，且不得出现「一致」 |

### C. 快照与写事务（7）

| ID | 用例 | 断言 |
|---|---|---|
| T12 | 写前必快照 | 每次写操作前 `data\backups\` 新增目录且 `manifest.json` 校验通过；顺序由 journal 时间戳验证 |
| T13 | 快照失败 → 零变化 | 把 `data\backups\` 设为拒绝写入 → 操作抛错，`%STEAM_ROOT%` diff 为空，oplog 记 `blocked_by_snapshot` |
| T14 | 空间不足 → 零变化 | 用 `fsutil file createnew` 造满剩余空间 → Preflight 中止，UI 提示所需/可用字节数 |
| T15 | staging + Replace 原子性 | 强制在 `File.Replace` 前杀进程 → 重启后 `%STEAM_ROOT%` 为旧版本或新版本之一，**不存在半写文件**；`txn` 状态为 `applying` |
| T16 | 校验失败回滚 | 注入错误 payload（哈希不符）→ 自动回滚，最终哈希 = 操作前 |
| T17 | 回滚失败 → SAFE_HALT | 同时锁住 target 与 orig → 进入 SAFE_HALT：所有写操作被拒、UI 显示 3 条绝对路径 + 2 条手工命令 |
| T18 | 普通日志与事务记录分离 | `logs\oplog.jsonl` 不含完整路径与账号名；`data\txn\*\journal.jsonl` 含 before/after 哈希；两者条目数不必相等 |

### D. 恢复与故障注入（6）

| ID | 用例 | 断言 |
|---|---|---|
| T19 | 备份损坏拒绝还原 | 篡改 `payload` 1 字节 → 拒绝，文案"备份已损坏"，**无强制还原入口** |
| T20 | manifest 自身损坏 | 截断 `manifest.json` → 拒绝，不猜测修复 |
| T21 | 恢复中再崩 | 在步骤 4 后杀进程 → 重启扫描 `txn`，UI 给两个选项（回滚/丢弃并保留现场），**默认不执行** |
| T22 | txn 记录损坏 | 截断 `journal.jsonl` 且 checksums 不符 → SAFE_HALT，展示原始文件前 2 KB，需人工确认解除 |
| T23 | 还原前必做 pre-restore 快照 | 还原一次配置后，`data\backups\` 多一份"还原前"快照，且可反向还原回原状 |
| T24 | 脱敏报告不可作还原来源 | 尝试把 `logs\report\*.md` 交给 `Backup.Restore()` → 类型层面不可构造 `BackupRef`，调用被拒 |

### E. 并发与单实例（3）

| ID | 用例 | 断言 |
|---|---|---|
| T25 | 双实例写互斥 | 启动两个进程同时切换模式 → 只有一个获取互斥体，另一个落只读模式并提示 |
| T26 | 进程内写串行 | 并发触发 10 个写任务 → journal 中无交错步骤，全部串行完成 |
| T27 | 外部进程占用检测 | 手工 `LockFile` 占住 `config.vdf` → 写操作前提示"被 steam.exe 占用"，不尝试强杀 |

### F. 构建与分发（3）

| ID | 用例 | 断言 |
|---|---|---|
| T28 | 云端构建验证 | `windows-2025` 上 `dotnet build -c Release` 成功并产出 net48 EXE（本次唯一编译路径）；本机不参与编译 |
| T29 | 旧 MSBuild 不支持的声明 | 明确记录：`MSBuild.exe 4.0` 构建失败 → 文档不得声称"零 SDK 离线构建"；CI 用 `dotnet build` |
| T30 | 运行时不依赖本机 Python/SDK | 在无 Python、无 .NET SDK 的干净 Win10 1903 上双击运行成功（仅需 net48 运行时，系统自带） |

### G. UI 行为（4）

| ID | 用例 | 断言 |
|---|---|---|
| T31 | 首页 200 ms 内出骨架 | 冷启动到首屏可交互 ≤ 2 s；耗时项全部显示"检测中"而非"通过" |
| T32 | 无取消快照入口 | 全 UI 搜索 `取消快照/跳过快照/Skip snapshot` → 0 命中 |
| T33 | 无隔离度评分 | 全 UI 搜索 `隔离度/IsolationScore/评分/进度条` → 0 命中 |
| T34 | 未知态可读 | 人为让 3 项 `Unknown` → 首页显示"3 项未能确认"，不得显示"环境正常" |

### H. 脱敏与仓库卫生（3）

| ID | 用例 | 断言 |
|---|---|---|
| T35 | 本地私人规则检查（离线，不进 CI） | 开发者机器上用 `private\redaction-patterns.txt` 扫 `box/`，每条 0 命中；该规则文件与内容不入库、不上传 |
| T37 | 云端通用规则检查（CI 必跑） | CI 内联通用正则（SteamID64、`BEGIN PRIVATE KEY`、`eyJ` 令牌前缀、`[A-Z]:\Users\`、`steamRefresh_`）扫 `box/`，0 命中即 fail；**不读取仓库外任何文件** |
| T36 | 运行数据不在仓库 | `box\` 下不存在 `data/ logs/ private/ archive/` 目录；`.gitignore` 覆盖但**不依赖**它 |

### I. 三预设切换执行（模拟目录，4）

| ID | 用例 | 断言 |
|---|---|---|
| T38 | 三预设整份动作表执行 | Main / AltSt / AltOst 各自在建有 `.steamtoolbox-simulation-root` 标记的 mock 上 `Committed`；8 类资产（K1、ST lua、manifest、OST 三件套、OST lua、toml、配置痕迹跳过）按计划落位；`config\config.vdf` 字节与 SHA-256 不变；`plan.json` 记录跳过项 |
| T39 | manifest 只按白名单搬 | 只搬 `depotcache\<appid>_*.manifest` 中被 lua `addappid` 引用者；未被引用的清单原地不动；不整目录移动 `depotcache`；扫描诊断只把"读不懂/越界"当阻断 |
| T40 | 真实模式与未标记目录拒绝 | `simulation=false` → `RejectedRealMode`（在任何读取/快照/写入之前）；去掉模拟标记 → `RejectedSimulationRoot`；两次拒绝后目录树 `(相对路径,size,sha256)` 零变化，且无事务目录残留 |
| T41 | 三预设交替 20 次一致 | 先 `Main→AltSt→Main` 到稳定态采 `baselineA.json`（全量相对路径+大小+SHA-256），再 20 次 `Main/AltSt` 交替；最终停 Main，与基线 diff 为空集；同批 ≥22 条事务 `journal.jsonl` 末态全 `committed` |

## 4. 执行顺序

1. T04 / T29 / T35（静态门禁，最快，先跑）
2. A 组（零写入）→ B 组（状态模型）
3. C 组（快照与事务）→ D 组（故障注入，必须在**模拟目录**上做，不碰真实 `%STEAM_ROOT%`）
4. E / F / G / I 组
5. T28 只在 CI 跑编译；T29 是文档口径断言；T30 在干净 Windows 上双击验证产物

## 5. 模拟目录约定（恢复功能的前置门槛）

- 建 `tests\fixtures\steam-mock\`：含 `config\config.vdf`（虚构账号）、`config\st-plug-in\*.lua`、`depotcache\`、`steamapps\`、`userdata\` 三个账号目录。
- 全部为虚构数据，**不含任何真实 SteamID / 令牌**。
- D 组与 T13–T18 一律在 mock 上跑；真实目录只允许**读**。
- 门槛：D 组 6 条全绿 + T13/T14/T16/T17 全绿，才允许在真实目录做第一次写操作（且需用户当次确认）。

## 6. 未验证项（诚实标注）

| 项 | 状态 | 原因 |
|---|---|---|
| 真实断电（物理断市电） | `待核实` | 只能做进程级 kill 注入，无法模拟掉电；文件系统行为依赖 NTFS 日志 |
| 杀软拦截导致 `File.Replace` 失败 | `待核实` | 不主动制造 AV 拦截；仅做"文件被占用"注入 |
| Win10 1809 实机 | `待核实` | 本机为 Win11；1809 结论来自 net48 支持矩阵，非实测 |
| 大文件（>2 GB）还原耗时 | `未验证` | 当前配置类文件均 < 1 MB；游戏目录不纳入 v1 备份 |
