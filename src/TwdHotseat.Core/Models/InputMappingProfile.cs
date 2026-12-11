namespace TwdHotseat.Core.Models;

public enum SplitOwner
{
    LeftHalf = 0,
    RightHalf = 1,
    Both = 2
}

public sealed class GamepadRemapConfig
{
    /// <summary>
    /// Maps physical button -> virtual target button.
    /// Any standard button missing from the dictionary defaults to identity.
    /// </summary>
    public Dictionary<GamepadButtons, GamepadButtons> PhysicalToVirtual { get; set; } = CreateIdentityMap();

    public bool SwapLeftRightSticks { get; set; }
    public bool InvertLeftStickY { get; set; }
    public bool InvertRightStickY { get; set; }

    public static readonly GamepadButtons[] StandardButtons =
    [
        GamepadButtons.A,
        GamepadButtons.B,
        GamepadButtons.X,
        GamepadButtons.Y,
        GamepadButtons.LeftShoulder,
        GamepadButtons.RightShoulder,
        GamepadButtons.DPadUp,
        GamepadButtons.DPadDown,
        GamepadButtons.DPadLeft,
        GamepadButtons.DPadRight,
        GamepadButtons.Start,
        GamepadButtons.Back,
        GamepadButtons.LeftThumb,
        GamepadButtons.RightThumb
    ];

    public static Dictionary<GamepadButtons, GamepadButtons> CreateIdentityMap()
    {
        var map = new Dictionary<GamepadButtons, GamepadButtons>(StandardButtons.Length);
        foreach (var b in StandardButtons)
            map[b] = b;
        return map;
    }

    public GamepadButtons GetPhysicalSourceForVirtual(GamepadButtons targetVirtual)
    {
        foreach (var kv in PhysicalToVirtual)
        {
            if (kv.Value == targetVirtual)
                return kv.Key;
        }
        return GamepadButtons.None;
    }

    /// <summary>
    /// Binds a physical button to produce targetVirtual, swapping with any previous owner so bindings stay 1-to-1.
    /// Pass GamepadButtons.None as physicalSource to disable targetVirtual.
    /// </summary>
    public void BindVirtualToPhysical(GamepadButtons targetVirtual, GamepadButtons physicalSource)
    {
        var oldSource = GetPhysicalSourceForVirtual(targetVirtual);

        if (physicalSource == GamepadButtons.None)
        {
            if (oldSource != GamepadButtons.None)
                PhysicalToVirtual[oldSource] = GamepadButtons.None;
            return;
        }

        PhysicalToVirtual.TryGetValue(physicalSource, out var previousTargetOfPhysical);
        PhysicalToVirtual[physicalSource] = targetVirtual;

        if (oldSource != GamepadButtons.None && oldSource != physicalSource)
        {
            PhysicalToVirtual[oldSource] = previousTargetOfPhysical;
        }
    }
}

public sealed class SplitLayoutConfig
{
    public SplitOwner LeftStickOwner { get; set; } = SplitOwner.LeftHalf;
    public SplitOwner RightStickOwner { get; set; } = SplitOwner.RightHalf;
    public SplitOwner LeftTriggerOwner { get; set; } = SplitOwner.LeftHalf;
    public SplitOwner RightTriggerOwner { get; set; } = SplitOwner.RightHalf;

    public Dictionary<GamepadButtons, SplitOwner> ButtonOwners { get; set; } = CreateDefaultOwners();

    public static Dictionary<GamepadButtons, SplitOwner> CreateDefaultOwners() => new()
    {
        [GamepadButtons.DPadUp] = SplitOwner.LeftHalf,
        [GamepadButtons.DPadDown] = SplitOwner.LeftHalf,
        [GamepadButtons.DPadLeft] = SplitOwner.LeftHalf,
        [GamepadButtons.DPadRight] = SplitOwner.LeftHalf,
        [GamepadButtons.LeftShoulder] = SplitOwner.LeftHalf,
        [GamepadButtons.LeftThumb] = SplitOwner.LeftHalf,
        [GamepadButtons.Start] = SplitOwner.LeftHalf,
        [GamepadButtons.Back] = SplitOwner.LeftHalf,

        [GamepadButtons.A] = SplitOwner.RightHalf,
        [GamepadButtons.B] = SplitOwner.RightHalf,
        [GamepadButtons.X] = SplitOwner.RightHalf,
        [GamepadButtons.Y] = SplitOwner.RightHalf,
        [GamepadButtons.RightShoulder] = SplitOwner.RightHalf,
        [GamepadButtons.RightThumb] = SplitOwner.RightHalf
    };
}

public sealed class VoteSlotBinding
{
    public string Label { get; set; } = "选项";
    public GamepadButtons InputButton { get; set; } = GamepadButtons.A;
    public GamepadButtons OutputButton { get; set; } = GamepadButtons.A;
}

public sealed class ExtraControllerConfig
{
    public string Id { get; set; } = "P3";
    public string DisplayName { get; set; } = "玩家 3";
    public bool Enabled { get; set; }
    public int XInputSlot { get; set; } = 2;
    public GamepadRemapConfig Remap { get; set; } = new();
}

