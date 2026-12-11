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
    private const double EdgeMargin = 24.0;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private sealed class BadgeVisualEntry
    {
        public long Id { get; init; }
        public Border Root { get; init; } = null!;
        public TranslateTransform Transform { get; init; } = null!;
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
    private long _toastExpiresAtMs;
    private bool _toastActive;
    private OverlayAnchor _anchor = OverlayAnchor.BottomRight;

    public event Action<double, double>? CustomPositionCommitted;

    public IntPtr NativeHandle => _hwnd;
    public bool IsPositionUnlocked => _isUnlocked;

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
            ApplyAnchorPosition(_anchor, -1, -1);
        };
    }

    public void ApplyAnchorPosition(OverlayAnchor anchor, double customLeft, double customTop)
    {
        _anchor = anchor;
        var area = SystemParameters.WorkArea;

        switch (anchor)
        {
            case OverlayAnchor.TopLeft:
                Left = area.Left + EdgeMargin;
                Top = area.Top + EdgeMargin;
                AnchorContainer.VerticalAlignment = VerticalAlignment.Top;
                AnchorContainer.HorizontalAlignment = HorizontalAlignment.Left;
                FeedStack.HorizontalAlignment = HorizontalAlignment.Left;
                ToastPill.HorizontalAlignment = HorizontalAlignment.Left;
                VoteStatusPill.HorizontalAlignment = HorizontalAlignment.Left;
                break;

            case OverlayAnchor.TopRight:
                Left = area.Right - Width - EdgeMargin;
                Top = area.Top + EdgeMargin;
                AnchorContainer.VerticalAlignment = VerticalAlignment.Top;
                AnchorContainer.HorizontalAlignment = HorizontalAlignment.Right;
                FeedStack.HorizontalAlignment = HorizontalAlignment.Right;
                ToastPill.HorizontalAlignment = HorizontalAlignment.Right;
                VoteStatusPill.HorizontalAlignment = HorizontalAlignment.Right;
                break;

            case OverlayAnchor.BottomLeft:
                Left = area.Left + EdgeMargin;
                Top = area.Bottom - Height - EdgeMargin;
                AnchorContainer.VerticalAlignment = VerticalAlignment.Bottom;
                AnchorContainer.HorizontalAlignment = HorizontalAlignment.Left;
                FeedStack.HorizontalAlignment = HorizontalAlignment.Left;
                ToastPill.HorizontalAlignment = HorizontalAlignment.Left;
                VoteStatusPill.HorizontalAlignment = HorizontalAlignment.Left;
                break;

            case OverlayAnchor.Custom when customLeft >= 0 && customTop >= 0:
                Left = Math.Clamp(customLeft, area.Left, area.Right - Width);
                Top = Math.Clamp(customTop, area.Top, area.Bottom - Height);
                AnchorContainer.VerticalAlignment = VerticalAlignment.Bottom;
                AnchorContainer.HorizontalAlignment = HorizontalAlignment.Right;
                FeedStack.HorizontalAlignment = HorizontalAlignment.Right;
                ToastPill.HorizontalAlignment = HorizontalAlignment.Right;
                VoteStatusPill.HorizontalAlignment = HorizontalAlignment.Right;
                break;

            case OverlayAnchor.BottomRight:
            default:
                Left = area.Right - Width - EdgeMargin;
                Top = area.Bottom - Height - EdgeMargin;
                AnchorContainer.VerticalAlignment = VerticalAlignment.Bottom;
                AnchorContainer.HorizontalAlignment = HorizontalAlignment.Right;
                FeedStack.HorizontalAlignment = HorizontalAlignment.Right;
                ToastPill.HorizontalAlignment = HorizontalAlignment.Right;
                VoteStatusPill.HorizontalAlignment = HorizontalAlignment.Right;
                break;
        }
    }

    public void TogglePositionUnlockMode()
    {
        _isUnlocked = !_isUnlocked;
        ApplyClickThroughStyle(clickThrough: !_isUnlocked);
        UnlockOutline.Visibility = _isUnlocked ? Visibility.Visible : Visibility.Collapsed;

        if (_isUnlocked)
        {
            ShowToast(new OverlayToastEvent("位置已解锁 · 拖动虚线框调整位置", OverlayToastTone.Info, 1800));
        }
        else
        {
            CustomPositionCommitted?.Invoke(Left, Top);
            ShowToast(new OverlayToastEvent("位置已锁定", OverlayToastTone.Success, 1200));
        }
    }

    public void PushKeystroke(OverlayKeystrokeEvent ev)
    {
        // Re-stamp with local monotonic clock so timer & dedupe share the exact same timebase
        long nowMs = _clock.ElapsedMilliseconds;
        var stamped = ev with { TimestampMs = nowMs };
        var res = _buffer.Push(stamped);

        foreach (long evictId in res.EvictedIds)
        {
            FadeAndRemoveVisual(evictId, fast: true);
        }

        if (res.IsUpdate && _visualMap.TryGetValue(res.Item.Id, out var existing))
        {
            existing.KeycapText.Text = res.Item.KeycapText;
            existing.CounterText.Text = $"×{res.Item.RepeatCount}";
            existing.CounterText.Visibility = res.Item.RepeatCount > 1 ? Visibility.Visible : Visibility.Collapsed;

            // Subtle crisp pulse on repeat counter without glow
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

    public void ShowToast(OverlayToastEvent toast)
    {
        TxtToast.Text = toast.Message;
        ToastPill.Background = toast.Tone switch
        {
            OverlayToastTone.Success => new SolidColorBrush(Color.FromArgb(0xC7, 0x10, 0x35, 0x28)),
            OverlayToastTone.Info => new SolidColorBrush(Color.FromArgb(0xC7, 0x18, 0x24, 0x38)),
            OverlayToastTone.Warning => new SolidColorBrush(Color.FromArgb(0xC7, 0x38, 0x24, 0x10)),
            _ => new SolidColorBrush(Color.FromArgb(0xC7, 0x18, 0x18, 0x1B))
        };
        ToastPill.BorderBrush = toast.Tone switch
        {
            OverlayToastTone.Success => new SolidColorBrush(Color.FromArgb(0x45, 0x10, 0xB9, 0x81)),
            OverlayToastTone.Info => new SolidColorBrush(Color.FromArgb(0x45, 0x3B, 0x82, 0xF6)),
            _ => new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF))
        };

        ToastPill.BeginAnimation(OpacityProperty, null);
        ToastPill.Opacity = 0;
        ToastPill.Visibility = Visibility.Visible;
        ToastPill.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));

        _toastActive = true;
        _toastExpiresAtMs = _clock.ElapsedMilliseconds + toast.DurationMs;
        EnsurePruneTimerRunning();
    }

    public void UpdateVoteStatus(HotseatSnapshot snap)
    {
        if (snap.VotePhase == VotePhase.Idle)
        {
            VoteStatusPill.Visibility = Visibility.Collapsed;
            return;
        }

        VoteStatusPill.Visibility = Visibility.Visible;
        TxtVoteHeadline.Text = snap.StatusMessage;

        if (snap.VotePhase == VotePhase.Voting)
        {
            var parts = snap.Voters.Select(v => $"{v.VoterId}:{(v.HasVoted ? "✓" : "…")}");
            TxtVoteSub.Text = string.Join("  ·  ", parts) + $"  |  平票听:{snap.NextTieBreakerName}";
        }
        else
        {
            var parts = snap.Voters.Select(v => $"{v.VoterId}:{(v.Choice?.ToString() ?? "-")}");
            TxtVoteSub.Text = string.Join("  ·  ", parts);
        }
    }

    private void OnPruneTick(object? sender, EventArgs e)
    {
        long nowMs = _clock.ElapsedMilliseconds;

        var expired = _buffer.PruneExpired(nowMs);
        foreach (long id in expired)
        {
            FadeAndRemoveVisual(id, fast: false);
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

        if (_visualMap.Count == 0 && !_toastActive)
        {
            _pruneTimer.Stop();
        }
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
            Text = item.PlayerLabel,
            Foreground = playerBrush,
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Microsoft YaHei UI"),
            FontSize = 12.5,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center
        };

        var sepTxt = new TextBlock
        {
            Text = " · ",
            Foreground = new SolidColorBrush(Color.FromRgb(0x71, 0x71, 0x7A)),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };

        var keycapTxt = new TextBlock
        {
            Text = item.KeycapText,
            Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5)),
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Microsoft YaHei UI"),
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center
        };

        var keycapBox = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2, 7, 2),
            Child = keycapTxt
        };

        var counterTxt = new TextBlock
        {
            Text = item.RepeatCount > 1 ? $"×{item.RepeatCount}" : string.Empty,
            Visibility = item.RepeatCount > 1 ? Visibility.Visible : Visibility.Collapsed,
            Foreground = new SolidColorBrush(Color.FromRgb(0xA1, 0xA1, 0xAA)),
            FontFamily = new FontFamily("Consolas, Cascadia Mono, Microsoft YaHei UI"),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        };

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        row.Children.Add(dot);
        row.Children.Add(playerTxt);
        row.Children.Add(sepTxt);
        row.Children.Add(keycapBox);
        row.Children.Add(counterTxt);

        var transform = new TranslateTransform(0, 10);
        var root = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xC7, 0x18, 0x18, 0x1B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 5, 10, 5),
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
            KeycapText = keycapTxt,
            CounterText = counterTxt
        };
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
        1 => Color.FromRgb(0x3B, 0x82, 0xF6), // Steel Blue
        2 => Color.FromRgb(0xE0, 0x5A, 0x47), // Coral Red
        3 => Color.FromRgb(0x10, 0xB9, 0x81), // Sage Green
        _ => Color.FromRgb(0xD9, 0x77, 0x06)  // Warm Amber
    };
}
