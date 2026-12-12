using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using TwdHotseat.Core.Engine;
using TwdHotseat.Core.Models;

namespace TwdHotseat.App.UI;

public partial class OverlayWindow : Window
{
    private const int WsExTransparent = 0x20;
    private const int WsExToolWindow = 0x80;
    private const int WsExNoActivate = 0x08000000;
    private const int GwlExStyle = -20;
    private const double ProgressBarWidth = 300.0;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private sealed class BadgeVisualEntry
    {
        public long Id { get; init; }
        public Border Root { get; init; } = null!;
        public TranslateTransform Transform { get; init; } = null!;
        public TextBlock PlayerLabelText { get; init; } = null!;
        public TextBlock KeycapText { get; init; } = null!;
        public TextBlock CounterText { get; init; } = null!;
        public bool IsFadingOut { get; set; }
    }

    private readonly TransientFeedBuffer _buffer = new();
    private readonly Dictionary<long, BadgeVisualEntry> _visualMap = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _pruneTimer;

    private IntPtr _hwnd;
    private bool _isUnlocked;
    private bool _overlayEnabled = true;
    private bool _alwaysShowActiveBadge = true;
    private bool _hardcoreVoteActive;
    private long _wakeBannerExpiresAtMs;
    private bool _wakeBannerActive;
    private long _toastExpiresAtMs;
    private bool _toastActive;
    private long _voteExpiresAtMs;
    private bool _votesActive;
    private OverlayAnchor _anchor = OverlayAnchor.TopCenter;
    private double _lastCustomLeft = -1;
    private double _lastCustomTop = -1;
    private double _overlayScale = 1.0;
    private double _overlayOpacity = 0.95;
    private double _edgeMargin = 18.0;
    private bool _showModeTag = true;
    private bool _showHandoffBanner = true;
    private int _bannerDurationMs = 2800;

    public event Action<double, double>? CustomPositionCommitted;

    public IntPtr NativeHandle => _hwnd;

    public OverlayWindow()
    {
        InitializeComponent();

        _pruneTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(55)
        };
        _pruneTimer.Tick += OnPruneTick;

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            ApplyClickThroughStyle(clickThrough: true);
            ApplyAnchorPosition(_anchor, _lastCustomLeft, _lastCustomTop);
        };

        SizeChanged += (_, _) =>
        {
            if (IsLoaded)
                ApplyAnchorPosition(_anchor, _lastCustomLeft, _lastCustomTop);
        };

        Closed += (_, _) => _pruneTimer.Stop();
    }

    public void ApplyAppearance(HotseatConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        ApplyAppearanceCore(
            config.OverlayScale,
            config.OverlayOpacity,
            config.OverlayEdgeMargin,
            config.OverlayShowModeTag,
            config.OverlayShowHandoffBanner,
            config.OverlayBannerDurationMs);
    }

    public void ApplyAppearance(MergerConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        ApplyAppearanceCore(
            config.OverlayScale,
            config.OverlayOpacity,
            config.OverlayEdgeMargin,
            config.OverlayShowModeTag,
            config.OverlayShowHandoffBanner,
            config.OverlayBannerDurationMs);
    }

    private void ApplyAppearanceCore(
        double scale,
        double opacity,
        double edgeMargin,
        bool showModeTag,
        bool showHandoffBanner,
        int bannerDurationMs)
    {
        _overlayScale = double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0
            ? 1.0
            : Math.Clamp(scale, 0.75, 1.80);
        _overlayOpacity = double.IsNaN(opacity) || double.IsInfinity(opacity) || opacity <= 0
            ? 0.95
            : Math.Clamp(opacity, 0.30, 1.00);
        _edgeMargin = double.IsNaN(edgeMargin) || double.IsInfinity(edgeMargin)
            ? 18.0
            : Math.Clamp(edgeMargin, 0.0, 80.0);
        _showModeTag = showModeTag;
        _showHandoffBanner = showHandoffBanner;
        _bannerDurationMs = bannerDurationMs <= 0 ? 2800 : Math.Clamp(bannerDurationMs, 1000, 6000);

        OverlayScaleTransform.ScaleX = _overlayScale;
        OverlayScaleTransform.ScaleY = _overlayScale;
        MaxWidth = Math.Max(420.0, 420.0 * _overlayScale);
        AnchorContainer.Opacity = _overlayOpacity;
        ActiveTurnModeBadge.Visibility = _showModeTag ? Visibility.Visible : Visibility.Collapsed;

        if (!_showHandoffBanner && _wakeBannerActive)
        {
            _wakeBannerActive = false;
            HandoffWakeBanner.BeginAnimation(OpacityProperty, null);
            HandoffWakeBanner.Visibility = Visibility.Collapsed;
            RefreshIdlePillVisibility();
        }

        UpdateLayout();
        ApplyAnchorPosition(_anchor, _lastCustomLeft, _lastCustomTop);
    }

    public void ConfigureVisibility(bool overlayEnabled, bool alwaysShowActiveBadge)
    {
        _overlayEnabled = overlayEnabled;
        _alwaysShowActiveBadge = alwaysShowActiveBadge;
        RefreshIdlePillVisibility();
    }

    public void UpdateActiveTurnIndicator(int activePlayerNumber, string activePlayerName, ControlMode mode, bool isPaused)
    {
        string display = string.IsNullOrWhiteSpace(activePlayerName) ? $"{activePlayerNumber}P" : TrimLabel(activePlayerName, 10);

        if (isPaused)
        {
            var slate = Color.FromRgb(0x94, 0xA3, 0xB8);
            ActiveTurnDot.Fill = new SolidColorBrush(slate);
            ActiveTurnPill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, slate.R, slate.G, slate.B));
            TxtActiveTurnPlayer.Text = "已暂停";
            TxtActiveTurnRole.Text = " · Ctrl+Shift+M 恢复";
            TxtActiveTurnMode.Text = FormatModeShort(mode);
        }
        else
        {
            var color = GetMorandiPlayerColor(activePlayerNumber);
            ActiveTurnDot.Fill = new SolidColorBrush(color);
            ActiveTurnPill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, color.R, color.G, color.B));
            TxtActiveTurnPlayer.Text = display;
            TxtActiveTurnRole.Text = mode == ControlMode.FreeMerge ? " 合并中" : " 控场";
            TxtActiveTurnMode.Text = FormatModeShort(mode);
        }

        RefreshIdlePillVisibility();
    }

    private void RefreshIdlePillVisibility()
    {
        bool showIdle = _overlayEnabled && _alwaysShowActiveBadge && !_wakeBannerActive && !_hardcoreVoteActive;
        ActiveTurnPill.Visibility = showIdle ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ApplyAnchorPosition(OverlayAnchor anchor, double customLeft, double customTop)
    {
        _anchor = anchor;
        _lastCustomLeft = customLeft;
        _lastCustomTop = customTop;
        var area = SystemParameters.WorkArea;
        double w = ActualWidth > 0 ? ActualWidth : 200.0;
        double h = ActualHeight > 0 ? ActualHeight : 44.0;

        switch (anchor)
        {
            case OverlayAnchor.TopCenter:
                Left = area.Left + (area.Width - w) / 2.0;
                Top = area.Top + _edgeMargin;
                SetStackAlignment(VerticalAlignment.Top, HorizontalAlignment.Center);
                break;
            case OverlayAnchor.TopLeft:
                Left = area.Left + _edgeMargin;
                Top = area.Top + _edgeMargin;
                SetStackAlignment(VerticalAlignment.Top, HorizontalAlignment.Left);
                break;
            case OverlayAnchor.TopRight:
                Left = area.Right - w - _edgeMargin;
                Top = area.Top + _edgeMargin;
                SetStackAlignment(VerticalAlignment.Top, HorizontalAlignment.Right);
                break;
            case OverlayAnchor.BottomLeft:
                Left = area.Left + _edgeMargin;
                Top = area.Bottom - h - _edgeMargin;
                SetStackAlignment(VerticalAlignment.Bottom, HorizontalAlignment.Left);
                break;
            case OverlayAnchor.Custom when customLeft >= 0 && customTop >= 0:
                Left = Math.Clamp(customLeft, area.Left, Math.Max(area.Left, area.Right - w));
                Top = Math.Clamp(customTop, area.Top, Math.Max(area.Top, area.Bottom - h));
                SetStackAlignment(VerticalAlignment.Top, HorizontalAlignment.Center);
                break;
            case OverlayAnchor.BottomRight:
            default:
                Left = area.Right - w - _edgeMargin;
                Top = area.Bottom - h - _edgeMargin;
                SetStackAlignment(VerticalAlignment.Bottom, HorizontalAlignment.Right);
                break;
        }
    }

    private void SetStackAlignment(VerticalAlignment v, HorizontalAlignment h)
    {
        AnchorContainer.VerticalAlignment = v;
        AnchorContainer.HorizontalAlignment = h;
        ActiveTurnPill.HorizontalAlignment = h;
        HandoffWakeBanner.HorizontalAlignment = h;
        FeedStack.HorizontalAlignment = h;
        ToastPill.HorizontalAlignment = h;
        VoteBubblesPill.HorizontalAlignment = h;
        HardcoreVotePill.HorizontalAlignment = h;
    }

    public void TogglePositionUnlockMode()
    {
        _isUnlocked = !_isUnlocked;
        ApplyClickThroughStyle(clickThrough: !_isUnlocked);
        UnlockOutline.Visibility = _isUnlocked ? Visibility.Visible : Visibility.Collapsed;

        if (_isUnlocked)
        {
            ShowToast(new OverlayToastEvent("位置已解锁 · 拖动调整", OverlayToastTone.Info, 1500));
        }
        else
        {
            CustomPositionCommitted?.Invoke(Left, Top);
            ShowToast(new OverlayToastEvent("位置已锁定", OverlayToastTone.Success, 1000));
        }
    }

    // Optional Debug Keystroke Feed (off by default)
    public void PushKeystroke(OverlayKeystrokeEvent ev)
    {
        long nowMs = _clock.ElapsedMilliseconds;
        var stamped = ev with { TimestampMs = nowMs };
        var res = _buffer.Push(stamped);

        foreach (long evictId in res.EvictedIds)
            FadeAndRemoveVisual(evictId, fast: true);

        if (res.IsUpdate && _visualMap.TryGetValue(res.Item.Id, out var existing))
        {
            existing.PlayerLabelText.Text = TrimLabel(res.Item.PlayerLabel, 10);
            existing.KeycapText.Text = res.Item.KeycapText;
            existing.CounterText.Text = $"×{res.Item.RepeatCount}";
            existing.CounterText.Visibility = res.Item.RepeatCount > 1 ? Visibility.Visible : Visibility.Collapsed;
            existing.Root.BeginAnimation(OpacityProperty, null);
            existing.Root.Opacity = 1.0;
        }
        else
        {
            var entry = CreateBadgeVisual(res.Item);
            _visualMap[res.Item.Id] = entry;
            FeedStack.Children.Add(entry.Root);
            AnimateBadgeIn(entry);
        }

        EnsurePruneTimerRunning();
    }

    // High-Contrast Baton Handoff Wake-Up Banner (configurable duration to wake up distracted players)
    public void ShowBatonHandoffToast(int newActivePlayerNumber, string? playerName = null)
    {
        if (!_showHandoffBanner)
            return;

        string display = string.IsNullOrWhiteSpace(playerName) ? $"{newActivePlayerNumber}P" : TrimLabel(playerName, 12);
        var color = GetMorandiPlayerColor(newActivePlayerNumber);
        var brush = new SolidColorBrush(color);

        WakeAccentBar.Background = brush;
        WakePlayerBadge.Background = brush;
        HandoffWakeBanner.BorderBrush = brush;
        TxtWakePlayerTag.Text = $"{newActivePlayerNumber}P";
        TxtWakeHeadline.Text = $"轮到 {display} 接管！";
        TxtWakeSubline.Text = "已交棒 · 请拿稳手柄";

        HandoffWakeBanner.BeginAnimation(OpacityProperty, null);
        WakeBannerTransform.BeginAnimation(TranslateTransform.YProperty, null);

        HandoffWakeBanner.Visibility = Visibility.Visible;
        _wakeBannerActive = true;
        _wakeBannerExpiresAtMs = _clock.ElapsedMilliseconds + _bannerDurationMs;
        RefreshIdlePillVisibility();

        // Entrance slide + attention double-pulse synced with double haptic tap
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        WakeBannerTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-8, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });

        var pulseAnim = new DoubleAnimationUsingKeyFrames();
        pulseAnim.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        pulseAnim.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(130))));
        pulseAnim.KeyFrames.Add(new LinearDoubleKeyFrame(0.72, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(320))));
        pulseAnim.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(480))));
        HandoffWakeBanner.BeginAnimation(OpacityProperty, pulseAnim);

        EnsurePruneTimerRunning();
    }

    public void ShowToast(OverlayToastEvent toast)
    {
        ToastDot.Visibility = Visibility.Collapsed;
        TxtToast.Text = toast.Message;
        TxtToast.Foreground = toast.Tone switch
        {
            OverlayToastTone.Success => new SolidColorBrush(Color.FromRgb(0x6E, 0xE7, 0xB7)),
            OverlayToastTone.Warning => new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)),
            OverlayToastTone.Info => new SolidColorBrush(Color.FromRgb(0x93, 0xC5, 0xFD)),
            _ => new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5))
        };

        ToastPill.Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x14, 0x14, 0x18));
        ToastPill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));

        ShowToastVisualFor(toast.DurationMs);
    }

    // Hardcore Voting Live Countdown + Lock-In Bubbles + Pending Voter Callout
    public void UpdateHardcoreVote(HardcoreVoteSnapshot? snapshot)
    {
        if (snapshot is null || !snapshot.IsVoting)
        {
            _hardcoreVoteActive = false;
            HardcoreVotePill.Visibility = Visibility.Collapsed;
            RefreshIdlePillVisibility();
            return;
        }

        _hardcoreVoteActive = true;
        RefreshIdlePillVisibility();

        bool isUnlimited = snapshot.TotalMs <= 0;
        double remSec = Math.Max(0, snapshot.RemainingMs) / 1000.0;
        double ratio = isUnlimited ? 1.0 : Math.Clamp((double)snapshot.RemainingMs / snapshot.TotalMs, 0.0, 1.0);

        TxtHardcoreInitiator.Text = !string.IsNullOrWhiteSpace(snapshot.InitiatorName)
            ? $"{TrimLabel(snapshot.InitiatorName, 8)}发起 · "
            : string.Empty;
        TxtHardcoreTimer.Text = isUnlimited ? "投票中 · 不限时" : $"投票中 {remSec:0.0}s";
        TxtHardcoreLockedCount.Text = $"{snapshot.LockedCount}/{snapshot.ExpectedVotersCount} 已锁";
        HardcoreProgressFill.Width = ProgressBarWidth * ratio;

        RenderVoteGroupsInto(HardcoreGroupsWrap, snapshot.LockedGroups, showLockGlyph: true);
        HardcoreGroupsWrap.Visibility = snapshot.LockedGroups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (snapshot.PendingVoterNames is { Count: > 0 })
        {
            string pendingList = string.Join("、", snapshot.PendingVoterNames.Select(n => TrimLabel(n, 8)));
            TxtHardcorePending.Text = $"待锁票: {pendingList}";
            TxtHardcorePending.Visibility = Visibility.Visible;
        }
        else
        {
            TxtHardcorePending.Visibility = Visibility.Collapsed;
        }

        TxtHardcorePrompt.Visibility = snapshot.LockedGroups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HardcoreVotePill.Visibility = Visibility.Visible;
    }

    public void ShowHardcoreVoteOutcome(HardcoreVoteOutcome outcome)
    {
        _hardcoreVoteActive = false;
        HardcoreVotePill.Visibility = Visibility.Collapsed;
        RefreshIdlePillVisibility();

        if (outcome.Cancelled)
        {
            ShowToast(new OverlayToastEvent("投票已取消", OverlayToastTone.Neutral, 1200));
            return;
        }

        if (outcome.ZeroVotes)
        {
            ShowToast(new OverlayToastEvent("无人投票 · 恢复控制", OverlayToastTone.Neutral, 1500));
            return;
        }

        if (outcome.WasTieBreaker)
        {
            ShowToast(new OverlayToastEvent($"平票随机 → [{outcome.WinningLabel}]", OverlayToastTone.Warning, 1600));
            return;
        }

        ShowToast(new OverlayToastEvent($"投票胜出 → [{outcome.WinningLabel}]", OverlayToastTone.Success, 1600));
    }

    // Soft Voting: Spectator Voting Bubbles ([A] 小明 小红 | [B] 3P)
    public void UpdateSpectatorVotes(IReadOnlyList<SpectatorVoteGroup> groups)
    {
        VoteGroupsWrap.Children.Clear();
        if (groups.Count == 0)
        {
            _votesActive = false;
            VoteBubblesPill.Visibility = Visibility.Collapsed;
            return;
        }

        RenderVoteGroupsInto(VoteGroupsWrap, groups, showLockGlyph: false);

        VoteBubblesPill.BeginAnimation(OpacityProperty, null);
        VoteBubblesPill.Opacity = 1.0;
        VoteBubblesPill.Visibility = Visibility.Visible;
        _votesActive = true;
        _voteExpiresAtMs = _clock.ElapsedMilliseconds + 5000;
        EnsurePruneTimerRunning();
    }

    private static void RenderVoteGroupsInto(WrapPanel targetWrap, IReadOnlyList<SpectatorVoteGroup> groups, bool showLockGlyph)
    {
        targetWrap.Children.Clear();
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            if (i > 0)
            {
                targetWrap.Children.Add(new TextBlock
                {
                    Text = " | ",
                    Foreground = new SolidColorBrush(Color.FromRgb(0x71, 0x71, 0x7A)),
                    FontFamily = new FontFamily("Consolas, Cascadia Mono"),
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            var keycap = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(0, 0, 5, 0),
                Child = new TextBlock
                {
                    Text = g.ButtonLabel,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5)),
                    FontFamily = new FontFamily("Consolas, Cascadia Mono, Microsoft YaHei UI"),
                    FontSize = 12,
                    FontWeight = FontWeights.Bold
                }
            };
            targetWrap.Children.Add(keycap);

            for (int j = 0; j < g.PlayerNumbers.Count; j++)
            {
                int p = g.PlayerNumbers[j];
                string name = (g.PlayerNames is not null && j < g.PlayerNames.Count && !string.IsNullOrWhiteSpace(g.PlayerNames[j]))
                    ? TrimLabel(g.PlayerNames[j], 8)
                    : $"{p}P";

                targetWrap.Children.Add(new TextBlock
                {
                    Text = showLockGlyph ? $"{name}🔒" : name,
                    Foreground = new SolidColorBrush(GetMorandiPlayerColor(p)),
                    FontFamily = new FontFamily("Consolas, Cascadia Mono, Microsoft YaHei UI"),
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 5, 0)
                });
            }
        }
    }

    private void ShowToastVisualFor(int durationMs)
    {
        ToastPill.BeginAnimation(OpacityProperty, null);
        ToastPill.Opacity = 0;
        ToastPill.Visibility = Visibility.Visible;
        ToastPill.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));

        _toastActive = true;
        _toastExpiresAtMs = _clock.ElapsedMilliseconds + durationMs;
        EnsurePruneTimerRunning();
    }

    private void OnPruneTick(object? sender, EventArgs e)
    {
        long nowMs = _clock.ElapsedMilliseconds;

        foreach (long id in _buffer.PruneExpired(nowMs))
            FadeAndRemoveVisual(id, fast: false);

        if (_wakeBannerActive && nowMs >= _wakeBannerExpiresAtMs)
        {
            _wakeBannerActive = false;
            var fade = new DoubleAnimation(HandoffWakeBanner.Opacity, 0, TimeSpan.FromMilliseconds(220));
            fade.Completed += (_, _) =>
            {
                if (!_wakeBannerActive)
                {
                    HandoffWakeBanner.Visibility = Visibility.Collapsed;
                    RefreshIdlePillVisibility();
                }
            };
            HandoffWakeBanner.BeginAnimation(OpacityProperty, fade);
        }

        if (_toastActive && nowMs >= _toastExpiresAtMs)
        {
            _toastActive = false;
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180));
            fade.Completed += (_, _) =>
            {
                if (!_toastActive) ToastPill.Visibility = Visibility.Collapsed;
            };
            ToastPill.BeginAnimation(OpacityProperty, fade);
        }

        if (_votesActive && nowMs >= _voteExpiresAtMs)
        {
            _votesActive = false;
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(200));
            fade.Completed += (_, _) =>
            {
                if (!_votesActive) VoteBubblesPill.Visibility = Visibility.Collapsed;
            };
            VoteBubblesPill.BeginAnimation(OpacityProperty, fade);
        }

        if (_visualMap.Count == 0 && !_wakeBannerActive && !_toastActive && !_votesActive)
            _pruneTimer.Stop();
    }

    private BadgeVisualEntry CreateBadgeVisual(TransientBadgeItem item)
    {
        var playerColor = GetMorandiPlayerColor(item.PlayerNumber);
        var playerBrush = new SolidColorBrush(playerColor);

        var dot = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = playerBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };

        var playerTxt = new TextBlock
        {
            Text = TrimLabel(item.PlayerLabel, 10),
            Foreground = playerBrush,
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Microsoft YaHei UI"),
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center
        };

        var sepTxt = new TextBlock
        {
            Text = " · ",
            Foreground = new SolidColorBrush(Color.FromRgb(0x71, 0x71, 0x7A)),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };

        var keycapTxt = new TextBlock
        {
            Text = item.KeycapText,
            Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5)),
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Microsoft YaHei UI"),
            FontSize = 12.5,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center
        };

        var keycapBox = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Child = keycapTxt
        };

        var counterTxt = new TextBlock
        {
            Text = item.RepeatCount > 1 ? $"×{item.RepeatCount}" : string.Empty,
            Visibility = item.RepeatCount > 1 ? Visibility.Visible : Visibility.Collapsed,
            Foreground = new SolidColorBrush(Color.FromRgb(0xA1, 0xA1, 0xAA)),
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Microsoft YaHei UI"),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(5, 0, 0, 0)
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(dot);
        row.Children.Add(playerTxt);
        row.Children.Add(sepTxt);
        row.Children.Add(keycapBox);
        row.Children.Add(counterTxt);

        var transform = new TranslateTransform(0, 10);
        var root = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xC7, 0x14, 0x14, 0x18)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = FeedStack.HorizontalAlignment,
            Opacity = 0,
            RenderTransform = transform,
            Child = row
        };

        return new BadgeVisualEntry
        {
            Id = item.Id,
            Root = root,
            Transform = transform,
            PlayerLabelText = playerTxt,
            KeycapText = keycapTxt,
            CounterText = counterTxt
        };
    }

    private static string FormatModeShort(ControlMode mode) => mode switch
    {
        ControlMode.StoryHotseat => "剧情热座",
        ControlMode.QteRescue => "QTE 救场",
        ControlMode.SplitKey => "键位拆分",
        ControlMode.FreeMerge => "自由合并",
        _ => "热座"
    };

    private static string TrimLabel(string text, int maxLen)
    {
        string trimmed = text.Trim();
        return trimmed.Length > maxLen ? trimmed[..maxLen] : trimmed;
    }

    private static void AnimateBadgeIn(BadgeVisualEntry entry)
    {
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        entry.Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease });
        entry.Transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease });
    }

    private void FadeAndRemoveVisual(long id, bool fast)
    {
        if (!_visualMap.TryGetValue(id, out var entry) || entry.IsFadingOut)
            return;

        entry.IsFadingOut = true;
        int ms = fast ? 110 : 220;
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };

        var fadeOut = new DoubleAnimation(entry.Root.Opacity, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease };
        fadeOut.Completed += (_, _) =>
        {
            FeedStack.Children.Remove(entry.Root);
            _visualMap.Remove(id);
        };

        entry.Root.BeginAnimation(OpacityProperty, fadeOut);
        entry.Transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -8, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
    }

    private void EnsurePruneTimerRunning()
    {
        if (!_pruneTimer.IsEnabled)
            _pruneTimer.Start();
    }

    private void ApplyClickThroughStyle(bool clickThrough)
    {
        if (_hwnd == IntPtr.Zero) return;
        int style = GetWindowLong(_hwnd, GwlExStyle);
        if (clickThrough)
            style |= WsExTransparent | WsExToolWindow | WsExNoActivate;
        else
            style = (style | WsExToolWindow | WsExNoActivate) & ~WsExTransparent;
        SetWindowLong(_hwnd, GwlExStyle, style);
    }

    private void UnlockOutline_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isUnlocked || e.ButtonState != MouseButtonState.Pressed)
            return;

        DragMove();
        CustomPositionCommitted?.Invoke(Left, Top);
    }

    private static Color GetMorandiPlayerColor(int playerNumber) => playerNumber switch
    {
        1 => Color.FromRgb(0x3B, 0x82, 0xF6),
        2 => Color.FromRgb(0xE0, 0x5A, 0x47),
        3 => Color.FromRgb(0x10, 0xB9, 0x81),
        _ => Color.FromRgb(0xD9, 0x77, 0x06)
    };
}
