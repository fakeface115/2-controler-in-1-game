using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using TwdHotseat.Core.Models;

namespace TwdHotseat.App.UI;

/// <summary>
/// Translucent TopMost HUD overlay showing active captain / Mode B split,
/// tie-breaker authority, and blind-voting state without obscuring gameplay.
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
    private readonly Label _lblVoteP1;
    private readonly Label _lblVoteP2;
    private readonly Label _lblHints;

    public OverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(18, 20, 26);
        Opacity = 0.88;
        Size = new Size(460, 128);

        var screen = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        Location = new Point(screen.Left + (screen.Width - Width) / 2, screen.Top + 18);

        _lblMode = new Label
        {
            AutoSize = false,
            Location = new Point(14, 10),
            Size = new Size(270, 24),
            Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(110, 215, 255),
            Text = "探索轮换 · 玩家 1 主控"
        };

        _lblTieBreaker = new Label
        {
            AutoSize = false,
            Location = new Point(288, 12),
            Size = new Size(158, 22),
            TextAlign = ContentAlignment.MiddleRight,
            Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
            ForeColor = Color.FromArgb(255, 205, 110),
            Text = "平票拍板: P1"
        };

        _lblMainStatus = new Label
        {
            AutoSize = false,
            Location = new Point(14, 38),
            Size = new Size(432, 26),
            Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold),
            ForeColor = Color.White,
            Text = "准备就绪"
        };

        _lblVoteP1 = new Label
        {
            AutoSize = false,
            Location = new Point(14, 68),
            Size = new Size(210, 24),
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(160, 220, 160),
            Text = "P1(Xbox): 待机"
        };

        _lblVoteP2 = new Label
        {
            AutoSize = false,
            Location = new Point(236, 68),
            Size = new Size(210, 24),
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(160, 220, 160),
            Text = "P2(通用): 待机"
        };

        _lblHints = new Label
        {
            AutoSize = false,
            Location = new Point(14, 98),
            Size = new Size(432, 20),
            Font = new Font("Microsoft YaHei UI", 8.2f),
            ForeColor = Color.FromArgb(165, 175, 190),
            Text = "[Back/F8] 盲投   [L3+R3/F7] QTE模式B   [Start+Back/F9] 换人/对调   [F10] 显隐"
        };

        Controls.AddRange([_lblMode, _lblTieBreaker, _lblMainStatus, _lblVoteP1, _lblVoteP2, _lblHints]);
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
        {
            style &= ~(WsExTransparent | WsExNoActivate);
        }
        else
        {
            style |= WsExTransparent | WsExNoActivate;
        }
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
        _lblTieBreaker.Text = $"平票拍板: {snap.NextTieBreaker}{rotateInfo}";
        _lblMainStatus.Text = snap.StatusMessage;

        if (snap.VotePhase == VotePhase.Voting)
        {
            BackColor = Color.FromArgb(35, 24, 52);
            _lblVoteP1.Text = snap.P1Vote.HasValue ? "P1(Xbox): 已投 ✓ (保密)" : "P1(Xbox): 思考中...";
            _lblVoteP1.ForeColor = snap.P1Vote.HasValue ? Color.LightGreen : Color.Gold;

            _lblVoteP2.Text = snap.P2Vote.HasValue ? "P2(通用): 已投 ✓ (保密)" : "P2(通用): 思考中...";
            _lblVoteP2.ForeColor = snap.P2Vote.HasValue ? Color.LightGreen : Color.Gold;
        }
        else if (snap.VotePhase is VotePhase.RestoringFocus or VotePhase.PulsingChoice or VotePhase.Revealing)
        {
            BackColor = Color.FromArgb(20, 42, 34);
            _lblVoteP1.Text = $"P1(Xbox): {(snap.P1Vote?.ToString() ?? "未投")}";
            _lblVoteP2.Text = $"P2(通用): {(snap.P2Vote?.ToString() ?? "未投")}";
            _lblVoteP1.ForeColor = Color.White;
            _lblVoteP2.ForeColor = Color.White;
        }
        else
        {
            BackColor = Color.FromArgb(18, 20, 26);
            _lblVoteP1.Text = p1Connected ? "P1(Xbox): 已连接" : "P1(Xbox): 未连接";
            _lblVoteP1.ForeColor = p1Connected ? Color.FromArgb(130, 230, 150) : Color.IndianRed;

            _lblVoteP2.Text = p2Connected ? "P2(通用): 已连接" : "P2(通用): 未连接";
            _lblVoteP2.ForeColor = p2Connected ? Color.FromArgb(130, 230, 150) : Color.IndianRed;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Color.FromArgb(90, 180, 255), 1.5f);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawRectangle(pen, 1, 1, Width - 3, Height - 3);
    }
}
