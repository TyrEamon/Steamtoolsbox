> **ID**: AUDIT-001
> **性质**: 参考记录（证据级审计）
> **状态**: 已确认（结论均标注 A/B/C 证据等级）
> **更新**: 2026-12-15
> **适用范围**: 本机 Defender 历史检测记录的字段级核对与可/不可下的结论
> **前提**: 只读核查，不改 Defender 任何配置
> **依据**: `Get-MpThreatDetection` / `Get-MpThreat` 原始字段 + Microsoft Learn 枚举文档
> **关联**: 独立审计文档——**不映射到 STATES 的 S1–S3**（S2 = 目标盘剩余空间，与本文件无关）；按 m14645 决定，Defender 历史在 v1 不展示

# DEFENDER-AUDIT — Defender 检测记录核查（修订版 v2）

> 脱敏约定：本文进 Git 仓库，身份与路径均为占位符。`%STEAM_ROOT%` = Steam 安装根；`%TOOL_ROOT%` = 工具目录；`%USERPROFILE%` = 用户目录。
> 证据分级：**[实测]** 本机命令输出 ｜ **[文档]** 厂商文档枚举 ｜ **[推测]** 未验证推断。
> 修订原因：v1 把 `ThreatStatusID 103` 解释为"已隔离"，与 Microsoft 枚举定义相反，已更正。

---

## 1. 枚举定义（依据 Microsoft Learn）

`MSFT_MpThreatDetection.ThreatStatusID` 的官方枚举 [文档]：

`0 Unknown`｜`1 Detected`｜`2 Cleaned`｜`3 Quarantined`｜`4 Removed`｜`5 Allowed`｜`6 Blocked`｜
`101 CleanFailed`(Blocked)｜`102 QuarantineFailed`｜**`103 RemoveFailed`**｜`104 AllowFailed`｜`105 Abandoned`｜`107 BlockedFailed`

`CurrentThreatExecutionStatusID`：`0 Unknown`｜`1 Blocked`｜`2 Allowed`｜`3 Executing`｜`4 NotExecuting`
`DetectionSourceTypeID`：`0 Unknown`｜`1 User`｜`2 System`｜`3 Real-time`｜`4 IOAV`｜`5 NRI`

**结论先行：`103` = RemoveFailed（移除失败），不等于已隔离。v1 该处解释错误，已作废。**

## 2. 原始记录（全字段）[实测]

| 时间 | 威胁 | ThreatID | ThreatStatusID | ErrorCode | ActionSuccess | CleaningActionID | ExecStatus | Source | 资源 |
|---|---|---|---|---|---|---|---|---|---|
| 12-05 21:54:30 | `HackTool:Linux/RedTeamToolkit!AMTB` | 2147981643 | **103 RemoveFailed** | -2142207965 | True | 2 | 1 Blocked | 3 RT | `file: .../dsh-purge/scripts/redteam-setup.sh` |
| 12-09 20:21:57 | `Trojan:Win32/Wacatac.B!ml` | 2147735505 | **103 RemoveFailed** | -2142207965 | True | 2 | 1 Blocked | 3 RT | `file: %STEAM_ROOT%\GreenLuma_2026_x86.dll` |
| 12-09 20:21:58 | `Trojan:Win64/DllInjector!rfn` | 2147977730 | **5 Allowed** | -2142207965 | True | 6 | 1 Blocked | 3 RT | `file: %STEAM_ROOT%\DLLInjector.exe` |
| 12-09 20:42:43 | `Trojan:Win64/DllInjector.BAB!MTB` | 2147969944 | 3 Quarantined | 0 | True | 2 | **3 Executing** | 2 System | `process: pid 40192` |
| 12-09 20:43:52 | 同上 | 2147969944 | 3 Quarantined | 0 | True | 2 | 3 Executing | 2 System | `process: pid 23932` |
| 12-09 20:44:07 | 同上 | 2147969944 | 3 Quarantined | 0 | True | 2 | 3 Executing | 2 System | `process: pid 39604` |
| 12-09 20:48:05 | 同上 | 2147969944 | 3 Quarantined | 0 | True | 2 | 3 Executing | 2 System | `process: pid 27644` |
| 12-09 20:49:55 | 同上 | 2147969944 | 3 Quarantined | 0 | True | 2 | 3 Executing | 2 System | `process: pid 28612` |
| 12-09 20:52:23 | 同上 | 2147969944 | 3 Quarantined | 0 | True | 2 | 3 Executing | 2 System | `process: pid 38512` |
| 12-09 21:02:28 | 同上 | 2147969944 | 3 Quarantined | 0 | True | 2 | 3 Executing | 2 System | `process: pid 38144` |
| 12-14 01:31:26 | `HackTool:Linux/RedTeamToolkit!AMTB` | 2147981643 | 3 Quarantined | 0 | True | 2 | 1 Blocked | 3 RT | 同一 `redteam-setup.sh` |

## 3. 逐项事实

**F1 [实测]** 11 条记录的 `ActionSuccess` 全为 `True`。

**F2 [实测]** 两条 `103 RemoveFailed` 记录同时带 `ThreatStatusErrorCode = -2142207965`、`ActionSuccess = True`、`CleaningActionID = 2`。**状态码与动作结果自相矛盾**，无法从记录判定实际处置结果。

**F3 [实测]** 这两条记录的资源文件（`GreenLuma_2026_x86.dll`、`redteam-setup.sh`）当前**均不存在**于磁盘。**没有记录说明是哪个动作删除了它们**。

**F4 [实测]** `DLLInjector.exe` 的首次检测是 `5 Allowed`（放行），`CleaningActionID=6`。放行发生在此后 7 条进程级检测之前。

**F5 [实测]** 7 条进程记录共享同一 `ThreatID 2147969944`、`DetectionSourceTypeID=2 (System)`、`CurrentThreatExecutionStatusID=3 (Executing)`。

**F6 [实测]** `Get-MpThreat` 中 `Trojan:Win64/DllInjector.BAB!MTB` 的 `DidThreatExecute = True`。其余 8 个威胁为 `False`。

**F7 [实测]** 9 个威胁的 `IsActive` 全为 `False`；实时保护为开；签名版本 `1.465.91.0`（2026-12-14 14:34 更新）。

**F8 [实测]** 排除项读取被拒（非管理员返回 `N/A: Must be an administrator`）。本次**未读取、未修改**任何排除配置。

## 4. 可以下的结论 / 不能下的结论

**可以（有直接证据）**

1. 本机在 12-09 20:42–21:02 期间，有一个被签名 `DllInjector.BAB!MTB` 覆盖的进程族**真实执行过**（`DidThreatExecute=True`，且 7 条记录的执行态为 Executing）。这是本次审计中唯一"已执行"的直接证据。
2. `DLLInjector.exe` 曾被放行（`5 Allowed`）而非被拦截；放行之后才出现上述执行记录，时间顺序一致。
3. 全部威胁当前 `IsActive=False`，且被记录的资源文件现在都不在盘上。
4. 当前 `%STEAM_ROOT%` 下存在一个**未被任何记录覆盖**的注入器文件 `XInput1_4.dll`（669,288 B）[实测]。它既不在威胁清单里，也没有检测记录。
5. `103` 的正确语义是"移除失败"，因此这两条记录**不能**用来证明"已被清理"。

**不能（证据不足，降级为推测）**

6. ~~"7 条记录来自同一个 exe 反复启动"~~ → **[推测]**。可确认的只有：7 个不同 pid、同一 ThreatID、同一执行态。"同一个 exe 文件"没有直接证据（`ProcessName` 字段为空）。
7. ~~"`redteam-setup.sh` 属误报"~~ → **[推测]**。两次命中的是同一路径与同一威胁 ID，说明命中是稳定的；但"误报"需要人审脚本内容才能判定，本文未做该审查。
8. ~~"`IsActive=False` 说明机器安全"~~ → **不成立**。`IsActive` 只表示"当前无待处置的活动威胁对象"，不覆盖：未被签名覆盖的注入器、已执行但已完成处置的进程、非文件型风险。**不得作为整机安全结论。**
9. ~~"GreenLuma 已被隔离"~~ → **不成立**，状态码是移除失败；文件消失的原因未知。

## 5. 未解决问题

| ID | 问题 | 现状 | 影响 |
|---|---|---|---|
| U1 | `103 RemoveFailed` 与 `ActionSuccess=True` 并存，文件又确实消失 | 无解释 | 无法确定"清理是否真的完成" |
| U2 | `ErrorCode -2142207965` 在 103 与 5 两种状态下都出现 | 未解析其含义 | 不能用它区分成功/失败 |
| U3 | `DLLInjector.BAB!MTB` 已执行，但未记录其落地文件与父进程 | 记录里 `ProcessName` 为空 | 无法回溯是由哪个程序拉起的 |
| U4 | `XInput1_4.dll` 未被检出 | 在盘、未加载 | 签名更新后可能被补检，届时 Steam 启动会失败 |
| U5 | 排除项是否存在历史配置 | 非管理员不可读 | 无法判断"未被拦截"是否因为排除项 |

## 6. 处置建议（均未执行）

1. 不改 Defender 配置、不加排除项；产品只做"检测到拦截事件"的提示，不做任何自动处置。
2. 内核二进制（`XInput1_4.dll`、OST 三件套）统一放仓库外的 `archive\`，需要时手动部署。
3. `archive\`、`private\`、`data\`、`logs\` 全部在 Git 仓库之外；`.gitignore` 作为兜底。
4. U1/U2 建议后续用 `Get-WinEvent -LogName "Microsoft-Windows-Windows Defender/Operational"` 交叉核对处置事件 ID（需管理员），本文未执行。
