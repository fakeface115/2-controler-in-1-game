using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using TwdHotseat.App.Controls;
using TwdHotseat.App.Services;
using TwdHotseat.Core.Models;
using TwdHotseat.Core.Native;
using TwdHotseat.Core.Services;

namespace TwdHotseat.App.UI;

public partial class MainWindow : Window
{
    private static readonly (OverlayAnchor Anchor, string Label)[] AnchorOptions =
    [
        (OverlayAnchor.TopCenter, "顶部居中 (灵动岛)"),
        (OverlayAnchor.BottomRight, "右下角"),
        (OverlayAnchor.BottomLeft, "左下角"),
        (OverlayAnchor.TopRight, "右上角"),
        (OverlayAnchor.TopLeft, "左上角"),
        (OverlayAnchor.Custom, "自定义拖拽")
    ];

    private readonly MergerConfigStore _configStore = new();
    private readonly MergerSettingsEnvelope _settingsEnvelope;
    private MergerConfig _config;

    private readonly OverlayWindow _overlay = new();
    private readonly MergerRunner _runner;
    private readonly GamepadCloakService _cloakService = new();
    private readonly DispatcherTimer _uiRenderTimer;
    private readonly DispatcherTimer _autoSaveTimer;

    private bool _isSidebarExpanded = true;
    private bool _suppressUiEvents;
    private bool _driversReady;
    private bool _hidProtected;
    private bool _hidGuardBusy;
    private bool _showAllPhysicalSlots;
    private string _lastLayoutKey = string.Empty;
    private string _lastOverlayStatusKey = string.Empty;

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

        _wireControls = [WireP1, WireP2, WireP3];
        _playerCards = [CardP1, CardP2, CardP3];
        _tokenBadges = [TokenBadge1, TokenBadge2, TokenBadge3];
        _metaTexts = [TxtMeta1, TxtMeta2, TxtMeta3];
        _modelTexts = [TxtModel1, TxtModel2, TxtModel3];
        _slotButtons = [BtnSlot1, BtnSlot2, BtnSlot3];
        _enableSwitches = [ChkEnable1, ChkEnable2, ChkEnable3];
        _nickBoxes = [TxtNick1, TxtNick2, TxtNick3];

        _settingsEnvelope = _configStore.Load();
        _config = MergerConfigStore.CloneConfig(MergerConfigStore.GetActiveProfile(_settingsEnvelope).Config);
        Wpf.Ui.Appearance.ApplicationThemeManager.Apply(Wpf.Ui.Appearance.ApplicationTheme.Dark);

        _autoSaveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _autoSaveTimer.Tick += (_, _) =>
        {
            _autoSaveTimer.Stop();
            SaveActiveProfileNow();
        };

        InitializeCombos();
        RefreshProfileCombo();
        ApplyConfigToUi(_config);
        UpdatePhysicalCardsLayout([0, 1]);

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
            _config.OverlayEnabled = enabled;
            _overlay.ConfigureVisibility(_config.OverlayEnabled, _config.OverlayAlwaysShowActiveBadge);
            if (enabled && !_overlay.IsVisible) _overlay.Show();
            ScheduleAutoSave();
        });

        _overlay.CustomPositionCommitted += (left, top) =>
        {
            _config.OverlayAnchor = OverlayAnchor.Custom;
            _config.OverlayCustomLeft = left;
            _config.OverlayCustomTop = top;
            _suppressUiEvents = true;
            SelectAnchorInCombo(OverlayAnchor.Custom);
            _suppressUiEvents = false;
            _runner.UpdateConfig(_config);
            ScheduleAutoSave();
        };

        // 60fps UI loop strictly decoupled from 250Hz polling thread
        _uiRenderTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _uiRenderTimer.Tick += OnUiRenderTick;

        Loaded += (_, _) =>
        {
            if (RootShell is not null && RootScale is not null)
            {
                RootShell.Opacity = 0;
                RootScale.ScaleX = 0.985;
                RootScale.ScaleY = 0.985;

                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                RootShell.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
                RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.985, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
                RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.985, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
            }

            _overlay.ConfigureVisibility(_config.OverlayEnabled, _config.OverlayAlwaysShowActiveBadge);
            _overlay.ApplyAnchorPosition(_config.OverlayAnchor, _config.OverlayCustomLeft, _config.OverlayCustomTop);
            _overlay.Show();

            _runner.Start();
            _ = InitializeCloakOnStartupAsync();
            _uiRenderTimer.Start();
        };

        Closing += (_, _) =>
        {
            _autoSaveTimer.Stop();
            SaveActiveProfileNow();
            _uiRenderTimer.Stop();
            _runner.Dispose();
            try { _cloakService.DisposeAsync().AsTask().Wait(3000); } catch { }
            _overlay.Close();
        };
    }

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyWin11Backdrop();
    }

    private void ApplyWin11Backdrop()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            int darkMode = 1;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

            int backdropType = DWMSBT_TRANSIENTWINDOW;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType, sizeof(int));

            Wpf.Ui.Controls.WindowBackdrop.ApplyBackdrop(this, Wpf.Ui.Controls.WindowBackdropType.Acrylic);
        }
        catch
        {
            // Ignore on Windows 10 or systems without DWM Acrylic support
        }
    }

    private void BtnToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        _isSidebarExpanded = !_isSidebarExpanded;
        double targetWidth = _isSidebarExpanded ? 200 : 56;
        BtnToggleSidebar.Tag = _isSidebarExpanded
            ? Wpf.Ui.Controls.SymbolRegular.PanelLeftContract16
            : Wpf.Ui.Controls.SymbolRegular.PanelLeftExpand16;

        var anim = new DoubleAnimationUsingKeyFrames();
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(targetWidth, TimeSpan.FromMilliseconds(165), new KeySpline(0, 0, 0, 1)));
        SidebarPanel.BeginAnimation(WidthProperty, anim);
    }

    private void PageNav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageStage is null || PageModes is null || PageRules is null || PageStudio is null)
            return;

        FrameworkElement targetPage = sender == RadNavModes
            ? PageModes
            : sender == RadNavRules
                ? PageRules
                : sender == RadNavStudio
                    ? PageStudio
                    : PageStage;

        (FrameworkElement Page, TranslateTransform Offset)[] pages =
        [
            (PageStage, PageStageOffset),
            (PageModes, PageModesOffset),
            (PageRules, PageRulesOffset),
            (PageStudio, PageStudioOffset)
        ];

        var spline = new KeySpline(0, 0, 0, 1);
        foreach (var (page, offset) in pages)
        {
            if (page == targetPage)
            {
                page.Visibility = Visibility.Visible;
                var opAnim = new DoubleAnimationUsingKeyFrames();
                opAnim.KeyFrames.Add(new LinearDoubleKeyFrame(0, TimeSpan.Zero));
                opAnim.KeyFrames.Add(new SplineDoubleKeyFrame(1, TimeSpan.FromMilliseconds(165), spline));
                page.BeginAnimation(OpacityProperty, opAnim);

                var yAnim = new DoubleAnimationUsingKeyFrames();
                yAnim.KeyFrames.Add(new LinearDoubleKeyFrame(10, TimeSpan.Zero));
                yAnim.KeyFrames.Add(new SplineDoubleKeyFrame(0, TimeSpan.FromMilliseconds(175), spline));
                offset.BeginAnimation(TranslateTransform.YProperty, yAnim);
            }
            else
            {
                page.Visibility = Visibility.Collapsed;
                page.Opacity = 0;
            }
        }
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void InitializeCombos()
    {
        _suppressUiEvents = true;

        CmbAnchor.Items.Clear();
        foreach (var (_, label) in AnchorOptions)
            CmbAnchor.Items.Add(label);
        CmbAnchor.SelectedIndex = 0;

        CmbVoteTrigger.Items.Clear();
        CmbVoteTrigger.Items.Add("View+Start (防误触)");
        CmbVoteTrigger.Items.Add("长按 View (0.25s)");
        CmbVoteTrigger.Items.Add("单按 View");
        CmbVoteTrigger.SelectedIndex = 0;

        CmbVotePermission.Items.Clear();
        CmbVotePermission.Items.Add("仅当前控场可开投");
        CmbVotePermission.Items.Add("全员可开投 (8s防刷)");
        CmbVotePermission.SelectedIndex = 0;

        CmbTieBreaker.Items.Clear();
        CmbTieBreaker.Items.Add("平票随机");
        CmbTieBreaker.Items.Add("控场优先");
        CmbTieBreaker.SelectedIndex = 0;

        _suppressUiEvents = false;
    }

    private void RefreshProfileCombo()
    {
        _suppressUiEvents = true;
        CmbProfile.Items.Clear();
        foreach (var profile in _settingsEnvelope.Profiles)
            CmbProfile.Items.Add(profile.Name);

        int activeIdx = _settingsEnvelope.Profiles.FindIndex(
            p => string.Equals(p.Name, _settingsEnvelope.ActiveProfileName, StringComparison.Ordinal));
        CmbProfile.SelectedIndex = activeIdx >= 0 ? activeIdx : 0;
        BtnDeleteProfile.IsEnabled = _settingsEnvelope.Profiles.Count > 1;
        _suppressUiEvents = false;
    }

    private void ApplyConfigToUi(MergerConfig cfg)
    {
        MergerConfigStore.NormalizeConfig(cfg);
        _suppressUiEvents = true;

        RadModeStory.IsChecked = cfg.Mode == ControlMode.StoryHotseat;
        RadModeQte.IsChecked = cfg.Mode == ControlMode.QteRescue;
        RadModeSplit.IsChecked = cfg.Mode == ControlMode.SplitKey;
        RadModeFree.IsChecked = cfg.Mode == ControlMode.FreeMerge;

        RadVoteHardcore.IsChecked = cfg.VotingMode == VotingMode.HardcoreLockIn;
        RadVoteSoft.IsChecked = cfg.VotingMode == VotingMode.SoftSuggestion;
        RadVoteOff.IsChecked = cfg.VotingMode == VotingMode.Disabled;

        CmbVoteTrigger.SelectedIndex = Math.Clamp((int)cfg.VoteTrigger, 0, CmbVoteTrigger.Items.Count - 1);
        CmbVotePermission.SelectedIndex = Math.Clamp((int)cfg.VoteTriggerPermission, 0, CmbVotePermission.Items.Count - 1);
        CmbTieBreaker.SelectedIndex = Math.Clamp((int)cfg.TieBreakerRule, 0, CmbTieBreaker.Items.Count - 1);

        bool isUnlimited = cfg.HardcoreVoteDurationMs <= 0;
        ChkVoteUnlimited.IsChecked = isUnlimited;
        double voteSec = isUnlimited ? 3.0 : Math.Clamp(cfg.HardcoreVoteDurationMs / 1000.0, 2.0, 5.0);
        SliderVoteDuration.Value = voteSec;
        SliderVoteDuration.IsEnabled = !isUnlimited;
        SliderVoteDuration.Opacity = isUnlimited ? 0.45 : 1.0;
        TxtVoteDurationSec.Text = isUnlimited ? "不限时" : $"{voteSec:0.0}s";
        ChkAllowDPadVote.IsChecked = cfg.AllowDPadVote;
        ChkVoteLockHaptic.IsChecked = cfg.VoteLockHaptic || cfg.VoteOpenHaptic;

        ChkAntiConsec.IsChecked = cfg.AntiConsecutivePass;
        ChkHapticHandoff.IsChecked = cfg.HapticHandoff;
        ChkOverlayEnabled.IsChecked = cfg.OverlayEnabled;
        ChkOverlayIdleBadge.IsChecked = cfg.OverlayAlwaysShowActiveBadge;
        ChkKeystrokeFeed.IsChecked = cfg.ShowKeystrokeFeed;

        SliderDeadzone.Value = cfg.StickDeadzonePercent;
        TxtDeadzonePct.Text = $"{cfg.StickDeadzonePercent}%";
        SliderTrigger.Value = cfg.TriggerThresholdPercent;
        TxtTriggerPct.Text = $"{cfg.TriggerThresholdPercent}%";
        SelectAnchorInCombo(cfg.OverlayAnchor);

        for (int i = 0; i < MergerConfig.MaxPhysicalPlayers && i < cfg.Players.Count; i++)
        {
            _enableSwitches[i].IsChecked = cfg.Players[i].Enabled;
            _nickBoxes[i].Text = cfg.Players[i].EffectiveName;
        }

        _suppressUiEvents = false;
        UpdateVotingControlsVisualState();
    }

    private void SelectAnchorInCombo(OverlayAnchor anchor)
    {
        int idx = Array.FindIndex(AnchorOptions, x => x.Anchor == anchor);
        CmbAnchor.SelectedIndex = idx >= 0 ? idx : 0;
    }

    private void ScheduleAutoSave()
    {
        if (TxtSaveIndicator is not null)
        {
            TxtSaveIndicator.Text = "保存中...";
            TxtSaveIndicator.Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));
        }

        _autoSaveTimer.Stop();
        _autoSaveTimer.Start();
    }

    private void SaveActiveProfileNow()
    {
        try
        {
            MergerConfigStore.UpsertProfile(_settingsEnvelope, _settingsEnvelope.ActiveProfileName, _config, setActive: true);
            _configStore.Save(_settingsEnvelope);
            if (TxtSaveIndicator is not null)
            {
                TxtSaveIndicator.Text = "已自动保存";
                TxtSaveIndicator.Foreground = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            }
        }
        catch
        {
            if (TxtSaveIndicator is not null)
            {
                TxtSaveIndicator.Text = "保存失败";
                TxtSaveIndicator.Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0x5A, 0x47));
            }
        }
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

        string permPrefix = _config.VoteTriggerPermission == VoteTriggerPermission.ActivePlayerOnly ? "仅控场" : "全员";
        TxtVoteTriggerHint.Text = _config.VotingMode switch
        {
            VotingMode.HardcoreLockIn => _config.VoteTrigger switch
            {
                VoteTriggerKind.ViewPlusStart => $"{permPrefix}按 View+Start 开投",
                VoteTriggerKind.ViewHold => $"{permPrefix}长按 View 开投",
                _ => $"{permPrefix}单按 View 开投"
            },
            VotingMode.SoftSuggestion => "观众按 A/B/X/Y 发送气泡",
            _ => "投票功能已关闭"
        };
    }

    private void UpdatePhysicalCardsLayout(List<int> visibleIndices)
    {
        string key = $"{_showAllPhysicalSlots}:{string.Join(",", visibleIndices)}";
        if (key == _lastLayoutKey)
            return;
        _lastLayoutKey = key;

        EmptyControllersCard.Visibility = visibleIndices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < _playerCards.Length; i++)
        {
            _playerCards[i].Visibility = Visibility.Collapsed;
        }

        if (visibleIndices.Count == 1)
        {
            var card = _playerCards[visibleIndices[0]];
            card.Visibility = Visibility.Visible;
            Grid.SetRow(card, 0);
            Grid.SetRowSpan(card, 2);
            Grid.SetColumn(card, 0);
            Grid.SetColumnSpan(card, 2);
            card.Margin = new Thickness(0);
        }
        else if (visibleIndices.Count == 2)
        {
            var left = _playerCards[visibleIndices[0]];
            left.Visibility = Visibility.Visible;
            Grid.SetRow(left, 0);
            Grid.SetRowSpan(left, 2);
            Grid.SetColumn(left, 0);
            Grid.SetColumnSpan(left, 1);
            left.Margin = new Thickness(0, 0, 7, 0);

            var right = _playerCards[visibleIndices[1]];
            right.Visibility = Visibility.Visible;
            Grid.SetRow(right, 0);
            Grid.SetRowSpan(right, 2);
            Grid.SetColumn(right, 1);
            Grid.SetColumnSpan(right, 1);
            right.Margin = new Thickness(7, 0, 0, 0);
        }
        else if (visibleIndices.Count >= 3)
        {
            var c0 = _playerCards[visibleIndices[0]];
            c0.Visibility = Visibility.Visible;
            Grid.SetRow(c0, 0);
            Grid.SetRowSpan(c0, 1);
            Grid.SetColumn(c0, 0);
            Grid.SetColumnSpan(c0, 1);
            c0.Margin = new Thickness(0, 0, 6, 6);

            var c1 = _playerCards[visibleIndices[1]];
            c1.Visibility = Visibility.Visible;
            Grid.SetRow(c1, 0);
            Grid.SetRowSpan(c1, 1);
            Grid.SetColumn(c1, 1);
            Grid.SetColumnSpan(c1, 1);
            c1.Margin = new Thickness(6, 0, 0, 6);

            var c2 = _playerCards[visibleIndices[2]];
            c2.Visibility = Visibility.Visible;
            Grid.SetRow(c2, 1);
            Grid.SetRowSpan(c2, 1);
            Grid.SetColumn(c2, 0);
            Grid.SetColumnSpan(c2, 2);
            c2.Margin = new Thickness(0, 6, 0, 0);
        }
    }

    private void OnUiRenderTick(object? sender, EventArgs e)
    {
        var snap = _runner.LatestSnapshot;
        if (snap is null) return;

        // Always keep the in-game Dynamic Island turn badge in sync even if main window is minimized
        string overlayKey = $"{snap.ActivePlayerNumber}|{snap.ActivePlayerName}|{snap.Mode}|{snap.IsMergingPaused}";
        if (overlayKey != _lastOverlayStatusKey)
        {
            _lastOverlayStatusKey = overlayKey;
            _overlay.UpdateActiveTurnIndicator(snap.ActivePlayerNumber, snap.ActivePlayerName, snap.Mode, snap.IsMergingPaused);
        }

        if (WindowState == WindowState.Minimized || !IsVisible)
            return;

        // Top Header Readouts
        TxtHeaderTelemetry.Text = $"{snap.LatencyMs:0.0} ms  ·  {snap.SampleRateHz} Hz";
        TxtVirtualSlotTag.Text = _runner.Sink.VirtualUserIndex is int vs
            ? $"XInput Slot {vs + 1}"
            : "Preview";

        if (snap.IsMergingPaused)
        {
            DotVirtualStatus.Fill = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));
            TxtVirtualStatus.Text = "已暂停 · Ctrl+Shift+M 恢复";
        }
        else if (_runner.Sink.IsConnected)
        {
            DotVirtualStatus.Fill = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            TxtVirtualStatus.Text = "虚拟手柄就绪 · Xbox 360";
        }
        else
        {
            DotVirtualStatus.Fill = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
            TxtVirtualStatus.Text = "预览模式 · 待安装驱动";
        }

        // Up to 3 Physical Controller Cards + adaptive visibility
        int connectedCount = 0;
        var visibleIndices = new List<int>(MergerConfig.MaxPhysicalPlayers);
        var playerNames = new Dictionary<int, string>(MergerConfig.MaxPhysicalPlayers);

        for (int i = 0; i < MergerConfig.MaxPhysicalPlayers && i < snap.Players.Count; i++)
        {
            var p = snap.Players[i];
            playerNames[p.PlayerNumber] = p.Nickname;
            if (p.IsConnected) connectedCount++;
            if (_showAllPhysicalSlots || p.IsConnected)
                visibleIndices.Add(i);

            _wireControls[i].SetLabelStyle(p.LabelStyle);
            _wireControls[i].UpdatePhysicalState(p.CalibratedState, p.PlayerNumber, showCoordinates: true);

            _tokenBadges[i].Visibility = p.HasControlToken ? Visibility.Visible : Visibility.Collapsed;
            _playerCards[i].BorderBrush = p.HasControlToken
                ? WireframeControllerControl.GetMorandiBrush(p.PlayerNumber)
                : (TryFindResource("BorderRaised") as Brush) ?? new SolidColorBrush(Color.FromRgb(0x28, 0x2C, 0x36));
            _playerCards[i].BorderThickness = new Thickness(p.HasControlToken ? 1.5 : 1);
            _playerCards[i].Opacity = p.Enabled ? 1.0 : 0.55;

            _metaTexts[i].Text = p.IsConnected
                ? $"{p.LatencyMs:0.0} ms · {p.Battery.DisplayText}"
                : "离线";
            _modelTexts[i].Text = p.Enabled ? p.ModelName : (p.IsConnected ? $"{p.ModelName} (已禁用)" : "已禁用");
            _slotButtons[i].Content = p.XInputSlot >= 0 ? $"Slot {p.XInputSlot + 1}" : "未分配";
        }

        UpdatePhysicalCardsLayout(visibleIndices);
        TxtPhysicalCountSummary.Text = $"{connectedCount}/{MergerConfig.MaxPhysicalPlayers} 在线";

        // Virtual Output Monitor + Nickname-aware Provenance Tags
        VirtualOutputMonitor.UpdateVirtualMergedState(snap.VirtualOutput, playerNames);

        var outState = snap.VirtualOutput.Output;
        int ltPct = (int)Math.Round(outState.LeftTrigger / 255.0 * 100.0);
        int rtPct = (int)Math.Round(outState.RightTrigger / 255.0 * 100.0);
        string btnLine = FormatCompactButtons(outState.Buttons);
        TxtDigitalReadout.Text = $"LS ({outState.LeftThumbX / 328}, {outState.LeftThumbY / 328})   ·   RS ({outState.RightThumbX / 328}, {outState.RightThumbY / 328})\n" +
                                 $"LT {ltPct}%   ·   RT {rtPct}%\n" +
                                 btnLine;

        // Baton & Voting status (using live Nickname)
        string lockHint = snap.AntiConsecutivePass && (snap.AntiConsecutiveRemainingMs > 0 || !snap.HasValidInputSinceHandoff)
            ? $"冷却 {snap.AntiConsecutiveRemainingMs / 1000.0:0.0}s"
            : "控场中";
        TxtAntiConsecStatus.Text = $"{snap.ActivePlayerName} · {lockHint}";

        if (snap.HardcoreVote is { IsVoting: true } hv)
        {
            bool isUnlimited = hv.TotalMs <= 0;
            string timerStr = isUnlimited ? "不限时" : $"{hv.RemainingMs / 1000.0:0.0}s";
            BtnStartHardcoreVote.Content = $"取消投票 ({timerStr})";
            string groupsTxt = hv.LockedGroups.Count == 0
                ? "等待按 A/B/X/Y 锁票"
                : string.Join("  |  ", hv.LockedGroups.Select(g => $"[{g.ButtonLabel}] {string.Join(" ", (g.PlayerNames ?? []).Select(n => $"{n}🔒"))}"));
            TxtSpectatorVotesBar.Text = $"{timerStr} · {groupsTxt}";
        }
        else
        {
            BtnStartHardcoreVote.Content = "发起投票";
            if (snap.VoteGroups.Count > 0)
            {
                TxtSpectatorVotesBar.Text = string.Join("  |  ", snap.VoteGroups.Select(g =>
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
                TxtSpectatorVotesBar.Text = "等待投票";
            }
        }

        // Timeline rendering (3 horizontal tracks over last 5000ms)
        RenderTimeline(snap.RecentTimelinePulses);
    }

    private static string FormatCompactButtons(GamepadButtons b)
    {
        if (b == GamepadButtons.None) return "空载待命";
        var list = new List<string>(8);
        if (b.HasFlag(GamepadButtons.A)) list.Add("A");
        if (b.HasFlag(GamepadButtons.B)) list.Add("B");
        if (b.HasFlag(GamepadButtons.X)) list.Add("X");
        if (b.HasFlag(GamepadButtons.Y)) list.Add("Y");
        if (b.HasFlag(GamepadButtons.LeftShoulder)) list.Add("LB");
        if (b.HasFlag(GamepadButtons.RightShoulder)) list.Add("RB");
        if (b.HasFlag(GamepadButtons.Back)) list.Add("View");
        if (b.HasFlag(GamepadButtons.Start)) list.Add("Menu");
        if (b.HasFlag(GamepadButtons.LeftThumb)) list.Add("L3");
        if (b.HasFlag(GamepadButtons.RightThumb)) list.Add("R3");
        if (b.HasFlag(GamepadButtons.DPadUp)) list.Add("↑");
        if (b.HasFlag(GamepadButtons.DPadDown)) list.Add("↓");
        if (b.HasFlag(GamepadButtons.DPadLeft)) list.Add("←");
        if (b.HasFlag(GamepadButtons.DPadRight)) list.Add("→");
        return list.Count == 0 ? "空载待命" : string.Join("  +  ", list);
    }

    private void RenderTimeline(IReadOnlyList<TimelinePulseItem> pulses)
    {
        double w = TimelineCanvas.ActualWidth;
        double h = TimelineCanvas.ActualHeight;
        if (w <= 10 || h <= 10) return;

        long newestMs = pulses.Count > 0 ? pulses[^1].TimestampMs : 0;
        long windowStart = newestMs - 5000;
        double trackHeight = h / MergerConfig.MaxPhysicalPlayers;

        var visible = pulses.Where(p => p.TimestampMs >= windowStart && p.PlayerNumber is >= 1 and <= MergerConfig.MaxPhysicalPlayers).ToList();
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

    // ==================== PROFILE SWITCHING & SAVE-AS ====================

    private void CmbProfile_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null || CmbProfile.SelectedItem is not string profileName)
            return;

        // Flush any unsaved edits on the previous profile before switching
        _autoSaveTimer.Stop();
        SaveActiveProfileNow();

        _settingsEnvelope.ActiveProfileName = profileName;
        var selected = MergerConfigStore.GetActiveProfile(_settingsEnvelope);
        _config = MergerConfigStore.CloneConfig(selected.Config);

        ApplyConfigToUi(_config);
        _runner.UpdateConfig(_config);
        _runner.AutoAssignPhysicalSlots();

        _overlay.ConfigureVisibility(_config.OverlayEnabled, _config.OverlayAlwaysShowActiveBadge);
        _overlay.ApplyAnchorPosition(_config.OverlayAnchor, _config.OverlayCustomLeft, _config.OverlayCustomTop);
        _overlay.UpdateSpectatorVotes([]);
        _overlay.UpdateHardcoreVote(null);
        _lastOverlayStatusKey = string.Empty;

        _configStore.Save(_settingsEnvelope);
        if (_config.OverlayEnabled)
        {
            _overlay.ShowToast(new OverlayToastEvent($"已切换配置 · {selected.Name}", OverlayToastTone.Info, 1300));
        }
    }

    private void BtnSaveProfileAs_Click(object sender, RoutedEventArgs e)
    {
        TxtNewProfileName.Text = $"{_settingsEnvelope.ActiveProfileName} 副本";
        PanelSaveProfileAs.Visibility = Visibility.Visible;
        TxtNewProfileName.Focus();
        TxtNewProfileName.SelectAll();
    }

    private void BtnConfirmSaveProfileAs_Click(object sender, RoutedEventArgs e)
    {
        CommitSaveProfileAs();
    }

    private void BtnCancelSaveProfileAs_Click(object sender, RoutedEventArgs e)
    {
        PanelSaveProfileAs.Visibility = Visibility.Collapsed;
    }

    private void TxtNewProfileName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitSaveProfileAs();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            PanelSaveProfileAs.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
    }

    private void CommitSaveProfileAs()
    {
        string name = TxtNewProfileName.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
            return;

        MergerConfigStore.UpsertProfile(_settingsEnvelope, name, _config, setActive: true);
        _configStore.Save(_settingsEnvelope);
        RefreshProfileCombo();
        PanelSaveProfileAs.Visibility = Visibility.Collapsed;

        if (TxtSaveIndicator is not null)
        {
            TxtSaveIndicator.Text = "已另存配置";
            TxtSaveIndicator.Foreground = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
        }
    }

    private void BtnDeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_settingsEnvelope.Profiles.Count <= 1)
            return;

        string currentName = _settingsEnvelope.ActiveProfileName;
        if (!MergerConfigStore.DeleteProfile(_settingsEnvelope, currentName))
            return;

        _configStore.Save(_settingsEnvelope);
        var next = MergerConfigStore.GetActiveProfile(_settingsEnvelope);
        _config = MergerConfigStore.CloneConfig(next.Config);

        RefreshProfileCombo();
        ApplyConfigToUi(_config);
        _runner.UpdateConfig(_config);
        _overlay.ConfigureVisibility(_config.OverlayEnabled, _config.OverlayAlwaysShowActiveBadge);
        _overlay.ApplyAnchorPosition(_config.OverlayAnchor, _config.OverlayCustomLeft, _config.OverlayCustomTop);
        _lastOverlayStatusKey = string.Empty;
    }

    private void BtnToggleShowAllSlots_Click(object sender, RoutedEventArgs e)
    {
        _showAllPhysicalSlots = !_showAllPhysicalSlots;
        BtnToggleShowAllSlots.Content = _showAllPhysicalSlots ? "自动精简" : "显示全部(3)";
        _lastLayoutKey = string.Empty;
    }

    // ==================== MODE & VOTING HANDLERS ====================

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
        ScheduleAutoSave();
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
        ScheduleAutoSave();
    }

    private void VoteOptions_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null) return;

        if (CmbVoteTrigger.SelectedIndex >= 0)
            _config.VoteTrigger = (VoteTriggerKind)CmbVoteTrigger.SelectedIndex;

        if (CmbVotePermission.SelectedIndex >= 0)
            _config.VoteTriggerPermission = (VoteTriggerPermission)CmbVotePermission.SelectedIndex;

        if (CmbTieBreaker.SelectedIndex >= 0)
            _config.TieBreakerRule = (VoteTieBreakerRule)CmbTieBreaker.SelectedIndex;

        bool isUnlimited = ChkVoteUnlimited.IsChecked == true;
        SliderVoteDuration.IsEnabled = !isUnlimited;
        SliderVoteDuration.Opacity = isUnlimited ? 0.45 : 1.0;
        _config.HardcoreVoteDurationMs = isUnlimited ? 0 : (int)Math.Round(SliderVoteDuration.Value * 1000.0);
        TxtVoteDurationSec.Text = isUnlimited ? "不限时" : $"{SliderVoteDuration.Value:0.0}s";
        _config.AllowDPadVote = ChkAllowDPadVote.IsChecked == true;
        _config.VoteOpenHaptic = ChkVoteLockHaptic.IsChecked == true;
        _config.VoteLockHaptic = ChkVoteLockHaptic.IsChecked == true;

        UpdateVotingControlsVisualState();
        _runner.UpdateConfig(_config);
        ScheduleAutoSave();
    }

    private void BtnStartHardcoreVote_Click(object sender, RoutedEventArgs e)
    {
        _runner.TriggerHardcoreVote();
    }

    private void PlayerConfig_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null) return;

        for (int i = 0; i < MergerConfig.MaxPhysicalPlayers && i < _config.Players.Count; i++)
        {
            _config.Players[i].Enabled = _enableSwitches[i].IsChecked == true;
            string nick = _nickBoxes[i].Text.Trim();
            _config.Players[i].Nickname = string.IsNullOrEmpty(nick) ? $"{i + 1}P" : nick;
        }

        _runner.AutoAssignPhysicalSlots();
        _runner.UpdateConfig(_config);
        ScheduleAutoSave();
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
        ScheduleAutoSave();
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
        _config.OverlayAlwaysShowActiveBadge = ChkOverlayIdleBadge.IsChecked == true;
        _config.ShowKeystrokeFeed = ChkKeystrokeFeed.IsChecked == true;
        _config.StickDeadzonePercent = (int)SliderDeadzone.Value;
        _config.TriggerThresholdPercent = (int)SliderTrigger.Value;

        TxtDeadzonePct.Text = $"{_config.StickDeadzonePercent}%";
        TxtTriggerPct.Text = $"{_config.TriggerThresholdPercent}%";

        _overlay.ConfigureVisibility(_config.OverlayEnabled, _config.OverlayAlwaysShowActiveBadge);
        _runner.UpdateConfig(_config);
        ScheduleAutoSave();
    }

    private void OverlaySettings_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null || !IsLoaded) return;
        bool next = ChkOverlayEnabled.IsChecked == true;
        _config.OverlayEnabled = next;
        _runner.UpdateConfig(_config);
        _overlay.ConfigureVisibility(_config.OverlayEnabled, _config.OverlayAlwaysShowActiveBadge);
        if (next && !_overlay.IsVisible) _overlay.Show();
        _overlay.ShowToast(new OverlayToastEvent(
            next ? "悬浮窗已开启" : "悬浮窗已关闭",
            next ? OverlayToastTone.Success : OverlayToastTone.Neutral,
            1000));
        ScheduleAutoSave();
    }

    private void OverlayAnchor_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || _runner is null || CmbAnchor.SelectedIndex < 0 || CmbAnchor.SelectedIndex >= AnchorOptions.Length)
            return;

        _config.OverlayAnchor = AnchorOptions[CmbAnchor.SelectedIndex].Anchor;
        _overlay.ApplyAnchorPosition(_config.OverlayAnchor, _config.OverlayCustomLeft, _config.OverlayCustomTop);
        _runner.UpdateConfig(_config);
        ScheduleAutoSave();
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

    private async Task InitializeCloakOnStartupAsync()
    {
        await RefreshDriverAndHidHideStatusAsync();
        if (_driversReady && _cloakService.IsDriverReady)
        {
            // Always reconcile HidHide rules, whitelist, and crash-recovery watchdog on startup
            // even if IsActive was left true by an older version or interrupted session.
            await EnableCloakFlowAsync(showDialogOnFinish: false);
        }
    }

    private void UpdateHidHideVisualBadges()
    {
        if (!_driversReady)
        {
            BtnHidHideGuard.Content = "安装驱动";
            TxtHidHideState.Text = "缺少驱动";
            TxtSidebarCloak.Text = "驱动未安装";
            var warn = TryFindResource("StatusWarning") as Brush ?? Brushes.Orange;
            var warnBg = TryFindResource("StatusWarningBg") as Brush;
            var warnFg = TryFindResource("StatusWarningFg") as Brush ?? warn;
            DotHidHideState.Fill = warn;
            DotSidebarCloak.Fill = warn;
            TxtHidHideState.Foreground = warnFg;
            if (warnBg is not null) BadgeHidHideState.Background = warnBg;
            return;
        }

        if (_hidProtected)
        {
            BtnHidHideGuard.Content = "关闭保护";
            TxtHidHideState.Text = "物理手柄已隔离";
            TxtSidebarCloak.Text = "防抢保护运行中";
            var ok = TryFindResource("StatusSuccess") as Brush ?? Brushes.LimeGreen;
            var okBg = TryFindResource("StatusSuccessBg") as Brush;
            var okFg = TryFindResource("StatusSuccessFg") as Brush ?? ok;
            DotHidHideState.Fill = ok;
            DotSidebarCloak.Fill = ok;
            TxtHidHideState.Foreground = okFg;
            if (okBg is not null) BadgeHidHideState.Background = okBg;
        }
        else
        {
            BtnHidHideGuard.Content = "开启保护";
            TxtHidHideState.Text = "未启用隔离";
            TxtSidebarCloak.Text = "隔离未开启";
            var warn = TryFindResource("StatusWarning") as Brush ?? Brushes.Orange;
            var warnBg = TryFindResource("StatusWarningBg") as Brush;
            var warnFg = TryFindResource("StatusWarningFg") as Brush ?? warn;
            DotHidHideState.Fill = warn;
            DotSidebarCloak.Fill = warn;
            TxtHidHideState.Foreground = warnFg;
            if (warnBg is not null) BadgeHidHideState.Background = warnBg;
        }
    }

    private async Task RefreshDriverAndHidHideStatusAsync()
    {
        var (report, cloakActive) = await Task.Run(() =>
        {
            var r = DriverDetector.Detect();
            bool active = r.AllReady && _cloakService.IsCloakActive;
            return (r, active);
        });

        _driversReady = report.AllReady;
        _hidProtected = _driversReady && cloakActive;
        UpdateHidHideVisualBadges();
    }

    private async void BtnHidHideGuard_Click(object sender, RoutedEventArgs e)
    {
        if (_hidGuardBusy) return;

        var report = await Task.Run(DriverDetector.Detect);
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

        if (_hidProtected)
        {
            _hidGuardBusy = true;
            BtnHidHideGuard.IsEnabled = false;
            BtnHidHideGuard.Content = "正在恢复物理手柄...";
            try
            {
                var res = await _cloakService.DisableCloakAsync();
                _hidProtected = res.IsCloakActive;
                await Task.Delay(350);
                _runner.ReconcilePhysicalSlotsAfterDeviceChange();
                if (_config.OverlayEnabled)
                {
                    _overlay.ShowToast(new OverlayToastEvent(res.SummaryMessage, OverlayToastTone.Info, 1800));
                }
            }
            finally
            {
                _hidGuardBusy = false;
                BtnHidHideGuard.IsEnabled = true;
                UpdateHidHideVisualBadges();
            }
            return;
        }

        await EnableCloakFlowAsync(showDialogOnFinish: true);
    }

    private async Task EnableCloakFlowAsync(bool showDialogOnFinish)
    {
        if (_hidGuardBusy) return;
        _hidGuardBusy = true;
        BtnHidHideGuard.IsEnabled = false;
        BtnHidHideGuard.Content = "正在重建设备栈...";
        TxtHidHideState.Text = "正在隐藏...";

        try
        {
            var result = await _cloakService.EnableCloakAsync(
                reconnectVirtualWhileDisabledAsync: () => Task.Run(() => _runner.ReconnectVirtualController()));

            _hidProtected = result.IsCloakActive;
            await Task.Delay(350);
            _runner.ReconcilePhysicalSlotsAfterDeviceChange();

            if (result.SteamInWhitelistWarning)
            {
                if (_config.OverlayEnabled)
                {
                    _overlay.ShowToast(new OverlayToastEvent("发现 steam.exe 在 HidHide 白名单，已自动移除", OverlayToastTone.Warning, 2200));
                }
                _cloakService.RemoveSteamFromWhitelist();
            }

            if (showDialogOnFinish)
            {
                if (result.Success)
                {
                    MessageBox.Show(this,
                        $"{result.SummaryMessage}\n\n已开启崩溃兜底守护，关闭本软件时会自动恢复物理手柄。",
                        "防抢保护已开启",
                        MessageBoxButton.OK,
                        result.NeedsRestart ? MessageBoxImage.Warning : MessageBoxImage.Information);
                }
                else
                {
                    MessageBox.Show(this, result.SummaryMessage, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            else if (result.Success && _config.OverlayEnabled)
            {
                _overlay.ShowToast(new OverlayToastEvent($"防抢已就绪 · 已隐藏 {result.HiddenCount} 节点", OverlayToastTone.Success, 1800));
            }
        }
        finally
        {
            _hidGuardBusy = false;
            BtnHidHideGuard.IsEnabled = true;
            UpdateHidHideVisualBadges();
        }
    }
}
