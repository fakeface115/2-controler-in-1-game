using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TwdHotseat.Core.Models;

namespace TwdHotseat.App.Controls;

public partial class WireframeControllerControl : UserControl
{
    private static Brush ThemeBrush(string key, Brush fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? fallback;

    private static SolidColorBrush NeutralBg => ThemeBrush("WireNeutralBtnFill", FallbackNeutralBg) as SolidColorBrush ?? FallbackNeutralBg;
    private static SolidColorBrush WhiteBg => ThemeBrush("WireBodyFill", FallbackWhiteBg) as SolidColorBrush ?? FallbackWhiteBg;
    private static SolidColorBrush NeutralBorder => ThemeBrush("WireNeutralBtnStroke", FallbackNeutralBorder) as SolidColorBrush ?? FallbackNeutralBorder;
    private static SolidColorBrush CharcoalText => ThemeBrush("WireTextPrimary", FallbackCharcoalText) as SolidColorBrush ?? FallbackCharcoalText;
    private static SolidColorBrush MutedText => ThemeBrush("WireTextMuted", FallbackMutedText) as SolidColorBrush ?? FallbackMutedText;

    private static readonly SolidColorBrush FallbackNeutralBg = Freeze(new SolidColorBrush(Color.FromRgb(0xFA, 0xF9, 0xF6)));
    private static readonly SolidColorBrush FallbackWhiteBg = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)));
    private static readonly SolidColorBrush FallbackNeutralBorder = Freeze(new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)));
    private static readonly SolidColorBrush FallbackCharcoalText = Freeze(new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1B)));
    private static readonly SolidColorBrush FallbackMutedText = Freeze(new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)));

    public static Color GetMorandiColor(int playerNumber) => playerNumber switch
    {
        1 => Color.FromRgb(0x3B, 0x82, 0xF6), // Steel Blue
        2 => Color.FromRgb(0xE0, 0x5A, 0x47), // Coral Red
        3 => Color.FromRgb(0x10, 0xB9, 0x81), // Sage Green
        _ => Color.FromRgb(0xD9, 0x77, 0x06)  // Warm Amber
    };

    public static SolidColorBrush GetMorandiBrush(int playerNumber) => Freeze(new SolidColorBrush(GetMorandiColor(playerNumber)));

    public WireframeControllerControl()
    {
        InitializeComponent();
    }

    public void SetLabelStyle(ControllerLabelStyle style)
    {
        switch (style)
        {
            case ControllerLabelStyle.PlayStation:
                TxtY.Text = "△"; TxtX.Text = "□"; TxtA.Text = "×"; TxtB.Text = "○";
                TxtLB.Text = "L1"; TxtRB.Text = "R1";
                break;
            case ControllerLabelStyle.Nintendo:
                TxtY.Text = "X"; TxtX.Text = "Y"; TxtA.Text = "B"; TxtB.Text = "A";
                TxtLB.Text = "L"; TxtRB.Text = "R";
                break;
            default:
                TxtY.Text = "Y"; TxtX.Text = "X"; TxtA.Text = "A"; TxtB.Text = "B";
                TxtLB.Text = "LB"; TxtRB.Text = "RB";
                break;
        }
    }

    public void UpdatePhysicalState(GamepadState s, int playerNumber, bool showCoordinates = true)
    {
        var accent = GetMorandiBrush(playerNumber);
        UpdateCore(s, _ => accent, showCoordinates, provenance: null, playerNames: null);
    }

    public void UpdateVirtualMergedState(MergedOutputFrame frame, IReadOnlyDictionary<int, string>? playerNames = null)
    {
        var prov = frame.Provenance;
        UpdateCore(
            frame.Output,
            btn => prov.ButtonSources.TryGetValue(btn, out int srcP) ? GetMorandiBrush(srcP) : GetMorandiBrush(1),
            showCoordinates: true,
            provenance: prov,
            playerNames: playerNames);
    }

    private void UpdateCore(
        GamepadState s,
        Func<GamepadButtons, SolidColorBrush> btnColorResolver,
        bool showCoordinates,
        OutputProvenance? provenance,
        IReadOnlyDictionary<int, string>? playerNames)
    {
        // Triggers
        int ltPct = (int)Math.Round(s.LeftTrigger / 255.0 * 100.0);
        int rtPct = (int)Math.Round(s.RightTrigger / 255.0 * 100.0);
        FillLT.Width = (s.LeftTrigger / 255.0) * 62.0;
        FillRT.Width = (s.RightTrigger / 255.0) * 62.0;
        FillLT.Background = provenance?.LeftTriggerSource is int lts ? GetMorandiBrush(lts) : btnColorResolver(GamepadButtons.LeftShoulder);
        FillRT.Background = provenance?.RightTriggerSource is int rts ? GetMorandiBrush(rts) : btnColorResolver(GamepadButtons.RightShoulder);
        TxtLT.Text = $"LT {ltPct}%";
        TxtRT.Text = $"RT {rtPct}%";
        TxtLT.Foreground = ltPct > 45 ? Brushes.White : MutedText;
        TxtRT.Foreground = rtPct > 45 ? Brushes.White : MutedText;

        // Left Stick Crosshair (center at Left=117, Top=99, +-14px deflection)
        double lx = (s.LeftThumbX / 32768.0) * 14.0;
        double ly = -(s.LeftThumbY / 32768.0) * 14.0;
        Canvas.SetLeft(CrosshairLS, 117 + lx);
        Canvas.SetTop(CrosshairLS, 99 + ly);

        bool l3 = s.HasButton(GamepadButtons.LeftThumb);
        var lsAccent = provenance?.LeftStickSource is int lss ? GetMorandiBrush(lss) : btnColorResolver(GamepadButtons.LeftThumb);
        DotLS.Fill = l3 ? lsAccent : WhiteBg;
        RingLS.Stroke = (l3 || s.LeftThumbX != 0 || s.LeftThumbY != 0) ? lsAccent : NeutralBorder;
        TxtCoordsLS.Visibility = showCoordinates ? Visibility.Visible : Visibility.Collapsed;
        if (showCoordinates)
            TxtCoordsLS.Text = $"({s.LeftThumbX / 328},{s.LeftThumbY / 328})";

        // Right Stick Crosshair (center at Left=263, Top=159, +-14px deflection)
        double rx = (s.RightThumbX / 32768.0) * 14.0;
        double ry = -(s.RightThumbY / 32768.0) * 14.0;
        Canvas.SetLeft(CrosshairRS, 263 + rx);
        Canvas.SetTop(CrosshairRS, 159 + ry);

        bool r3 = s.HasButton(GamepadButtons.RightThumb);
        var rsAccent = provenance?.RightStickSource is int rss ? GetMorandiBrush(rss) : btnColorResolver(GamepadButtons.RightThumb);
        DotRS.Fill = r3 ? rsAccent : WhiteBg;
        RingRS.Stroke = (r3 || s.RightThumbX != 0 || s.RightThumbY != 0) ? rsAccent : NeutralBorder;
        TxtCoordsRS.Visibility = showCoordinates ? Visibility.Visible : Visibility.Collapsed;
        if (showCoordinates)
            TxtCoordsRS.Text = $"({s.RightThumbX / 328},{s.RightThumbY / 328})";

        // Buttons
        SetButtonState(BdLB, TxtLB, s.HasButton(GamepadButtons.LeftShoulder), btnColorResolver(GamepadButtons.LeftShoulder));
        SetButtonState(BdRB, TxtRB, s.HasButton(GamepadButtons.RightShoulder), btnColorResolver(GamepadButtons.RightShoulder));
        SetButtonState(BdBack, TxtBack, s.HasButton(GamepadButtons.Back), btnColorResolver(GamepadButtons.Back));
        SetButtonState(BdStart, TxtStart, s.HasButton(GamepadButtons.Start), btnColorResolver(GamepadButtons.Start));

        SetDPadState(BdDPadUp, TxtDPadUp, s.HasButton(GamepadButtons.DPadUp), btnColorResolver(GamepadButtons.DPadUp));
        SetDPadState(BdDPadDown, TxtDPadDown, s.HasButton(GamepadButtons.DPadDown), btnColorResolver(GamepadButtons.DPadDown));
        SetDPadState(BdDPadLeft, TxtDPadLeft, s.HasButton(GamepadButtons.DPadLeft), btnColorResolver(GamepadButtons.DPadLeft));
        SetDPadState(BdDPadRight, TxtDPadRight, s.HasButton(GamepadButtons.DPadRight), btnColorResolver(GamepadButtons.DPadRight));

        SetButtonState(BdY, TxtY, s.HasButton(GamepadButtons.Y), btnColorResolver(GamepadButtons.Y));
        SetButtonState(BdX, TxtX, s.HasButton(GamepadButtons.X), btnColorResolver(GamepadButtons.X));
        SetButtonState(BdA, TxtA, s.HasButton(GamepadButtons.A), btnColorResolver(GamepadButtons.A));
        SetButtonState(BdB, TxtB, s.HasButton(GamepadButtons.B), btnColorResolver(GamepadButtons.B));

        // Source provenance tags on Virtual Output Monitor
        if (provenance is null)
        {
            ProvLS.Visibility = Visibility.Collapsed;
            ProvRS.Visibility = Visibility.Collapsed;
            ProvLT.Visibility = Visibility.Collapsed;
            ProvRT.Visibility = Visibility.Collapsed;
            ProvFace.Visibility = Visibility.Collapsed;
            return;
        }

        UpdateProvenanceTag(ProvLS, TxtProvLS, provenance.LeftStickSource, "LS", playerNames);
        UpdateProvenanceTag(ProvRS, TxtProvRS, provenance.RightStickSource, "RS", playerNames);
        UpdateProvenanceTag(ProvLT, TxtProvLT, provenance.LeftTriggerSource, "LT", playerNames);
        UpdateProvenanceTag(ProvRT, TxtProvRT, provenance.RightTriggerSource, "RT", playerNames);

        var activeFace = provenance.ButtonSources
            .Select(kv => $"{ShortBtn(kv.Key)} [{ResolveTag(kv.Value, playerNames)}]")
            .ToList();

        if (activeFace.Count > 0)
        {
            var firstSrc = provenance.ButtonSources.Values.First();
            ProvFace.Background = GetMorandiBrush(firstSrc);
            TxtProvFace.Text = string.Join(" · ", activeFace.Take(2));
            ProvFace.Visibility = Visibility.Visible;
        }
        else
        {
            ProvFace.Visibility = Visibility.Collapsed;
        }
    }

    private static void UpdateProvenanceTag(Border pill, TextBlock txt, int? sourcePlayer, string label, IReadOnlyDictionary<int, string>? playerNames)
    {
        if (sourcePlayer is int p)
        {
            pill.Background = GetMorandiBrush(p);
            txt.Text = $"{label} [{ResolveTag(p, playerNames)}]";
            pill.Visibility = Visibility.Visible;
        }
        else
        {
            pill.Visibility = Visibility.Collapsed;
        }
    }

    private static string ResolveTag(int playerNumber, IReadOnlyDictionary<int, string>? playerNames)
    {
        if (playerNames is not null && playerNames.TryGetValue(playerNumber, out var name) && !string.IsNullOrWhiteSpace(name))
        {
            string t = name.Trim();
            return t.Length > 6 ? t[..6] : t;
        }
        return $"{playerNumber}P";
    }

    private static void SetButtonState(Border bd, TextBlock txt, bool pressed, SolidColorBrush activeBrush)
    {
        if (pressed)
        {
            bd.Background = activeBrush;
            bd.BorderBrush = activeBrush;
            txt.Foreground = Brushes.White;
        }
        else
        {
            bd.Background = NeutralBg;
            bd.BorderBrush = NeutralBorder;
            txt.Foreground = CharcoalText;
        }
    }

    private static void SetDPadState(Border bd, TextBlock txt, bool pressed, SolidColorBrush activeBrush)
    {
        if (pressed)
        {
            bd.Background = activeBrush;
            txt.Foreground = Brushes.White;
        }
        else
        {
            bd.Background = Brushes.Transparent;
            txt.Foreground = MutedText;
        }
    }

    private static string ShortBtn(GamepadButtons btn) => btn switch
    {
        GamepadButtons.LeftShoulder => "LB",
        GamepadButtons.RightShoulder => "RB",
        GamepadButtons.LeftThumb => "L3",
        GamepadButtons.RightThumb => "R3",
        GamepadButtons.DPadUp => "↑",
        GamepadButtons.DPadDown => "↓",
        GamepadButtons.DPadLeft => "←",
        GamepadButtons.DPadRight => "→",
        _ => btn.ToString()
    };

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}
