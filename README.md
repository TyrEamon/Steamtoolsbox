# SteamToolbox

轻量级 Steam 环境管理器（V1.0 / W1 骨架）。C# WinForms，.NET Framework 4.8，单工程单程序集，编译产物为**一个免安装 EXE**。

## 构建与发布

构建**只在 GitHub Actions（`windows-2025`）上执行**，本地不参与编译。

- 推送到 `main` 或手动 `workflow_dispatch` → 构建 + 自检 + 打包 + SHA-256 → Artifacts 下载
- 打 `v*` 标签 → 额外生成 GitHub Release

产物内容：`SteamToolbox.exe`、`SHA256SUMS.txt`、`BUILD-INFO.txt`。

## 目录

```
box\
├─ .github\workflows\ci.yml       # 构建、自检、脱敏门禁、打包、发布
├─ src\SteamToolbox\              # 主程序（WinForms）
│   ├─ Core\                      # 状态模型、结论算法、脱敏、日志、设置
│   ├─ Data\                      # 虚构样本（W1 UI 驱动数据）
│   └─ UI\                        # 主窗口与 5 个页面
├─ tests\SteamToolbox.SelfTest\   # 零依赖自检（断言失败 → 非 0 退出）
└─ docs\                          # 需求 / 状态 / 架构 / 测试 / UI / 盘点 / 审计
```

## 运行数据位置

- 程序数据根默认 `E:\SteamToolbox`（E 盘存在时），否则回退 `%LOCALAPPDATA%\SteamToolbox`
- 启动配置指针固定放 `%LOCALAPPDATA%\SteamToolbox\settings.ini`，避免 C 盘堆积
- `data\`（快照/备份/事务）、`logs\`（oplog、诊断日志、脱敏报告）全部在仓库外

## W1 边界

W1 只做骨架与只读视图：**不注入、不执行旧脚本、不读写真实 Steam 目录、不接触令牌、不做真实写入与还原**。UI 由 `Data\MockDiagnostics.cs` 的虚构数据驱动。

## 许可与用途

内部工具，未发布。第三方内核二进制不入库。
