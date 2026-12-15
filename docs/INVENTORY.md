> **ID**: INV-001
> **性质**: 参考记录（未执行任何移动/删除）
> **状态**: 待确认（§8 三问待用户答复）
> **更新**: 2026-12-15
> **适用范围**: 现有 32 个脚本入口与第三方目录的处置建议、敏感数据清单、目录布局
> **前提**: 现阶段不删不移任何文件；所有处置均为建议
> **依据**: 实测盘点（递归 2 层，2026-12-15 07:39）
> **关联**: [ARCH-001](ARCHITECTURE.md)（仓库边界）

# INVENTORY — 现有文件存废表（v2）

盘点时间：2026-12-15 07:39｜修订：v2（2026-12-15）｜范围：`%TOOLKIT_ROOT%`（递归 2 层，排除 `box\`、`OSTFork\`、`_cr_src\`、`node_modules`、`.git`）
**本文只做盘点与建议，未移动、未删除任何文件。**

> v2 修订：① 目录布局改为「`box\` 是唯一 Git 根，`archive\ private\ data\ logs\` 全在仓库外」；② 纠正 v1 的"备份默认脱敏"——恢复备份必须完整保真，脱敏只用于导出报告；③ 补计数核对；④ 补"谁动过这些文件"的实测线索。

处置代码：`保留`（继续用）｜`归档`（移入仓库外 `archive\`）｜`重写`（能力迁移到 C#，原件留档）｜`入口`（被 EXE 取代后删除）｜`待定`（需用户确认）

**计数核对（实测递归 2 层）：32 个可执行文件 = 12 bat + 11 ps1 + 6 py + 3 lnk**，与 §2–§5 表格条目一致；第三方目录（`OSTFork\`、`HM-STEAM-TOOLS\`、`SteamManifestCache\`、`_cr_src\`）单独成节，不计入 32。

---

## 1. 第三方内核与清单源

| 文件 / 目录 | 大小 | 职责 | 处置 | 理由 |
|---|---|---|---|---|
| `SteamTools.exe` | 17 MB | ST 家族加载器，投放 `XInput1_4.dll` | 归档 | 未部署进 `%STEAM_ROOT%` [实测]，V1.0 不管理内核二进制 |
| `OST-Plus\`（`bin\dwmapi.dll` 146 KB、`winmm.dll` 156 KB、`OpenSteamTool.dll` 1.58 MB、`opensteamtool.toml`） | — | OST 内核与开关模板 | 归档 | 同上；`%STEAM_ROOT%` 侧当前全不在盘 [实测] |
| `OSTFork\` | 630 文件（git） | OST 源码/分支 | 归档（保留 git 历史） | 只读参考，V1.0 不需要 |
| `HM-STEAM-TOOLS\`（含 `Library\manifest` 8 份、`hmluadata\games.json` 10.6 MB、`games_dlc.json` 4.8 MB、`temp\games_appid.json` 21 MB、`open.key` 1 MB） | 大 | 清单下载器 | 保留（原样，不接管） | 你的决策：入库功能暂缓，第三方已够用 |
| `SteamManifestCache\`（`SteamAppImportUI.exe`、`gh.exe` 35 MB、`sailist.bin`、`e_sqlite3.dll`、`SAI.bat`） | 大 | 另一个清单下载器 | 保留 | 同上 |
| `_cr_src\cloudredirect-master\` | — | 第三方项目副本（含 `check-linux64-abi.py`） | 归档 | 与产品无关 |
| `_ostp_src\`、`_ostp_video\`、`_hmst_probe\`、`_pubpet_probe\` | — | 逆向/探针中间产物 | 归档 | 不参与运行 |
| `2291680\`、`酒鬼女神的酒诡\`、`Wallpaper Engine\`、`out\` | — | 数据/导出目录 | 待定 | 用途未明，按你决策「暂不清理」 |

## 2. 胶水脚本（V1.0 要取代的）

| 文件 | 大小 | 实际职责 | 被谁调用 | 写盘 | 处置 |
|---|---|---|---|---|---|
| `Manifest2Lua\switch.ps1` | 21,131 B / 445 行 | 大号/小号-ST/小号-OST 三态迁移；`Move-Item` 13、`Copy-Item` 6、`New-Item` 11、`Start-Process` 4；调用 `lua-fix.ps1` 与 `st_scrub.py` | 4 个 bat | 是（核心） | **重写**（V1.0 核心逻辑来源） |
| `Manifest2Lua\import.ps1` | 9,270 B | 按 `-Backend ost/st/auto` 落 lua + manifest，搬 OST 三件套 | `导入入库.bat`、`web_server.py` | 是 | 重写（V2 入库时再用），V1.0 仅保留其"落点表"知识 |
| `Manifest2Lua\lua-fix.ps1` | 10,480 B | lua 语法归一（两参 `setManifestid`，剔除 `setmanifestmode`） | `switch.ps1` | 是 | 归档（V1.0 不做 lua 转换） |
| `Manifest2Lua\start-steam.ps1` | 4,323 B | 启动前按**账号白名单**决定是否保留 OST | `启动Steam.bat` | 是 | 重写（并入"启动"动作，白名单改为显式配置） |
| `acf2lua.ps1` | 6,393 B | 从 `appmanifest` + `config.vdf` 的 DecryptionKey 反推 lua，支持 `-DryRun` | 手动 | 是 | 归档（V1.0 不做） |
| `Manifest2Lua\st_scrub.py` | 2,222 B | 从 `config.vdf` 删指定 appid（块式 + 扁平式） | `switch.ps1` | 是（改 config.vdf） | **重写**（V1.0 需要，改 C# 结构化删除） |
| `Manifest2Lua\m2l.py` | 8,153 B | 清单库搜索 → 生成 lua（含镜像轮询） | `查一下.bat` | 是 | 归档 |
| `Manifest2Lua\main.py` | 10,187 B | 同上的原始版（仓库列表含已 404 的 `ikun0014/ManifestHub`） | — | 是 | 归档（与 `m2l.py` 重复且已分叉） |
| `Manifest2Lua\dumpdepot.py` | 6,746 B | 走 CM 协议导出 depot key + 官方 manifest | 手动 | 是 | 归档 |
| `Manifest2Lua\web_server.py` | 47,824 B | 8899 面板：`/api/ost/status`、`/api/index`、`/api/manifest/mode`、`/api/import`、`/api/import/files`、`/api/zip`；`POST` 会调 `import.ps1` | `网页版.bat`、`看OST面板.bat` | 是 | 归档（按决策取消日常入口） |

## 3. 诊断脚本

| 文件 | 大小 | 职责 | 缺口 [源码] | 处置 |
|---|---|---|---|---|
| `检查大号干净.ps1` | 3,890 B | 5–6 项自检：注入 DLL、`stplug-in`、两处 `depotcache` 的 `28688*`、`config.vdf` 的 `2868840\|2868841`、暂存快照 | 不查 OST 三件套 / `config\lua` / toml；appid 硬编码 `28688*`；不看进程模块 | **重写**（作为 STATES.md 检测项来源，口径全部重定义） |
| `Manifest2Lua\switch.ps1`（`status` 分支） | — | 状态概览：hooked 判定、lua 计数、manifest 计数、OST 在盘数、暂存区统计 | hooked 只看 DLL 在盘 + 大小 669,288 | 重写 |

## 4. 实验脚本（与产品无关）

| 文件 | 用途 | 处置 |
|---|---|---|
| `scan-token.ps1` | 内存扫描 JWT（内嵌 C# `MemTok`） | 移出产品目录 |
| `scan-elevated.ps1` | RunAs 包装 | 同上 |
| `watch-token.ps1` | 循环采样 steam/UURentEngine | 同上 |
| `watch-rental.ps1` | 租号期间持续采样（内嵌 `MemTok2`） | 同上 |
| `probe-rental.ps1` | 判断当前号能否导出 lua（acf + key + gid 三条件） | 归档（诊断逻辑可作为 V2 参考） |

## 5. 入口（12 bat + 3 lnk）

| 文件 | 内容 | 处置 |
|---|---|---|
| `大号模式.bat` / `小号模式.bat` / `OST小号模式.bat` | `switch.ps1 big\|small\|ost` + `pause` | 入口 → 由 EXE 的 3 个预设取代 |
| `状态.bat` / `切号状态.bat` | 两者**逐字相同**，均 `switch.ps1 status` | 入口（合并为一个页面） |
| `检查大号干净.bat` | `检查大号干净.ps1` | 入口 |
| `导入入库.bat` | `import.ps1 %*`，`chcp 936` | 入口（V2 再恢复） |
| `查一下.bat` | 交互式 `m2l.py` | 入口（V2） |
| `网页版.bat` | 写死 `%USERPROFILE%\AppData\Local\Programs\Python\Python38\python.exe` | 入口（归档） |
| `Manifest2Lua\启动Steam.bat` + `启动Steam.lnk` | `start-steam.ps1` | 入口（并入 EXE"启动"） |
| `Manifest2Lua\看OST面板.bat` | 起 `web_server.py` 并开 8899 | 入口（归档） |
| `SteamManifestCache\SAI.bat` | 启动 ImportUI | 保留（第三方入口） |
| `HM-STEAM-TOOLS.lnk` / `SteamAppImportUI.lnk` | 第三方 GUI | 保留 |

## 6. 敏感数据清单（**不得进仓库**）

| 位置 | 内容 | 风险级别 | 建议 |
|---|---|---|---|
| `%STEAM_ROOT%\config\loginusers.vdf` | 6 个账号：PersonaName + SteamID64 明文 | 高 | 纳入 V1.0 备份对象；不复制进仓库 |
| `%STEAM_ROOT%\config\config.vdf` | 3 条 `RememberedMachineID` 设备令牌（3 条；2 条已过期、1 条有效至 2027-07；键名与值一律不入库） | 高 | **恢复备份必须完整保真（含令牌原文），否则无法保证还原后哈希一致**；仅"导出给别人"的诊断报告才是脱敏的（令牌值替换为 `<REDACTED>`） |
| `%LOCALAPPDATA%\UURent\steam-login-backup\0.bak` | 上号器写的 6 个账号名 + SteamID 备份（1,315 B） | 高 | 租号结束后删除；纳入"敏感文件"提示清单 |
| `logs\rental-token-1..8.txt`、`logs\rental-tokens-20261214-2119.txt` | 完整 JWT 明文（8,723 B） | 高 | 归档到 `private\`，或删除（已确认 web 侧不可用） |
| `logs\token-analysis.md`、`logs\watch-*.log` | 令牌分析结论与采样日志 | 中 | 同上 |
| `logs\elev-scan-*.log` | 提权内存扫描产物 | 中 | 同上 |
| `Manifest2Lua\__pycache__\`、`out\` | 运行产物 | 低 | 加入 `.gitignore` |

## 7. 建议的目录布局（v2：`box\` 是唯一 Git 根）

```
Tool  File\steamtool\           ← 工作根（不是仓库根）
├─ box\                         ← ✅ Git 仓库根，只有这里进仓库
│   ├─ src\SteamToolbox\        # 新代码
│   ├─ docs\                    # 7 份文档（已脱敏）
│   ├─ tests\fixtures\          # 虚构样本（无真实 SteamID / 令牌）
│   ├─ .gitignore               # 兜底，不作唯一防线
│   └─ .github\workflows\       # windows-2025 CI
├─ archive\                     ← ❌ 仓库外：旧脚本 + 内核二进制 + OSTFork 源码
├─ private\                     ← ❌ 仓库外：账号清单、真实路径映射、敏感备注
├─ data\                        ← ❌ 仓库外：state.json、backups\（保真）、txn\
├─ logs\                        ← ❌ 仓库外：oplog.jsonl、diag-*.log、report\*（脱敏）
└─ （第三方目录 HM-STEAM-TOOLS / SteamManifestCache 原样不动）
```

**边界规则**：`box\` 内不得出现 `data/ logs/ private/ archive/` 四个目录，也不得出现任何真实 SteamID、账号名、令牌、个人绝对路径。`archive\` 里的内核二进制与脚本**不进仓库**（既因体积，也因含可执行注入器会被 CI/杀软误伤）。

## 8. 待你确认

1. `2291680\`、`酒鬼女神的酒诡\`、`out\`、`Wallpaper Engine\` 四处用途未知，保持原样还是归档？
2. `logs\` 下 JWT 明文（`rental-token-*.txt`、`rental-tokens-20261214-2119.txt`）是否可直接删除——这些令牌只在 CM LogOn 阶段可用，web 侧已验证不可用。
3. `HM-STEAM-TOOLS` 与 `SteamManifestCache` 是否纳入"设置页可配置的路径"，还是先写死不动。
