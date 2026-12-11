using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using TwdHotseat.Core.Models;

namespace TwdHotseat.App.UI;

public partial class OverlayWindow : Window
{
    private const int WsExTransparent = 0x20;
    private const int WsExToolWindow = 0x80;
    private const int WsExNoActivate = 0x08000000;
    private const int GwlExStyle = -20;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private IntPtr _hwnd;
    private readonly List<(Border Pill, TextBlock Label)> _voterPills = [];

    public IntPtr NativeHandle => _hwnd;

    public OverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            var area = SystemParameters.WorkArea;
            Left = area.Left + (area.Width - Width) / 2;
            Top = area.Top + 14;
            SetFocusableForVoteFreeze(false);
        };
    }

    public void SetFocusableForVoteFreeze(bool focusable)
    {
        if (_hwnd == IntPtr.Zero) return;
        int style = GetWindowLong(_hwnd, GwlExStyle);
        if (focusable)
        {
            style &= ~(WsExTransparent | WsExNoActivate);
            style |= WsExToolWindow;
        }
        else
        {
            style |= WsExTransparent | WsExToolWindow | WsExNoActivate;
        }
        SetWindowLong(_hwnd, GwlExStyle, style);
    }

    public void ApplySnapshot(HotseatSnapshot snap, bool p1Connected, bool p2Connected)
    {
        TxtMode.Text = snap.Mode switch
        {
            PlayMode.QteSplitModeB => snap.ModeBHalvesSwapped
                ? "🤝 半边合体 (QTE) · P2左手 / P1右手"
                : "🤝 半边合体 (QTE) · P1左手 / P2右手",
            PlayMode.CoopMerge => "⚡ 双人一起抢按模式",
            _ => $"🔄 轮流带队 · {(snap.ActiveCaptain == PlayerId.P1 ? "玩家 1" : "玩家 2")}"
        };

        string rotateInfo = snap.VotesUntilRotate > 0 ? $" · {snap.VotesUntilRotate}票后换人" : "";
        TxtTieBreaker.Text = $"⚖️ 平票听: {snap.NextTieBreakerName}{rotateInfo}";
        TxtStatus.Text = snap.StatusMessage;

        if (snap.VotePhase == VotePhase.Voting)
        {
            RootCard.Background = new SolidColorBrush(Color.FromArgb(0xEC, 0x1E, 0x15, 0x33));
            RootCard.BorderBrush = new SolidColorBrush(Color.FromRgb(0xA8, 0x55, 0xF7));
            TxtMode.Foreground = new SolidColorBrush(Color.FromRgb(0xD8, 0xB4, 0xFE));
        }
        else if (snap.VotePhase is VotePhase.RestoringFocus or VotePhase.PulsingChoice or VotePhase.Revealing)
        {
            RootCard.Background = new SolidColorBrush(Color.FromArgb(0xEC, 0x11, 0x29, 0x20));
            RootCard.BorderBrush = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
            TxtMode.Foreground = new SolidColorBrush(Color.FromRgb(0x86, 0xEF, 0xAC));
        }
        else if (snap.Mode == PlayMode.QteSplitModeB)
        {
            RootCard.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1A, 0x14, 0x14));
            RootCard.BorderBrush = new SolidColorBrush(Color.FromRgb(0xF9, 0x73, 0x16));
            TxtMode.Foreground = new SolidColorBrush(Color.FromRgb(0xFD, 0xBA, 0x74));
        }
        else
        {
            RootCard.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x11, 0x16, 0x22));
            RootCard.BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
            TxtMode.Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
        }

        EnsureVoterPillCount(snap.Voters.Count);
        for (int i = 0; i < snap.Voters.Count; i++)
        {
            var v = snap.Voters[i];
            var (pill, label) = _voterPills[i];
            string icon = v.IsWebVoter ? "📱" : "🎮";

            if (snap.VotePhase == VotePhase.Voting)
            {
                string text = v.HasVoted ? $"{icon} {v.DisplayName}: 已投 ✓" : $"{icon} {v.DisplayName}: 思考中...";
                if (label.Text != text) label.Text = text;
                label.Foreground = new SolidColorBrush(v.HasVoted ? Color.FromRgb(0x86, 0xEF, 0xAC) : Color.FromRgb(0xFD, 0xE0, 0x47));
                pill.Background = new SolidColorBrush(v.HasVoted ? Color.FromRgb(0x1B, 0x43, 0x2E) : Color.FromRgb(0x34, 0x25, 0x52));
            }
            else if (snap.VotePhase is VotePhase.RestoringFocus or VotePhase.PulsingChoice or VotePhase.Revealing)
            {
                string text = $"{icon} {v.DisplayName}: {(v.Choice?.ToString() ?? "弃权")}";
                if (label.Text != text) label.Text = text;
                label.Foreground = Brushes.White;
                pill.Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x4B, 0x3A));
            }
            else
            {
                bool online = v.VoterId == "P1" ? p1Connected : (v.VoterId == "P2" ? p2Connected : v.IsConnected);
                string text = online ? $"{icon} {v.DisplayName}: 在线" : $"{icon} {v.DisplayName}: 未插手柄";
                if (label.Text != text) label.Text = text;
                label.Foreground = new SolidColorBrush(online ? Color.FromRgb(0x86, 0xEF, 0xAC) : Color.FromRgb(0xFB, 0x71, 0x85));
                pill.Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x26, 0x38));
            }
        }
    }

    private void EnsureVoterPillCount(int count)
    {
        if (_voterPills.Count == count) return;

        while (_voterPills.Count < count)
        {
            var tb = new TextBlock
            {
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            };
            var bd = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 2, 6, 4),
                Child = tb
            };
            _voterPills.Add((bd, tb));
            VotersWrap.Children.Add(bd);
        }

        while (_voterPills.Count > count)
        {
            int last = _voterPills.Count - 1;
            VotersWrap.Children.Remove(_voterPills[last].Pill);
            _voterPills.RemoveAt(last);
        }
    }
}
