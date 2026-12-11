using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TwdHotseat.Core.Models;

namespace TwdHotseat.App.Controls;

public partial class GamepadLineArtControl : UserControl
{
    public bool IsInteractive
    {
        get => (bool)GetValue(IsInteractiveProperty);
        set => SetValue(IsInteractiveProperty, value);
    }

    public static readonly DependencyProperty IsInteractiveProperty =
        DependencyProperty.Register(nameof(IsInteractive), typeof(bool), typeof(GamepadLineArtControl), new PropertyMetadata(false, OnInteractiveChanged));

    public event Action<GamepadButtons>? ButtonClicked;
    public event Action<GamepadButtons>? ButtonRightClicked;

    private readonly Dictionary<GamepadButtons, Border> _borderMap = [];
    private GamepadButtons _selectedForCapture = GamepadButtons.None;

    public GamepadLineArtControl()
    {
        InitializeComponent();
        _borderMap[GamepadButtons.LeftShoulder] = BdLB;
        _borderMap[GamepadButtons.RightShoulder] = BdRB;
        _borderMap[GamepadButtons.DPadUp] = BdDPadUp;
        _borderMap[GamepadButtons.DPadDown] = BdDPadDown;
        _borderMap[GamepadButtons.DPadLeft] = BdDPadLeft;
        _borderMap[GamepadButtons.DPadRight] = BdDPadRight;
        _borderMap[GamepadButtons.Back] = BdBack;
        _borderMap[GamepadButtons.Start] = BdStart;
        _borderMap[GamepadButtons.Y] = BdY;
        _borderMap[GamepadButtons.X] = BdX;
        _borderMap[GamepadButtons.A] = BdA;
        _borderMap[GamepadButtons.B] = BdB;
    }

    private static void OnInteractiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not GamepadLineArtControl ctrl) return;
        var cursor = (bool)e.NewValue ? Cursors.Hand : Cursors.Arrow;
        foreach (var b in ctrl._borderMap.Values) b.Cursor = cursor;
        ctrl.RingLS.Cursor = cursor;
        ctrl.KnobLS.Cursor = cursor;
        ctrl.RingRS.Cursor = cursor;
        ctrl.KnobRS.Cursor = cursor;
    }

    public void SetLabelStyle(ControllerLabelStyle style)
    {
        switch (style)
        {
            case ControllerLabelStyle.PlayStation:
                TxtY.Text = "△"; TxtY.Foreground = new SolidColorBrush(Color.FromRgb(0x2D, 0xD4, 0xBF)); BdY.BorderBrush = TxtY.Foreground;
                TxtX.Text = "□"; TxtX.Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0x72, 0xB6)); BdX.BorderBrush = TxtX.Foreground;
                TxtA.Text = "×"; TxtA.Foreground = new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA)); BdA.BorderBrush = TxtA.Foreground;
                TxtB.Text = "○"; TxtB.Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0x71, 0x85)); BdB.BorderBrush = TxtB.Foreground;
                TxtLB.Text = "L1"; TxtRB.Text = "R1";
                break;

            case ControllerLabelStyle.Nintendo:
                TxtY.Text = "X"; TxtX.Text = "Y"; TxtA.Text = "B"; TxtB.Text = "A";
                TxtY.Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)); BdY.BorderBrush = TxtY.Foreground;
                TxtX.Foreground = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)); BdX.BorderBrush = TxtX.Foreground;
                TxtA.Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0x92, 0x3C)); BdA.BorderBrush = TxtA.Foreground;
                TxtB.Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)); BdB.BorderBrush = TxtB.Foreground;
                TxtLB.Text = "L"; TxtRB.Text = "R";
                break;

            default:
                TxtY.Text = "Y"; TxtY.Foreground = new SolidColorBrush(Color.FromRgb(0xEA, 0xB3, 0x08)); BdY.BorderBrush = TxtY.Foreground;
                TxtX.Text = "X"; TxtX.Foreground = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)); BdX.BorderBrush = TxtX.Foreground;
                TxtA.Text = "A"; TxtA.Foreground = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E)); BdA.BorderBrush = TxtA.Foreground;
                TxtB.Text = "B"; TxtB.Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)); BdB.BorderBrush = TxtB.Foreground;
                TxtLB.Text = "LB"; TxtRB.Text = "RB";
                break;
        }
    }

    public void SetCaptureTarget(GamepadButtons target)
    {
        _selectedForCapture = target;
    }

    public void UpdateRemapBadges(GamepadRemapConfig remap, ControllerLabelStyle style)
    {
        SetLabelStyle(style);

        void ApplyTipAndOpacity(GamepadButtons virtualBtn, FrameworkElement elem, string baseName)
        {
            var src = remap.GetPhysicalSourceForVirtual(virtualBtn);
            if (src == GamepadButtons.None)
            {
                elem.Opacity = 0.35;
                elem.ToolTip = $"{baseName}: 已禁用（左键点击可重新绑定）";
            }
            else if (src == virtualBtn)
            {
                elem.Opacity = 1.0;
                elem.ToolTip = IsInteractive ? $"{baseName}: 默认（点击更换按键，右键禁用）" : baseName;
            }
            else
            {
                elem.Opacity = 1.0;
                elem.ToolTip = $"{baseName}: 已改由物理 [{src}] 触发（点击更换，右键禁用）";
            }
        }

        foreach (var (btn, bd) in _borderMap)
            ApplyTipAndOpacity(btn, bd, btn.ToString());

        ApplyTipAndOpacity(GamepadButtons.LeftThumb, RingLS, "L3");
        ApplyTipAndOpacity(GamepadButtons.RightThumb, RingRS, "R3");

        TxtLS.Text = FormatStickTag(remap, GamepadButtons.LeftThumb, "L3");
        TxtRS.Text = FormatStickTag(remap, GamepadButtons.RightThumb, "R3");
    }

    private static string FormatStickTag(GamepadRemapConfig remap, GamepadButtons stickBtn, string def)
    {
        var src = remap.GetPhysicalSourceForVirtual(stickBtn);
        if (src == GamepadButtons.None) return "禁用";
        return src == stickBtn ? def : $"←{src}";
    }

    public void UpdateLiveState(GamepadState s)
    {
        // Analog Triggers (width 56 max)
        FillLT.Width = (s.LeftTrigger / 255.0) * 54.0;
        FillRT.Width = (s.RightTrigger / 255.0) * 54.0;
        BdLT.BorderBrush = new SolidColorBrush(s.LeftTrigger > 20 ? Color.FromRgb(0x38, 0xBD, 0xF8) : Color.FromRgb(0x47, 0x55, 0x69));
        BdRT.BorderBrush = new SolidColorBrush(s.RightTrigger > 20 ? Color.FromRgb(0xF9, 0x73, 0x16) : Color.FromRgb(0x47, 0x55, 0x69));

        // Left Stick Position (center at Left=105, Top=93, max deflection +-12px)
        double lx = (s.LeftThumbX / 32768.0) * 12.0;
        double ly = -(s.LeftThumbY / 32768.0) * 12.0;
        Canvas.SetLeft(KnobLS, 105 + lx);
        Canvas.SetTop(KnobLS, 93 + ly);

        bool l3 = s.HasButton(GamepadButtons.LeftThumb);
        bool lMoved = Math.Abs((int)s.LeftThumbX) > 4500 || Math.Abs((int)s.LeftThumbY) > 4500;
        KnobLS.Fill = new SolidColorBrush(l3 ? Color.FromRgb(0x38, 0xBD, 0xF8) : (lMoved ? Color.FromRgb(0x02, 0x84, 0xC7) : Color.FromRgb(0x1E, 0x29, 0x3B)));
        RingLS.Stroke = new SolidColorBrush(_selectedForCapture == GamepadButtons.LeftThumb ? Color.FromRgb(0xFA, 0xCC, 0x15) : (l3 ? Color.FromRgb(0x38, 0xBD, 0xF8) : Color.FromRgb(0x47, 0x55, 0x69)));

        // Right Stick Position (center at Left=251, Top=143, max deflection +-12px)
        double rx = (s.RightThumbX / 32768.0) * 12.0;
        double ry = -(s.RightThumbY / 32768.0) * 12.0;
        Canvas.SetLeft(KnobRS, 251 + rx);
        Canvas.SetTop(KnobRS, 143 + ry);

        bool r3 = s.HasButton(GamepadButtons.RightThumb);
        bool rMoved = Math.Abs((int)s.RightThumbX) > 4500 || Math.Abs((int)s.RightThumbY) > 4500;
        KnobRS.Fill = new SolidColorBrush(r3 ? Color.FromRgb(0x38, 0xBD, 0xF8) : (rMoved ? Color.FromRgb(0x02, 0x84, 0xC7) : Color.FromRgb(0x1E, 0x29, 0x3B)));
        RingRS.Stroke = new SolidColorBrush(_selectedForCapture == GamepadButtons.RightThumb ? Color.FromRgb(0xFA, 0xCC, 0x15) : (r3 ? Color.FromRgb(0x38, 0xBD, 0xF8) : Color.FromRgb(0x47, 0x55, 0x69)));

        // Digital Buttons
        SetGlow(BdLB, s.HasButton(GamepadButtons.LeftShoulder), Color.FromRgb(0x38, 0xBD, 0xF8), GamepadButtons.LeftShoulder);
        SetGlow(BdRB, s.HasButton(GamepadButtons.RightShoulder), Color.FromRgb(0x38, 0xBD, 0xF8), GamepadButtons.RightShoulder);
        SetGlow(BdBack, s.HasButton(GamepadButtons.Back), Color.FromRgb(0xA8, 0x55, 0xF7), GamepadButtons.Back);
        SetGlow(BdStart, s.HasButton(GamepadButtons.Start), Color.FromRgb(0x38, 0xBD, 0xF8), GamepadButtons.Start);

        SetGlow(BdDPadUp, s.HasButton(GamepadButtons.DPadUp), Color.FromRgb(0x38, 0xBD, 0xF8), GamepadButtons.DPadUp);
        SetGlow(BdDPadDown, s.HasButton(GamepadButtons.DPadDown), Color.FromRgb(0x38, 0xBD, 0xF8), GamepadButtons.DPadDown);
        SetGlow(BdDPadLeft, s.HasButton(GamepadButtons.DPadLeft), Color.FromRgb(0x38, 0xBD, 0xF8), GamepadButtons.DPadLeft);
        SetGlow(BdDPadRight, s.HasButton(GamepadButtons.DPadRight), Color.FromRgb(0x38, 0xBD, 0xF8), GamepadButtons.DPadRight);

        SetFaceGlow(BdY, s.HasButton(GamepadButtons.Y), Color.FromRgb(0xCA, 0x8A, 0x04), GamepadButtons.Y);
        SetFaceGlow(BdX, s.HasButton(GamepadButtons.X), Color.FromRgb(0x25, 0x63, 0xEB), GamepadButtons.X);
        SetFaceGlow(BdA, s.HasButton(GamepadButtons.A), Color.FromRgb(0x16, 0xA3, 0x4A), GamepadButtons.A);
        SetFaceGlow(BdB, s.HasButton(GamepadButtons.B), Color.FromRgb(0xDC, 0x26, 0x26), GamepadButtons.B);
    }

    private void SetGlow(Border bd, bool active, Color activeBg, GamepadButtons btn)
    {
        bool isCapture = _selectedForCapture == btn;
        bd.Background = new SolidColorBrush(active ? activeBg : Color.FromRgb(0x13, 0x19, 0x26));
        if (isCapture)
            bd.BorderBrush = new SolidColorBrush(Color.FromRgb(0xFA, 0xCC, 0x15));
        else if (btn is GamepadButtons.DPadUp or GamepadButtons.DPadDown or GamepadButtons.DPadLeft or GamepadButtons.DPadRight)
            bd.BorderBrush = Brushes.Transparent;
        else
            bd.BorderBrush = new SolidColorBrush(active ? activeBg : Color.FromRgb(0x47, 0x55, 0x69));
    }

    private void SetFaceGlow(Border bd, bool active, Color activeBg, GamepadButtons btn)
    {
        bd.Background = new SolidColorBrush(active ? activeBg : Color.FromRgb(0x10, 0x15, 0x21));
        if (_selectedForCapture == btn)
            bd.BorderThickness = new Thickness(3);
        else
            bd.BorderThickness = new Thickness(1.8);
    }

    private void Part_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!IsInteractive) return;
        if (sender is FrameworkElement fe && fe.Tag is string tag && Enum.TryParse<GamepadButtons>(tag, out var btn))
        {
            ButtonClicked?.Invoke(btn);
            e.Handled = true;
        }
    }

    private void Part_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!IsInteractive) return;
        if (sender is FrameworkElement fe && fe.Tag is string tag && Enum.TryParse<GamepadButtons>(tag, out var btn))
        {
            ButtonRightClicked?.Invoke(btn);
            e.Handled = true;
        }
    }
}
