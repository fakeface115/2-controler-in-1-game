using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using TwdHotseat.App.Controls;
using TwdHotseat.App.Services;
using TwdHotseat.Core.Models;
using TwdHotseat.Core.Native;

namespace TwdHotseat.App.UI;

public partial class MainWindow : Window
{
    private readonly MergerConfig _config = new();
    private readonly OverlayWindow _overlay = new();
    private readonly MergerRunner _runner;
    private readonly DispatcherTimer _uiRenderTimer;

    private bool _suppressUiEvents;
    private bool _driversReady;
    private bool _hidProtected;

    private readonly WireframeControllerControl[] _wireControls;
    private readonly Border[] _playerCards;
    private readonly Border[] _tokenBadges;
    private readonly TextBlock[] _metaTexts;
    private readonly TextBlock[] _modelTexts;
    private readonly Button[] _slotButtons;
    private readonly CheckBox[] _enableSwitches;
    private readonly TextBox[] _nickBoxes;

    private readonly List<Rectangle> _timelinePool = [];

    public MainWindow()
    {
        InitializeComponent();

        _wireControls = [WireP1, WireP2, WireP3, WireP4];
        _playerCards = [CardP1, CardP2, CardP3, CardP4];
        _tokenBadges = [TokenBadge1, TokenBadge2, TokenBadge3, TokenBadge4];
        _metaTexts = [TxtMeta1, TxtMeta2, TxtMeta3, TxtMeta4];
        _modelTexts = [TxtModel1, TxtModel2, TxtModel3, TxtModel4];
        _slotButtons = [BtnSlot1, BtnSlot2, BtnSlot3, BtnSlot4];
        _enableSwitches = [ChkEnable1, ChkEnable2, ChkEnable3, ChkEnable4];
        _nickBoxes = [TxtNick1, TxtNick2, TxtNick3, TxtNick4];

        InitializeCombos();
        UpdateVotingControlsVisualState();

        var reader = new XInputControllerReader();
        var sink = new ViGEmOutputSink();
        _runner = new MergerRunner(reader, sink, _config);

        // Decoupled overlay events (direct from 250Hz runner -> OverlayWindow)
        _runner.KeystrokeRaised += ev => _overlay.Dispatcher.BeginInvoke(() => _overlay.PushKeystroke(ev));
        _runner.BatonHandoffRaised += (p, name) => _overlay.Dispatcher.BeginInvoke(() => _overlay.ShowBatonHandoffToast(p, name));
        _runner.SpectatorVotesChanged += groups => _overlay.Dispatcher.BeginInvoke(() => _overlay.UpdateSpectatorVotes(groups));
        _runner.HardcoreVoteUpdated += hv => _overlay.Dispatcher.BeginInvoke(() => _overlay.UpdateHardcoreVote(hv));
        _runner.HardcoreVoteResolved += outcome => _overlay.Dispatcher.BeginInvoke(() => _overlay.ShowHardcoreVoteOutcome(outcome));
        _runner.ToastRaised += toast => _overlay.Dispatcher.BeginInvoke(() => _overlay.ShowToast(toast));
        _runner.OverlayUnlockToggleRequested += () => _overlay.Dispatcher.BeginInvoke(() =>
        {
            if (!_overlay.IsVisible) _overlay.Show();
            _overlay.TogglePositionUnlockMode();
        });
        _runner.OverlayEnabledChanged += enabled => Dispatcher.BeginInvoke(() =>
        {
            _suppressUiEvents = true;
            ChkOverlayEnabled.IsChecked = enabled;
            _suppressUiEvents = false;
            if (enabled && !_overlay.IsVisible) _overlay.Show();
        });

        _overlay.CustomPositionCommitted += (left, top) =>
        {
            _config.OverlayAnchor = OverlayAnchor.Custom;
            _config.OverlayCustomLeft = left;
            _config.OverlayCustomTop = top;
            _suppressUiEvents = true;
            CmbAnchor.SelectedIndex = (int)OverlayAnchor.Custom;
            _suppressUiEvents = false;
            _runner.UpdateConfig(_config);
        };

        // 60fps UI loop strictly decoupled from 250Hz polling thread
        _uiRenderTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _uiRenderTimer.Tick += OnUiRenderTick;

        Loaded += (_, _) =>
        {
            _overlay.ApplyAnchorPosition(_config.OverlayAnchor, _config.OverlayCustomLeft, _config.OverlayCustomTop);
            _overlay.Show();

            _runner.Start();
            RefreshDriverAndHidHideStatus();
            _uiRenderTimer.Start();
        };

        Closing += (_, _) =>
        {
            _uiRenderTimer.Stop();
            _runner.Dispose();
            _overlay.Close();
        };
    }

    private void InitializeCombos()
    {
        _suppressUiEvents = true;

        CmbAnchor.Items.Add("右下角 (默认)");
        CmbAnchor.Items.Add("左下角");
        CmbAnchor.Items.Add("右上角");
        CmbAnchor.Items.Add("左上角");
        CmbAnchor.Items.Add("自定义拖拽");
        CmbAnchor.SelectedIndex = 0;

        CmbVoteTrigger.Items.Add("View+Start (防误触)");
        CmbVoteTrigger.Items.Add("长按 View (0.25s)");
        CmbVoteTrigger.Items.Add("单按 View");
        CmbVoteTrigger.SelectedIndex = 0;

        CmbTieBreaker.Items.Add("平票随机");
        CmbTieBreaker.Items.Add("控场优先");
        CmbTieBreaker.SelectedIndex = 0;

        _suppressUiEvents = false;
    }

    private void UpdateVotingControlsVisualState()
    {
        if (BdVotingControls is null || PanelHardcoreOptions is null || TxtVoteTriggerHint is null || BtnStartHardcoreVote is null)
            return;

        bool isStory = _config.Mode == ControlMode.StoryHotseat;
        BdVotingControls.IsEnabled = isStory;
        BdVotingControls.Opacity = isStory ? 1.0 : 0.52;

        bool isHardcore = isStory && _config.VotingMode == VotingMode.HardcoreLockIn;
        PanelHardcoreOptions.IsEnabled = isHardcore;
        PanelHardcoreOptions.Opacity = isHardcore ? 1.0 : 0.45;
        BtnStartHardcoreVote.IsEnabled = isHardcore;

        if (!isStory)
        {
            TxtVoteTriggerHint.Text = "仅【剧情热座】可用";
            return;
        }

        TxtVoteTriggerHint.Text = _config.VotingMode switch
        {
            VotingMode.HardcoreLockIn => _config.VoteTrigger switch
            {
                VoteTriggerKind.ViewPlusStart => "按 View+Start 开投",
                VoteTriggerKind.ViewHold => "长按 View 0.25s 开投",
                _ => "单按 View 开投"
            },
            VotingMode.SoftSuggestion => "观众按 A/B/X/Y 发送气泡",
            _ => "投票功能已关闭"
        };
    }

    private void OnUiRenderTick(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized || !IsVisible)
            return;

        var snap = _runner.LatestSnapshot;
        if (snap is null) return;

        // Top Header Readouts
        TxtHeaderTelemetry.Text = $"总延迟: {snap.LatencyMs:0.0}ms | 采样率: {snap.SampleRateHz}Hz";
        TxtVirtualSlotTag.Text = _runner.Sink.VirtualUserIndex is int vs
            ? $"系统输出槽位: {vs + 1} (XInput {vs})"
            : "预览模式 (未装 ViGEmBus)";

        if (snap.IsMergingPaused)
        {
            DotVirtualStatus.Fill = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));
            TxtVirtualStatus.Text = "已暂停 · 按 Ctrl+Shift+M 恢复";
        }
        else if (_runner.Sink.IsConnected)
        {
            DotVirtualStatus.Fill = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            TxtVirtualStatus.Text = "运行中 · 虚拟手柄已启用 (Xbox 360)";
        }
        else
        {
            DotVirtualStatus.Fill = new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06));
            TxtVirtualStatus.Text = "预览模式 · 请先安装 ViGEmBus 驱动";
        }

        // 4 Physical Controller Cards + nickname lookup
        int activeCount = 0;
        var playerNames = new Dictionary<int, string>(4);
        for (int i = 0; i < 4 && i < snap.Players.Count; i++)
        {
            var p = snap.Players[i];
            playerNames[p.PlayerNumber] = p.Nickname;
            if (p.Enabled && p.IsConnected) activeCount++;

            _wireControls[i].SetLabelStyle(p.LabelStyle);
            _wireControls[i].UpdatePhysicalState(p.CalibratedState, p.PlayerNumber, showCoordinates: true);

            _tokenBadges[i].Visibility = p.HasControlToken ? Visibility.Visible : Visibility.Collapsed;
            _playerCards[i].BorderBrush = p.HasControlToken
                ? WireframeControllerControl.GetMorandiBrush(p.PlayerNumber)
                : new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            _playerCards[i].BorderThickness = new Thickness(p.HasControlToken ? 1.5 : 1);
            _playerCards[i].Opacity = p.Enabled ? 1.0 : 0.55;

            _metaTexts[i].Text = p.IsConnected
                ? $"{p.LatencyMs:0.0}ms | {p.Battery.DisplayText}"
                : "离线 | --";
            _modelTexts[i].Text = p.Enabled ? p.ModelName : "已禁用";
            _slotButtons[i].Content = p.XInputSlot >= 0 ? $"接口 {p.XInputSlot + 1}" : "未分配";
        }
        TxtPhysicalCountSummary.Text = $"已连接 {activeCount} 只 · 250Hz";

        // Virtual Output Monitor + Nickname-aware Provenance Tags
        VirtualOutputMonitor.UpdateVirtualMergedState(snap.VirtualOutput, playerNames);

        var outState = snap.VirtualOutput.Output;
        int ltPct = (int)Math.Round(outState.LeftTrigger / 255.0 * 100.0);
        int rtPct = (int)Math.Round(outState.RightTrigger / 255.0 * 100.0);
        string btnStr = outState.Buttons == GamepadButtons.None ? "无" : outState.Buttons.ToString();
        TxtDigitalReadout.Text = $"LS: ({outState.LeftThumbX / 328},{outState.LeftThumbY / 328})  |  " +
                                 $"RS: ({outState.RightThumbX / 328},{outState.RightThumbY / 328})  |  " +
                                 $"LT:{ltPct}% RT:{rtPct}%  |  按键: {btnStr}";

        // Baton & Voting status (using live Nickname)
        string lockHint = snap.AntiConsecutivePass && (snap.AntiConsecutiveRemainingMs > 0 || !snap.HasValidInputSinceHandoff)
            ? $" · 防连丢锁定 ({snap.AntiConsecutiveRemainingMs / 1000.0:0.0}s)"
            : " · 可交棒";
        TxtAntiConsecStatus.Text = $"当前控场: {snap.ActivePlayerName}{lockHint}";

        if (snap.HardcoreVote is { IsVoting: true } hv)
        {
            BtnStartHardcoreVote.Content = $"取消投票 ({hv.RemainingMs / 1000.0:0.0}s)";
            string groupsTxt = hv.LockedGroups.Count == 0
                ? "等待按 A/B/X/Y 锁票"
                : string.Join(" | ", hv.LockedGroups.Select(g => $"[{g.ButtonLabel}] {string.Join(" ", (g.PlayerNames ?? []).Select(n => $"{n}🔒"))}"));
            TxtSpectatorVotesBar.Text = $"硬核投票 {hv.RemainingMs / 1000.0:0.0}s · {groupsTxt}";
        }
        else
        {
            BtnStartHardcoreVote.Content = "发起投票";
            if (snap.VoteGroups.Count > 0)
            {
                TxtSpectatorVotesBar.Text = "建议投票: " + string.Join(" | ", snap.VoteGroups.Select(g =>
                {
                    var names = g.PlayerNames ?? g.PlayerNumbers.Select(n => $"{n}P").ToList();
                    return $"[{g.ButtonLabel}] {string.Join(" ", names)}";
                }));
            }
            else if (snap.Mode == ControlMode.StoryHotseat && snap.VotingMode == VotingMode.HardcoreLockIn)
            {
                TxtSpectatorVotesBar.Text = "硬核锁票就绪";
            }
            else
            {
                TxtSpectatorVotesBar.Text = "观众投票: 无";
            }
        }

        // Timeline rendering (4 horizontal tracks over last 5000ms)
        RenderTimeline(snap.RecentTimelinePulses);
    }

    private void RenderTimeline(IReadOnlyList<TimelinePulseItem> pulses)
    {
        double w = TimelineCanvas.ActualWidth;
        double h = TimelineCanvas.ActualHeight;
        if (w <= 10 || h <= 10) return;

        long newestMs = pulses.Count > 0 ? pulses[^1].TimestampMs : 0;
        long windowStart = newestMs - 5000;
        double trackHeight = h / 4.0;

        var visible = pulses.Where(p => p.TimestampMs >= windowStart).ToList();
        EnsureTimelinePool(visible.Count);

        for (int i = 0; i < _timelinePool.Count; i++)
        {
            var rect = _timelinePool[i];
            if (i >= visible.Count)
            {
                rect.Visibility = Visibility.Collapsed;
                continue;
            }

            var item = visible[i];
            double ratio = Math.Clamp((item.TimestampMs - windowStart) / 5000.0, 0.0, 1.0);
            double x = ratio * (w - 8);
            double y = (item.PlayerNumber - 1) * trackHeight + 2;

            rect.Fill = WireframeControllerControl.GetMorandiBrush(item.PlayerNumber);
            rect.Height = Math.Max(5, trackHeight - 4);
            rect.ToolTip = $"{item.PlayerNumber}P · {item.Label}";
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, y);
            rect.Visibility = Visibility.Visible;
        }
    }

    private void EnsureTimelinePool(int count)
    {
        while (_timelinePool.Count < count)
        {
            var r = new Rectangle { Width = 6, RadiusX = 2, RadiusY = 2 };
            _timelinePool.Add(r);
            TimelineCanvas.Children.Add(r);
        }
    }

    private void ModeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null) return;

        _config.Mode = RadModeQte.IsChecked == true ? ControlMode.QteRescue
                     : RadModeSplit.IsChecked == true ? ControlMode.SplitKey
                     : RadModeFree.IsChecked == true ? ControlMode.FreeMerge
                     : ControlMode.StoryHotseat;

        if (_config.Mode != ControlMode.StoryHotseat)
        {
            _overlay.UpdateSpectatorVotes([]);
            _overlay.UpdateHardcoreVote(null);
        }

        UpdateVotingControlsVisualState();
        _runner.UpdateConfig(_config);
    }

    private void VotingMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null) return;

        _config.VotingMode = RadVoteHardcore.IsChecked == true ? VotingMode.HardcoreLockIn
                           : RadVoteSoft.IsChecked == true ? VotingMode.SoftSuggestion
                           : VotingMode.Disabled;

        _overlay.UpdateSpectatorVotes([]);
        _overlay.UpdateHardcoreVote(null);
        UpdateVotingControlsVisualState();
        _runner.UpdateConfig(_config);
    }

    private void VoteOptions_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null) return;

        if (CmbVoteTrigger.SelectedIndex >= 0)
            _config.VoteTrigger = (VoteTriggerKind)CmbVoteTrigger.SelectedIndex;

        if (CmbTieBreaker.SelectedIndex >= 0)
            _config.TieBreakerRule = (VoteTieBreakerRule)CmbTieBreaker.SelectedIndex;

        _config.HardcoreVoteDurationMs = (int)Math.Round(SliderVoteDuration.Value * 1000.0);
        TxtVoteDurationSec.Text = $"{SliderVoteDuration.Value:0.0}s";
        _config.AllowDPadVote = ChkAllowDPadVote.IsChecked == true;
        _config.VoteOpenHaptic = ChkVoteLockHaptic.IsChecked == true;
        _config.VoteLockHaptic = ChkVoteLockHaptic.IsChecked == true;

        UpdateVotingControlsVisualState();
        _runner.UpdateConfig(_config);
    }

    private void BtnStartHardcoreVote_Click(object sender, RoutedEventArgs e)
    {
        _runner.TriggerHardcoreVote();
    }

    private void PlayerConfig_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null) return;

        for (int i = 0; i < 4; i++)
        {
            _config.Players[i].Enabled = _enableSwitches[i].IsChecked == true;
            string nick = _nickBoxes[i].Text.Trim();
            _config.Players[i].Nickname = string.IsNullOrEmpty(nick) ? $"{i + 1}P" : nick;
        }

        _runner.AutoAssignPhysicalSlots();
        _runner.UpdateConfig(_config);
    }

    private void BtnCycleSlot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || !int.TryParse(btn.Tag?.ToString(), out int playerNum))
            return;

        var p = _config.Players.FirstOrDefault(x => x.PlayerNumber == playerNum);
        if (p is null) return;

        int? virt = _runner.Sink.VirtualUserIndex;
        for (int step = 0; step < 4; step++)
        {
            p.XInputSlot = (p.XInputSlot + 1) % 4;
            if (p.XInputSlot != virt) break;
        }
        _runner.UpdateConfig(_config);
    }

    private void BtnManualBatonPass_Click(object sender, RoutedEventArgs e)
    {
        _runner.TriggerManualBatonPass();
    }

    private void BtnTestHaptics_Click(object sender, RoutedEventArgs e)
    {
        _runner.TriggerTestHaptics();
    }

    private void SettingsControl_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null) return;

        _config.AntiConsecutivePass = ChkAntiConsec.IsChecked == true;
        _config.HapticHandoff = ChkHapticHandoff.IsChecked == true;
        _config.ShowKeystrokeFeed = ChkKeystrokeFeed.IsChecked == true;
        _config.StickDeadzonePercent = (int)SliderDeadzone.Value;
        _config.TriggerThresholdPercent = (int)SliderTrigger.Value;

        TxtDeadzonePct.Text = $"{_config.StickDeadzonePercent}%";
        TxtTriggerPct.Text = $"{_config.TriggerThresholdPercent}%";

        _runner.UpdateConfig(_config);
    }

    private void OverlaySettings_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null || !IsLoaded) return;
        bool next = ChkOverlayEnabled.IsChecked == true;
        _config.OverlayEnabled = next;
        _runner.UpdateConfig(_config);
        if (next && !_overlay.IsVisible) _overlay.Show();
        _overlay.ShowToast(new OverlayToastEvent(
            next ? "悬浮窗已开启" : "悬浮窗已关闭",
            next ? OverlayToastTone.Success : OverlayToastTone.Neutral,
            1000));
    }

    private void OverlayAnchor_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null || CmbAnchor.SelectedIndex < 0) return;
        _config.OverlayAnchor = (OverlayAnchor)CmbAnchor.SelectedIndex;
        _overlay.ApplyAnchorPosition(_config.OverlayAnchor, _config.OverlayCustomLeft, _config.OverlayCustomTop);
        _runner.UpdateConfig(_config);
    }

    private void BtnToggleUnlockOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (!_overlay.IsVisible) _overlay.Show();
        _overlay.TogglePositionUnlockMode();
    }

    // ==================== DRIVER & HIDHIDE 1-CLICK PROTECTION ====================

    private static string ResolveAppExePath()
    {
        string exeCandidate = System.IO.Path.Combine(AppContext.BaseDirectory, "TwdHotseat.exe");
        return File.Exists(exeCandidate) ? exeCandidate : (Environment.ProcessPath ?? exeCandidate);
    }

    private void RefreshDriverAndHidHideStatus()
    {
        var report = DriverDetector.Detect();
        _driversReady = report.AllReady;

        if (!_driversReady)
        {
            _hidProtected = false;
            BtnHidHideGuard.Content = "安装虚拟手柄驱动";
            return;
        }

        var status = HidHideService.QueryStatus(report.HidHideCliPath, ResolveAppExePath());
        _hidProtected = status.IsFullyProtected;
        BtnHidHideGuard.Content = _hidProtected
            ? "防抢保护: 已开启 (点此关闭)"
            : "防抢保护: 未开启 (点此启用)";
    }

    private void BtnHidHideGuard_Click(object sender, RoutedEventArgs e)
    {
        var report = DriverDetector.Detect();
        if (!report.AllReady)
        {
            string? dir = AppContext.BaseDirectory;
            for (int i = 0; i < 6 && dir is not null; i++)
            {
                string bat = System.IO.Path.Combine(dir, "scripts", "install-drivers.bat");
                if (File.Exists(bat))
                {
                    Process.Start(new ProcessStartInfo { FileName = bat, UseShellExecute = true });
                    return;
                }
                dir = Directory.GetParent(dir)?.FullName;
            }
            MessageBox.Show(this, "请先安装 ViGEmBus 与 HidHide 驱动。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (string.IsNullOrEmpty(report.HidHideCliPath)) return;

        if (_hidProtected)
        {
            if (HidHideService.SetCloakEnabled(report.HidHideCliPath, false))
                RefreshDriverAndHidHideStatus();
            return;
        }

        string exePath = ResolveAppExePath();
        var status = HidHideService.QueryStatus(report.HidHideCliPath, exePath);
        if (status.PresentPhysicalDevices.Count == 0)
        {
            MessageBox.Show(this, "未检测到已插入的物理手柄，请先插好手柄。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (HidHideService.ApplyOneClickProtection(report.HidHideCliPath, exePath, status.PresentPhysicalDevices))
        {
            _runner.ReconnectVirtualController();
            RefreshDriverAndHidHideStatus();
            MessageBox.Show(this, "已开启防抢手柄保护并隐藏物理手柄，游戏将只识别虚拟 Xbox 360 手柄。", "配置完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
