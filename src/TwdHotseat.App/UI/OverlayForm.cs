using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using TwdHotseat.Core.Models;

namespace TwdHotseat.App.UI;

/// <summary>
/// Translucent TopMost HUD overlay with dynamic multi-player voter pills,
/// mode indicators, tie-breaker owner, and blind-voting reveal banner.
/// </summary>
public sealed class OverlayForm : Form
{
    private const int WsExTransparent = 0x20;
    private const int WsExToolWindow = 0x80;
    private const int WsExNoActivate = 0x08000000;
    private const int GwlExStyle = -20;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private readonly Label _lblMode;
    private readonly Label _lblTieBreaker;
    private readonly Label _lblMainStatus;
    private readonly FlowLayoutPanel _votersPanel;
    private readonly Label _lblHints;
    private readonly List<Label> _voterLabels = [];

    public OverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(18, 20, 26);
        Opacity = 0.88;
        Size = new Size(490, 132);

        var screen = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        Location = new Point(screen.Left + (screen.Width - Width) / 2, screen.Top + 18);

        _lblMode = new Label
        {
            AutoSize = false,
            Location = new Point(14, 10),
            Size = new Size(274, 24),
            Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(110, 215, 255),
            Text = "探索轮换 · 玩家 1 主控"
        };

        _lblTieBreaker = new Label
        {
            AutoSize = false,
            Location = new Point(292, 12),
            Size = new Size(184, 22),
            TextAlign = ContentAlignment.MiddleRight,
            Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
            ForeColor = Color.FromArgb(255, 205, 110),
            Text = "平票拍板: P1"
        };

        _lblMainStatus = new Label
        {
            AutoSize = false,
            Location = new Point(14, 38),
            Size = new Size(462, 24),
            Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold),
            ForeColor = Color.White,
            Text = "准备就绪"
        };

        _votersPanel = new FlowLayoutPanel
        {
            Location = new Point(14, 66),
            Size = new Size(462, 32),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            BackColor = Color.Transparent
        };

        _lblHints = new Label
        {
            AutoSize = false,
            Location = new Point(14, 104),
            Size = new Size(462, 20),
            Font = new Font("Microsoft YaHei UI", 8.2f),
            ForeColor = Color.FromArgb(165, 175, 190),
            Text = "[Back/F8]盲投 [F6]立即结算 [L3+R3/F7]模式B [Start+Back/F9]换人 [F10]显隐"
        };

        Controls.AddRange([_lblMode, _lblTieBreaker, _lblMainStatus, _votersPanel, _lblHints]);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExTransparent | WsExToolWindow | WsExNoActivate;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    public void SetFocusableForVoteFreeze(bool focusable)
    {
        if (!IsHandleCreated) return;
        int style = GetWindowLong(Handle, GwlExStyle);
        if (focusable)
            style &= ~(WsExTransparent | WsExNoActivate);
        else
            style |= WsExTransparent | WsExNoActivate;
        SetWindowLong(Handle, GwlExStyle, style);
    }

    public void ApplySnapshot(HotseatSnapshot snap, bool p1Connected, bool p2Connected)
    {
        _lblMode.Text = snap.Mode switch
        {
            PlayMode.QteSplitModeB => snap.ModeBHalvesSwapped
                ? "QTE 模式 B · P2左半 / P1右半"
                : "QTE 模式 B · P1左半 / P2右半",
            PlayMode.CoopMerge => "双人联合直通模式",
            _ => $"探索轮换 · {(snap.ActiveCaptain == PlayerId.P1 ? "玩家 1 主控" : "玩家 2 主控")}"
        };

        _lblMode.ForeColor = snap.Mode == PlayMode.QteSplitModeB
            ? Color.FromArgb(255, 140, 110)
            : Color.FromArgb(110, 215, 255);

        string rotateInfo = snap.VotesUntilRotate > 0 ? $" · {snap.VotesUntilRotate}票后轮换" : "";
        _lblTieBreaker.Text = $"平票拍板: {snap.NextTieBreakerName}{rotateInfo}";
        _lblMainStatus.Text = snap.StatusMessage;

        BackColor = snap.VotePhase switch
        {
            VotePhase.Voting => Color.FromArgb(35, 24, 52),
            VotePhase.RestoringFocus or VotePhase.PulsingChoice or VotePhase.Revealing => Color.FromArgb(20, 42, 34),
            _ => Color.FromArgb(18, 20, 26)
        };

        EnsureVoterLabelCount(snap.Voters.Count);
        for (int i = 0; i < snap.Voters.Count; i++)
        {
            var v = snap.Voters[i];
            var lbl = _voterLabels[i];
            string icon = v.IsWebVoter ? "📱" : "🎮";

            if (snap.VotePhase == VotePhase.Voting)
            {
                lbl.Text = v.HasVoted ? $"{icon}{v.DisplayName}: 已投✓" : $"{icon}{v.DisplayName}: 思考中";
                lbl.ForeColor = v.HasVoted ? Color.LightGreen : Color.Gold;
                lbl.BackColor = v.HasVoted ? Color.FromArgb(28, 66, 44) : Color.FromArgb(52, 42, 70);
            }
            else if (snap.VotePhase is VotePhase.RestoringFocus or VotePhase.PulsingChoice or VotePhase.Revealing)
            {
                lbl.Text = $"{icon}{v.DisplayName}: {(v.Choice?.ToString() ?? "弃权")}";
                lbl.ForeColor = Color.White;
                lbl.BackColor = Color.FromArgb(32, 68, 56);
            }
            else
            {
                bool online = v.VoterId == "P1" ? p1Connected : (v.VoterId == "P2" ? p2Connected : v.IsConnected);
                lbl.Text = online ? $"{icon}{v.DisplayName}: 在线" : $"{icon}{v.DisplayName}: 离线";
                lbl.ForeColor = online ? Color.FromArgb(145, 230, 165) : Color.IndianRed;
                lbl.BackColor = Color.FromArgb(30, 34, 44);
            }
        }

        // Auto-grow HUD height cleanly if many mobile/controller voters join
        int rows = Math.Max(1, (int)Math.Ceiling(snap.Voters.Count / 3.0));
        int panelHeight = rows * 28 + 4;
        if (_votersPanel.Height != panelHeight)
        {
            _votersPanel.Height = panelHeight;
            _lblHints.Top = _votersPanel.Bottom + 6;
            Height = _lblHints.Bottom + 8;
        }
    }

    private void EnsureVoterLabelCount(int count)
    {
        if (_voterLabels.Count == count) return;

        _votersPanel.SuspendLayout();
        while (_voterLabels.Count < count)
        {
            var lbl = new Label
            {
                AutoSize = false,
                Size = new Size(146, 24),
                Margin = new Padding(0, 2, 6, 2),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Microsoft YaHei UI", 8.6f, FontStyle.Bold)
            };
            _voterLabels.Add(lbl);
            _votersPanel.Controls.Add(lbl);
        }

        while (_voterLabels.Count > count)
        {
            int last = _voterLabels.Count - 1;
            var lbl = _voterLabels[last];
            _votersPanel.Controls.Remove(lbl);
            lbl.Dispose();
            _voterLabels.RemoveAt(last);
        }
        _votersPanel.ResumeLayout();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Color.FromArgb(90, 180, 255), 1.5f);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawRectangle(pen, 1, 1, Width - 3, Height - 3);
    }
}
