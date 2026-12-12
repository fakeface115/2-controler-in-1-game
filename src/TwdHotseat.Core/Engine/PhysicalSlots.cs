using TwdHotseat.Core.Models;

namespace TwdHotseat.Core.Engine;

public static class PhysicalSlots
{
    public static int[] Candidates(IEnumerable<int> connected, bool virtualConnected, int? virtualSlot)
    {
        // A ViGEm target may be present before Windows assigns its XInput index.
        if (virtualConnected && virtualSlot is not (>= 0 and <= 3))
            return [];

        return connected.Where(s => s is >= 0 and <= 3 && s != virtualSlot)
            .Distinct().Order().ToArray();
    }

    public static void Assign(IEnumerable<PlayerSlotConfig> players, IReadOnlyList<int> physical)
    {
        var free = physical.ToHashSet();
        // Disabled cards can preview spare controllers only after all enabled players are served.
        foreach (var group in players.OrderByDescending(p => p.Enabled).ThenBy(p => p.PlayerNumber)
                     .GroupBy(p => p.Enabled))
        {
            foreach (var player in group)
                if (!free.Remove(player.XInputSlot))
                    player.XInputSlot = -1;

            foreach (var player in group.Where(p => p.XInputSlot < 0))
            {
                player.XInputSlot = physical.FirstOrDefault(free.Contains, -1);
                free.Remove(player.XInputSlot);
            }
        }
    }

    public static void Cycle(List<PlayerSlotConfig> players, int playerNumber, IReadOnlyList<int> physical)
    {
        Assign(players, physical);
        var player = players.Find(p => p.PlayerNumber == playerNumber);
        if (player is null || !player.Enabled || physical.Count == 0) return;

        int next = physical.FirstOrDefault(s => s > player.XInputSlot, physical[0]);
        var other = players.Find(p => p.XInputSlot == next);
        if (other != null) other.XInputSlot = player.XInputSlot;
        player.XInputSlot = next;
    }
}
