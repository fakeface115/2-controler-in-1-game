# 《行尸走肉：终极版》双手柄热座 & 盲投工具 (2-Controller-in-1)

专为 PC Steam 版《行尸走肉：终极版》（以及其他单人剧情/QTE 游戏）设计的**双手柄本地热座辅助工具**。  
通过 `ViGEmBus + HidHide` 将两把实体 XInput 手柄（如 Xbox 授权手柄 + 通用 XInput 手柄）隔离并汇聚为 **1 个标准虚拟 Xbox 360 手柄**，实现：

- **对话盲投锁**：一键进入盲投，双方各自用自己手柄按 `Y / X / A / B`（互相保密，投完同时揭晓），支持**轮流拍板 / 随机 / 主控决断**三种平票规则。
- **无边框失焦定格（防倒计时焦虑）**：将游戏设为“无边框窗口”模式时，开启盲投会自动临时切出窗口焦点冻结画面并保留选项文字，投完自动切回游戏并按下胜出选项。
- **QTE 模式 B（半边手柄协同）**：一键切换左右分工——默认 **P1 控制左半边**（左摇杆 / 十字键 / LB / LT / Start），**P2 控制右半边**（右摇杆 / A / B / X / Y / RB / RT），支持一键左右对调。
- **探索轮换防误触**：自由探索期只响应当前主控玩家的手柄，支持每 N 次投票自动轮换主控与短震动提醒。

---

## 前置驱动安装（必装，约 1 分钟）

因为两把实体手柄均为 XInput，Windows 默认会让 1 号实体手柄直接被游戏读取，必须安装以下两个 Nefarius 官方开源驱动：

1. **ViGEmBus**（生成唯一的虚拟 Xbox 360 手柄）：  
   https://github.com/nefarius/ViGEmBus/releases
2. **HidHide**（对游戏隐藏两把实体手柄，只放行给本工具）：  
   https://github.com/nefarius/HidHide/releases

### HidHide 配置步骤（只需配一次）
1. 先确保本工具处于关闭状态，打开 **HidHide Configuration Client**。
2. 切换到 **Applications** 标签页，点击 `+` 号，把本程序 `TwdHotseat.exe` 加入白名单。
3. 切换到 **Devices** 标签页，勾选你的**两把物理手柄**（不要勾选虚拟 Xbox 手柄），并勾选底部的 **Enable device hiding**。
4. 按 `Win + R` 输入 `joy.cpl` 检查：未开本工具时应看到 0 个手柄；开启本工具后应看到 **1 个 Controller (Xbox 360 For Windows)**。

---

## 默认快捷键 & 手柄组合键

| 操作 | 手柄触发（任意一方手柄） | 键盘热键 |
| --- | --- | --- |
| **发起 / 取消盲投** | 短按 `Back / View` 键（可在界面改 `LB+RB`） | `F8` |
| **切换 探索轮换 ↔ QTE 模式 B** | 同时按下 `L3 + R3`（左右摇杆下压） | `F7` |
| **手动换人 / 对调模式 B 左右半边** | 同时按下 `Start + Back` | `F9` |
| **显示 / 隐藏屏幕悬浮窗** | — | `F10` |

---

## 本地构建与测试

需要 **.NET 9 SDK**（Windows）：

```powershell
# 运行自动化单元测试
dotnet test

# 编译桌面应用
dotnet build src/TwdHotseat.App/TwdHotseat.App.csproj -c Release

# 直接运行
dotnet run --project src/TwdHotseat.App/TwdHotseat.App.csproj
```
