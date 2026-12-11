using System.Diagnostics;
using TwdHotseat.App.Services;
using TwdHotseat.Core.Models;
using TwdHotseat.Core.Native;

namespace TwdHotseat.App.UI;

public sealed class MainForm : Form
{
    private readonly HotseatConfig _config = new();
    private readonly OverlayForm _overlay = new();
    private readonly HotseatRunner _runner;
    private readonly HashSet<IntPtr> _ownHandles = [];
    private bool _suppressUiEvents;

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

    private Button _btnStartStop = null!;
    private Button _btnToggleOverlay = null!;
    private Button _btnSwapTurn = null!;
    private Button _btnTestVote = null!;

    private Label _lblLiveP1 = null!;
    private Label _lblLiveP2 = null!;
    private Label _lblLiveOut = null!;
    private Label _lblLivePhase = null!;

    public MainForm()
    {
        Text = "行尸走肉 双手柄热座控制台 (2-Controller-in-1)";
        Size = new Size(640, 620);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(24, 26, 32);
        ForeColor = Color.White;
        Font = new Font("Microsoft YaHei UI", 9.5f);

        BuildLayout();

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
        int y = 14;

        var title = new Label
        {
            Text = "行尸走肉：终极版 · 双手柄盲投 & QTE 模式 B 工具",
            Location = new Point(18, y),
            Size = new Size(590, 26),
            Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold),
            ForeColor = Color.FromArgb(110, 215, 255)
        };
        Controls.Add(title);
        y += 34;

        // Driver status box
        var grpDriver = CreateGroupBox("1. 底层驱动检测 (Nefarius ViGEmBus + HidHide)", 18, y, 588, 92);
        _lblDrivers = new Label { Location = new Point(14, 24), Size = new Size(410, 24), Text = "正在检测驱动..." };
        _lblViGEm = new Label { Location = new Point(14, 50), Size = new Size(410, 28), ForeColor = Color.LightGray };

        var btnDriverHelp = new Button
        {
            Text = "打开驱动安装说明",
            Location = new Point(438, 30),
            Size = new Size(134, 34),
            BackColor = Color.FromArgb(48, 56, 72),
            FlatStyle = FlatStyle.Flat
        };
        btnDriverHelp.Click += (_, _) => ShowDriverHelpDialog();
        grpDriver.Controls.AddRange([_lblDrivers, _lblViGEm, btnDriverHelp]);
        Controls.Add(grpDriver);
        y += 102;

        // Controller slots & mode
        var grpControl = CreateGroupBox("2. 手柄槽位与热座模式", 18, y, 588, 126);

        grpControl.Controls.Add(new Label { Text = "玩家 1 (Xbox 授权):", Location = new Point(14, 28), Size = new Size(130, 22) });
        _cmbP1Slot = CreateSlotCombo(150, 25, 0);
        grpControl.Controls.Add(new Label { Text = "玩家 2 (通用 XInput):", Location = new Point(304, 28), Size = new Size(140, 22) });
        _cmbP2Slot = CreateSlotCombo(450, 25, 1);

        grpControl.Controls.Add(new Label { Text = "当前玩法模式:", Location = new Point(14, 64), Size = new Size(110, 22) });
        _cmbMode = new ComboBox
        {
            Location = new Point(150, 61),
            Size = new Size(210, 26),
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        _cmbMode.Items.AddRange(["探索轮换 (单人主控防误触)", "QTE 模式 B (左右半边分工)", "双人联合直通 (紧急抢按)"]);
        _cmbMode.SelectedIndex = 0;
        _cmbMode.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUiEvents) return;
            _runner.SetMode((PlayMode)_cmbMode.SelectedIndex);
        };

        _btnSwapTurn = new Button
        {
            Text = "手动换人 / 对调左右 (F9)",
            Location = new Point(378, 59),
            Size = new Size(194, 30),
            BackColor = Color.FromArgb(52, 74, 96),
            FlatStyle = FlatStyle.Flat
        };
        _btnSwapTurn.Click += (_, _) => _runner.SwitchTurnOrSwapHalves();

        var lblSplitDesc = new Label
        {
            Text = "模式 B 说明：左半边=左摇杆/十字键/LB/LT/Start；右半边=右摇杆/A/B/X/Y/RB/RT",
            Location = new Point(14, 96),
            Size = new Size(560, 20),
            ForeColor = Color.FromArgb(180, 190, 205),
            Font = new Font("Microsoft YaHei UI", 8.5f)
        };

        grpControl.Controls.AddRange([_cmbP1Slot, _cmbP2Slot, _cmbMode, _btnSwapTurn, lblSplitDesc]);
        Controls.Add(grpControl);
        y += 136;

        // Voting settings
        var grpVote = CreateGroupBox("3. 对话盲投 & 无边框失焦定格设置", 18, y, 588, 152);

        grpVote.Controls.Add(new Label { Text = "盲投触发键:", Location = new Point(14, 28), Size = new Size(92, 22) });
        _cmbTrigger = new ComboBox { Location = new Point(110, 25), Size = new Size(165, 26), DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbTrigger.Items.AddRange(["Back / View 键 (推荐)", "LB + RB 组合键", "仅键盘 F8"]);
        _cmbTrigger.SelectedIndex = 0;
        _cmbTrigger.SelectedIndexChanged += (_, _) => ApplyConfigChanges();

        grpVote.Controls.Add(new Label { Text = "平票决断规则:", Location = new Point(296, 28), Size = new Size(98, 22) });
        _cmbTieBreaker = new ComboBox { Location = new Point(400, 25), Size = new Size(172, 26), DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbTieBreaker.Items.AddRange(["轮流拍板 (最公平)", "随机二选一", "听当前主控队长"]);
        _cmbTieBreaker.SelectedIndex = 0;
        _cmbTieBreaker.SelectedIndexChanged += (_, _) => ApplyConfigChanges();

        _chkFocusFreeze = new CheckBox
        {
            Text = "开启“无边框失焦定格”（投票时自动切出焦点暂停倒计时，投完自动切回按选项）",
            Location = new Point(14, 62),
            Size = new Size(560, 24),
            Checked = true
        };
        _chkFocusFreeze.CheckedChanged += (_, _) => ApplyConfigChanges();

        grpVote.Controls.Add(new Label { Text = "每 N 次投票自动轮换:", Location = new Point(14, 96), Size = new Size(146, 22) });
        _numAutoRotateVotes = new NumericUpDown { Location = new Point(162, 93), Size = new Size(58, 26), Minimum = 0, Maximum = 20, Value = 2 };
        _numAutoRotateVotes.ValueChanged += (_, _) => ApplyConfigChanges();

        grpVote.Controls.Add(new Label { Text = "切回延迟(ms):", Location = new Point(234, 96), Size = new Size(92, 22) });
        _numFocusDelay = new NumericUpDown { Location = new Point(328, 93), Size = new Size(66, 26), Minimum = 30, Maximum = 600, Increment = 10, Value = 130 };
        _numFocusDelay.ValueChanged += (_, _) => ApplyConfigChanges();

        grpVote.Controls.Add(new Label { Text = "游戏进程名:", Location = new Point(406, 96), Size = new Size(78, 22) });
        _txtProcessHint = new TextBox { Location = new Point(486, 93), Size = new Size(86, 26), Text = "WDC" };
        _txtProcessHint.TextChanged += (_, _) => ApplyConfigChanges();

        grpVote.Controls.Add(new Label
        {
            Text = "提示：请把《行尸走肉：终极版》设为“无边框窗口”模式，失焦定格即可完整保留选项文字。",
            Location = new Point(14, 124),
            Size = new Size(560, 20),
            ForeColor = Color.FromArgb(255, 205, 110),
            Font = new Font("Microsoft YaHei UI", 8.5f)
        });

        grpVote.Controls.AddRange([_cmbTrigger, _cmbTieBreaker, _chkFocusFreeze, _numAutoRotateVotes, _numFocusDelay, _txtProcessHint]);
        Controls.Add(grpVote);
        y += 162;

        // Live telemetry & actions
        var grpLive = CreateGroupBox("4. 实时手柄输入监测", 18, y, 588, 100);
        _lblLiveP1 = new Label { Location = new Point(14, 24), Size = new Size(270, 22), Text = "P1: 检测中..." };
        _lblLiveP2 = new Label { Location = new Point(298, 24), Size = new Size(276, 22), Text = "P2: 检测中..." };
        _lblLiveOut = new Label { Location = new Point(14, 48), Size = new Size(560, 22), ForeColor = Color.FromArgb(140, 225, 255), Text = "虚拟 1P 输出: 待机" };
        _lblLivePhase = new Label { Location = new Point(14, 72), Size = new Size(560, 22), ForeColor = Color.FromArgb(255, 205, 110), Text = "状态: 等待运行" };
        grpLive.Controls.AddRange([_lblLiveP1, _lblLiveP2, _lblLiveOut, _lblLivePhase]);
        Controls.Add(grpLive);
        y += 110;

        _btnStartStop = new Button
        {
            Text = "停止热座服务",
            Location = new Point(18, y),
            Size = new Size(140, 36),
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
            Location = new Point(168, y),
            Size = new Size(145, 36),
            BackColor = Color.FromArgb(60, 68, 86),
            FlatStyle = FlatStyle.Flat
        };
        _btnToggleOverlay.Click += (_, _) => ToggleOverlay();

        _btnTestVote = new Button
        {
            Text = "发起 / 取消盲投 (F8)",
            Location = new Point(323, y),
            Size = new Size(155, 36),
            BackColor = Color.FromArgb(105, 65, 145),
            FlatStyle = FlatStyle.Flat
        };
        _btnTestVote.Click += (_, _) => _runner.TriggerBlindVote();

        var btnRefreshDrivers = new Button
        {
            Text = "重检驱动",
            Location = new Point(488, y),
            Size = new Size(118, 36),
            BackColor = Color.FromArgb(55, 60, 72),
            FlatStyle = FlatStyle.Flat
        };
        btnRefreshDrivers.Click += (_, _) => RefreshDriverDiagnostics();

        Controls.AddRange([_btnStartStop, _btnToggleOverlay, _btnTestVote, btnRefreshDrivers]);
    }

    private ComboBox CreateSlotCombo(int x, int y, int defaultSlot)
    {
        var cmb = new ComboBox { Location = new Point(x, y), Size = new Size(122, 26), DropDownStyle = ComboBoxStyle.DropDownList };
        cmb.Items.AddRange(["XInput 槽位 0", "XInput 槽位 1", "XInput 槽位 2", "XInput 槽位 3"]);
        cmb.SelectedIndex = defaultSlot;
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

    private void ApplyConfigChanges()
    {
        if (_cmbP1Slot is null || _cmbP2Slot is null) return;

        _config.P1Slot = _cmbP1Slot.SelectedIndex;
        _config.P2Slot = _cmbP2Slot.SelectedIndex;
        _config.VoteTrigger = (VoteTriggerMode)_cmbTrigger.SelectedIndex;
        _config.TieBreaker = (TieBreakerRule)_cmbTieBreaker.SelectedIndex;
        _config.BorderlessFocusFreeze = _chkFocusFreeze.Checked;
        _config.AutoRotateEveryNVotes = (int)_numAutoRotateVotes.Value;
        _config.FocusRestoreDelayMs = (int)_numFocusDelay.Value;
        _config.TargetProcessHint = _txtProcessHint.Text.Trim();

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
                _lblLivePhase.Text = $"状态: {t.Snapshot.StatusMessage} (已完成投票: {t.Snapshot.CompletedVotes})";

                if (_cmbMode.SelectedIndex != (int)t.Snapshot.Mode)
                {
                    _suppressUiEvents = true;
                    _cmbMode.SelectedIndex = (int)t.Snapshot.Mode;
                    _suppressUiEvents = false;
                }

                _overlay.ApplySnapshot(t.Snapshot, t.P1Connected, t.P2Connected);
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
        _btnStartStop.Text = _runner.IsRunning ? "停止热座服务" : "启动热座服务";
        _btnStartStop.BackColor = _runner.IsRunning ? Color.FromArgb(52, 125, 85) : Color.FromArgb(145, 65, 65);
    }

    private static string FormatState(GamepadState s)
    {
        string btns = s.Buttons == GamepadButtons.None ? "无按键" : s.Buttons.ToString();
        return $"[{btns}] LX:{s.LeftThumbX} LY:{s.LeftThumbY} RX:{s.RightThumbX}";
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
            "配置完成后重启本工具，打开 Win+R 运行 joy.cpl 即可验证只有 1 个虚拟 Xbox 360 手柄！";

        MessageBox.Show(this, guide, "ViGEmBus + HidHide 安装配置指南", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
