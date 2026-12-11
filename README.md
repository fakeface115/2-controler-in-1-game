# 2-Controller-in-1 (TwdHotseat)

[![Build and Test](https://github.com/fakeface115/2-controler-in-1-game/actions/workflows/ci.yml/badge.svg)](https://github.com/fakeface115/2-controler-in-1-game/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

> **中文简介** | [English Guide](#english-guide)

专为 PC 单人剧情互动与 QTE 游戏（如《行尸走肉：终极版》《底特律：变人》《黑相集》等）打造的**本地多人手柄热座、QTE 半边协同与盲投工具**。  
通过 `ViGEmBus + HidHide` 将多把实体 XInput 手柄隔离并汇聚为 **1 个标准虚拟 Xbox 360 手柄**，同时支持**手机浏览器扫码/打开局域网链接加入多人投票**。

---

## 核心功能

1. **多人盲投（实体手柄 + 手机局域网网页混合）**：
   - 支持 **2~3 把 XInput 手柄** 直接投票，外加内置免管理员权限的局域网 HTTP 投票页（同 Wi-Fi 下手机打开 `http://局域网IP:17890` 即可参与盲投，人数无上限）。
   - 所有人投票前互不可见，投完同时揭晓；支持**多数胜出 + 多人轮流拍板 / 随机 / 主控决断**，也支持 `F6` 提前结算当前票数。
2. **无边框失焦定格（防对话倒计时焦虑）**：
   - 在《行尸走肉：终极版》等游戏的**无边框窗口**模式下，发起盲投时自动切出窗口焦点暂停倒计时（完整保留屏幕选项文字），投完自动切回游戏并替你按下胜出选项。
3. **QTE 模式 B（半边手柄协同与自定义分工）**：
   - 默认 **P1 控制左半边**（左摇杆 / 十字键 / LB / LT / Start），**P2 控制右半边**（右摇杆 / A / B / X / Y / RB / RT），支持一键左右对调；可在 GUI 编辑器里逐键自定义为左/右/双方共用 (`Both`)。
4. **GUI 按手柄直接录键映射 & 多游戏配置档案**：
   - 在 **映射编辑器** 里直接按下实体手柄按键即可重映射按键、录入组合键、设置摇杆互换与 Y 轴反转，并可按不同游戏保存为多套 `.json` 档案。

---

## 前置驱动安装（必装，约 1 分钟）

Windows 原生会让游戏直读 1 号物理手柄，因此需要以下两个 Nefarius 官方开源驱动（不含在本仓库二进制中，请自行从官方发布页或运行 [scripts/install-drivers.bat](scripts/install-drivers.bat) 安装）：

1. **ViGEmBus**（生成唯一的虚拟 Xbox 360 手柄）：https://github.com/nefarius/ViGEmBus/releases
2. **HidHide**（对游戏隐藏物理手柄，只放行给本工具）：https://github.com/nefarius/HidHide/releases

### HidHide 首次配置（3 步）
1. 关闭本工具，打开 **HidHide Configuration Client**。
2. **Applications** 标签页 → 点 `+` 号将 `TwdHotseat.exe` 加入白名单。
3. **Devices** 标签页 → 勾选需要接管的物理手柄（**不要**勾选虚拟 Xbox 手柄）并勾选 **Enable device hiding**。
4. `Win + R` 运行 `joy.cpl` 验证：开启本工具后应只看到 **1 个 Controller (Xbox 360 For Windows)**。

> **关于 4 人以上多手柄说明**：Windows XInput 协议系统级上限为 4 个槽位（含 1 个虚拟手柄），因此最多同时直连 **3 把物理 XInput 手柄**；4 人以上请开启软件内置的**手机局域网投票**，其余人直接用手机浏览器参与盲投。

---

## 默认快捷键

| 操作 | 手柄触发（可在 GUI 自定义） | 键盘热键 |
| --- | --- | --- |
| **发起 / 取消盲投** | 短按 `Back / View` 键 | `F8` |
| **提前结算当前已投票数** | — | `F6` |
| **切换 探索轮换 ↔ QTE 模式 B** | 同时按下 `L3 + R3` | `F7` |
| **手动换人 / 对调模式 B 左右半边** | 同时按下 `Start + Back` | `F9` |
| **显示 / 隐藏悬浮窗** | — | `F10` |

---

<a id="english-guide"></a>
## English Guide

**2-Controller-in-1 (TwdHotseat)** turns single-player narrative and QTE games (like *The Walking Dead: The Telltale Definitive Series*, *Detroit: Become Human*, etc.) into a balanced couch-coop party experience by isolating multiple physical XInput controllers via **ViGEmBus + HidHide** into a single virtual Xbox 360 gamepad, combined with an optional **LAN mobile browser voting server**.

### Highlights
- **Blind Group Voting (Controllers + Mobile Browsers)**: Supports 2–3 physical XInput controllers plus unlimited LAN phone voters (zero-admin `TcpListener` web server on port `17890`). Ties are resolved via rotating tie-breaker, random, or active captain.
- **Borderless Focus-Freeze**: Automatically unfocuses borderless games during voting to pause countdown timers while keeping choices visible on screen, then restores focus and pulses the winning button.
- **QTE Mode B (Split Controller Coop)**: Splits left-half and right-half controls between P1 and P2, with per-button GUI customization (`LeftHalf`, `RightHalf`, or `Both`).
- **Press-to-Capture GUI Remapper & Per-Game Profiles**: Bind buttons, combos, stick swaps, and Y-axis inversions directly by pressing physical controller buttons, saved per game as JSON.

### Build & Test (.NET 9 SDK)
```powershell
dotnet build TwdHotseat.sln -c Release
dotnet test TwdHotseat.sln -c Release --no-build
```

### License & Third-Party Notice
- Licensed under the [MIT License](LICENSE).
- Uses [`Nefarius.ViGEm.Client`](https://github.com/nefarius/ViGEm.NET) and requires the external open-source [ViGEmBus](https://github.com/nefarius/ViGEmBus) and [HidHide](https://github.com/nefarius/HidHide) drivers by Nefarius Software Solutions.
