using TwdHotseat.Core.Engine;
using TwdHotseat.Core.Models;

namespace TwdHotseat.App.UI;

/// <summary>
/// Interactive mapping editor allowing users to press physical controller buttons
/// to customize button remaps, QTE Mode B split ownership, shortcuts, and blind-vote slots.
/// </summary>
public sealed class MappingEditorForm : Form
{
    private enum CaptureTarget
    {
        None,
        RemapButton,
        ComboVoteTrigger,
        ComboModeToggle,
        ComboSwitchTurn,
        VoteSlotInput,
        VoteSlotOutput
    }

    private readonly HotseatConfig _workingCopy;
    private readonly Label _lblLiveBanner;
    private readonly Label _lblCapturePrompt;

    private int _editingPlayerIndex; // 0=P1, 1=P2, 2+=ExtraControllers
    private ComboBox _cmbEditPlayer = null!;
    private CheckBox _chkSwapSticks = null!;
    private CheckBox _chkInvertLY = null!;
    private CheckBox _chkInvertRY = null!;

    private readonly Dictionary<GamepadButtons, Label> _remapValueLabels = [];
    private readonly Dictionary<GamepadButtons, ComboBox> _splitButtonCombos = [];
    private ComboBox _cmbLeftStickOwner = null!;
    private ComboBox _cmbRightStickOwner = null!;
    private ComboBox _cmbLeftTriggerOwner = null!;
    private ComboBox _cmbRightTriggerOwner = null!;

    private Label _lblVoteTriggerVal = null!;
    private Label _lblModeToggleVal = null!;
    private Label _lblSwitchTurnVal = null!;
    private readonly TextBox[] _txtSlotLabels = new TextBox[4];
    private readonly Label[] _lblSlotInputs = new Label[4];
    private readonly Label[] _lblSlotOutputs = new Label[4];

    private CaptureTarget _captureTarget = CaptureTarget.None;
    private GamepadButtons _captureVirtualButton;
    private int _captureSlotIndex;
    private bool _captureAllowEitherPlayer;
    private GamepadButtons _comboAccumulator;
    private GamepadState _prevRawP1;
    private GamepadState _prevRawP2;
    private readonly Dictionary<string, GamepadState> _prevExtraRaw = [];

    public HotseatConfig ResultConfig => _workingCopy;

    public MappingEditorForm(HotseatConfig currentConfig)
    {
        _workingCopy = ProfileStore.Clone(currentConfig);

        Text = "自定义手柄映射 / 模式 B 分工 / 组合键编辑器";
        Size = new Size(740, 650);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(24, 26, 32);
        ForeColor = Color.White;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        KeyPreview = true;

        _lblLiveBanner = new Label
        {
            Location = new Point(16, 12),
            Size = new Size(700, 24),
            ForeColor = Color.FromArgb(130, 225, 255),
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            Text = "实时手柄监听：P1 [未按下]  |  P2 [未按下]"
        };

        _lblCapturePrompt = new Label
        {
            Location = new Point(16, 38),
            Size = new Size(700, 28),
            BackColor = Color.FromArgb(38, 42, 54),
            ForeColor = Color.FromArgb(255, 210, 110),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 0, 0),
            Text = "提示：点击任意【按手柄录入】按钮后，直接按下你实体手柄上的按键即可完成绑定。"
        };

        var tabs = new TabControl
        {
            Location = new Point(16, 74),
            Size = new Size(700, 482)
        };

        tabs.TabPages.Add(BuildRemapTab());
        tabs.TabPages.Add(BuildSplitTab());
        tabs.TabPages.Add(BuildCombosAndVotesTab());

        var btnOk = new Button
        {
            Text = "保存并应用到当前方案",
            Location = new Point(442, 566),
            Size = new Size(168, 36),
            BackColor = Color.FromArgb(46, 130, 86),
            FlatStyle = FlatStyle.Flat,
            DialogResult = DialogResult.OK
        };

        var btnCancel = new Button
        {
            Text = "取消",
            Location = new Point(620, 566),
            Size = new Size(96, 36),
            BackColor = Color.FromArgb(70, 74, 86),
            FlatStyle = FlatStyle.Flat,
            DialogResult = DialogResult.Cancel
        };

        Controls.AddRange([_lblLiveBanner, _lblCapturePrompt, tabs, btnOk, btnCancel]);

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape && _captureTarget != CaptureTarget.None)
            {
                CancelCapture("已取消本次按键录入。");
                e.Handled = true;
            }
        };

        RefreshRemapUi();
        RefreshSplitUi();
        RefreshCombosAndVotesUi();
    }

    /// <summary>
    /// Feeds raw physical controller states from HotseatRunner telemetry so users can bind by pressing buttons.
    /// </summary>
    public void FeedRawTelemetry(
        bool p1Connected,
        bool p2Connected,
        GamepadState rawP1,
        GamepadState rawP2,
        IReadOnlyDictionary<string, GamepadState>? extraRawStates = null)
    {
        if (IsDisposed) return;

        string p1Text = p1Connected
            ? (rawP1.Buttons == GamepadButtons.None ? "空闲" : rawP1.Buttons.ToString())
            : "未连接";
        string p2Text = p2Connected
            ? (rawP2.Buttons == GamepadButtons.None ? "空闲" : rawP2.Buttons.ToString())
            : "未连接";

        string extraText = "";
        if (extraRawStates is not null && extraRawStates.Count > 0)
        {
            extraText = "   |   " + string.Join(" | ", extraRawStates.Select(kv =>
                $"{kv.Key} [{(kv.Value.Buttons == GamepadButtons.None ? "空闲" : kv.Value.Buttons.ToString())}]"));
        }

        _lblLiveBanner.Text = $"实时手柄监听：P1 [{p1Text}]   |   P2 [{p2Text}]{extraText}";

        if (_captureTarget != CaptureTarget.None)
        {
            ProcessCapture(rawP1, rawP2, extraRawStates);
        }

        _prevRawP1 = rawP1;
        _prevRawP2 = rawP2;
        if (extraRawStates is not null)
        {
            foreach (var (id, st) in extraRawStates)
                _prevExtraRaw[id] = st;
        }
    }

    private TabPage BuildRemapTab()
    {
        var page = new TabPage("1. 手柄按键重映射 (按手柄录入)")
        {
            BackColor = Color.FromArgb(28, 31, 38),
            ForeColor = Color.White
        };

        page.Controls.Add(new Label { Text = "选择要编辑的手柄:", Location = new Point(16, 14), Size = new Size(140, 22) });
        _cmbEditPlayer = new ComboBox
        {
            Location = new Point(162, 11),
            Size = new Size(280, 26),
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        _cmbEditPlayer.Items.Add($"玩家 1 ({_workingCopy.P1Name})");
        _cmbEditPlayer.Items.Add($"玩家 2 ({_workingCopy.P2Name})");
        foreach (var extra in _workingCopy.ExtraControllers.Where(e => e.Enabled))
        {
            _cmbEditPlayer.Items.Add($"{extra.Id} ({extra.DisplayName})");
        }
        _cmbEditPlayer.SelectedIndex = 0;
        _cmbEditPlayer.SelectedIndexChanged += (_, _) =>
        {
            if (_cmbEditPlayer.SelectedIndex >= 0)
            {
                _editingPlayerIndex = _cmbEditPlayer.SelectedIndex;
                RefreshRemapUi();
            }
        };

        var btnReset = new Button
        {
            Text = "恢复该玩家默认映射",
            Location = new Point(510, 10),
            Size = new Size(164, 30),
            BackColor = Color.FromArgb(85, 62, 62),
            FlatStyle = FlatStyle.Flat
        };
        btnReset.Click += (_, _) =>
        {
            var remap = CurrentRemap;
            remap.PhysicalToVirtual = GamepadRemapConfig.CreateIdentityMap();
            remap.SwapLeftRightSticks = false;
            remap.InvertLeftStickY = false;
            remap.InvertRightStickY = false;
            RefreshRemapUi();
        };

        _chkSwapSticks = new CheckBox { Text = "左右摇杆互换", Location = new Point(16, 46), Size = new Size(140, 24) };
        _chkInvertLY = new CheckBox { Text = "反转左摇杆 Y 轴", Location = new Point(170, 46), Size = new Size(150, 24) };
        _chkInvertRY = new CheckBox { Text = "反转右摇杆 Y 轴", Location = new Point(334, 46), Size = new Size(150, 24) };

        _chkSwapSticks.CheckedChanged += (_, _) => CurrentRemap.SwapLeftRightSticks = _chkSwapSticks.Checked;
        _chkInvertLY.CheckedChanged += (_, _) => CurrentRemap.InvertLeftStickY = _chkInvertLY.Checked;
        _chkInvertRY.CheckedChanged += (_, _) => CurrentRemap.InvertRightStickY = _chkInvertRY.Checked;

        var scroll = new Panel
        {
            Location = new Point(14, 78),
            Size = new Size(664, 362),
            AutoScroll = true,
            BackColor = Color.FromArgb(22, 24, 30)
        };

        int rowY = 8;
        foreach (var virtualBtn in GamepadRemapConfig.StandardButtons)
        {
            var lblTarget = new Label
            {
                Text = $"虚拟 {FormatButtonName(virtualBtn)}",
                Location = new Point(12, rowY + 4),
                Size = new Size(165, 22),
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold)
            };

            var lblPhysical = new Label
            {
                Location = new Point(188, rowY + 4),
                Size = new Size(195, 22),
                ForeColor = Color.FromArgb(145, 230, 170)
            };
            _remapValueLabels[virtualBtn] = lblPhysical;

            var btnCapture = new Button
            {
                Text = "按手柄录入",
                Location = new Point(396, rowY),
                Size = new Size(138, 28),
                BackColor = Color.FromArgb(54, 86, 128),
                FlatStyle = FlatStyle.Flat
            };
            var capturedTarget = virtualBtn;
            btnCapture.Click += (_, _) => StartButtonCapture(capturedTarget);

            var btnClear = new Button
            {
                Text = "禁用",
                Location = new Point(544, rowY),
                Size = new Size(88, 28),
                BackColor = Color.FromArgb(72, 62, 62),
                FlatStyle = FlatStyle.Flat
            };
            btnClear.Click += (_, _) =>
            {
                CurrentRemap.BindVirtualToPhysical(capturedTarget, GamepadButtons.None);
                RefreshRemapUi();
            };

            scroll.Controls.AddRange([lblTarget, lblPhysical, btnCapture, btnClear]);
            rowY += 34;
        }

        page.Controls.AddRange([_cmbEditPlayer, btnReset, _chkSwapSticks, _chkInvertLY, _chkInvertRY, scroll]);
        return page;
    }

    private TabPage BuildSplitTab()
    {
        var page = new TabPage("2. QTE 模式 B 分工自定义")
        {
            BackColor = Color.FromArgb(28, 31, 38),
            ForeColor = Color.White
        };

        var lblDesc = new Label
        {
            Text = "为每个摇杆/扳机/按键指定在 QTE 模式 B 下归【左半边】、【右半边】还是【双方共用(Both)】：",
            Location = new Point(16, 14),
            Size = new Size(660, 22),
            ForeColor = Color.FromArgb(210, 220, 235)
        };

        var scroll = new Panel
        {
            Location = new Point(16, 44),
            Size = new Size(660, 354),
            AutoScroll = true,
            BackColor = Color.FromArgb(22, 24, 30)
        };

        int rowY = 10;
        _cmbLeftStickOwner = AddSplitRow(scroll, "左摇杆 (Left Stick)", ref rowY, v => _workingCopy.SplitLayout.LeftStickOwner = v);
        _cmbRightStickOwner = AddSplitRow(scroll, "右摇杆 (Right Stick)", ref rowY, v => _workingCopy.SplitLayout.RightStickOwner = v);
        _cmbLeftTriggerOwner = AddSplitRow(scroll, "左扳机 (LT)", ref rowY, v => _workingCopy.SplitLayout.LeftTriggerOwner = v);
        _cmbRightTriggerOwner = AddSplitRow(scroll, "右扳机 (RT)", ref rowY, v => _workingCopy.SplitLayout.RightTriggerOwner = v);

        foreach (var btn in GamepadRemapConfig.StandardButtons)
        {
            var capturedBtn = btn;
            var cmb = AddSplitRow(scroll, FormatButtonName(btn), ref rowY, v =>
            {
                _workingCopy.SplitLayout.ButtonOwners[capturedBtn] = v;
            });
            _splitButtonCombos[btn] = cmb;
        }

        var btnResetSplit = new Button
        {
            Text = "恢复标准左右分工",
            Location = new Point(16, 408),
            Size = new Size(160, 32),
            BackColor = Color.FromArgb(72, 76, 92),
            FlatStyle = FlatStyle.Flat
        };
        btnResetSplit.Click += (_, _) =>
        {
            _workingCopy.SplitLayout = new SplitLayoutConfig();
            RefreshSplitUi();
        };

        var btnShareFace = new Button
        {
            Text = "设 A/B/X/Y 为双方共用 (QTE 抢按)",
            Location = new Point(188, 408),
            Size = new Size(256, 32),
            BackColor = Color.FromArgb(54, 96, 118),
            FlatStyle = FlatStyle.Flat
        };
        btnShareFace.Click += (_, _) =>
        {
            foreach (var b in new[] { GamepadButtons.A, GamepadButtons.B, GamepadButtons.X, GamepadButtons.Y })
                _workingCopy.SplitLayout.ButtonOwners[b] = SplitOwner.Both;
            RefreshSplitUi();
        };

        page.Controls.AddRange([lblDesc, scroll, btnResetSplit, btnShareFace]);
        return page;
    }

    private TabPage BuildCombosAndVotesTab()
    {
        var page = new TabPage("3. 盲投键位 & 快捷键组合录入")
        {
            BackColor = Color.FromArgb(28, 31, 38),
            ForeColor = Color.White
        };

        int y = 16;
        page.Controls.Add(new Label
        {
            Text = "手柄快捷组合键（点击录入后，可在 P1 或 P2 任意手柄按下单键或同时按组合键）：",
            Location = new Point(16, y),
            Size = new Size(650, 22),
            ForeColor = Color.FromArgb(140, 220, 255)
        });
        y += 30;

        _lblVoteTriggerVal = AddComboRow(page, "发起 / 取消盲投:", ref y, () => StartComboCapture(CaptureTarget.ComboVoteTrigger, "请按用于【发起盲投】的按键或组合键..."));
        _lblModeToggleVal = AddComboRow(page, "切换 轮换 ↔ 模式 B:", ref y, () => StartComboCapture(CaptureTarget.ComboModeToggle, "请按用于【切换模式 B】的按键或组合键..."));
        _lblSwitchTurnVal = AddComboRow(page, "手动换人 / 对调左右:", ref y, () => StartComboCapture(CaptureTarget.ComboSwitchTurn, "请按用于【换人/对调】的按键或组合键..."));

        y += 12;
        page.Controls.Add(new Label
        {
            Text = "4 个盲投选项键位适配（可分别绑定“玩家投票按键”与“虚拟手柄最终输出按键”，适配不同游戏）：",
            Location = new Point(16, y),
            Size = new Size(655, 22),
            ForeColor = Color.FromArgb(255, 205, 110)
        });
        y += 30;

        for (int i = 0; i < 4; i++)
        {
            int idx = i;
            var txtLabel = new TextBox
            {
                Location = new Point(16, y + 2),
                Size = new Size(132, 24),
                Text = _workingCopy.VoteSlots[idx].Label
            };
            txtLabel.TextChanged += (_, _) => _workingCopy.VoteSlots[idx].Label = txtLabel.Text;
            _txtSlotLabels[idx] = txtLabel;

            var lblIn = new Label { Location = new Point(158, y + 5), Size = new Size(128, 22), ForeColor = Color.LightGreen };
            var btnIn = new Button
            {
                Text = "录投票键",
                Location = new Point(290, y),
                Size = new Size(105, 28),
                BackColor = Color.FromArgb(54, 86, 128),
                FlatStyle = FlatStyle.Flat
            };
            btnIn.Click += (_, _) => StartVoteSlotCapture(idx, isOutput: false);

            var lblOut = new Label { Location = new Point(408, y + 5), Size = new Size(128, 22), ForeColor = Color.FromArgb(140, 220, 255) };
            var btnOut = new Button
            {
                Text = "录输出键",
                Location = new Point(540, y),
                Size = new Size(105, 28),
                BackColor = Color.FromArgb(84, 72, 128),
                FlatStyle = FlatStyle.Flat
            };
            btnOut.Click += (_, _) => StartVoteSlotCapture(idx, isOutput: true);

            _lblSlotInputs[idx] = lblIn;
            _lblSlotOutputs[idx] = lblOut;

            page.Controls.AddRange([txtLabel, lblIn, btnIn, lblOut, btnOut]);
            y += 38;
        }

        return page;
    }

    private ComboBox AddSplitRow(Panel container, string name, ref int y, Action<SplitOwner> onChanged)
    {
        var lbl = new Label { Text = name, Location = new Point(12, y + 4), Size = new Size(220, 22) };
        var cmb = new ComboBox
        {
            Location = new Point(245, y),
            Size = new Size(240, 26),
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        cmb.Items.AddRange(["左半边 (LeftHalf)", "右半边 (RightHalf)", "双方共用 (Both)"]);
        cmb.SelectedIndexChanged += (_, _) =>
        {
            if (cmb.SelectedIndex >= 0)
                onChanged((SplitOwner)cmb.SelectedIndex);
        };
        container.Controls.AddRange([lbl, cmb]);
        y += 32;
        return cmb;
    }

    private Label AddComboRow(TabPage page, string caption, ref int y, Action onStartCapture)
    {
        var lblCap = new Label { Text = caption, Location = new Point(16, y + 5), Size = new Size(165, 22) };
        var lblVal = new Label
        {
            Location = new Point(190, y + 5),
            Size = new Size(280, 22),
            ForeColor = Color.LightGreen,
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold)
        };
        var btn = new Button
        {
            Text = "按手柄组合键录入",
            Location = new Point(482, y),
            Size = new Size(164, 28),
            BackColor = Color.FromArgb(54, 86, 128),
            FlatStyle = FlatStyle.Flat
        };
        btn.Click += (_, _) => onStartCapture();
        page.Controls.AddRange([lblCap, lblVal, btn]);
        y += 36;
        return lblVal;
    }

    private GamepadRemapConfig CurrentRemap
    {
        get
        {
            if (_editingPlayerIndex == 0) return _workingCopy.P1Remap;
            if (_editingPlayerIndex == 1) return _workingCopy.P2Remap;
            var enabledExtras = _workingCopy.ExtraControllers.Where(e => e.Enabled).ToList();
            int extraIdx = _editingPlayerIndex - 2;
            if (extraIdx >= 0 && extraIdx < enabledExtras.Count)
                return enabledExtras[extraIdx].Remap;
            return _workingCopy.P1Remap;
        }
    }

    private string CurrentEditingPlayerLabel =>
        _cmbEditPlayer.SelectedItem?.ToString() ?? "玩家 1";

    private void StartButtonCapture(GamepadButtons virtualBtn)
    {
        _captureTarget = CaptureTarget.RemapButton;
        _captureVirtualButton = virtualBtn;
        _captureAllowEitherPlayer = false;
        _comboAccumulator = GamepadButtons.None;
        _lblCapturePrompt.Text = $"【等待输入】请按下 {CurrentEditingPlayerLabel} 手柄上的任意键来绑定 [虚拟 {FormatButtonName(virtualBtn)}]（Esc 取消）";
    }

    private void StartComboCapture(CaptureTarget target, string prompt)
    {
        _captureTarget = target;
        _captureAllowEitherPlayer = true;
        _comboAccumulator = GamepadButtons.None;
        _lblCapturePrompt.Text = $"【等待组合键】{prompt}（同时按住再松开即可，Esc 取消）";
    }

    private void StartVoteSlotCapture(int slotIdx, bool isOutput)
    {
        _captureTarget = isOutput ? CaptureTarget.VoteSlotOutput : CaptureTarget.VoteSlotInput;
        _captureSlotIndex = slotIdx;
        _captureAllowEitherPlayer = true;
        _comboAccumulator = GamepadButtons.None;
        string kind = isOutput ? "虚拟输出键" : "投票输入键";
        _lblCapturePrompt.Text = $"【等待输入】请按手柄上的单键来设置 选项 {slotIdx + 1} 的【{kind}】（Esc 取消）";
    }

    private void CancelCapture(string message)
    {
        _captureTarget = CaptureTarget.None;
        _comboAccumulator = GamepadButtons.None;
        _lblCapturePrompt.Text = message;
    }

    private void ProcessCapture(
        GamepadState rawP1,
        GamepadState rawP2,
        IReadOnlyDictionary<string, GamepadState>? extraRawStates)
    {
        if (_captureTarget is CaptureTarget.ComboVoteTrigger or CaptureTarget.ComboModeToggle or CaptureTarget.ComboSwitchTurn)
        {
            var combined = rawP1.Buttons | rawP2.Buttons;
            if (extraRawStates is not null)
            {
                foreach (var st in extraRawStates.Values)
                    combined |= st.Buttons;
            }

            if (combined != GamepadButtons.None)
            {
                _comboAccumulator |= combined;
                _lblCapturePrompt.Text = $"已检测到组合键：[{_comboAccumulator}]，松开手柄按键即确认...";
                return;
            }

            if (_comboAccumulator != GamepadButtons.None)
            {
                var captured = _comboAccumulator;
                switch (_captureTarget)
                {
                    case CaptureTarget.ComboVoteTrigger:
                        _workingCopy.VoteTrigger = VoteTriggerMode.CustomCombo;
                        _workingCopy.VoteTriggerCombo = captured;
                        break;
                    case CaptureTarget.ComboModeToggle:
                        _workingCopy.ModeToggleCombo = captured;
                        break;
                    case CaptureTarget.ComboSwitchTurn:
                        _workingCopy.SwitchTurnCombo = captured;
                        break;
                }
                RefreshCombosAndVotesUi();
                CancelCapture($"绑定成功！已录入组合键 [{captured}]。");
            }
            return;
        }

        // Single button capture
        GamepadButtons? newlyPressed = null;
        if (_captureAllowEitherPlayer)
        {
            newlyPressed = GetFirstNewlyPressed(rawP1, _prevRawP1) ?? GetFirstNewlyPressed(rawP2, _prevRawP2);
            if (!newlyPressed.HasValue && extraRawStates is not null)
            {
                foreach (var (id, st) in extraRawStates)
                {
                    _prevExtraRaw.TryGetValue(id, out var prevEx);
                    newlyPressed = GetFirstNewlyPressed(st, prevEx);
                    if (newlyPressed.HasValue) break;
                }
            }
        }
        else if (_editingPlayerIndex == 0)
        {
            newlyPressed = GetFirstNewlyPressed(rawP1, _prevRawP1);
        }
        else if (_editingPlayerIndex == 1)
        {
            newlyPressed = GetFirstNewlyPressed(rawP2, _prevRawP2);
        }
        else
        {
            var enabledExtras = _workingCopy.ExtraControllers.Where(e => e.Enabled).ToList();
            int extraIdx = _editingPlayerIndex - 2;
            if (extraIdx >= 0 && extraIdx < enabledExtras.Count &&
                extraRawStates is not null &&
                extraRawStates.TryGetValue(enabledExtras[extraIdx].Id, out var curEx))
            {
                _prevExtraRaw.TryGetValue(enabledExtras[extraIdx].Id, out var prevEx);
                newlyPressed = GetFirstNewlyPressed(curEx, prevEx);
            }
        }

        if (!newlyPressed.HasValue)
            return;

        var physicalBtn = newlyPressed.Value;

        if (_captureTarget == CaptureTarget.RemapButton)
        {
            CurrentRemap.BindVirtualToPhysical(_captureVirtualButton, physicalBtn);
            RefreshRemapUi();
            CancelCapture($"已绑定：物理 [{FormatButtonName(physicalBtn)}] -> 虚拟 [{FormatButtonName(_captureVirtualButton)}]。");
        }
        else if (_captureTarget == CaptureTarget.VoteSlotInput)
        {
            _workingCopy.VoteSlots[_captureSlotIndex].InputButton = physicalBtn;
            RefreshCombosAndVotesUi();
            CancelCapture($"选项 {_captureSlotIndex + 1} 投票输入键已设为 [{FormatButtonName(physicalBtn)}]。");
        }
        else if (_captureTarget == CaptureTarget.VoteSlotOutput)
        {
            _workingCopy.VoteSlots[_captureSlotIndex].OutputButton = physicalBtn;
            RefreshCombosAndVotesUi();
            CancelCapture($"选项 {_captureSlotIndex + 1} 虚拟输出键已设为 [{FormatButtonName(physicalBtn)}]。");
        }
    }

    private static GamepadButtons? GetFirstNewlyPressed(GamepadState current, GamepadState prev)
    {
        foreach (var btn in GamepadRemapConfig.StandardButtons)
        {
            if (current.HasButton(btn) && !prev.HasButton(btn))
                return btn;
        }
        return null;
    }

    private void RefreshRemapUi()
    {
        var remap = CurrentRemap;
        _chkSwapSticks.Checked = remap.SwapLeftRightSticks;
        _chkInvertLY.Checked = remap.InvertLeftStickY;
        _chkInvertRY.Checked = remap.InvertRightStickY;

        foreach (var (virtualBtn, lbl) in _remapValueLabels)
        {
            var src = remap.GetPhysicalSourceForVirtual(virtualBtn);
            if (src == GamepadButtons.None)
            {
                lbl.Text = "已禁用 (无绑定)";
                lbl.ForeColor = Color.IndianRed;
            }
            else
            {
                lbl.Text = $"物理 {FormatButtonName(src)}" + (src == virtualBtn ? " (默认)" : " (已改键)");
                lbl.ForeColor = src == virtualBtn ? Color.FromArgb(145, 230, 170) : Color.Gold;
            }
        }
    }

    private void RefreshSplitUi()
    {
        var split = _workingCopy.SplitLayout;
        _cmbLeftStickOwner.SelectedIndex = (int)split.LeftStickOwner;
        _cmbRightStickOwner.SelectedIndex = (int)split.RightStickOwner;
        _cmbLeftTriggerOwner.SelectedIndex = (int)split.LeftTriggerOwner;
        _cmbRightTriggerOwner.SelectedIndex = (int)split.RightTriggerOwner;

        foreach (var (btn, cmb) in _splitButtonCombos)
        {
            var defaultOwner = (InputCombiner.LeftHalfButtons & btn) != 0
                ? SplitOwner.LeftHalf
                : SplitOwner.RightHalf;
            cmb.SelectedIndex = (int)split.ButtonOwners.GetValueOrDefault(btn, defaultOwner);
        }
    }

    private void RefreshCombosAndVotesUi()
    {
        var effectiveVote = _workingCopy.VoteTrigger switch
        {
            VoteTriggerMode.BackButton => GamepadButtons.Back,
            VoteTriggerMode.LbPlusRb => GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder,
            VoteTriggerMode.KeyboardOnly => GamepadButtons.None,
            _ => _workingCopy.VoteTriggerCombo
        };

        _lblVoteTriggerVal.Text = effectiveVote == GamepadButtons.None ? "仅键盘 F8" : effectiveVote.ToString();
        _lblModeToggleVal.Text = _workingCopy.ModeToggleCombo == GamepadButtons.None ? "未绑定" : _workingCopy.ModeToggleCombo.ToString();
        _lblSwitchTurnVal.Text = _workingCopy.SwitchTurnCombo == GamepadButtons.None ? "未绑定" : _workingCopy.SwitchTurnCombo.ToString();

        for (int i = 0; i < 4; i++)
        {
            _txtSlotLabels[i].Text = _workingCopy.VoteSlots[i].Label;
            _lblSlotInputs[i].Text = $"投票按: {FormatButtonName(_workingCopy.VoteSlots[i].InputButton)}";
            _lblSlotOutputs[i].Text = $"输出按: {FormatButtonName(_workingCopy.VoteSlots[i].OutputButton)}";
        }
    }

    private static string FormatButtonName(GamepadButtons btn) => btn switch
    {
        GamepadButtons.LeftShoulder => "LB (左肩键)",
        GamepadButtons.RightShoulder => "RB (右肩键)",
        GamepadButtons.LeftThumb => "L3 (左摇杆按下)",
        GamepadButtons.RightThumb => "R3 (右摇杆按下)",
        GamepadButtons.DPadUp => "十字键 上",
        GamepadButtons.DPadDown => "十字键 下",
        GamepadButtons.DPadLeft => "十字键 左",
        GamepadButtons.DPadRight => "十字键 右",
        _ => btn.ToString()
    };
}
