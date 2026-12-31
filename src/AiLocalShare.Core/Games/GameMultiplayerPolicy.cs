using AiLocalShare.Core.Network;

namespace AiLocalShare.Core.Games;

public enum MatchEndAction
{
    None = 0,
    LocalKoSpectate = 1,
    LocalWin = 2,
    LocalLose = 3
}

public readonly record struct MatchEventDecision(
    MatchEndAction EndAction,
    int Rank,
    bool ShouldRelayToOthers,
    bool ShouldRouteSkillFromHost);

/// <summary>
/// Shared, UI-independent multiplayer rules and state-transition policy used by both
/// the WPF GamesViewModel and headless end-to-end integration tests.
/// Centralizing these invariants prevents regressions across all 6 games (1v1 &amp; 2-4P LAN).
/// </summary>
public static class GameMultiplayerPolicy
{
    /// <summary>
    /// Only Tetris, Puyo, Columns, and Snake support 2-4P Host-Relayed rooms.
    /// Gomoku and Game2048 are strictly 1v1.
    /// </summary>
    public static bool SupportsMultiPeerRoom(GameKind kind) =>
        kind is GameKind.Tetris or GameKind.Puyo or GameKind.Columns or GameKind.Snake;

    /// <summary>
    /// Resolves whether the receiver of a Gomoku ExtraJson plays Black.
    /// </summary>
    public static bool ResolveGomokuExtraHostIsBlack(bool hostWantsBlack, bool forRecipient) =>
        forRecipient ? !hostWantsBlack : hostWantsBlack;

    /// <summary>
    /// Alternates Gomoku Black/White side on 1v1 rematch.
    /// </summary>
    public static bool NextRematchLocalIsBlack(bool currentLocalIsBlack) => !currentLocalIsBlack;

    /// <summary>
    /// Evaluates an incoming <see cref="GameEventPayload"/> in a 2-4P room or 1v1 match
    /// and returns the authoritative local state transition (including ensuring KO'd spectators
    /// always transition to Ended when a WIN event arrives, and 2048 Reached2048 ends the opponent).
    /// </summary>
    public static MatchEventDecision EvaluateIncomingEvent(
        GameKind activeKind,
        GameEventPayload ev,
        bool isMultiPeerRoom,
        bool isRoomHost,
        int myGlobalSlot,
        int mappedLocalSlot)
    {
        if (isMultiPeerRoom)
        {
            if (ev.EventType == "KO")
            {
                if (mappedLocalSlot == 0)
                    return new(MatchEndAction.LocalKoSpectate, ev.Rank, false, false);
                return new(MatchEndAction.None, ev.Rank, false, false);
            }
            if (ev.EventType == "WIN")
            {
                bool iWon = ev.SlotIndex == myGlobalSlot;
                return new(iWon ? MatchEndAction.LocalWin : MatchEndAction.LocalLose, iWon ? 1 : 0, false, false);
            }
            if (ev.EventType == "Skill")
            {
                return new(MatchEndAction.None, 0, false, isRoomHost);
            }
            if (ev.EventType is "Shift" or "PuyoPop" or "ColumnsClear")
            {
                return new(MatchEndAction.None, 0, isRoomHost, false);
            }
            return new(MatchEndAction.None, 0, false, false);
        }

        // 1v1 PvP
        if (ev.EventType == "Reached2048" && activeKind == GameKind.Game2048)
            return new(MatchEndAction.LocalLose, 2, false, false);
        if (ev.EventType == "GameOver")
            return new(MatchEndAction.LocalWin, 1, false, false);

        return new(MatchEndAction.None, 0, false, false);
    }

    /// <summary>
    /// Determines whether an incoming 2048 state snapshot forces immediate match conclusion.
    /// </summary>
    public static MatchEndAction Evaluate2048RemoteFlags(bool remoteReached2048, bool remoteGameOver)
    {
        if (remoteReached2048) return MatchEndAction.LocalLose;
        if (remoteGameOver) return MatchEndAction.LocalWin;
        return MatchEndAction.None;
    }

    /// <summary>
    /// Returns the effective garbage mode for a PvP or solo match (preserving Classic vs Colored uniformly for humans &amp; AI).
    /// </summary>
    public static GameGarbageMode ResolveGarbageMode(GameGarbageMode configured) => configured;
}
