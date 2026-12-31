using System.Text.Json;
using System.Windows.Input;
using AiLocalShare.App.Localization;
using AiLocalShare.Core.Games;
using AiLocalShare.Core.Network;

namespace AiLocalShare.App.ViewModels;

public sealed record ReversiMoveDto(int X, int Y, int Disc, int Seq, int Hash);
public sealed record ReversiAuthStateDto(int Size, string CellsBase64, int CurrentTurn, int MoveCount, int LastX, int LastY);

public sealed record DarkChessMoveDto(int Action, int FromX, int FromY, int ToX, int ToY, int Seat, int Seq, int Hash);
public sealed record DarkChessAuthStateDto(string PackedBase64, int CurrentSeat, int Seat0Side, int Seat1Side, int MoveCount, int NoProgressPlies);

public sealed partial class GamesViewModel
{
    private ReversiEngine? _reversiEngine;
    private readonly ReversiAiPlayer _reversiAi = new();
    private ReversiSnapshot? _cachedReversiSnap;
    private ReversiDisc _reversiLocalDisc = ReversiDisc.Black;
    private ReversiMovePlan? _reversiHintMove;
    private bool _reversiAiThinking;
    private double _reversiAiCooldownMs;
    private int _activeReversiSize = 8;

    private DarkChessEngine? _darkChessEngine;
    private readonly DarkChessAiPlayer _darkChessAi = new();
    private DarkChessSnapshot? _cachedDarkChessSnap;
    private int _darkChessLocalSeat; // 0 = moves/flips first, 1 = moves second
    private DarkChessMovePlan? _darkChessHintMove;
    private bool _darkChessAiThinking;
    private double _darkChessAiCooldownMs;

    private int _boardThinkToken;
    private CancellationTokenSource? _boardThinkCts;

    public GameSizeOption[] ReversiSizeOptions { get; } =
    [
        new(6, "6 × 6"),
        new(8, "8 × 8"),
        new(10, "10 × 10"),
        new(12, "12 × 12")
    ];

    public GomokuSideOption[] DarkChessOrderOptions { get; } =
    [
        new(true, "Games.DarkChessFirst"),
        new(false, "Games.DarkChessSecond")
    ];

    private int _selectedReversiSize = 8;
    public int SelectedReversiSize
    {
        get => _selectedReversiSize;
        set { if (SetProperty(ref _selectedReversiSize, ReversiConfig.NormalizeSize(value))) RefreshStats(); }
    }

    private bool _reversiVsAiSolo = true;
    public bool ReversiVsAiSolo
    {
        get => _reversiVsAiSolo;
        set => SetProperty(ref _reversiVsAiSolo, value);
    }

    private bool _reversiLocalIsBlack = true;
    public bool ReversiLocalIsBlack
    {
        get => _reversiLocalIsBlack;
        set => SetProperty(ref _reversiLocalIsBlack, value);
    }

    private bool _darkChessVsAiSolo = true;
    public bool DarkChessVsAiSolo
    {
        get => _darkChessVsAiSolo;
        set => SetProperty(ref _darkChessVsAiSolo, value);
    }

    private bool _darkChessLocalMovesFirst = true;
    public bool DarkChessLocalMovesFirst
    {
        get => _darkChessLocalMovesFirst;
        set => SetProperty(ref _darkChessLocalMovesFirst, value);
    }

    private double _darkChessBoardScale = 0.80;
    public double DarkChessBoardScale
    {
        get => _darkChessBoardScale;
        set
        {
            double clamped = Math.Clamp(Math.Round(value, 2), 0.55, 1.00);
            if (SetProperty(ref _darkChessBoardScale, clamped))
            {
                OnPropertyChanged(nameof(DarkChessBoardScaleLabel));
                StageConfigChanged?.Invoke();
            }
        }
    }
    public string DarkChessBoardScaleLabel => $"{(int)Math.Round(DarkChessBoardScale * 100)}%";

    public bool IsReversiSelected => SelectedGameKind == GameKind.Reversi;
    public bool IsDarkChessSelected => SelectedGameKind == GameKind.DarkChess;
    public bool ShowReversiStage => IsInMatch && _activeGameKind == GameKind.Reversi;
    public bool ShowDarkChessStage => IsInMatch && _activeGameKind == GameKind.DarkChess;

    public ReversiDisc ReversiLocalDisc => _reversiLocalDisc;
    public bool ReversiCanLocalMove => _activeGameKind == GameKind.Reversi && SessionState == GameSessionState.Playing && !IsPaused
        && _reversiEngine is not null && !_reversiEngine.IsGameOver && !EnableLocalAiPlay
        && (!_isPvp && (!_isAiEnabledInMatch || _reversiEngine.CurrentTurn == _reversiLocalDisc)
            || (_isPvp && _reversiEngine.CurrentTurn == _reversiLocalDisc));
    public bool ReversiIsAiThinking => _reversiAiThinking;
    public ReversiMovePlan? ReversiHintMove => _reversiHintMove;

    public int DarkChessLocalSeat => _darkChessLocalSeat;
    public bool DarkChessCanLocalMove => _activeGameKind == GameKind.DarkChess && SessionState == GameSessionState.Playing && !IsPaused
        && _darkChessEngine is not null && !_darkChessEngine.IsGameOver && !EnableLocalAiPlay
        && (!_isPvp && (!_isAiEnabledInMatch || _darkChessEngine.CurrentSeat == _darkChessLocalSeat)
            || (_isPvp && _darkChessEngine.CurrentSeat == _darkChessLocalSeat));
    public bool DarkChessIsAiThinking => _darkChessAiThinking;
    public DarkChessMovePlan? DarkChessHintMove => _darkChessHintMove;

    public event Action<ReversiMoveRecord>? ReversiMoveVisual;
    public event Action<ReversiDisc>? ReversiPassVisual;
    public event Action<int>? ReversiPreviewVfxVisual;

    public event Action<DarkChessMoveRecord>? DarkChessMoveVisual;
    public event Action<int>? DarkChessPreviewVfxVisual;

    public ReversiSnapshot? GetReversiSnapshot() => _cachedReversiSnap;
    public ReversiCell[] GetReversiHoverFlips(int x, int y)
        => _reversiEngine is not null && ReversiCanLocalMove ? _reversiEngine.GetFlippedCells(x, y, _reversiEngine.CurrentTurn) : [];

    public DarkChessSnapshot? GetDarkChessSnapshot() => _cachedDarkChessSnap;
    public List<DarkChessMove> GetDarkChessLegalMovesForCell(int x, int y)
        => _darkChessEngine is not null && DarkChessCanLocalMove ? _darkChessEngine.GetLegalMovesForCell(x, y) : [];

    private void CancelBoardThink()
    {
        _boardThinkToken++;
        try { _boardThinkCts?.Cancel(); _boardThinkCts?.Dispose(); } catch { }
        _boardThinkCts = null;
        _reversiAiThinking = false;
        _darkChessAiThinking = false;
    }

    private void BeginBoardGameMatch(GameKind kind, int boardWidth, int seed, GameInviteExtraDto extra)
    {
        CancelBoardThink();
        _reversiEngine = null;
        _cachedReversiSnap = null;
        _reversiHintMove = null;
        _darkChessEngine = null;
        _cachedDarkChessSnap = null;
        _darkChessHintMove = null;

        if (kind == GameKind.Reversi)
        {
            _activeReversiSize = ReversiConfig.NormalizeSize(boardWidth);
            if (!_isPvp) _isAiEnabledInMatch = ReversiVsAiSolo;
            _reversiLocalDisc = _isPvp
                ? (extra.HostIsBlack ? ReversiDisc.Black : ReversiDisc.White)
                : (ReversiLocalIsBlack ? ReversiDisc.Black : ReversiDisc.White);

            _reversiEngine = new ReversiEngine(new ReversiConfig(_activeReversiSize, _reversiLocalDisc == ReversiDisc.Black));
            _reversiEngine.MovePlaced += OnReversiMovePlaced;
            _reversiEngine.TurnPassed += OnReversiTurnPassed;
            _reversiEngine.GameEnded += OnReversiGameEnded;
            _cachedReversiSnap = _reversiEngine.CreateSnapshot();
            _reversiAiCooldownMs = _reversiLocalDisc == ReversiDisc.White ? 520 : 360;
        }
        else if (kind == GameKind.DarkChess)
        {
            if (!_isPvp) _isAiEnabledInMatch = DarkChessVsAiSolo;
            bool localFirst = _isPvp ? extra.HostIsBlack : DarkChessLocalMovesFirst;
            _darkChessLocalSeat = localFirst ? 0 : 1;

            _darkChessEngine = new DarkChessEngine(new DarkChessConfig(seed, localFirst));
            _darkChessEngine.MoveExecuted += OnDarkChessMoveExecuted;
            _darkChessEngine.GameEnded += OnDarkChessGameEnded;
            _cachedDarkChessSnap = _darkChessEngine.CreateSnapshot();
            _darkChessAiCooldownMs = _darkChessLocalSeat == 1 ? 560 : 380;
        }
    }

    private void DetachBoardGameEvents()
    {
        CancelBoardThink();
        if (_reversiEngine is not null)
        {
            _reversiEngine.MovePlaced -= OnReversiMovePlaced;
            _reversiEngine.TurnPassed -= OnReversiTurnPassed;
            _reversiEngine.GameEnded -= OnReversiGameEnded;
        }
        if (_darkChessEngine is not null)
        {
            _darkChessEngine.MoveExecuted -= OnDarkChessMoveExecuted;
            _darkChessEngine.GameEnded -= OnDarkChessGameEnded;
        }
    }

    private void TickBoardGame(double deltaMs)
    {
        if (_activeGameKind == GameKind.Reversi && _reversiEngine is not null)
        {
            if (!_reversiEngine.IsGameOver)
            {
                bool isAiTurn = (!_isPvp && _isAiEnabledInMatch && _reversiEngine.CurrentTurn != _reversiLocalDisc) || EnableLocalAiPlay;
                if (isAiTurn && !_reversiAiThinking)
                {
                    _reversiAiCooldownMs -= deltaMs;
                    if (_reversiAiCooldownMs <= 0)
                    {
                        var diff = EnableLocalAiPlay && _reversiEngine.CurrentTurn == _reversiLocalDisc ? LocalAiPlayDifficulty : _activeAiDiff;
                        RunReversiAiAsync(_reversiEngine.CurrentTurn, diff);
                    }
                }
                else if (ShowAiHint && _reversiHintMove is null && !_reversiAiThinking && ReversiCanLocalMove)
                {
                    ComputeReversiHintAsync();
                }
            }
            _cachedReversiSnap = _reversiEngine.CreateSnapshot();
            CurrentScore = _reversiLocalDisc == ReversiDisc.Black ? _reversiEngine.BlackCount : _reversiEngine.WhiteCount;
            CurrentLines = _reversiEngine.MoveCount;
            CurrentLevel = _reversiEngine.Size;
            return;
        }

        if (_activeGameKind == GameKind.DarkChess && _darkChessEngine is not null)
        {
            if (!_darkChessEngine.IsGameOver)
            {
                bool isAiTurn = (!_isPvp && _isAiEnabledInMatch && _darkChessEngine.CurrentSeat != _darkChessLocalSeat) || EnableLocalAiPlay;
                if (isAiTurn && !_darkChessAiThinking)
                {
                    _darkChessAiCooldownMs -= deltaMs;
                    if (_darkChessAiCooldownMs <= 0)
                    {
                        var diff = EnableLocalAiPlay && _darkChessEngine.CurrentSeat == _darkChessLocalSeat ? LocalAiPlayDifficulty : _activeAiDiff;
                        RunDarkChessAiAsync(_darkChessEngine.CurrentSeat, diff);
                    }
                }
                else if (ShowAiHint && _darkChessHintMove is null && !_darkChessAiThinking && DarkChessCanLocalMove)
                {
                    ComputeDarkChessHintAsync();
                }
            }
            _cachedDarkChessSnap = _darkChessEngine.CreateSnapshot();
            var mySide = _darkChessEngine.GetSideForSeat(_darkChessLocalSeat);
            CurrentScore = mySide == DarkChessSide.Red ? (16 - _cachedDarkChessSnap.RedCaptured.Length)
                         : mySide == DarkChessSide.Black ? (16 - _cachedDarkChessSnap.BlackCaptured.Length)
                         : 16;
            CurrentLines = _darkChessEngine.MoveCount;
            CurrentLevel = _cachedDarkChessSnap.FaceDownCount;
        }
    }

    // ==================== Reversi Interaction, AI & 1v1 LAN ====================

    public void HandleReversiCellClick(int x, int y)
    {
        if (!ReversiCanLocalMove || _reversiEngine is null) return;
        ReversiDisc? expected = (_isPvp || _isAiEnabledInMatch) ? _reversiLocalDisc : null;
        if (_reversiEngine.TryPlace(x, y, expected))
        {
            _reversiHintMove = null;
            CancelBoardThink();
            _reversiAiCooldownMs = 380;
            if (_isPvp && _activeOpponentId is not null && _activeMatchId is not null)
            {
                var dto = new ReversiMoveDto(x, y, (int)_reversiLocalDisc, _reversiEngine.MoveCount, _reversiEngine.ComputeStateHash());
                _engine.SendGameEvent(_activeOpponentId, new GameEventPayload
                {
                    MatchId = _activeMatchId,
                    EventType = "ReversiMove",
                    Value = dto.Seq,
                    JsonData = JsonSerializer.Serialize(dto)
                });
            }
            OnPropertyChanged(nameof(ReversiCanLocalMove));
            OnPropertyChanged(nameof(ReversiIsAiThinking));
            StageConfigChanged?.Invoke();
        }
    }

    private void RunReversiAiAsync(ReversiDisc turn, TetrisAiDifficulty diff)
    {
        if (_reversiEngine is null || _reversiEngine.IsGameOver) return;
        CancelBoardThink();
        _reversiAiThinking = true;
        int tok = ++_boardThinkToken;
        var cts = new CancellationTokenSource();
        _boardThinkCts = cts;
        var copy = CloneReversiEngine(_reversiEngine);
        StageConfigChanged?.Invoke();

        _ = Task.Run(() =>
        {
            var plan = _reversiAi.ChooseMove(copy, turn, diff, cts.Token);
            _dispatcher.BeginInvoke(() =>
            {
                if (tok != _boardThinkToken || _reversiEngine is null || _reversiEngine.IsGameOver || SessionState != GameSessionState.Playing)
                {
                    _reversiAiThinking = false;
                    return;
                }
                _reversiAiThinking = false;
                if (plan is not null)
                {
                    _reversiHintMove = null;
                    _reversiEngine.TryPlace(plan.X, plan.Y, turn);
                    _reversiAiCooldownMs = 360;
                }
                OnPropertyChanged(nameof(ReversiCanLocalMove));
                OnPropertyChanged(nameof(ReversiIsAiThinking));
                StageConfigChanged?.Invoke();
            });
        });
    }

    private void ComputeReversiHintAsync()
    {
        if (_reversiEngine is null || _reversiEngine.IsGameOver) return;
        int tok = _boardThinkToken;
        var turn = _reversiEngine.CurrentTurn;
        var copy = CloneReversiEngine(_reversiEngine);
        _ = Task.Run(() =>
        {
            var plan = new ReversiAiPlayer().ChooseMove(copy, turn, TetrisAiDifficulty.Hard);
            _dispatcher.BeginInvoke(() =>
            {
                if (tok == _boardThinkToken && _reversiEngine is not null && !_reversiEngine.IsGameOver && _reversiEngine.CurrentTurn == turn)
                {
                    _reversiHintMove = plan;
                    StageConfigChanged?.Invoke();
                }
            });
        });
    }

    private static ReversiEngine CloneReversiEngine(ReversiEngine src)
    {
        var copy = new ReversiEngine(new ReversiConfig(src.Size));
        copy.LoadAuthoritativeState(src.CloneRawBoard(), src.CurrentTurn, src.MoveCount, src.LastMove);
        return copy;
    }

    private void OnReversiMovePlaced(ReversiMoveRecord rec)
    {
        _cachedReversiSnap = _reversiEngine?.CreateSnapshot();
        ReversiMoveVisual?.Invoke(rec);
    }

    private void OnReversiTurnPassed(ReversiDisc passedDisc)
    {
        ReversiPassVisual?.Invoke(passedDisc);
    }

    private void OnReversiGameEnded(ReversiDisc winner, bool isDraw)
    {
        _dispatcher.BeginInvoke(() =>
        {
            _cachedReversiSnap = _reversiEngine?.CreateSnapshot();
            bool localWon = !isDraw && (!_isAiEnabledInMatch && !_isPvp
                ? winner == ReversiDisc.Black
                : winner == _reversiLocalDisc);
            FinishMultiGameMatch(localWon: localWon, isDraw: isDraw);
        });
    }

    // ==================== Dark Chess Interaction, Fair AI & 1v1 LAN ====================

    public void HandleDarkChessMoveRequest(DarkChessMove move)
    {
        if (!DarkChessCanLocalMove || _darkChessEngine is null) return;
        int? expectedSeat = (_isPvp || _isAiEnabledInMatch) ? _darkChessLocalSeat : null;
        if (_darkChessEngine.TryExecute(move, expectedSeat))
        {
            _darkChessHintMove = null;
            CancelBoardThink();
            _darkChessAiCooldownMs = 420;
            if (_isPvp && _activeOpponentId is not null && _activeMatchId is not null)
            {
                var dto = new DarkChessMoveDto((int)move.Action, move.FromX, move.FromY, move.ToX, move.ToY,
                    _darkChessLocalSeat, _darkChessEngine.MoveCount, _darkChessEngine.ComputeStateHash());
                _engine.SendGameEvent(_activeOpponentId, new GameEventPayload
                {
                    MatchId = _activeMatchId,
                    EventType = "DarkChessMove",
                    Value = dto.Seq,
                    JsonData = JsonSerializer.Serialize(dto)
                });
            }
            OnPropertyChanged(nameof(DarkChessCanLocalMove));
            OnPropertyChanged(nameof(DarkChessIsAiThinking));
            StageConfigChanged?.Invoke();
        }
    }

    private void RunDarkChessAiAsync(int seat, TetrisAiDifficulty diff)
    {
        if (_darkChessEngine is null || _darkChessEngine.IsGameOver) return;
        CancelBoardThink();
        _darkChessAiThinking = true;
        int tok = ++_boardThinkToken;
        var cts = new CancellationTokenSource();
        _boardThinkCts = cts;
        // STRICTLY FAIR: AI receives ONLY the public observable state (ZERO hidden piece leakage!)
        var pub = _darkChessEngine.CreatePublicState();
        StageConfigChanged?.Invoke();

        _ = Task.Run(() =>
        {
            var plan = _darkChessAi.ChooseMove(pub, diff, cts.Token);
            _dispatcher.BeginInvoke(() =>
            {
                if (tok != _boardThinkToken || _darkChessEngine is null || _darkChessEngine.IsGameOver || SessionState != GameSessionState.Playing)
                {
                    _darkChessAiThinking = false;
                    return;
                }
                _darkChessAiThinking = false;
                if (plan is not null)
                {
                    _darkChessHintMove = null;
                    _darkChessEngine.TryExecute(plan.Move, seat);
                    _darkChessAiCooldownMs = 420;
                }
                OnPropertyChanged(nameof(DarkChessCanLocalMove));
                OnPropertyChanged(nameof(DarkChessIsAiThinking));
                StageConfigChanged?.Invoke();
            });
        });
    }

    private void ComputeDarkChessHintAsync()
    {
        if (_darkChessEngine is null || _darkChessEngine.IsGameOver) return;
        int tok = _boardThinkToken;
        int seat = _darkChessEngine.CurrentSeat;
        // STRICTLY FAIR: Hint also only sees public observable board!
        var pub = _darkChessEngine.CreatePublicState();
        _ = Task.Run(() =>
        {
            var plan = new DarkChessAiPlayer().ChooseMove(pub, TetrisAiDifficulty.Hard);
            _dispatcher.BeginInvoke(() =>
            {
                if (tok == _boardThinkToken && _darkChessEngine is not null && !_darkChessEngine.IsGameOver && _darkChessEngine.CurrentSeat == seat)
                {
                    _darkChessHintMove = plan;
                    StageConfigChanged?.Invoke();
                }
            });
        });
    }

    private void OnDarkChessMoveExecuted(DarkChessMoveRecord rec)
    {
        _cachedDarkChessSnap = _darkChessEngine?.CreateSnapshot();
        DarkChessMoveVisual?.Invoke(rec);
    }

    private void OnDarkChessGameEnded(int winnerSeat, DarkChessSide winnerSide, bool isDraw)
    {
        _dispatcher.BeginInvoke(() =>
        {
            _cachedDarkChessSnap = _darkChessEngine?.CreateSnapshot();
            bool localWon = !isDraw && (!_isAiEnabledInMatch && !_isPvp
                ? winnerSeat == 0
                : winnerSeat == _darkChessLocalSeat);
            FinishMultiGameMatch(localWon: localWon, isDraw: isDraw);
        });
    }

    // ==================== Shared Undo & 1v1 LAN Move + Self-Healing Sync ====================

    private void ExecuteBoardGameUndo()
    {
        if (_isPvp) return;
        if (_activeGameKind == GameKind.Reversi && _reversiEngine is not null && _reversiEngine.MoveCount > 0)
        {
            CancelBoardThink();
            _reversiHintMove = null;
            if (_isAiEnabledInMatch) _reversiEngine.TryUndoToTurn(_reversiLocalDisc);
            else _reversiEngine.TryUndo(1);
            _cachedReversiSnap = _reversiEngine.CreateSnapshot();
            if (SessionState == GameSessionState.Ended) { SessionState = GameSessionState.Playing; LeftStatusOverlay = string.Empty; }
            StageConfigChanged?.Invoke();
            return;
        }
        if (_activeGameKind == GameKind.DarkChess && _darkChessEngine is not null && _darkChessEngine.MoveCount > 0)
        {
            CancelBoardThink();
            _darkChessHintMove = null;
            if (_isAiEnabledInMatch) _darkChessEngine.TryUndoToSeat(_darkChessLocalSeat);
            else _darkChessEngine.TryUndo(1);
            _cachedDarkChessSnap = _darkChessEngine.CreateSnapshot();
            if (SessionState == GameSessionState.Ended) { SessionState = GameSessionState.Playing; LeftStatusOverlay = string.Empty; }
            StageConfigChanged?.Invoke();
        }
    }

    private bool HandleBoardGameEvent(string peerId, GameEventPayload ge)
    {
        if (ge.EventType == "ReversiMove" && _activeGameKind == GameKind.Reversi && _reversiEngine is not null && !string.IsNullOrEmpty(ge.JsonData))
        {
            try
            {
                var m = JsonSerializer.Deserialize<ReversiMoveDto>(ge.JsonData);
                if (m is null) return true;
                // Idempotent seq guard against retransmits
                if (m.Seq > 0 && m.Seq <= _reversiEngine.MoveCount) return true;
                if (m.Seq > _reversiEngine.MoveCount + 1)
                {
                    RequestBoardAuthoritativeSync(peerId);
                    return true;
                }
                var oppDisc = ReversiEngine.OpponentOf(_reversiLocalDisc);
                if ((ReversiDisc)m.Disc != oppDisc) return true; // Turn-spoof protection
                bool applied = _reversiEngine.TryPlace(m.X, m.Y, oppDisc);
                if (!applied || (m.Hash != 0 && _reversiEngine.ComputeStateHash() != m.Hash))
                    RequestBoardAuthoritativeSync(peerId);
                _reversiHintMove = null;
                _cachedReversiSnap = _reversiEngine.CreateSnapshot();
                StageConfigChanged?.Invoke();
            }
            catch { }
            return true;
        }

        if (ge.EventType == "DarkChessMove" && _activeGameKind == GameKind.DarkChess && _darkChessEngine is not null && !string.IsNullOrEmpty(ge.JsonData))
        {
            try
            {
                var m = JsonSerializer.Deserialize<DarkChessMoveDto>(ge.JsonData);
                if (m is null) return true;
                if (m.Seq > 0 && m.Seq <= _darkChessEngine.MoveCount) return true;
                if (m.Seq > _darkChessEngine.MoveCount + 1)
                {
                    RequestBoardAuthoritativeSync(peerId);
                    return true;
                }
                int oppSeat = 1 - _darkChessLocalSeat;
                if (m.Seat != oppSeat) return true; // Turn-spoof protection
                var mv = new DarkChessMove((DarkChessAction)m.Action, m.FromX, m.FromY, m.ToX, m.ToY);
                bool applied = _darkChessEngine.TryExecute(mv, oppSeat);
                if (!applied || (m.Hash != 0 && _darkChessEngine.ComputeStateHash() != m.Hash))
                    RequestBoardAuthoritativeSync(peerId);
                _darkChessHintMove = null;
                _cachedDarkChessSnap = _darkChessEngine.CreateSnapshot();
                StageConfigChanged?.Invoke();
            }
            catch { }
            return true;
        }

        if (ge.EventType == "BoardSyncRequest" && _activeMatchId is not null)
        {
            SendBoardAuthoritativeSync(peerId);
            return true;
        }
        return false;
    }

    private void RequestBoardAuthoritativeSync(string peerId)
    {
        if (_activeMatchId is null) return;
        _engine.SendGameEvent(peerId, new GameEventPayload { MatchId = _activeMatchId, EventType = "BoardSyncRequest" });
    }

    private void SendBoardAuthoritativeSync(string peerId)
    {
        if (_activeMatchId is null) return;
        if (_activeGameKind == GameKind.Reversi && _reversiEngine is not null)
        {
            var dto = new ReversiAuthStateDto(
                _reversiEngine.Size,
                Convert.ToBase64String(_reversiEngine.CloneRawBoard()),
                (int)_reversiEngine.CurrentTurn,
                _reversiEngine.MoveCount,
                _reversiEngine.LastMove?.X ?? -1,
                _reversiEngine.LastMove?.Y ?? -1);
            _engine.SendGameStateSync(peerId, new GameStateSyncPayload
            {
                MatchId = _activeMatchId,
                Seq = ++_localSyncSeq,
                BoardChanged = true,
                Width = _reversiEngine.Size,
                Height = _reversiEngine.Size,
                Score = _reversiEngine.BlackCount,
                Lines = _reversiEngine.MoveCount,
                IsGameOver = _reversiEngine.IsGameOver,
                ExtraJson = JsonSerializer.Serialize(dto)
            });
        }
        else if (_activeGameKind == GameKind.DarkChess && _darkChessEngine is not null)
        {
            var dto = new DarkChessAuthStateDto(
                Convert.ToBase64String(_darkChessEngine.ExportAuthoritativeBytes()),
                _darkChessEngine.CurrentSeat,
                (int)_darkChessEngine.Seat0Side,
                (int)_darkChessEngine.Seat1Side,
                _darkChessEngine.MoveCount,
                _darkChessEngine.NoProgressPlies);
            _engine.SendGameStateSync(peerId, new GameStateSyncPayload
            {
                MatchId = _activeMatchId,
                Seq = ++_localSyncSeq,
                BoardChanged = true,
                Width = DarkChessEngine.Cols,
                Height = DarkChessEngine.Rows,
                Lines = _darkChessEngine.MoveCount,
                IsGameOver = _darkChessEngine.IsGameOver,
                ExtraJson = JsonSerializer.Serialize(dto)
            });
        }
    }

    private bool HandleBoardGameStateSync(GameStateSyncPayload sync)
    {
        if (string.IsNullOrEmpty(sync.ExtraJson)) return false;
        try
        {
            if (_activeGameKind == GameKind.Reversi && _reversiEngine is not null)
            {
                var d = JsonSerializer.Deserialize<ReversiAuthStateDto>(sync.ExtraJson);
                if (d is null || string.IsNullOrEmpty(d.CellsBase64)) return true;
                if (d.MoveCount >= _reversiEngine.MoveCount)
                {
                    var last = d.LastX >= 0 && d.LastY >= 0 ? new ReversiCell(d.LastX, d.LastY) : (ReversiCell?)null;
                    _reversiEngine.LoadAuthoritativeState(Convert.FromBase64String(d.CellsBase64), (ReversiDisc)d.CurrentTurn, d.MoveCount, last);
                    _cachedReversiSnap = _reversiEngine.CreateSnapshot();
                    StageConfigChanged?.Invoke();
                }
                return true;
            }
            if (_activeGameKind == GameKind.DarkChess && _darkChessEngine is not null)
            {
                var d = JsonSerializer.Deserialize<DarkChessAuthStateDto>(sync.ExtraJson);
                if (d is null || string.IsNullOrEmpty(d.PackedBase64)) return true;
                if (d.MoveCount >= _darkChessEngine.MoveCount)
                {
                    _darkChessEngine.LoadAuthoritativeState(
                        Convert.FromBase64String(d.PackedBase64),
                        d.CurrentSeat, (DarkChessSide)d.Seat0Side, (DarkChessSide)d.Seat1Side,
                        d.MoveCount, d.NoProgressPlies);
                    _cachedDarkChessSnap = _darkChessEngine.CreateSnapshot();
                    StageConfigChanged?.Invoke();
                }
                return true;
            }
        }
        catch { }
        return false;
    }
}
