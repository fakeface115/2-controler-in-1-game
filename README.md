# 多手柄虚拟合并辅助工具 | Gamepad Merger Utility

[![Build and Test](https://github.com/fakeface115/2-controler-in-1-game/actions/workflows/ci.yml/badge.svg)](https://github.com/fakeface115/2-controler-in-1-game/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

基于 **瑞士工业极简风（Analogue OS / Dieter Rams 启发）** 打造的桌面工具，将 2–4 把实体手柄合并为 **1 个虚拟 Xbox 360 控制器**，实现零延迟轮流控场、QTE 救场、键位拆分与观众投票体验。

---

## 核心特性

1. **250Hz 独立高频采集线程 + 60fps 极简 UI 渲染解耦**
   - `MergerRunner` 以 250Hz (`4ms`) 采集 XInput 状态，独立驱动 `ViGEmBus` 虚拟 Xbox 360 手柄。
   - **左栏 2×2 实体手柄检测**：独立显示 `1P`–`4P`（莫兰迪色标 `#3B82F6` / `#E05A47` / `#10B981` / `#D97706`）、设备型号、延迟与电量、实时线框按键与摇杆十字准星。
   - **右栏虚拟输出监视器 & 输入时间流**：实时显示合并输出与输入来源标注（如 `A [1P]`、`RT [2P]`）以及 4 轨道实时脉冲时间轴。
2. **4 种合作控制模式**
   - **剧情热座 (Story Hotseat)**：仅当前控场玩家操作游戏；其余观众按 `A/B/X/Y` 或方向键即可实时投票。
   - **QTE 救场 (QTE Rescue)**：摇杆/扳机归当前控场玩家，`A/B/X/Y` 面向所有已启用玩家透传救场。
   - **键位拆分 (Split-Key)**：拆分左右摇杆、扳机与按键分工（如 `1P: LS + X/Y + LB/LT`，`2P: RS + A/B + RB/RT`）。
   - **自由合并 (Free Merge)**：所有已启用手柄输入合并汇总输出。
3. **交棒控制 (`LB + RB`) & 防连丢保护 & 双脉冲触觉反馈**
   - 当前控场玩家同时按下 `LB + RB` 按轮询顺序移交控制权（`1P → 2P → 3P → 4P → 1P`）。
   - 开启**防连丢保护**后，接棒方需持有满 **3 秒** 且完成至少 **1 次有效按键/摇杆操作** 才允许再次交棒。
   - 交棒瞬间仅向新控场玩家的物理手柄发送轻柔双短震（`80ms 震 → 60ms 停 → 80ms 震`）。
4. **瞬态游戏内悬浮窗 (`OverlayWindow`)**
   - 空闲时 100% 透明不可见，默认**右下角 24px 边距**，鼠标穿透且不抢焦点。
   - 支持**瞬态按键流水**（`1P · A`，最多 5 条，1.5s 渐隐，300ms 連按 `×2` 去重）、**交棒提示**（`控制权 → 2P`）与**观众投票气泡**（`[A] 2P 4P | [B] 3P`，5 秒无操作消失或控场者按 `A/B/X/Y` 立刻清除）。

---

## 全局快捷键

| 快捷键 | 功能 |
| --- | --- |
| `Ctrl + Shift + H` | 显示 / 隐藏悬浮窗 |
| `Ctrl + Shift + L` | 解锁 / 锁定悬浮窗虚线框拖动 |
| `Ctrl + Shift + M` | 暂停 / 恢复手柄合并输出 |
| `LB + RB`（控场手柄） | 移交控制权给下一位玩家 |

---

## 前置驱动

需安装 Nefarius 开源驱动 **ViGEmBus** 与 **HidHide**（点击软件顶部栏 `防抢保护` 按钮可一键检测并提权配置白名单与实体手柄隐藏）：
- ViGEmBus: https://github.com/nefarius/ViGEmBus/releases
- HidHide: https://github.com/nefarius/HidHide/releases
- 或运行 [scripts/install-drivers.bat](scripts/install-drivers.bat)

## 构建与测试 (.NET 9 SDK)
```powershell
dotnet build TwdHotseat.sln -c Release
dotnet test TwdHotseat.sln -c Release --no-build
```
