namespace TwdHotseat.Core.Models;

public sealed record HotseatSnapshot(
    PlayMode Mode,
    PlayerId ActiveCaptain,
    bool ModeBHalvesSwapped,
    PlayerId NextTieBreaker,
    VotePhase VotePhase,
    VoteChoice? P1Vote,
    VoteChoice? P2Vote,
    VoteChoice? WinningChoice,
    bool WasTie,
    PlayerId? TieResolvedBy,
    int CompletedVotes,
    int VotesUntilRotate,
    string StatusMessage,
    bool FocusFrozen)
{
    public bool IsVoting => VotePhase == VotePhase.Voting;
}
