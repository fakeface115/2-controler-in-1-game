# 双人手柄热座助手 · 2-Controller-in-1 (TwdHotseat)

[![Build and Test](https://github.com/fakeface115/2-controler-in-1-game/actions/workflows/ci.yml/badge.svg)](https://github.com/fakeface115/2-controler-in-1-game/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

> **中文简介** | [English Guide](#english-guide)

专为喜欢**一起坐沙发玩单机剧情/QTE游戏**（如《行尸走肉：终极版》《底特律：变人》《黑相集》等）的玩家打造——界面零技术门槛，**不用懂电脑知识，选好游戏就能直接玩**。

---

## 核心亮点

1. **新手友好的现代游戏主机风界面（WPF）**：
   - 首页只需 3 步：**选游戏 → 晃手柄看实时线条图亮灯 → 选合作玩法**，所有底层设置全部收纳进向导页。
2. **自动检测手柄品牌 + 实时简洁线条图**：
   - 自动识别接入的物理手柄类型（Xbox、PlayStation、Nintendo Switch、八位堂、罗技或通用兼容手柄），不预设假定手柄型号。
   - 内置简洁矢量线条手柄图示：按键高亮、**左右摇杆圆点实时跟着动、LT/RT 扳机实时进度条**，还能按需切换 `Y/X/A/B`、`△/□/×/○`、`X/Y/B/A` 键标。
3. **所见即所得“点线条图 + 按手柄”改按键**：
   - 直接在手柄线条图上点击任意按键，再按下实体手柄上的任意键即可绑定；右键可禁用，支持一键切换 QTE 半边合体模式下每个键归左手 / 右手 / 两人都能按。
4. **多人盲投 + 手机微信/相机扫码投票**：
   - 最多支持 **3 把实体 XInput 手柄** + **内置局域网二维码网页投票**（同 Wi-Fi 下手机扫一扫即刻加入盲投，人数无上限）。
   - 支持**无边框失焦定格**（《行尸走肉》设为无边框窗口后，投票自动定格画面防倒计时焦虑）与多种平票轮流拍板规则。

---

## 首次游玩安装小插件（约 1 分钟）

Windows 原生会让游戏直读 1 号手柄，因此需要以下两个 Nefarius 官方开源驱动（可直接点击软件首页右上角的提示按钮，或运行 [scripts/install-drivers.bat](scripts/install-drivers.bat) 安装）：

1. **ViGEmBus**（生成唯一的虚拟 Xbox 360 手柄）：https://github.com/nefarius/ViGEmBus/releases
2. **HidHide**（对游戏隐藏实体手柄，只放行给本工具）：https://github.com/nefarius/HidHide/releases

装好后在软件首页点一下 **“防抢手柄设置”**，软件会自动把自己加入白名单并打开 HidHide 窗口，在 `Devices` 里把你们的实体手柄打勾并勾选底部 `Enable device hiding` 即可。

---

## 默认快捷操作

| 操作 | 手柄触发（可在界面自定义） | 键盘热键 |
| --- | --- | --- |
| **显示 / 隐藏瞬态悬浮窗** | — | `Ctrl + Shift + H` |
| **解锁 / 锁定悬浮窗位置拖动** | — | `Ctrl + Shift + L` |
| **暂停 / 恢复手柄合并** | — | `Ctrl + Shift + M` |
| **发起 / 取消盲投** | 短按 `Back / View` 键 | `F8` |
| **提前结算当前已投票数** | — | `F6` |
| **切换 轮流带队 ↔ 半边合体 (QTE)** | 同时按下 `L3 + R3` | `F7` |
| **手动换人 / 对调左右半边** | 同时按下 `Start + Back` | `F9` |

---

<a id="english-guide"></a>
## English Guide

**2-Controller-in-1 (TwdHotseat)** is a beginner-friendly WPF couch-coop & party voting launcher for single-player narrative and QTE games (*The Walking Dead: The Telltale Definitive Series*, *Detroit: Become Human*, etc.).

### Key Features
- **Beginner-Friendly Dark Gaming UI**: Clean 4-tab sidebar (`Play`, `Visual Mapper`, `Phone QR Party`, `Wizard & Settings`) hiding technical complexity.
- **Hardware Controller Detection & Live Vector Line-Art Diagram**: Automatically inspects connected HID/XInput controllers (Xbox, PlayStation, Switch, 8BitDo, Logitech, Generic) without hardcoding brands, renders real-time moving analog sticks, trigger fills, and adaptive glyphs (`Y/X/A/B`, `△/□/×/○`, `X/Y/B/A`).
- **Click-on-Diagram Remapping & Split QTE Mode B**: Click any button on the line-art controller and press your physical button to rebind; cycle per-button Mode B ownership (`LeftHalf`, `RightHalf`, `Both`).
- **LAN QR Code Phone Voting**: Zero-admin `TcpListener` server + built-in QR code so extra friends scan and blind-vote from their mobile browser.

### Build & Test (.NET 9 SDK)
```powershell
dotnet build TwdHotseat.sln -c Release
dotnet test TwdHotseat.sln -c Release --no-build
```

### License & Third-Party Notice
- Licensed under the [MIT License](LICENSE).
- Uses [`Nefarius.ViGEm.Client`](https://github.com/nefarius/ViGEm.NET) and [`QRCoder`](https://github.com/codebude/QRCoder); requires external open-source [ViGEmBus](https://github.com/nefarius/ViGEmBus) and [HidHide](https://github.com/nefarius/HidHide) drivers by Nefarius Software Solutions.
