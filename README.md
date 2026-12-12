<div align="center">

# TWD HUB · 多手柄虚拟合并与剧情热座助手

**把 2–3 把任意实体手柄合并为 1 个虚拟 Xbox 360 控制器，让 Steam 单人剧情游戏秒变“本地多人协作 / 投票整活”！**

[![Build and Test](https://github.com/fakeface115/2-controler-in-1-game/actions/workflows/ci.yml/badge.svg)](https://github.com/fakeface115/2-controler-in-1-game/actions/workflows/ci.yml)
[![.NET 9](https://img.shields.io/badge/.NET-9.0%20WPF-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Windows 10/11](https://img.shields.io/badge/OS-Windows%2010%2F11%20x64-0078D6?logo=windows)](https://github.com/fakeface115/2-controler-in-1-game)
[![License: MIT](https://img.shields.io/badge/License-MIT-10B981.svg)](LICENSE)

[快速上手](#-3-步快速上手) · [核心玩法](#-四大核心玩法模式) · [游戏内悬浮窗](#-灵动岛游戏内悬浮窗) · [快捷键](#-全局快捷键) · [源码构建](#-源码构建与测试)

</div>

---

## 为什么做这个工具？

玩《行尸走肉：终极版》《底特律：变人》《黑相集》这类单人剧情 / QTE 选择游戏时，经常遇到两个痛点：
1. **想和朋友/对象同屏一起玩**：传统只能“你玩一章我玩一章”递手柄，缺少参与感；
2. **多只手柄插电脑游戏直接乱套**：游戏和 Steam 同时识别多把物理手柄，互相抢控、弹窗冲突。

**TWD HUB** 通过 `ViGEmBus` 虚拟出唯一 1 个标准 Xbox 360 手柄输出给游戏，并用 `HidHide` 在底层隐藏物理手柄（防止游戏双识别），让你随时用 **交接棒、硬核锁票、QTE 合力救场** 一起打通单人游戏。

---

## ✨ 核心特性

- **⚡ 250Hz 高频独立采集 + 零阻塞 UI**
  输入采集线程（`4ms` 轮询）与 60fps WPF 界面完全解耦，实时显示 `1P–3P` 线框按键、摇杆坐标、电量与虚拟输出流来源（如 `A [1P]`、`RT [2P]`）。
- **🛡️ 一键防抢独占保护（ViGEmBus + HidHide）**
  自动识别 XInput / HID 物理手柄并排除虚拟总线节点，将本程序加入白名单、对游戏与 Steam 隐藏真实手柄，并附带 `--watchdog` 伴生守护，异常退出自动恢复手柄可见。
- **🎮 四大合作控制模式**
  - **剧情热座（Story Hotseat）**：只有当前控场玩家的操作进游戏；随时 `LB + RB` 顺时针交棒给下一位（含 **3 秒防连丢保护** + 接棒手柄 **双短震动提示**）。
  - **QTE 救场（QTE Rescue）**：移动摇杆与扳机归控场玩家，关键 QTE 时所有玩家的 `A / B / X / Y` 同时透传帮忙连打。
  - **键位拆分（Split-Key）**：半边合体协作（`1P` 管左摇杆/十字键/LB/LT，`2P` 管右摇杆/ABXY/RB/RT）。
  - **自由合并（Free Merge）**：所有已启用手柄输入实时并集输出。
- **🗳️ 硬核锁票 & 建议气泡**
  - **硬核锁票（落子无悔）**：按 `View / Back`（支持 `View+Start` 防误触）全员冻结输入开启投票（支持 **2–5 秒限时** 或 **不限时**），每人锁定后不可反悔（带锁票震动反馈），全员投完提前结算自动按下最高票，**平票支持随机抽取或控场优先**。
  - **观众建议气泡**：观众随时按 `A/B/X/Y` 或方向键在悬浮窗展示建议，控场玩家做出选择后自动清屏。

---

## 🏝️ 灵动岛游戏内悬浮窗

- **默认顶部居中灵动岛**（可选四角停靠或自定义拖拽），**鼠标穿透、永不抢游戏焦点**。
- **自由缩放与细节调节**：支持主界面实时拖动 **75%–180% 整体缩放**、**30%–100% 透明度**、**0–80px 贴边距**、**模式标签开关**、**交棒大横幅开关与停留时长**，边调边预览，配置自动保存到本地。

---

## 🚀 3 步快速上手

1. **安装虚拟手柄驱动（仅首次需要）**
   下载发布包后，右键以管理员身份运行目录里的 `scripts\install-drivers.bat` 安装 **ViGEmBus** 与 **HidHide**（或前往官方 Release 安装），安装后建议重启一次电脑。
2. **插上手柄启动 `TwdHotseat.exe`**
   连接 2–3 把手柄，在「设备总览」确认 `1P / 2P` 正常识别并响应。
3. **开启防抢保护并打开游戏**
   确保「防抢保护」处于开启状态，再打开 Steam / 游戏（游戏内只会出现 1 只虚拟 Xbox 360 手柄，互不抢控）。

---

## ⌨️ 全局快捷键

| 快捷键 | 功能 |
| --- | --- |
| `Ctrl + Shift + H` | 显示 / 隐藏游戏内悬浮窗 |
| `Ctrl + Shift + L` | 解锁 / 锁定悬浮窗位置拖拽框 |
| `Ctrl + Shift + M` | 暂停 / 恢复手柄合并输出 |
| `LB + RB`（控场手柄） | 顺时针移交控制权给下一位已连接玩家 |
| `View + Start`（或设置项） | 开启剧情硬核锁票投票 |

---

## 🛠️ 源码构建与测试

需要 [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)（Windows x64）：

```powershell
dotnet build TwdHotseat.sln -c Release
dotnet test tests\TwdHotseat.Tests\TwdHotseat.Tests.csproj -c Release --no-build
```

打包独立单文件可执行程序：

```powershell
dotnet publish src\TwdHotseat.App\TwdHotseat.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish\TwdHotseat-win-x64
```

---

## 💖 支持作者 / 反馈

如果这个小工具让你和朋友、另一半玩单机剧情游戏更开心，欢迎给仓库点一颗 **Star ⭐**！
遇到兼容问题或想提新功能建议，欢迎在 [Issues](https://github.com/fakeface115/2-controler-in-1-game/issues) 反馈。
