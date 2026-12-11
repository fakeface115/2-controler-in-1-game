# 双人手柄热座 & 自定义映射工具 (2-Controller-in-1)

专为 PC Steam 版《行尸走肉：终极版》（并可通过自定义映射适配《底特律：变人》《黑相集》等各类单人剧情/动作游戏）设计的**双手柄本地热座桌面工具**。  
通过 `ViGEmBus + HidHide` 将两把实体 XInput 手柄（如 Xbox 授权手柄 + 通用 XInput 手柄）隔离并汇聚为 **1 个标准虚拟 Xbox 360 手柄**。

---

## 核心功能

1. **GUI 可视化按手柄录键重映射 (`MappingEditorForm`)**：
   - 打开编辑器后实时显示 P1 / P2 当前按下的物理按键。
   - 点击任意虚拟键旁的 **“按手柄录入”**，直接按下你实体手柄上的按键即可完成 1 对 1 重映射（支持禁用某键、左右摇杆互换、Y 轴反转）。
   - 支持 **按手柄组合键录入** 自定义“发起盲投”“切换模式 B”“换人/对调”的快捷键，以及自定义 4 个投票选项的“投票输入键 → 虚拟输出键”。
2. **QTE 模式 B（半边分工自定义）**：
   - 默认 **P1 控制左半边**（左摇杆 / 十字键 / LB / LT / Start），**P2 控制右半边**（右摇杆 / A / B / X / Y / RB / RT），支持一键左右对调。
   - 可在编辑器里为每个摇杆/扳机/按键单独设置归 **左半边 / 右半边 / 双方共用 (`Both`)**，适配不同游戏 QTE 键位。
3. **对话盲投锁 & 无边框失焦定格**：
   - 一键进入盲投，双方各自用自己手柄选择，互相保密，投完同时揭晓。
   - 支持**轮流拍板 / 随机 / 主控决断**三种平票规则。
   - 开启**无边框失焦定格**时，投票瞬间自动切出窗口焦点暂停倒计时（完整保留选项文字），投完自动切回游戏并按下胜出选项。
4. **多游戏配置档案 (`ProfileStore`)**：
   - 内置 3 套预设（《行尸走肉：终极版》《底特律：变人 / 互动电影》《动作 / QTE 双人半边模式》），支持**新建、保存、另存为、删除**，配置自动保存为 JSON。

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

## 默认快捷键 & 手柄组合键（均可在 GUI 中按手柄修改）

| 操作 | 默认手柄触发（任意一方手柄） | 键盘热键 |
| --- | --- | --- |
| **发起 / 取消盲投** | 短按 `Back / View` 键（可自定义录键） | `F8` |
| **切换 探索轮换 ↔ QTE 模式 B** | 同时按下 `L3 + R3`（可自定义录键） | `F7` |
| **手动换人 / 对调模式 B 左右半边** | 同时按下 `Start + Back`（可自定义录键） | `F9` |
| **显示 / 隐藏屏幕悬浮窗** | — | `F10` |

---

## 本地构建与测试

需要 **.NET 9 SDK**（Windows）：

```powershell
# 运行自动化单元测试
dotnet test TwdHotseat.sln -c Release

# 编译桌面应用
dotnet build TwdHotseat.sln -c Release

# 直接运行
dotnet run --project src/TwdHotseat.App/TwdHotseat.App.csproj
```
