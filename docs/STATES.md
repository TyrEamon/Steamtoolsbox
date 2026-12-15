> **ID**: SPEC-001
> **性质**: 权威规范
> **状态**: 已确认
> **更新**: 2026-12-15
> **适用范围**: 22 个检测项的三轴模型、9 个 ★ 关键项、四级结论算法
> **前提**: 允许重定义判定口径，不承诺与旧 `检查大号干净.ps1` 输出兼容
> **依据**: [REQ-001](PRD.md) · [DEF-001](DEFENDER-AUDIT.md)
> **关联**: [ARCH-001](ARCHITECTURE.md) · [TEST-001](TEST.md)
> **冲突裁决**: 检测项的定义与计数以本文为唯一来源

# STATES — 状态模型与诊断项定义（v2）

> 修订要点：① 结论分级改为可成立的规则（C5 不再阻塞完整结论）；② 检测结果与证据可信度**分离建模**；③ 新增 `NotApplicable` 与 `Pending`，区分"不存在"与"检测失败"；④ 诊断全程**零写入**；⑤ A1/A2 明确 Inferred 上限。

---

## 1. 三个轴，互不推导

| 轴 | 取值 | 含义 |
|---|---|---|
| 适用性 Applicability | `Applicable` / `NotApplicable` | 该检查的**前提**是否成立。`NotApplicable` = 前提不成立且属正常（例：Steam 未运行 → "模块是否已加载"不适用） |
| 结果 Result | `Present` / `Absent` / `Unknown` / `Pending` | 事实。`Unknown` = **探测失败**；`Pending` = 尚未执行 |
| 证据 Evidence | `Verified` / `Inferred` / `Unknown` | 这条结果**怎么来的**：直接观测 / 间接推断 / 无依据 |

三条硬规则：

1. **Result 与 Evidence 不得互相赋值。** `Absent` 不等于 `Verified`；`Present` 也可能是 `Inferred`（例：路径不存在而推出"未部署"）。
2. **`NotApplicable` 不是失败，`Unknown` 不是正常。** UI 上 `NotApplicable` 用灰色 `—`，`Unknown` 用黄色 `?`，`Pending` 用转圈，三者视觉与文案都不同。
3. **`Unknown` / `Pending` 永不折算成"通过"。** 任何汇总数字都必须含"未确认"计数。

## 2. 检查完整性 × 期望符合性（两个独立维度）

**v3 修正**：v2 的 L1 只要求"证据充分（Verified）"，而 `Verified` 只说明**这条事实看得见**，不说明**结果符合预期**。`K1 = Present`（注入器在盘）在大号 profile 下是缺陷，可它同样是 `Verified`。因此新增派生字段 `Conformance`，并把结论拆成两个独立维度。

### 2.1 Conformance（派生，非第四条观测轴）

| 条件 | Conformance |
|---|---|
| Applicability = `NotApplicable` | `未判定` |
| Result ∈ {`Unknown`, `Pending`} | `未判定` |
| Result ∈ {`Present`, `Absent`} 且 = 该项 `Expected` | `符合` |
| Result ∈ {`Present`, `Absent`} 且 ≠ 该项 `Expected` | `偏离` |

`Expected` 来自 `state.json` 的**期望 profile**（大号 / 小号-ST / 小号-OST），是变量不是常量；profile 未知时全部 `未判定`，并被计为"未能判定"。

### 2.2 完整性（只看 Applicable 的 9 个 ★）

- `Complete`：9 项全部有确定 Result（`Present`/`Absent`）
- `Partial`：存在 `Unknown` 或 `Pending`

### 2.3 结论分级（两个维度共同决定，互不替代）

设 K = 9 个 ★ 项。

| 级别 | 成立条件 | 文案 |
|---|---|---|
| **L1 完整** | 完整性 `Complete` + 所有 K 项 `Conformance=符合` + Evidence 全 `Verified` | 「与期望一致：已核对 N 项，M 项不适用」 |
| **L2 有条件** | 完整性 `Complete` + 所有 K 项 `符合` + 至少一项 Evidence `Inferred` | 「与期望一致；其中 X 项为推断，非直接观测」 |
| **L3 不完整** | 完整性 `Partial` 且尚无 `偏离` | 「无法判定：X 项未能检测」＋ 原因列表 |
| **L4 偏离** | 任一 K 项 `Conformance=偏离`（可与 L3 并存） | 「发现偏离 X 项：K1 注入器在盘、…」；若同时有 Partial，追加「另有 Y 项未能检测」 |
| **禁止** | 任何情况下不输出「安全」「干净」「不会被封」这类整体性判断 | — |

优先级：**L4 > L3 > L2 > L1**。一旦存在偏离，结论行不得出现"一致""通过"字样；一旦存在 `Unknown`/`Pending`，同样不得出现。UI 必须同时显示"完整性"和"符合性"两个词（见 UI.md §2）。

`NotApplicable` 的 K 项**不阻塞** L1，但必须在结论下一行列出「未验证：E1/E2（Steam 未运行）」，且该行不能计入"符合"。

## 3. 22 个诊断项（六维）

### D1 进程与环境（P）
| ID | 项 | ★ | 判定方法 | Result | Evidence 上限 |
|---|---|---|---|---|---|
| P1 | Steam 主进程运行状态 | ★ | `Get-Process steam` + `StartTime` | Present/Absent | Verified |
| P2 | 启动命令行（是否带调试口/注入参数） | | `Win32_Process.CommandLine` | Present/Absent | Verified |
| P3 | 客户端类型（原生 / SteamTools 启动器） | | 进程名 + 模块列表 | Present/Absent | Verified |

### D2 内核二进制（K）
| ID | 项 | ★ | 判定方法 | Result | Evidence 上限 |
|---|---|---|---|---|---|
| K1 | 根目录注入器 `XInput1_4.dll` | ★ | `FileInfo` 存在性 + 大小 | Present/Absent | Verified |
| K2 | OST 三件套（`bin\dwmapi.dll` / `winmm.dll` / `OpenSteamTool.dll`） | ★ | 三路径逐一存在性 | Present/Absent | Verified |
| K3 | `opensteamtool.toml` / `.off` 配对状态 | ★ | 两路径存在性 → 配置态枚举 | Present/Absent | Verified |
| K4 | 其它注入器（目录内未登记的 `*.dll` 偏离基线） | | 与基线清单比对文件名集合 | Present/Absent | Verified |

### D3 加载态（E）
| ID | 项 | ★ | 判定方法 | Result | Evidence 上限 |
|---|---|---|---|---|---|
| E1 | Steam 进程已加载模块的来源路径 | ★ | `Process.Modules` → 路径集合，与期望根比对 | Present/Absent | Verified（Steam 运行时）／NotApplicable（未运行） |
| E2 | **期望状态 vs 实际加载**是否一致 | ★ | E1 的路径集合 vs 期望根 | Present/Absent | Verified（依赖 E1） |
| E3 | 加载模块的签名/哈希一致性 | | 仅当 E1 可得时取 `FileVersionInfo` + 大小 | Present/Absent/Unknown | Inferred |

### D4 配置与痕迹（C）
| ID | 项 | ★ | 判定方法 | Result | Evidence 上限 |
|---|---|---|---|---|---|
| C1 | `config.vdf` 可解析（VDF 语法） | ★ | 只读流式解析，不写回 | Present(Ok)/Absent(损坏) | Verified |
| C2 | 注入痕迹（`2868840\|2868841` 等 ID 命中） | ★ | 正则扫描字符串，剔除历史键 | Present/Absent | Verified |
| C3 | `config\st-plug-in` 条目数 | | 目录枚举计数 | Present(0)/Absent(>0) | Verified |
| C4 | `loginusers.vdf` 账号记录数 | ★ | 解析 + 计数 | Present(>0)/Absent(0 或缺失) | Verified |
| C5 | 设备令牌记录（`RememberedMachineID`） | | 存在性 + 逐条解 payload 取 `exp` | Present/Absent | 存在性 **Verified**；有效性 **Inferred**（需网络） |
| C6 | `userdata` 下 accountId 目录数 | | 目录枚举计数 | Present(>0) | Verified |

> **C5 从关键项移出**（原 v1 死锁根源）。它被拆成两个字段：`存在性` 可 Verified，`有效性` 只能 Inferred。因此它不再阻塞 L1。

### D5 账号态（A）
| ID | 项 | ★ | 判定方法 | Result | Evidence 上限 |
|---|---|---|---|---|---|
| A1 | 当前登录身份（SteamID / 账号名） | | 从 `loginusers.vdf` 的 `MostRecent` + `Timestamp` 读 | Present/Absent | **Inferred**（无法证明当前会话就是它） |
| A2 | 当前身份 vs `state.json` 期望是否一致 | | A1 的结果 vs 期望值 | Present/Absent | **Inferred**（跟随 A1 上限） |
| A3 | 最近登录时间 | | `Timestamp` → 本地时间 | Present | Verified |

> **A1 不得升级为 Verified**：文件里的"最近一次登录记录"是**历史**，不是**当前会话身份**。A2 因此继承 Inferred，不允许无条件升级。
> **A3 是历史事实，可用，但不能用来回答"现在登录的是谁"。**

### D6 落盘安全（S）
| ID | 项 | ★ | 判定方法 | Result | Evidence 上限 |
|---|---|---|---|---|---|
| S1 | 落点目录存在性 + 可写性判定 | | ACL 读取 + 只读属性。**不创建任何测试文件** | Present/Absent | **Inferred** |
| S2 | 目标盘剩余空间 | | `DriveInfo.AvailableFreeSpace` | 数值 | Verified |
| S3 | 备份暂存区条目数与占用 | | 目录枚举 + 求和 | 数值 | Verified |

> **S1 改法**：v1 用"写测试文件再删"验证可写性——违反零写入。改为 ACL/属性推断，Evidence 记为 `Inferred`；**真实可写性只在写操作 Preflight（备份/切换/还原）时验证**，那是写动作，不属于诊断。

**计数校验：3 + 4 + 3 + 6 + 3 + 3 = 22 项；其中 ★ 关键项 9 项。**

## 4. 零写入不变量（默认诊断与全面诊断都适用）

- 「默认诊断」与「全面诊断」的差别**只有覆盖范围**（是否含 C5/C6/E3/K4），不含"是否写盘"。
- 全程只调用读操作：`File.Open(Read)`、目录枚举、`Process.Modules`、注册表读取。
- 不得创建临时文件、不得创建锁文件、不得改 mtime、不得写 `state.json`（诊断结果只进内存与日志文件，日志在仓库外）。
- 唯一允许写的路径：`%DATA_ROOT%\logs\diag-<ts>.log`。
- 违反此不变量视为**缺陷**，由 TEST.md 的 A28 断言强制。

## 5. 检测结果如何被消费

- 首屏只显示：4 行摘要（账号态 / 内核态 / 加载态 / 结论级别）+ 一句结论 + 未确认计数。
- `state.json` 只承载**期望状态**与**历史记录**；UI 绝不把 `state.json` 的值当"实际状态"显示，必须以本次探测结果为准。二者不一致时显示「期望 ≠ 实际」并给差异明细。
- 耗时项（C2 全量正则、K4 目录比对）异步执行，先出 `Pending`，完成后就地更新，不刷新整页。

## 6. 与 v1 的差异

| 改动 | v1 | v2 |
|---|---|---|
| 结论规则 | 要求所有关键项 Verified，而 C5 最高只能 Inferred → **完整结论永远不成立** | C5 移出关键项；K = 9 项均可 Verified |
| A2 | Verified | Inferred（跟随 A1） |
| 状态词 | 存在/不存在/无法检测 | 增加 `NotApplicable`（不适用）与 `Pending`（检测中），`Unknown` 专指探测失败 |
| 评分 | IsolationScore 百分制 + 进度条 | **删除**。改为共享项计数（7 项）+ 逐条依据 |
| 可写性 | 写测试文件 | ACL 推断，零写入 |
