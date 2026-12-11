using System.Diagnostics;
using TwdHotseat.App.Services;
using TwdHotseat.Core.Models;
using TwdHotseat.Core.Native;
using TwdHotseat.Core.Web;

namespace TwdHotseat.App.UI;

public sealed class MainForm : Form
{
    private readonly ProfileStore _profileStore = new();
    private List<HotseatConfig> _profiles = [];
    private HotseatConfig _config;

    private readonly OverlayForm _overlay = new();
    private readonly HotseatRunner _runner;
    private readonly HashSet<IntPtr> _ownHandles = [];
    private MappingEditorForm? _activeMappingEditor;
    private bool _suppressUiEvents;

    private ComboBox _cmbProfile = null!;
    private Label _lblDrivers = null!;
    private Label _lblViGEm = null!;
    private ComboBox _cmbP1Slot = null!;
    private ComboBox _cmbP2Slot = null!;
    private ComboBox _cmbMode = null!;
    private ComboBox _cmbTrigger = null!;
    private ComboBox _cmbTieBreaker = null!;
    private CheckBox _chkFocusFreeze = null!;
    private NumericUpDown _numAutoRotateVotes = null!;
    private NumericUpDown _numFocusDelay = null!;
    private TextBox _txtProcessHint = null!;

    private CheckBox _chkP3Enabled = null!;
    private ComboBox _cmbP3Slot = null!;
    private TextBox _txtP3Name = null!;
    private CheckBox _chkWebVoting = null!;
    private NumericUpDown _numWebPort = null!;
    private Label _lblWebUrl = null!;

    private Button _btnStartStop = null!;
    private Button _btnToggleOverlay = null!;
    private Button _btnSwapTurn = null!;
    private Button _btnTestVote = null!;
    private Button _btnForceResolve = null!;

    private Label _lblLiveP1 = null!;
    private Label _lblLiveP2 = null!;
    private Label _lblLiveOut = null!;
    private Label _lblLivePhase = null!;

    public MainForm()
    {
        _profiles = _profileStore.LoadAll();
        _config = ProfileStore.Clone(_profiles[0]);

        Text = "多人手柄热座 & 自定义映射控制台 (2-Controller-in-1)";
        ClientSize = new Size(630, 722);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(24, 26, 32);
        ForeColor = Color.White;
        Font = new Font("Microsoft YaHei UI", 9.5f);

        BuildLayout();
        SyncUiFromConfig();

        var reader = new XInputControllerReader();
        var sink = new ViGEmOutputSink();
        _runner = new HotseatRunner(reader, sink, _config);

        _runner.TelemetryUpdated += OnTelemetryUpdated;
        _runner.FocusActionRequested += OnFocusActionRequested;
        _runner.OverlayToggleRequested += OnOverlayToggleRequested;

        Load += (_, _) =>
        {
            _ownHandles.Add(Handle);
            _overlay.Show();
            _ownHandles.Add(_overlay.Handle);
            RefreshDriverDiagnostics();
            _runner.Start();
            UpdateActionButtons();
        };

        FormClosing += (_, _) =>
        {
            _runner.Dispose();
            _overlay.Close();
        };
    }

    private void BuildLayout()
    {
        int y = 10;

        var title = new Label
        {
            Text = "2-Controller-in-1 · 多人热座 / 盲投 / 自定义映射控制台",
            Location = new Point(18, y),
            Size = new Size(594, 24),
            Font = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(110, 215, 255)
        };
        Controls.Add(title);
        y += 28;

        // 0. Profile bar
        var grpProfile = CreateGroupBox("0. 游戏配置档案（按不同游戏分别保存）", 18, y, 594, 58);
        _cmbProfile = new ComboBox
        {
            Location = new Point(14, 22),
            Size = new Size(258, 26),
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        RefreshProfileDropdown();
        _cmbProfile.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents || _cmbProfile.SelectedIndex < 0) return;
            SwitchToProfile(_profiles[_cmbProfile.SelectedIndex]);
        };

        var btnSaveProfile = CreateSmallBtn("保存", 280, 21, 62, Color.FromArgb(46, 120, 82), (_, _) =>
        {
            _profileStore.Save(_config);
            ReloadProfilesKeepingSelection(_config.ProfileName);
            MessageBox.Show(this, $"已保存配置档案：{_config.ProfileName}", "保存成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
        });
        var btnSaveAs = CreateSmallBtn("另存为...", 348, 21, 82, Color.FromArgb(54, 86, 128), (_, _) => SaveAsNewProfile());
        var btnDeleteProfile = CreateSmallBtn("删除", 436, 21, 60, Color.FromArgb(120, 60, 60), (_, _) => DeleteCurrentProfile());
        var btnOpenMapper = CreateSmallBtn("改键/分工...", 502, 21, 82, Color.FromArgb(118, 76, 152), (_, _) => OpenMappingEditor());

        grpProfile.Controls.AddRange([_cmbProfile, btnSaveProfile, btnSaveAs, btnDeleteProfile, btnOpenMapper]);
        Controls.Add(grpProfile);
        y += 64;

        // 1. Driver status box
        var grpDriver = CreateGroupBox("1. 底层驱动检测 (ViGEmBus + HidHide)", 18, y, 594, 78);
        _lblDrivers = new Label { Location = new Point(14, 22), Size = new Size(340, 22), Text = "正在检测驱动..." };
        _lblViGEm = new Label { Location = new Point(14, 46), Size = new Size(340, 24), ForeColor = Color.LightGray };

        var btnOpenHidHide = new Button
        {
            Text = "加白并打开HidHide",
            Location = new Point(362, 22),
            Size = new Size(126, 34),
            BackColor = Color.FromArgb(48, 92, 112),
            FlatStyle = FlatStyle.Flat
        };
        btnOpenHidHide.Click += (_, _) => RegisterWhitelistAndOpenHidHide();

        var btnDriverHelp = new Button
        {
            Text = "配置指南",
            Location = new Point(494, 22),
            Size = new Size(86, 34),
            BackColor = Color.FromArgb(48, 56, 72),
            FlatStyle = FlatStyle.Flat
        };
        btnDriverHelp.Click += (_, _) => ShowDriverHelpDialog();
        grpDriver.Controls.AddRange([_lblDrivers, _lblViGEm, btnOpenHidHide, btnDriverHelp]);
        Controls.Add(grpDriver);
        y += 84;

        // 2. Controller slots & mode
        var grpControl = CreateGroupBox("2. 主力双手柄与热座模式", 18, y, 594, 126);

        grpControl.Controls.Add(new Label { Text = "玩家 1 (Xbox 授权):", Location = new Point(14, 25), Size = new Size(130, 22) });
        _cmbP1Slot = CreateSlotCombo(150, 22);
        grpControl.Controls.Add(new Label { Text = "玩家 2 (通用 XInput):", Location = new Point(308, 25), Size = new Size(140, 22) });
        _cmbP2Slot = CreateSlotCombo(454, 22);

        grpControl.Controls.Add(new Label { Text = "当前玩法模式:", Location = new Point(14, 58), Size = new Size(110, 22) });
        _cmbMode = new ComboBox
        {
            Location = new Point(150, 55),
            Size = new Size(216, 26),
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        _cmbMode.Items.AddRange(["探索轮换 (单人主控防误触)", "QTE 模式 B (左右半边分工)", "双人联合直通 (紧急抢按)"]);
        _cmbMode.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _config.InitialMode = (PlayMode)_cmbMode.SelectedIndex;
            _runner.SetMode(_config.InitialMode);
        };

        _btnSwapTurn = new Button
        {
            Text = "手动换人 / 对调左右 (F9)",
            Location = new Point(382, 54),
            Size = new Size(198, 28),
            BackColor = Color.FromArgb(52, 74, 96),
            FlatStyle = FlatStyle.Flat
        };
        _btnSwapTurn.Click += (_, _) => _runner.SwitchTurnOrSwapHalves();

        var btnCustomMapBig = new Button
        {
            Text = "打开【按手柄录键映射 / 模式 B 分工 / 组合键】编辑器...",
            Location = new Point(14, 90),
            Size = new Size(566, 28),
            BackColor = Color.FromArgb(62, 78, 114),
            FlatStyle = FlatStyle.Flat
        };
        btnCustomMapBig.Click += (_, _) => OpenMappingEditor();

        grpControl.Controls.AddRange([_cmbP1Slot, _cmbP2Slot, _cmbMode, _btnSwapTurn, btnCustomMapBig]);
        Controls.Add(grpControl);
        y += 132;

        // 3. Voting settings
        var grpVote = CreateGroupBox("3. 对话盲投 & 无边框失焦定格设置", 18, y, 594, 142);

        grpVote.Controls.Add(new Label { Text = "盲投触发键:", Location = new Point(14, 25), Size = new Size(92, 22) });
        _cmbTrigger = new ComboBox { Location = new Point(110, 22), Size = new Size(172, 26), DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbTrigger.Items.AddRange(["Back / View 键", "LB + RB 组合键", "仅键盘 F8", "自定义录入组合键"]);
        _cmbTrigger.SelectedIndexChanged += (_, _) => ApplyConfigChanges();

        grpVote.Controls.Add(new Label { Text = "平票决断规则:", Location = new Point(300, 25), Size = new Size(98, 22) });
        _cmbTieBreaker = new ComboBox { Location = new Point(404, 22), Size = new Size(176, 26), DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbTieBreaker.Items.AddRange(["轮流拍板 (最公平)", "随机二选一", "听当前主控队长"]);
        _cmbTieBreaker.SelectedIndexChanged += (_, _) => ApplyConfigChanges();

        _chkFocusFreeze = new CheckBox
        {
            Text = "开启“无边框失焦定格”（投票时自动切出焦点暂停倒计时，投完自动切回按选项）",
            Location = new Point(14, 56),
            Size = new Size(566, 24)
        };
        _chkFocusFreeze.CheckedChanged += (_, _) => ApplyConfigChanges();

        grpVote.Controls.Add(new Label { Text = "每 N 次投票自动轮换:", Location = new Point(14, 89), Size = new Size(146, 22) });
        _numAutoRotateVotes = new NumericUpDown { Location = new Point(162, 86), Size = new Size(58, 26), Minimum = 0, Maximum = 20 };
        _numAutoRotateVotes.ValueChanged += (_, _) => ApplyConfigChanges();

        grpVote.Controls.Add(new Label { Text = "切回延迟(ms):", Location = new Point(234, 89), Size = new Size(92, 22) });
        _numFocusDelay = new NumericUpDown { Location = new Point(328, 86), Size = new Size(66, 26), Minimum = 30, Maximum = 600, Increment = 10 };
        _numFocusDelay.ValueChanged += (_, _) => ApplyConfigChanges();

        grpVote.Controls.Add(new Label { Text = "游戏进程名:", Location = new Point(406, 89), Size = new Size(78, 22) });
        _txtProcessHint = new TextBox { Location = new Point(486, 86), Size = new Size(94, 26) };
        _txtProcessHint.TextChanged += (_, _) => ApplyConfigChanges();

        grpVote.Controls.Add(new Label
        {
            Text = "提示：无边框窗口模式下开启失焦定格可保留选项文字；按键映射可在上方编辑器内修改。",
            Location = new Point(14, 117),
            Size = new Size(566, 20),
            ForeColor = Color.FromArgb(255, 205, 110),
            Font = new Font("Microsoft YaHei UI", 8.5f)
        });

        grpVote.Controls.AddRange([_cmbTrigger, _cmbTieBreaker, _chkFocusFreeze, _numAutoRotateVotes, _numFocusDelay, _txtProcessHint]);
        Controls.Add(grpVote);
        y += 148;

        // 4. Multi-player voting extension (Extra P3 controller + LAN Phone Voting)
        var grpMulti = CreateGroupBox("4. 多人投票扩展（第 3 把手柄 + 手机局域网投票）", 18, y, 594, 102);

        _chkP3Enabled = new CheckBox { Text = "启用第 3 把 XInput 手柄 (P3)", Location = new Point(14, 24), Size = new Size(216, 24) };
        _chkP3Enabled.CheckedChanged += (_, _) => ApplyConfigChanges();

        _cmbP3Slot = CreateSlotCombo(236, 22);
        grpMulti.Controls.Add(new Label { Text = "P3 昵称:", Location = new Point(372, 25), Size = new Size(64, 22) });
        _txtP3Name = new TextBox { Location = new Point(440, 22), Size = new Size(140, 26), Text = "玩家 3" };
        _txtP3Name.TextChanged += (_, _) => ApplyConfigChanges();

        _chkWebVoting = new CheckBox { Text = "开启手机局域网投票", Location = new Point(14, 58), Size = new Size(165, 24) };
        _chkWebVoting.CheckedChanged += (_, _) => ApplyConfigChanges();

        grpMulti.Controls.Add(new Label { Text = "端口:", Location = new Point(182, 60), Size = new Size(42, 22) });
        _numWebPort = new NumericUpDown { Location = new Point(226, 57), Size = new Size(68, 26), Minimum = 1024, Maximum = 65535, Value = 17890 };
        _numWebPort.ValueChanged += (_, _) => ApplyConfigChanges();

        _lblWebUrl = new Label
        {
            Location = new Point(300, 61),
            Size = new Size(162, 20),
            ForeColor = Color.FromArgb(130, 225, 255),
            Text = "http://..."
        };

        var btnCopyUrl = CreateSmallBtn("复制", 464, 56, 52, Color.FromArgb(54, 86, 128), (_, _) =>
        {
            var urls = WebVoteServer.GetLanUrls(_runner.WebBoundPort > 0 ? _runner.WebBoundPort : (int)_numWebPort.Value);
            Clipboard.SetText(urls[0]);
            MessageBox.Show(this, $"已复制手机投票链接：\n{urls[0]}\n\n同一 Wi-Fi 下手机浏览器打开即可投票！", "已复制", MessageBoxButtons.OK, MessageBoxIcon.Information);
        });

        var btnClearWeb = CreateSmallBtn("清访客", 522, 56, 58, Color.FromArgb(95, 65, 65), (_, _) => _runner.ClearWebVoters());

        grpMulti.Controls.AddRange([_chkP3Enabled, _cmbP3Slot, _txtP3Name, _chkWebVoting, _numWebPort, _lblWebUrl, btnCopyUrl, btnClearWeb]);
        Controls.Add(grpMulti);
        y += 108;

        // 5. Live telemetry & actions
        var grpLive = CreateGroupBox("5. 实时输入监测", 18, y, 594, 94);
        _lblLiveP1 = new Label { Location = new Point(14, 22), Size = new Size(276, 20), Text = "P1: 检测中..." };
        _lblLiveP2 = new Label { Location = new Point(302, 22), Size = new Size(278, 20), Text = "P2: 检测中..." };
        _lblLiveOut = new Label { Location = new Point(14, 44), Size = new Size(566, 20), ForeColor = Color.FromArgb(140, 225, 255), Text = "虚拟 1P 输出: 待机" };
        _lblLivePhase = new Label { Location = new Point(14, 66), Size = new Size(566, 20), ForeColor = Color.FromArgb(255, 205, 110), Text = "状态: 等待运行" };
        grpLive.Controls.AddRange([_lblLiveP1, _lblLiveP2, _lblLiveOut, _lblLivePhase]);
        Controls.Add(grpLive);
        y += 102;

        _btnStartStop = new Button
        {
            Text = "停止热座",
            Location = new Point(18, y),
            Size = new Size(108, 36),
            BackColor = Color.FromArgb(52, 125, 85),
            FlatStyle = FlatStyle.Flat
        };
        _btnStartStop.Click += (_, _) =>
        {
            if (_runner.IsRunning) _runner.Stop();
            else _runner.Start();
            UpdateActionButtons();
        };

        _btnToggleOverlay = new Button
        {
            Text = "隐藏悬浮窗 (F10)",
            Location = new Point(134, y),
            Size = new Size(124, 36),
            BackColor = Color.FromArgb(60, 68, 86),
            FlatStyle = FlatStyle.Flat
        };
        _btnToggleOverlay.Click += (_, _) => ToggleOverlay();

        _btnTestVote = new Button
        {
            Text = "发起/取消盲投 (F8)",
            Location = new Point(266, y),
            Size = new Size(134, 36),
            BackColor = Color.FromArgb(105, 65, 145),
            FlatStyle = FlatStyle.Flat
        };
        _btnTestVote.Click += (_, _) => _runner.TriggerBlindVote();

        _btnForceResolve = new Button
        {
            Text = "立即结算 (F6)",
            Location = new Point(408, y),
            Size = new Size(110, 36),
            BackColor = Color.FromArgb(145, 96, 40),
            FlatStyle = FlatStyle.Flat
        };
        _btnForceResolve.Click += (_, _) => _runner.ForceResolveVote();

        var btnRefreshDrivers = new Button
        {
            Text = "重检驱动",
            Location = new Point(526, y),
            Size = new Size(86, 36),
            BackColor = Color.FromArgb(55, 60, 72),
            FlatStyle = FlatStyle.Flat
        };
        btnRefreshDrivers.Click += (_, _) => RefreshDriverDiagnostics();

        Controls.AddRange([_btnStartStop, _btnToggleOverlay, _btnTestVote, _btnForceResolve, btnRefreshDrivers]);
    }

    private Button CreateSmallBtn(string text, int x, int y, int w, Color back, EventHandler onClick)
    {
        var btn = new Button
        {
            Text = text,
            Location = new Point(x, y),
            Size = new Size(w, 26),
            BackColor = back,
            FlatStyle = FlatStyle.Flat
        };
        btn.Click += onClick;
        return btn;
    }

    private ComboBox CreateSlotCombo(int x, int y)
    {
        var cmb = new ComboBox { Location = new Point(x, y), Size = new Size(124, 26), DropDownStyle = ComboBoxStyle.DropDownList };
        cmb.Items.AddRange(["XInput 槽位 0", "XInput 槽位 1", "XInput 槽位 2", "XInput 槽位 3"]);
        cmb.SelectedIndexChanged += (_, _) => ApplyConfigChanges();
        return cmb;
    }

    private GroupBox CreateGroupBox(string text, int x, int y, int w, int h)
    {
        return new GroupBox
        {
            Text = text,
            Location = new Point(x, y),
            Size = new Size(w, h),
            ForeColor = Color.FromArgb(200, 215, 235)
        };
    }

    private void RefreshProfileDropdown(string? selectName = null)
    {
        _suppressUiEvents = true;
        _cmbProfile.Items.Clear();
        foreach (var p in _profiles)
            _cmbProfile.Items.Add(p.ProfileName);

        int idx = 0;
        if (!string.IsNullOrEmpty(selectName))
        {
            int found = _profiles.FindIndex(p => p.ProfileName == selectName);
            if (found >= 0) idx = found;
        }
        if (_cmbProfile.Items.Count > 0)
            _cmbProfile.SelectedIndex = idx;
        _suppressUiEvents = false;
    }

    private void ReloadProfilesKeepingSelection(string name)
    {
        _profiles = _profileStore.LoadAll();
        RefreshProfileDropdown(name);
    }

    private void SwitchToProfile(HotseatConfig selected)
    {
        _config = ProfileStore.Clone(selected);
        SyncUiFromConfig();
        _runner.UpdateConfig(_config);
        _runner.SetMode(_config.InitialMode);
    }

    private void SaveAsNewProfile()
    {
        string? name = PromptInputDialog("另存为游戏配置档案", "请输入新档案名称（例如：奇异人生 / 双人成行）：", _config.ProfileName + " - 自定义");
        if (string.IsNullOrWhiteSpace(name)) return;

        _config.ProfileName = name.Trim();
        _profileStore.Save(_config);
        ReloadProfilesKeepingSelection(_config.ProfileName);
    }

    private void DeleteCurrentProfile()
    {
        if (_profiles.Count <= 1)
        {
            MessageBox.Show(this, "至少需要保留 1 个配置档案。", "无法删除", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (MessageBox.Show(this, $"确定删除配置档案【{_config.ProfileName}】吗？", "确认删除", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        _profileStore.Delete(_config.ProfileName);
        _profiles = _profileStore.LoadAll();
        RefreshProfileDropdown();
        SwitchToProfile(_profiles[0]);
    }

    private void OpenMappingEditor()
    {
        using var editor = new MappingEditorForm(_config);
        _activeMappingEditor = editor;
        try
        {
            if (editor.ShowDialog(this) == DialogResult.OK)
            {
                _config = ProfileStore.Clone(editor.ResultConfig);
                SyncUiFromConfig();
                _runner.UpdateConfig(_config);
            }
        }
        finally
        {
            _activeMappingEditor = null;
        }
    }

    private ExtraControllerConfig EnsureP3Config()
    {
        var p3 = _config.ExtraControllers.FirstOrDefault(e => e.Id == "P3");
        if (p3 is null)
        {
            p3 = new ExtraControllerConfig { Id = "P3", DisplayName = "玩家 3", Enabled = false, XInputSlot = 2 };
            _config.ExtraControllers.Add(p3);
        }
        return p3;
    }

    private void SyncUiFromConfig()
    {
        _suppressUiEvents = true;
        _cmbP1Slot.SelectedIndex = Math.Clamp(_config.P1Slot, 0, 3);
        _cmbP2Slot.SelectedIndex = Math.Clamp(_config.P2Slot, 0, 3);
        _cmbMode.SelectedIndex = (int)_config.InitialMode;
        _cmbTrigger.SelectedIndex = (int)_config.VoteTrigger;
        _cmbTieBreaker.SelectedIndex = (int)_config.TieBreaker;
        _chkFocusFreeze.Checked = _config.BorderlessFocusFreeze;
        _numAutoRotateVotes.Value = Math.Clamp(_config.AutoRotateEveryNVotes, 0, 20);
        _numFocusDelay.Value = Math.Clamp(_config.FocusRestoreDelayMs, 30, 600);
        _txtProcessHint.Text = _config.TargetProcessHint;

        var p3 = EnsureP3Config();
        _chkP3Enabled.Checked = p3.Enabled;
        _cmbP3Slot.SelectedIndex = Math.Clamp(p3.XInputSlot, 0, 3);
        _txtP3Name.Text = p3.DisplayName;

        _chkWebVoting.Checked = _config.EnableWebVoting;
        _numWebPort.Value = Math.Clamp(_config.WebVotePort, 1024, 65535);
        _suppressUiEvents = false;
    }

    private void ApplyConfigChanges()
    {
        if (_suppressUiEvents || _cmbP1Slot is null || _cmbP2Slot is null) return;

        _config.P1Slot = _cmbP1Slot.SelectedIndex;
        _config.P2Slot = _cmbP2Slot.SelectedIndex;
        _config.VoteTrigger = (VoteTriggerMode)_cmbTrigger.SelectedIndex;
        _config.TieBreaker = (TieBreakerRule)_cmbTieBreaker.SelectedIndex;
        _config.BorderlessFocusFreeze = _chkFocusFreeze.Checked;
        _config.AutoRotateEveryNVotes = (int)_numAutoRotateVotes.Value;
        _config.FocusRestoreDelayMs = (int)_numFocusDelay.Value;
        _config.TargetProcessHint = _txtProcessHint.Text.Trim();

        var p3 = EnsureP3Config();
        p3.Enabled = _chkP3Enabled.Checked;
        p3.XInputSlot = _cmbP3Slot.SelectedIndex;
        p3.DisplayName = string.IsNullOrWhiteSpace(_txtP3Name.Text) ? "玩家 3" : _txtP3Name.Text.Trim();

        _config.EnableWebVoting = _chkWebVoting.Checked;
        _config.WebVotePort = (int)_numWebPort.Value;

        _runner.UpdateConfig(_config);
    }

    private void RefreshDriverDiagnostics()
    {
        var report = DriverDetector.Detect();
        _lblDrivers.Text = $"ViGEmBus: {(report.ViGEmBusInstalled ? "已安装 ✓" : "未检测到 ✗")}   |   " +
                           $"HidHide: {(report.HidHideInstalled ? "已安装 ✓" : "未检测到 ✗")}";
        _lblDrivers.ForeColor = report.AllReady ? Color.LightGreen : Color.FromArgb(255, 190, 95);
        _lblViGEm.Text = _runner.Sink.StatusText;
    }

    private void OnTelemetryUpdated(LiveTelemetry t)
    {
        if (IsDisposed) return;
        try
        {
            BeginInvoke(() =>
            {
                _lblLiveP1.Text = t.P1Connected
                    ? $"P1(槽{_config.P1Slot}): {FormatState(t.P1Raw)}"
                    : $"P1(槽{_config.P1Slot}): 未连接";
                _lblLiveP2.Text = t.P2Connected
                    ? $"P2(槽{_config.P2Slot}): {FormatState(t.P2Raw)}"
                    : $"P2(槽{_config.P2Slot}): 未连接";
                _lblLiveOut.Text = $"虚拟 1P 输出: {FormatState(t.VirtualOutput)}";
                _lblLivePhase.Text = $"状态: {t.Snapshot.StatusMessage} (参与:{t.Snapshot.Voters.Count}人 | 已完成:{t.Snapshot.CompletedVotes})";
                _lblWebUrl.Text = t.WebServerText;

                if (_cmbMode.SelectedIndex != (int)t.Snapshot.Mode)
                {
                    _suppressUiEvents = true;
                    _cmbMode.SelectedIndex = (int)t.Snapshot.Mode;
                    _suppressUiEvents = false;
                }

                _overlay.ApplySnapshot(t.Snapshot, t.P1Connected, t.P2Connected);
                _activeMappingEditor?.FeedRawTelemetry(t.P1Connected, t.P2Connected, t.P1Raw, t.P2Raw, t.ExtraRawStates);
            });
        }
        catch (ObjectDisposedException) { }
    }

    private void OnFocusActionRequested(FocusAction action)
    {
        if (IsDisposed) return;
        try
        {
            BeginInvoke(() =>
            {
                if (action == FocusAction.StealFocusForVote)
                {
                    _runner.CaptureGameWindowBeforeFocusSteal(_ownHandles);
                    if (!_overlay.Visible) _overlay.Show();
                    _overlay.SetFocusableForVoteFreeze(true);
                    _runner.FocusWindowHandle(_overlay.Handle);
                }
                else if (action == FocusAction.RestoreGameFocus)
                {
                    _overlay.SetFocusableForVoteFreeze(false);
                    _runner.RestoreGameWindowFocus();
                }
            });
        }
        catch (ObjectDisposedException) { }
    }

    private void OnOverlayToggleRequested()
    {
        if (IsDisposed) return;
        try { BeginInvoke(ToggleOverlay); } catch (ObjectDisposedException) { }
    }

    private void ToggleOverlay()
    {
        if (_overlay.Visible) _overlay.Hide();
        else _overlay.Show();
        _btnToggleOverlay.Text = _overlay.Visible ? "隐藏悬浮窗 (F10)" : "显示悬浮窗 (F10)";
    }

    private void UpdateActionButtons()
    {
        _btnStartStop.Text = _runner.IsRunning ? "停止热座" : "启动热座";
        _btnStartStop.BackColor = _runner.IsRunning ? Color.FromArgb(52, 125, 85) : Color.FromArgb(145, 65, 65);
    }

    private static string FormatState(GamepadState s)
    {
        string btns = s.Buttons == GamepadButtons.None ? "无按键" : s.Buttons.ToString();
        return $"[{btns}] LX:{s.LeftThumbX} LY:{s.LeftThumbY} RX:{s.RightThumbX}";
    }

    private static string? PromptInputDialog(string title, string prompt, string defaultValue)
    {
        using var dlg = new Form
        {
            Text = title,
            Size = new Size(420, 165),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Color.FromArgb(28, 31, 38),
            ForeColor = Color.White
        };

        var lbl = new Label { Text = prompt, Location = new Point(16, 16), Size = new Size(375, 22) };
        var txt = new TextBox { Text = defaultValue, Location = new Point(16, 44), Size = new Size(372, 26) };
        var ok = new Button { Text = "确定", DialogResult = DialogResult.OK, Location = new Point(220, 84), Size = new Size(80, 30), BackColor = Color.FromArgb(46, 125, 85), FlatStyle = FlatStyle.Flat };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Location = new Point(308, 84), Size = new Size(80, 30), BackColor = Color.FromArgb(72, 75, 86), FlatStyle = FlatStyle.Flat };
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;
        dlg.Controls.AddRange([lbl, txt, ok, cancel]);

        return dlg.ShowDialog() == DialogResult.OK ? txt.Text : null;
    }

    private void RegisterWhitelistAndOpenHidHide()
    {
        var report = DriverDetector.Detect();
        if (!report.HidHideInstalled)
        {
            ShowDriverHelpDialog();
            return;
        }

        string exeCandidate = Path.Combine(AppContext.BaseDirectory, "TwdHotseat.exe");
        string exePath = File.Exists(exeCandidate)
            ? exeCandidate
            : (Environment.ProcessPath ?? exeCandidate);

        if (!string.IsNullOrEmpty(report.HidHideCliPath) && File.Exists(exePath))
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = report.HidHideCliPath,
                    Arguments = $"--app-reg \"{exePath}\"",
                    UseShellExecute = true,
                    CreateNoWindow = true
                });
                proc?.WaitForExit(3000);
            }
            catch
            {
                // Fallback to manual selection in HidHideClient GUI
            }
        }

        if (!string.IsNullOrEmpty(report.HidHideClientPath))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = report.HidHideClientPath,
                    UseShellExecute = true
                });
                return;
            }
            catch
            {
                // Fall through to guide dialog
            }
        }

        ShowDriverHelpDialog();
    }

    private void ShowDriverHelpDialog()
    {
        const string guide =
            "完整双手柄隔离需要安装两个 Nefarius 官方开源驱动：\n\n" +
            "1. ViGEmBus（虚拟 Xbox 360 手柄驱动）：\n" +
            "   https://github.com/nefarius/ViGEmBus/releases\n\n" +
            "2. HidHide（隐藏物理手柄防游戏直读）：\n" +
            "   https://github.com/nefarius/HidHide/releases\n\n" +
            "HidHide 配置 3 步：\n" +
            "① 先关闭本工具，打开 HidHide Configuration Client；\n" +
            "② 在 Applications 标签点 + 号，把本程序 TwdHotseat.exe 加入白名单；\n" +
            "③ 在 Devices 标签勾选两把物理手柄并开启 Enable device hiding。\n\n" +
            "注：Windows XInput 系统上限为 4 个槽位（含 1 个虚拟手柄），最多同时接 3 把物理 XInput 手柄；4 人以上请配合【手机局域网投票】！";

        MessageBox.Show(this, guide, "ViGEmBus + HidHide 安装配置指南", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
