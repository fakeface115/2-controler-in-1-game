using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;
using TwdHotseat.App.Services;
using TwdHotseat.Core.Engine;
using TwdHotseat.Core.Models;
using TwdHotseat.Core.Native;
using TwdHotseat.Core.Web;

namespace TwdHotseat.App.UI;

public partial class MainWindow : Window
{
    private enum CaptureMode
    {
        None,
        VisualPadButton,
        ComboVoteTrigger,
        ComboModeToggle,
        ComboSwitchTurn
    }

    private readonly ProfileStore _profileStore = new();
    private List<HotseatConfig> _profiles = [];
    private HotseatConfig _config;

    private readonly OverlayWindow _overlay = new();
    private Window? _focusCatcherWindow;
    private readonly HotseatRunner _runner;
    private readonly HashSet<IntPtr> _ownHandles = [];
    private bool _suppressUiEvents;
    private bool _driversReady;
    private bool _hidHideProtected;

    private CaptureMode _captureMode = CaptureMode.None;
    private GamepadButtons _captureTargetVirtualBtn;
    private GamepadButtons _comboAccumulator;
    private GamepadState _prevRawP1;
    private GamepadState _prevRawP2;
    private readonly Dictionary<string, GamepadState> _prevExtraRaw = [];
    private int _lastQrPort = -1;

    private DateTime _lastHardwareScanUtc = DateTime.MinValue;
    private List<DetectedPhysicalController> _cachedHidDevices = [];
    private ControllerBrandKind _p1DetectedBrand = ControllerBrandKind.Unknown;
    private ControllerBrandKind _p2DetectedBrand = ControllerBrandKind.Unknown;

    public MainWindow()
    {
        InitializeComponent();

        _profiles = _profileStore.LoadAll();
        _config = ProfileStore.Clone(_profiles[0]);

        InitializeStaticDropdowns();
        SyncUiFromConfig();
        RebuildGameCards();
        RebuildSplitChips();

        var reader = new XInputControllerReader();
        var sink = new ViGEmOutputSink();
        _runner = new HotseatRunner(reader, sink, _config);

        // Decoupled overlay feed pipeline (never goes through MainWindow's SVG loop)
        _runner.KeystrokeRaised += ev => _overlay.Dispatcher.BeginInvoke(() => _overlay.PushKeystroke(ev));
        _runner.ToastRaised += toast => _overlay.Dispatcher.BeginInvoke(() => _overlay.ShowToast(toast));
        _runner.VoteOverlayUpdated += snap => _overlay.Dispatcher.BeginInvoke(() => _overlay.UpdateVoteStatus(snap));
        _runner.OverlayUnlockToggleRequested += () => _overlay.Dispatcher.BeginInvoke(() =>
        {
            if (!_overlay.IsVisible) _overlay.Show();
            _overlay.TogglePositionUnlockMode();
        });
        _runner.OverlayEnabledChanged += enabled => Dispatcher.BeginInvoke(() =>
        {
            _suppressUiEvents = true;
            ChkOverlayVisible.IsChecked = enabled;
            _suppressUiEvents = false;
            if (enabled && !_overlay.IsVisible) _overlay.Show();
        });

        _overlay.CustomPositionCommitted += (left, top) =>
        {
            _config.OverlayAnchor = OverlayAnchor.Custom;
            _config.OverlayCustomLeft = left;
            _config.OverlayCustomTop = top;
            _suppressUiEvents = true;
            CmbOverlayAnchor.SelectedIndex = (int)OverlayAnchor.Custom;
            _suppressUiEvents = false;
            _runner.UpdateConfig(_config);
        };

        // MainWindow telemetry (throttled & skipped when MainWindow is minimized)
        _runner.TelemetryUpdated += OnTelemetryUpdated;
        _runner.FocusActionRequested += OnFocusActionRequested;

        Loaded += (_, _) =>
        {
            var mainHwnd = new WindowInteropHelper(this).Handle;
            _ownHandles.Add(mainHwnd);

            _overlay.ApplyAnchorPosition(_config.OverlayAnchor, _config.OverlayCustomLeft, _config.OverlayCustomTop);
            _overlay.Show();
            if (_overlay.NativeHandle != IntPtr.Zero)
                _ownHandles.Add(_overlay.NativeHandle);

            _runner.Start();
            SyncUiFromConfig();
            RefreshDriverDiagnostics();
            RefreshControllerHardwareDetection(force: true);
            UpdateQrCodeIfNeeded();
            UpdateHeroControls();
        };

        Closing += (_, _) =>
        {
            _runner.Dispose();
            _focusCatcherWindow?.Close();
            _overlay.Close();
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _captureMode != CaptureMode.None)
            {
                CancelCapture("已取消本次按手柄录入。");
                e.Handled = true;
            }
        };
    }

    private void InitializeStaticDropdowns()
    {
        _suppressUiEvents = true;

        CmbTieBreaker.Items.Add("轮流拍板（一人一次最公平）");
        CmbTieBreaker.Items.Add("随机二选一");
        CmbTieBreaker.Items.Add("永远听当前带队的人");

        CmbAutoRotate.Items.Add("不自动换人（手动或每章换）");
        CmbAutoRotate.Items.Add("每 1 次投票自动换人");
        CmbAutoRotate.Items.Add("每 2 次投票自动换人");
        CmbAutoRotate.Items.Add("每 3 次投票自动换人");
        CmbAutoRotate.Items.Add("每 5 次投票自动换人");

        CmbOverlayAnchor.Items.Add("右下角（默认 · 24px边距）");
        CmbOverlayAnchor.Items.Add("左下角（24px边距）");
        CmbOverlayAnchor.Items.Add("右上角（24px边距）");
        CmbOverlayAnchor.Items.Add("左上角（24px边距）");
        CmbOverlayAnchor.Items.Add("自定义拖拽位置");

        for (int i = 0; i < 4; i++)
            CmbP3Slot.Items.Add($"接口 {i + 1} (槽位 {i})");

        RefreshMapperPlayerDropdown();
        _suppressUiEvents = false;
    }

    private void NavTab_Checked(object sender, RoutedEventArgs e)
    {
        if (PagePlay is null) return;

        PagePlay.Visibility = NavPlay.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageMap.Visibility = NavMap.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageParty.Visibility = NavParty.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (NavMap.IsChecked == true)
        {
            RefreshMapperPlayerDropdown();
            RefreshInteractiveMapperBadges();
        }
        else if (NavParty.IsChecked == true)
        {
            UpdateQrCodeIfNeeded();
        }
    }

    private void RebuildGameCards()
    {
        GameCardsPanel.Children.Clear();

        foreach (var profile in _profiles)
        {
            bool selected = string.Equals(profile.ProfileName, _config.ProfileName, StringComparison.OrdinalIgnoreCase);
            string icon = profile.ProfileName.Contains("行尸走肉") ? "🧟"
                        : profile.ProfileName.Contains("底特律") ? "🤖"
                        : profile.ProfileName.Contains("动作") ? "⚡"
                        : "🎮";

            string subtitle = profile.InitialMode switch
            {
                PlayMode.QteSplitModeB => "半边合体模式",
                PlayMode.CoopMerge => "一起抢按模式",
                _ => "轮流带队 + 盲投"
            };

            var btn = new Button
            {
                Margin = new Thickness(0, 0, 10, 10),
                Padding = new Thickness(14, 10, 14, 10),
                Cursor = Cursors.Hand,
                Background = new SolidColorBrush(selected ? Color.FromRgb(0x20, 0x26, 0x36) : Color.FromRgb(0x18, 0x18, 0x1B)),
                BorderBrush = new SolidColorBrush(selected ? Color.FromRgb(0x3B, 0x82, 0xF6) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(selected ? 1.5 : 1),
                Style = (Style)FindResource("SecondaryPillButton")
            };

            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = $"{icon} {profile.ProfileName}",
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5))
            });
            sp.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11,
                Foreground = new SolidColorBrush(selected ? Color.FromRgb(0x93, 0xC5, 0xFD) : Color.FromRgb(0xA1, 0xA1, 0xAA)),
                Margin = new Thickness(0, 2, 0, 0)
            });

            btn.Content = sp;
            var captured = profile;
            btn.Click += (_, _) => SwitchToProfile(captured);
            GameCardsPanel.Children.Add(btn);
        }

        var addBtn = new Button
        {
            Margin = new Thickness(0, 0, 10, 10),
            Padding = new Thickness(16, 14, 16, 14),
            Style = (Style)FindResource("SecondaryPillButton"),
            Content = "➕ 添加新游戏",
            Foreground = new SolidColorBrush(Color.FromRgb(0x6E, 0xE7, 0xB7))
        };
        addBtn.Click += BtnSaveAsProfile_Click;
        GameCardsPanel.Children.Add(addBtn);
    }

    private void SwitchToProfile(HotseatConfig selected)
    {
        _config = ProfileStore.Clone(selected);
        _runner.UpdateConfig(_config);
        _runner.AutoPickPhysicalSlotsNow();
        SyncUiFromConfig();
        _overlay.ApplyAnchorPosition(_config.OverlayAnchor, _config.OverlayCustomLeft, _config.OverlayCustomTop);
        RebuildGameCards();
        RebuildSplitChips();
        RefreshInteractiveMapperBadges();
        RefreshControllerHardwareDetection(force: true);
        _runner.SetMode(_config.InitialMode);
    }

    private void SyncUiFromConfig()
    {
        _suppressUiEvents = true;

        TxtP1NameHome.Text = _config.P1Name;
        TxtP2NameHome.Text = _config.P2Name;

        CardModeTurn.IsChecked = _config.InitialMode == PlayMode.TurnBased;
        CardModeSplit.IsChecked = _config.InitialMode == PlayMode.QteSplitModeB;
        CardModeCoop.IsChecked = _config.InitialMode == PlayMode.CoopMerge;

        var p3 = EnsureP3Config();
        ChkP3Enabled.IsChecked = p3.Enabled;
        CmbP3Slot.SelectedIndex = Math.Clamp(p3.XInputSlot, 0, 3);
        TxtP3Name.Text = p3.DisplayName;

        ChkWebVoteSwitch.IsChecked = _config.EnableWebVoting;
        ChkOverlayVisible.IsChecked = _config.OverlayEnabled;
        CmbOverlayAnchor.SelectedIndex = Math.Clamp((int)_config.OverlayAnchor, 0, 4);
        ChkFocusFreeze.IsChecked = _config.BorderlessFocusFreeze;
        ChkHandoffBuzz.IsChecked = _config.EnableHandoffBuzz;
        ChkForwardRumble.IsChecked = _config.ForwardGameRumble;
        CmbTieBreaker.SelectedIndex = (int)_config.TieBreaker;

        CmbAutoRotate.SelectedIndex = _config.AutoRotateEveryNVotes switch
        {
            0 => 0,
            1 => 1,
            2 => 2,
            3 => 3,
            _ => 4
        };

        SliderFocusDelay.Value = Math.Clamp(_config.FocusRestoreDelayMs, 40, 450);
        TxtDelayLabel.Text = $"切回游戏延迟 ({_config.FocusRestoreDelayMs} ms)：";
        TxtProcessHint.Text = _config.TargetProcessHint;
        TxtWebPort.Text = _config.WebVotePort.ToString();
        TxtCurrentProfileName.Text = $"当前游戏档案：{_config.ProfileName}";

        RefreshComboButtonLabels();
        _suppressUiEvents = false;
    }

    private void RefreshComboButtonLabels()
    {
        var effectiveVote = _config.VoteTrigger switch
        {
            VoteTriggerMode.BackButton => GamepadButtons.Back,
            VoteTriggerMode.LbPlusRb => GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder,
            VoteTriggerMode.KeyboardOnly => GamepadButtons.None,
            _ => _config.VoteTriggerCombo
        };

        BtnComboVote.Content = effectiveVote == GamepadButtons.None ? "仅键盘 F8" : effectiveVote.ToString();
        BtnComboMode.Content = _config.ModeToggleCombo == GamepadButtons.None ? "未绑定" : _config.ModeToggleCombo.ToString();
        BtnComboSwitch.Content = _config.SwitchTurnCombo == GamepadButtons.None ? "未绑定" : _config.SwitchTurnCombo.ToString();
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

    private void TxtPlayerNames_Changed(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null) return;
        _config.P1Name = string.IsNullOrWhiteSpace(TxtP1NameHome.Text) ? "玩家 1" : TxtP1NameHome.Text.Trim();
        _config.P2Name = string.IsNullOrWhiteSpace(TxtP2NameHome.Text) ? "玩家 2" : TxtP2NameHome.Text.Trim();
        _runner.UpdateConfig(_config);
    }

    private void BtnCycleP1Slot_Click(object sender, RoutedEventArgs e)
    {
        int? virt = _runner.Sink.VirtualUserIndex;
        for (int i = 0; i < 4; i++)
        {
            _config.P1Slot = (_config.P1Slot + 1) % 4;
            if (_config.P1Slot != _config.P2Slot && _config.P1Slot != virt) break;
        }
        _runner.UpdateConfig(_config);
        RefreshControllerHardwareDetection(force: true);
    }

    private void BtnCycleP2Slot_Click(object sender, RoutedEventArgs e)
    {
        int? virt = _runner.Sink.VirtualUserIndex;
        for (int i = 0; i < 4; i++)
        {
            _config.P2Slot = (_config.P2Slot + 1) % 4;
            if (_config.P2Slot != _config.P1Slot && _config.P2Slot != virt) break;
        }
        _runner.UpdateConfig(_config);
        RefreshControllerHardwareDetection(force: true);
    }

    private void BtnCycleP1Style_Click(object sender, RoutedEventArgs e)
    {
        _config.P1LabelStyle = (ControllerLabelStyle)(((int)_config.P1LabelStyle + 1) % 4);
        ApplyPreviewLabelStyles();
    }

    private void BtnCycleP2Style_Click(object sender, RoutedEventArgs e)
    {
        _config.P2LabelStyle = (ControllerLabelStyle)(((int)_config.P2LabelStyle + 1) % 4);
        ApplyPreviewLabelStyles();
    }

    private void ModeCard_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null) return;

        var mode = CardModeSplit.IsChecked == true ? PlayMode.QteSplitModeB
                 : CardModeCoop.IsChecked == true ? PlayMode.CoopMerge
                 : PlayMode.TurnBased;

        _config.InitialMode = mode;
        _runner.SetMode(mode);
        RebuildGameCards();
    }

    private void BtnTestVote_Click(object sender, RoutedEventArgs e) => _runner.TriggerBlindVote();
    private void BtnSwapTurn_Click(object sender, RoutedEventArgs e) => _runner.SwitchTurnOrSwapHalves();
    private void BtnForceResolve_Click(object sender, RoutedEventArgs e) => _runner.ForceResolveVote();

    private void BtnEngineToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_runner.IsRunning) _runner.Stop();
        else _runner.Start();
        UpdateHeroControls();
    }

    private void UpdateHeroControls()
    {
        if (_runner.IsRunning)
        {
            BtnEngineToggle.Content = "⏸ 热座运行中（点此暂停）";
            BtnEngineToggle.Background = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            DotEngine.Fill = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            TxtRailStatus.Text = _runner.Sink.IsConnected ? " 虚拟手柄已连接" : " 预览模式 (缺驱动)";
        }
        else
        {
            BtnEngineToggle.Content = "▶ 开启热座";
            BtnEngineToggle.Background = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
            DotEngine.Fill = new SolidColorBrush(Color.FromRgb(0x71, 0x71, 0x7A));
            TxtRailStatus.Text = " 已暂停";
        }
    }

    private void ChkOverlayVisible_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null || !IsLoaded) return;
        bool next = ChkOverlayVisible.IsChecked == true;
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
        if (_suppressUiEvents || _runner is null || CmbOverlayAnchor.SelectedIndex < 0) return;
        _config.OverlayAnchor = (OverlayAnchor)CmbOverlayAnchor.SelectedIndex;
        _overlay.ApplyAnchorPosition(_config.OverlayAnchor, _config.OverlayCustomLeft, _config.OverlayCustomTop);
        _runner.UpdateConfig(_config);
    }

    private void BtnToggleUnlockOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (!_overlay.IsVisible) _overlay.Show();
        _overlay.TogglePositionUnlockMode();
    }

    // ==================== CONTROLLER HARDWARE DETECTION ====================

    private void RefreshControllerHardwareDetection(bool force)
    {
        var now = DateTime.UtcNow;
        if (!force && (now - _lastHardwareScanUtc).TotalSeconds < 2.5)
            return;

        _lastHardwareScanUtc = now;
        _cachedHidDevices = ControllerDetector.DetectPhysicalHidControllers();
        int? virtSlot = _runner.Sink.VirtualUserIndex;

        var sum1 = ControllerDetector.InspectXInputSlot(_config.P1Slot, virtSlot, _cachedHidDevices);
        var sum2 = ControllerDetector.InspectXInputSlot(_config.P2Slot, virtSlot, _cachedHidDevices);

        _p1DetectedBrand = sum1.InferredBrand;
        _p2DetectedBrand = sum2.InferredBrand;

        TxtP1DetectedType.Text = sum1.IsXInputConnected
            ? $"{sum1.InferredLabel} · 接口 {_config.P1Slot + 1}"
            : $"接口 {_config.P1Slot + 1} · 未插手柄";
        TxtP1DetectedType.Foreground = new SolidColorBrush(sum1.IsXInputConnected
            ? Color.FromRgb(0x3B, 0x82, 0xF6)
            : Color.FromRgb(0xA1, 0xA1, 0xAA));

        TxtP2DetectedType.Text = sum2.IsXInputConnected
            ? $"{sum2.InferredLabel} · 接口 {_config.P2Slot + 1}"
            : $"接口 {_config.P2Slot + 1} · 未插手柄";
        TxtP2DetectedType.Foreground = new SolidColorBrush(sum2.IsXInputConnected
            ? Color.FromRgb(0xE0, 0x5A, 0x47)
            : Color.FromRgb(0xA1, 0xA1, 0xAA));

        var nonVirtualHid = _cachedHidDevices.Where(d => !d.IsVirtualViGEm).ToList();
        bool hasPsOrSwitch = nonVirtualHid.Any(d => d.Brand is ControllerBrandKind.PlayStation or ControllerBrandKind.Nintendo);
        if (hasPsOrSwitch && (!sum1.IsXInputConnected || !sum2.IsXInputConnected))
        {
            TxtHidNotice.Text = "检测到 PS/Switch 手柄，如未响应请开启 Steam 输入或 DS4Windows";
        }
        else
        {
            string virtInfo = virtSlot.HasValue ? $" · 虚拟1P占槽位{virtSlot.Value + 1}" : "";
            TxtHidNotice.Text = nonVirtualHid.Count > 0
                ? $"已识别 {nonVirtualHid.Count} 只实体手柄{virtInfo}"
                : string.Empty;
        }

        ApplyPreviewLabelStyles();
    }

    private void ApplyPreviewLabelStyles()
    {
        var s1 = ControllerDetector.ResolveLabelStyle(_config.P1LabelStyle, _p1DetectedBrand);
        var s2 = ControllerDetector.ResolveLabelStyle(_config.P2LabelStyle, _p2DetectedBrand);
        _runner?.SetDisplayStyles(s1, s2);
        PadPreviewP1.SetLabelStyle(s1);
        PadPreviewP2.SetLabelStyle(s2);
        RefreshInteractiveMapperBadges();
    }

    // ==================== VISUAL LINE-ART CONTROLLER MAPPER ====================

    private void RefreshMapperPlayerDropdown()
    {
        int prevIdx = CmbMapPlayer.SelectedIndex;
        _suppressUiEvents = true;
        CmbMapPlayer.Items.Clear();
        CmbMapPlayer.Items.Add($"玩家 1 ({_config.P1Name})");
        CmbMapPlayer.Items.Add($"玩家 2 ({_config.P2Name})");
        foreach (var extra in _config.ExtraControllers.Where(x => x.Enabled))
        {
            CmbMapPlayer.Items.Add($"{extra.Id} ({extra.DisplayName})");
        }
        CmbMapPlayer.SelectedIndex = prevIdx >= 0 && prevIdx < CmbMapPlayer.Items.Count ? prevIdx : 0;
        _suppressUiEvents = false;
        RefreshMapperExtraCheckboxes();
    }

    private GamepadRemapConfig CurrentEditingRemap
    {
        get
        {
            int idx = CmbMapPlayer.SelectedIndex;
            if (idx == 1) return _config.P2Remap;
            if (idx >= 2)
            {
                var enabled = _config.ExtraControllers.Where(e => e.Enabled).ToList();
                if (idx - 2 < enabled.Count) return enabled[idx - 2].Remap;
            }
            return _config.P1Remap;
        }
    }

    private ControllerLabelStyle CurrentEditingLabelStyle
    {
        get
        {
            int idx = CmbMapPlayer.SelectedIndex;
            if (idx == 1) return ControllerDetector.ResolveLabelStyle(_config.P2LabelStyle, _p2DetectedBrand);
            if (idx == 0) return ControllerDetector.ResolveLabelStyle(_config.P1LabelStyle, _p1DetectedBrand);
            return ControllerLabelStyle.Xbox;
        }
    }

    private void CmbMapPlayer_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        RefreshMapperExtraCheckboxes();
        RefreshInteractiveMapperBadges();
    }

    private void RefreshMapperExtraCheckboxes()
    {
        _suppressUiEvents = true;
        var remap = CurrentEditingRemap;
        ChkSwapSticks.IsChecked = remap.SwapLeftRightSticks;
        ChkInvertLY.IsChecked = remap.InvertLeftStickY;
        _suppressUiEvents = false;
    }

    private void RemapOpt_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null) return;
        var remap = CurrentEditingRemap;
        remap.SwapLeftRightSticks = ChkSwapSticks.IsChecked == true;
        remap.InvertLeftStickY = ChkInvertLY.IsChecked == true;
        _runner.UpdateConfig(_config);
    }

    private void BtnResetRemap_Click(object sender, RoutedEventArgs e)
    {
        var remap = CurrentEditingRemap;
        remap.PhysicalToVirtual = GamepadRemapConfig.CreateIdentityMap();
        remap.SwapLeftRightSticks = false;
        remap.InvertLeftStickY = false;
        remap.InvertRightStickY = false;
        RefreshMapperExtraCheckboxes();
        RefreshInteractiveMapperBadges();
        _runner.UpdateConfig(_config);
        TxtMapperPrompt.Text = "✅ 已恢复默认按键映射！";
    }

    private void RefreshInteractiveMapperBadges()
    {
        PadInteractiveMapper?.UpdateRemapBadges(CurrentEditingRemap, CurrentEditingLabelStyle);
    }

    private void PadInteractiveMapper_ButtonClicked(GamepadButtons virtualBtn)
    {
        _captureMode = CaptureMode.VisualPadButton;
        _captureTargetVirtualBtn = virtualBtn;
        _comboAccumulator = GamepadButtons.None;
        PadInteractiveMapper.SetCaptureTarget(virtualBtn);
        TxtMapperPrompt.Text = $"👉 请直接按一下【{CmbMapPlayer.SelectedItem}】手柄上的任意按键，把它绑成【{ShortBtn(virtualBtn)}】！（Esc 取消）";
    }

    private void PadInteractiveMapper_ButtonRightClicked(GamepadButtons virtualBtn)
    {
        CurrentEditingRemap.BindVirtualToPhysical(virtualBtn, GamepadButtons.None);
        PadInteractiveMapper.SetCaptureTarget(GamepadButtons.None);
        RefreshInteractiveMapperBadges();
        _runner.UpdateConfig(_config);
        TxtMapperPrompt.Text = $"🚫 已禁用按键【{ShortBtn(virtualBtn)}】（再次左键点击可重新录入）";
    }

    private void BtnCaptureComboVote_Click(object sender, RoutedEventArgs e)
        => StartComboCapture(CaptureMode.ComboVoteTrigger, "请按任意手柄上想用来【发起盲投】的键或组合键...");

    private void BtnCaptureComboMode_Click(object sender, RoutedEventArgs e)
        => StartComboCapture(CaptureMode.ComboModeToggle, "请按任意手柄上想用来【切换半边合体】的组合键...");

    private void BtnCaptureComboSwitch_Click(object sender, RoutedEventArgs e)
        => StartComboCapture(CaptureMode.ComboSwitchTurn, "请按任意手柄上想用来【换人/对调】的组合键...");

    private void StartComboCapture(CaptureMode mode, string prompt)
    {
        _captureMode = mode;
        _comboAccumulator = GamepadButtons.None;
        PadInteractiveMapper.SetCaptureTarget(GamepadButtons.None);
        TxtMapperPrompt.Text = $"⚡ {prompt}（按住后松开即保存，Esc 取消）";
    }

    private void CancelCapture(string msg)
    {
        _captureMode = CaptureMode.None;
        _comboAccumulator = GamepadButtons.None;
        PadInteractiveMapper.SetCaptureTarget(GamepadButtons.None);
        TxtMapperPrompt.Text = msg;
    }

    private void RebuildSplitChips()
    {
        SplitChipsPanel.Children.Clear();

        void AddChip(string label, Func<SplitOwner> getter, Action<SplitOwner> setter)
        {
            var btn = new Button
            {
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(11, 6, 11, 6),
                Cursor = Cursors.Hand,
                Style = (Style)FindResource("SecondaryPillButton")
            };

            void RefreshChip()
            {
                var owner = getter();
                (string prefix, Color bg, Color border) = owner switch
                {
                    SplitOwner.LeftHalf => ("🔵 左手", Color.FromRgb(0x18, 0x26, 0x3E), Color.FromRgb(0x3B, 0x82, 0xF6)),
                    SplitOwner.RightHalf => ("🟠 右手", Color.FromRgb(0x3B, 0x1F, 0x1C), Color.FromRgb(0xE0, 0x5A, 0x47)),
                    _ => ("🟣 都能按", Color.FromRgb(0x18, 0x33, 0x29), Color.FromRgb(0x10, 0xB9, 0x81))
                };
                btn.Content = $"{prefix} · {label}";
                btn.Background = new SolidColorBrush(bg);
                btn.BorderBrush = new SolidColorBrush(border);
            }

            RefreshChip();
            btn.Click += (_, _) =>
            {
                var next = (SplitOwner)(((int)getter() + 1) % 3);
                setter(next);
                RefreshChip();
                _runner?.UpdateConfig(_config);
            };
            SplitChipsPanel.Children.Add(btn);
        }

        AddChip("左摇杆", () => _config.SplitLayout.LeftStickOwner, v => _config.SplitLayout.LeftStickOwner = v);
        AddChip("右摇杆", () => _config.SplitLayout.RightStickOwner, v => _config.SplitLayout.RightStickOwner = v);
        AddChip("LT", () => _config.SplitLayout.LeftTriggerOwner, v => _config.SplitLayout.LeftTriggerOwner = v);
        AddChip("RT", () => _config.SplitLayout.RightTriggerOwner, v => _config.SplitLayout.RightTriggerOwner = v);

        GamepadButtons[] mainSplitButtons =
        [
            GamepadButtons.A, GamepadButtons.B, GamepadButtons.X, GamepadButtons.Y,
            GamepadButtons.LeftShoulder, GamepadButtons.RightShoulder,
            GamepadButtons.DPadUp, GamepadButtons.Start
        ];

        foreach (var b in mainSplitButtons)
        {
            var captured = b;
            var def = (InputCombiner.LeftHalfButtons & captured) != 0 ? SplitOwner.LeftHalf : SplitOwner.RightHalf;
            AddChip(
                ShortBtn(captured),
                () => _config.SplitLayout.ButtonOwners.GetValueOrDefault(captured, def),
                v => _config.SplitLayout.ButtonOwners[captured] = v);
        }
    }

    private void BtnResetSplit_Click(object sender, RoutedEventArgs e)
    {
        _config.SplitLayout = new SplitLayoutConfig();
        RebuildSplitChips();
        _runner.UpdateConfig(_config);
    }

    // ==================== PARTY & QR CODE ====================

    private void UpdateQrCodeIfNeeded()
    {
        int port = _runner.WebBoundPort > 0 ? _runner.WebBoundPort : _config.WebVotePort;
        if (port == _lastQrPort && ImgQrCode.Source is not null)
            return;

        _lastQrPort = port;
        var urls = WebVoteServer.GetLanUrls(port);
        string targetUrl = urls[0];
        TxtLanUrlBig.Text = _config.EnableWebVoting ? targetUrl : "手机扫码投票已关闭";

        try
        {
            byte[] pngBytes = PngByteQRCodeHelper.GetQRCode(targetUrl, QRCodeGenerator.ECCLevel.Q, 10);
            using var ms = new MemoryStream(pngBytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            ImgQrCode.Source = bmp;
        }
        catch { }
    }

    private void BtnCopyLanUrl_Click(object sender, RoutedEventArgs e)
    {
        int port = _runner.WebBoundPort > 0 ? _runner.WebBoundPort : _config.WebVotePort;
        string url = WebVoteServer.GetLanUrls(port)[0];
        Clipboard.SetText(url);
        MessageBox.Show(this, $"已复制投票链接：\n{url}\n\n同一 Wi-Fi 下发给朋友打开就能投票！", "已复制", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnClearWebVoters_Click(object sender, RoutedEventArgs e) => _runner.ClearWebVoters();

    private void PartySetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null) return;
        var p3 = EnsureP3Config();
        p3.Enabled = ChkP3Enabled.IsChecked == true;
        p3.XInputSlot = Math.Clamp(CmbP3Slot.SelectedIndex, 0, 3);
        p3.DisplayName = string.IsNullOrWhiteSpace(TxtP3Name.Text) ? "玩家 3" : TxtP3Name.Text.Trim();
        _config.EnableWebVoting = ChkWebVoteSwitch.IsChecked == true;
        _runner.UpdateConfig(_config);
        _lastQrPort = -1;
        UpdateQrCodeIfNeeded();
    }

    // ==================== WIZARD, DRIVERS & HIDHIDE ====================

    private static string ResolveAppExePath()
    {
        string exeCandidate = Path.Combine(AppContext.BaseDirectory, "TwdHotseat.exe");
        return File.Exists(exeCandidate) ? exeCandidate : (Environment.ProcessPath ?? exeCandidate);
    }

    private void RefreshDriverDiagnostics()
    {
        var report = DriverDetector.Detect();
        _driversReady = report.AllReady;

        string exePath = ResolveAppExePath();
        var hidStatus = HidHideService.QueryStatus(report.HidHideCliPath, exePath);
        _hidHideProtected = hidStatus.IsFullyProtected;

        TxtWizStep1.Text = report.ViGEmBusInstalled
            ? "1. 虚拟手柄插件 (ViGEmBus)：✅ 已安装"
            : "1. 虚拟手柄插件 (ViGEmBus)：⚠️ 未安装（必须安装才能让游戏认出虚拟手柄）";

        if (!report.HidHideInstalled)
        {
            TxtWizStep2.Text = "2. 防抢手柄插件 (HidHide)：⚠️ 未安装（必须安装才能防游戏直接抢走手柄）";
        }
        else if (hidStatus.IsFullyProtected)
        {
            TxtWizStep2.Text = $"2. 防抢手柄保护：✅ 已开启（已保护 {hidStatus.PresentPhysicalDevices.Count} 只实体手柄）";
        }
        else
        {
            TxtWizStep2.Text = $"2. 防抢手柄保护：⚠️ 未开启（检测到 {hidStatus.PresentPhysicalDevices.Count} 只实体手柄尚未隐藏）";
        }

        if (!_driversReady)
        {
            BannerCard.Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x1F, 0x12));
            BannerCard.BorderBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06));
            TxtBannerTitle.Text = "⚠️ 还差小组件没装，当前处于预览模式";
            TxtBannerTitle.Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24));
            TxtBannerDesc.Text = "现在能点按键看线条图发光，但进游戏前需要点击右侧安装必需的虚拟手柄组件。";
            BtnBannerAction.Content = "⬇️ 一键安装组件";
            BtnBannerAction.Background = new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06));
        }
        else if (!_hidHideProtected)
        {
            BannerCard.Background = new SolidColorBrush(Color.FromRgb(0x18, 0x20, 0x30));
            BannerCard.BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
            TxtBannerTitle.Text = "🛡️ 还差一步：开启【防抢手柄保护】";
            TxtBannerTitle.Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xC5, 0xFD));
            TxtBannerDesc.Text = "不开启防抢会导致游戏只认1号手柄、或切出时变成键盘提示！点右边按钮并在弹窗点“是”即可一键搞定。";
            BtnBannerAction.Content = "🛡️ 一键开启防抢 (点一次是)";
            BtnBannerAction.Background = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
        }
        else
        {
            BannerCard.Background = new SolidColorBrush(Color.FromRgb(0x14, 0x26, 0x20));
            BannerCard.BorderBrush = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            TxtBannerTitle.Text = "✅ 防抢保护已开启，可以直接进游戏开玩！";
            TxtBannerTitle.Foreground = new SolidColorBrush(Color.FromRgb(0x6E, 0xE7, 0xB7));
            TxtBannerDesc.Text = $"游戏现在只能看到唯一的虚拟手柄（槽位 {(_runner.Sink.VirtualUserIndex ?? 0) + 1}），会原生显示手柄按键提示。平时玩其他双人游戏可点右侧关闭。";
            BtnBannerAction.Content = "🔓 退出防抢模式";
            BtnBannerAction.Background = new SolidColorBrush(Color.FromRgb(0x27, 0x27, 0x2A));
        }

        UpdateHeroControls();
    }

    private void BtnBannerAction_Click(object sender, RoutedEventArgs e)
    {
        if (!_driversReady)
        {
            RunDriverInstallerScript();
            return;
        }

        if (_hidHideProtected)
            DisableHidHideProtection();
        else
            EnableOneClickHidHideProtection();
    }

    private void BtnRecheckDrivers_Click(object sender, RoutedEventArgs e)
    {
        RefreshDriverDiagnostics();
        RefreshControllerHardwareDetection(force: true);
    }

    private void BtnRunDriverInstaller_Click(object sender, RoutedEventArgs e) => RunDriverInstallerScript();
    private void BtnOpenHidHideWizard_Click(object sender, RoutedEventArgs e) => EnableOneClickHidHideProtection();
    private void BtnDisableHidHide_Click(object sender, RoutedEventArgs e) => DisableHidHideProtection();

    private void RunDriverInstallerScript()
    {
        string? dir = AppContext.BaseDirectory;
        string? batPath = null;
        for (int i = 0; i < 6 && dir is not null; i++)
        {
            string candidate = Path.Combine(dir, "scripts", "install-drivers.bat");
            if (File.Exists(candidate))
            {
                batPath = candidate;
                break;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }

        if (batPath is not null)
        {
            Process.Start(new ProcessStartInfo { FileName = batPath, UseShellExecute = true });
        }
        else
        {
            MessageBox.Show(this,
                "请安装以下两个开源驱动：\n1. ViGEmBus: https://github.com/nefarius/ViGEmBus/releases\n2. HidHide: https://github.com/nefarius/HidHide/releases",
                "驱动下载指引", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void EnableOneClickHidHideProtection()
    {
        var report = DriverDetector.Detect();
        if (!report.HidHideInstalled || string.IsNullOrEmpty(report.HidHideCliPath))
        {
            MessageBox.Show(this, "尚未检测到 HidHide，请先安装 HidHide 驱动组件。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string exePath = ResolveAppExePath();
        var status = HidHideService.QueryStatus(report.HidHideCliPath, exePath);
        if (status.PresentPhysicalDevices.Count == 0)
        {
            MessageBox.Show(this, "未检测到已插入的物理游戏手柄，请先插好两只手柄后再点一次！", "未检测到手柄", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        bool ok = HidHideService.ApplyOneClickProtection(report.HidHideCliPath, exePath, status.PresentPhysicalDevices);
        if (ok)
        {
            _runner.ReconnectVirtualController();
            RefreshDriverDiagnostics();
            RefreshControllerHardwareDetection(force: true);

            string names = string.Join("、", status.PresentPhysicalDevices.Select(d => d.FriendlyName));
            MessageBox.Show(this,
                $"✅ 已自动加白本软件并隐藏以下物理手柄：\n{names}\n\n现在可以重新打开或切回《行尸走肉：终极版》开玩（如果游戏开着，建议重启一下游戏让它只认虚拟1P手柄）。",
                "防抢保护开启成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show(this, "需要在弹出的管理员权限弹窗中点击【是】才能完成防抢保护配置。", "未授权", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DisableHidHideProtection()
    {
        var report = DriverDetector.Detect();
        if (!report.HidHideInstalled || string.IsNullOrEmpty(report.HidHideCliPath))
            return;

        if (HidHideService.SetCloakEnabled(report.HidHideCliPath, false))
        {
            RefreshDriverDiagnostics();
            MessageBox.Show(this, "🔓 已关闭防抢隐藏，所有实体手柄已恢复对系统和其他游戏可见。", "已恢复普通模式", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void AdvSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null) return;

        _config.BorderlessFocusFreeze = ChkFocusFreeze.IsChecked == true;
        _config.EnableHandoffBuzz = ChkHandoffBuzz.IsChecked == true;
        _config.ForwardGameRumble = ChkForwardRumble.IsChecked == true;
        _config.TieBreaker = (TieBreakerRule)Math.Clamp(CmbTieBreaker.SelectedIndex, 0, 2);
        _config.AutoRotateEveryNVotes = CmbAutoRotate.SelectedIndex switch
        {
            0 => 0,
            1 => 1,
            2 => 2,
            3 => 3,
            _ => 5
        };
        _config.FocusRestoreDelayMs = (int)SliderFocusDelay.Value;
        TxtDelayLabel.Text = $"切回游戏延迟 ({_config.FocusRestoreDelayMs} ms)：";
        _config.TargetProcessHint = TxtProcessHint.Text.Trim();

        if (int.TryParse(TxtWebPort.Text, out int port) && port is >= 1024 and <= 65535)
        {
            _config.WebVotePort = port;
        }

        _runner.UpdateConfig(_config);
        _lastQrPort = -1;
        UpdateQrCodeIfNeeded();
    }

    private void BtnSaveProfile_Click(object sender, RoutedEventArgs e)
    {
        _profileStore.Save(_config);
        _profiles = _profileStore.LoadAll();
        RebuildGameCards();
        MessageBox.Show(this, $"已保存配置：【{_config.ProfileName}】", "保存成功", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnSaveAsProfile_Click(object sender, RoutedEventArgs e)
    {
        string? name = PromptSimpleDialog("添加新游戏 / 另存档案", "输入游戏名称（例如：黑相集 / 双人成行）：", _config.ProfileName + " - 新版");
        if (string.IsNullOrWhiteSpace(name)) return;

        _config.ProfileName = name.Trim();
        _profileStore.Save(_config);
        _profiles = _profileStore.LoadAll();
        SyncUiFromConfig();
        RebuildGameCards();
    }

    private void BtnDeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_profiles.Count <= 1)
        {
            MessageBox.Show(this, "至少需要保留 1 个游戏档案哦。", "无法删除", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (MessageBox.Show(this, $"确定删除【{_config.ProfileName}】吗？", "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _profileStore.Delete(_config.ProfileName);
        _profiles = _profileStore.LoadAll();
        SwitchToProfile(_profiles[0]);
    }

    // ==================== MAIN WINDOW TELEMETRY (SKIPPED WHEN MINIMIZED) ====================

    private void OnTelemetryUpdated(LiveTelemetry t)
    {
        Dispatcher.BeginInvoke(() =>
        {
            // Decouple heavy SVG loop from overlay when MainWindow is minimized or hidden
            if (WindowState == WindowState.Minimized || !IsVisible)
                return;

            RefreshControllerHardwareDetection(force: false);

            DotP1.Fill = new SolidColorBrush(t.P1Connected ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0x71, 0x71, 0x7A));
            DotP2.Fill = new SolidColorBrush(t.P2Connected ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0x71, 0x71, 0x7A));

            if (PagePlay.Visibility == Visibility.Visible)
            {
                PadPreviewP1.UpdateLiveState(t.P1Raw);
                PadPreviewP2.UpdateLiveState(t.P2Raw);
            }

            TxtPlayHintBig.Text = t.IsMergingPaused
                ? "当前状态：⏸ 手柄合并已暂停（按 Ctrl+Shift+M 恢复）"
                : $"当前状态：{t.Snapshot.StatusMessage}";
            TxtRailSub.Text = $"{t.Snapshot.Voters.Count} 人参与 · 已投 {t.Snapshot.CompletedVotes} 轮";

            _suppressUiEvents = true;
            CardModeTurn.IsChecked = t.Snapshot.Mode == PlayMode.TurnBased;
            CardModeSplit.IsChecked = t.Snapshot.Mode == PlayMode.QteSplitModeB;
            CardModeCoop.IsChecked = t.Snapshot.Mode == PlayMode.CoopMerge;
            _suppressUiEvents = false;

            if (PageParty.Visibility == Visibility.Visible)
            {
                UpdatePartyVoterPills(t.Snapshot, t.P1Connected, t.P2Connected);
            }

            if (PageMap.Visibility == Visibility.Visible)
            {
                int playerIdx = CmbMapPlayer.SelectedIndex;
                var liveFocusState = playerIdx == 0 ? t.P1Raw
                                   : playerIdx == 1 ? t.P2Raw
                                   : t.ExtraRawStates.Values.FirstOrDefault();
                PadInteractiveMapper.UpdateLiveState(liveFocusState);

                string rawP1Txt = t.P1Raw.Buttons == GamepadButtons.None ? "无" : t.P1Raw.Buttons.ToString();
                string rawP2Txt = t.P2Raw.Buttons == GamepadButtons.None ? "无" : t.P2Raw.Buttons.ToString();
                TxtMapperLiveRaw.Text = $"P1:[{rawP1Txt}]  P2:[{rawP2Txt}]";

                if (_captureMode != CaptureMode.None)
                    ProcessMapperCapture(t.P1Raw, t.P2Raw, t.ExtraRawStates);
            }

            _prevRawP1 = t.P1Raw;
            _prevRawP2 = t.P2Raw;
            foreach (var (id, st) in t.ExtraRawStates)
                _prevExtraRaw[id] = st;
        });
    }

    private void UpdatePartyVoterPills(HotseatSnapshot snap, bool p1Conn, bool p2Conn)
    {
        PartyVotersPanel.Children.Clear();
        foreach (var v in snap.Voters)
        {
            string icon = v.IsWebVoter ? "📱" : "🎮";
            bool online = v.VoterId == "P1" ? p1Conn : (v.VoterId == "P2" ? p2Conn : v.IsConnected);
            string sub = snap.VotePhase == VotePhase.Voting
                ? (v.HasVoted ? "已投 ✓" : "思考中...")
                : (online ? "在线" : "未连手柄");

            var bd = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 8, 8),
                Background = new SolidColorBrush(online ? Color.FromRgb(0x18, 0x22, 0x33) : Color.FromRgb(0x20, 0x20, 0x25)),
                BorderBrush = new SolidColorBrush(v.HasVoted ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1)
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = $"{icon} {v.DisplayName}", FontWeight = FontWeights.Bold, FontSize = 13 });
            sp.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = new SolidColorBrush(online ? Color.FromRgb(0x6E, 0xE7, 0xB7) : Color.FromRgb(0xA1, 0xA1, 0xAA)) });
            bd.Child = sp;
            PartyVotersPanel.Children.Add(bd);
        }
    }

    private void ProcessMapperCapture(GamepadState rawP1, GamepadState rawP2, IReadOnlyDictionary<string, GamepadState> extras)
    {
        if (_captureMode is CaptureMode.ComboVoteTrigger or CaptureMode.ComboModeToggle or CaptureMode.ComboSwitchTurn)
        {
            var combined = rawP1.Buttons | rawP2.Buttons;
            foreach (var st in extras.Values) combined |= st.Buttons;

            if (combined != GamepadButtons.None)
            {
                _comboAccumulator |= combined;
                TxtMapperPrompt.Text = $"已按住 [{_comboAccumulator}]，松开按键即保存...";
                return;
            }

            if (_comboAccumulator != GamepadButtons.None)
            {
                var captured = _comboAccumulator;
                if (_captureMode == CaptureMode.ComboVoteTrigger)
                {
                    _config.VoteTrigger = VoteTriggerMode.CustomCombo;
                    _config.VoteTriggerCombo = captured;
                }
                else if (_captureMode == CaptureMode.ComboModeToggle)
                {
                    _config.ModeToggleCombo = captured;
                }
                else
                {
                    _config.SwitchTurnCombo = captured;
                }
                RefreshComboButtonLabels();
                _runner.UpdateConfig(_config);
                CancelCapture($"✅ 组合键已设为 [{captured}]！");
            }
            return;
        }

        int playerIdx = CmbMapPlayer.SelectedIndex;
        GamepadButtons? newlyPressed = null;

        if (playerIdx == 0)
            newlyPressed = GetFirstNewlyPressed(rawP1, _prevRawP1);
        else if (playerIdx == 1)
            newlyPressed = GetFirstNewlyPressed(rawP2, _prevRawP2);
        else
        {
            var enabled = _config.ExtraControllers.Where(e => e.Enabled).ToList();
            if (playerIdx - 2 < enabled.Count && extras.TryGetValue(enabled[playerIdx - 2].Id, out var curEx))
            {
                _prevExtraRaw.TryGetValue(enabled[playerIdx - 2].Id, out var prevEx);
                newlyPressed = GetFirstNewlyPressed(curEx, prevEx);
            }
        }

        if (!newlyPressed.HasValue) return;

        CurrentEditingRemap.BindVirtualToPhysical(_captureTargetVirtualBtn, newlyPressed.Value);
        RefreshInteractiveMapperBadges();
        _runner.UpdateConfig(_config);
        CancelCapture($"✅ 绑定成功！按下实体 [{ShortBtn(newlyPressed.Value)}] 现在会触发游戏里的 [{ShortBtn(_captureTargetVirtualBtn)}]！");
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

    private void OnFocusActionRequested(FocusAction action)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (action == FocusAction.StealFocusForVote)
            {
                _runner.CaptureGameWindowBeforeFocusSteal(_ownHandles);
                EnsureFocusCatcherWindow();
                _runner.FocusWindowHandle(new WindowInteropHelper(_focusCatcherWindow!).Handle);
            }
            else if (action == FocusAction.RestoreGameFocus)
            {
                _focusCatcherWindow?.Hide();
                _runner.RestoreGameWindowFocus();
            }
        });
    }

    private void EnsureFocusCatcherWindow()
    {
        if (_focusCatcherWindow is null)
        {
            _focusCatcherWindow = new Window
            {
                Width = 1,
                Height = 1,
                Left = -10000,
                Top = -10000,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                Topmost = false
            };
            _focusCatcherWindow.Show();
            _ownHandles.Add(new WindowInteropHelper(_focusCatcherWindow).Handle);
        }
        else if (!_focusCatcherWindow.IsVisible)
        {
            _focusCatcherWindow.Show();
        }
        _focusCatcherWindow.Activate();
    }

    private static string ShortBtn(GamepadButtons btn) => btn switch
    {
        GamepadButtons.LeftShoulder => "LB",
        GamepadButtons.RightShoulder => "RB",
        GamepadButtons.LeftThumb => "L3",
        GamepadButtons.RightThumb => "R3",
        GamepadButtons.DPadUp => "上",
        GamepadButtons.DPadDown => "下",
        GamepadButtons.DPadLeft => "左",
        GamepadButtons.DPadRight => "右",
        _ => btn.ToString()
    };

    private string? PromptSimpleDialog(string title, string prompt, string defaultValue)
    {
        var win = new Window
        {
            Title = title,
            Width = 420,
            Height = 185,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1B)),
            Foreground = Brushes.White
        };

        var sp = new StackPanel { Margin = new Thickness(18) };
        sp.Children.Add(new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 10), FontSize = 13 });
        var tb = new TextBox { Text = defaultValue, Margin = new Thickness(0, 0, 0, 14) };
        sp.Children.Add(tb);

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "确定", Width = 84, Margin = new Thickness(0, 0, 8, 0), Style = (Style)FindResource("PrimaryPillButton"), Padding = new Thickness(10, 6, 10, 6) };
        var cancel = new Button { Content = "取消", Width = 84, Style = (Style)FindResource("SecondaryPillButton"), Padding = new Thickness(10, 6, 10, 6) };
        ok.Click += (_, _) => { win.DialogResult = true; win.Close(); };
        cancel.Click += (_, _) => { win.DialogResult = false; win.Close(); };
        row.Children.Add(ok);
        row.Children.Add(cancel);
        sp.Children.Add(row);

        win.Content = sp;
        return win.ShowDialog() == true ? tb.Text : null;
    }
}
