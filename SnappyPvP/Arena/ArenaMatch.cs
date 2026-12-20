using System;
using System.Collections.Generic;
using System.Linq;

namespace SnappyPvP.Arena;

public enum MatchStyle : byte { Rounds, Free }

public enum Phase : byte { Idle, Countdown, Fighting, RoundOver, MatchOver }

// The arena's rules, kept free of Unity and SSMP so they can be tested outside the game. Runs on the host only.
public class ArenaMatch {
    private readonly List<ushort> _players = new();
    private readonly HashSet<ushort> _alive = new();
    private readonly Dictionary<ushort, int> _scores = new();
    private readonly int _roundsToWin;
    private readonly float _countdownSeconds, _roundOverSeconds, _matchOverSeconds;
    private MatchStyle _style;

    public ArenaMatch(int roundsToWin, float countdownSeconds, float roundOverSeconds = 2f, float matchOverSeconds = 4f) {
        _roundsToWin = Math.Max(1, roundsToWin);
        _countdownSeconds = countdownSeconds;
        _roundOverSeconds = roundOverSeconds;
        _matchOverSeconds = matchOverSeconds;
    }

    public event Action? Changed;
    public Phase Phase { get; private set; }
    public int Round { get; private set; }
    public float PhaseTimeLeft { get; private set; }
    public ushort? Winner { get; private set; }
    public IReadOnlyList<ushort> Players => _players;

    public MatchStyle Style {
        get => _style;
        set {
            if (_style == value) return;
            _style = value;
            _scores.Clear();
            Winner = null;
            Restart();
            Changed?.Invoke();
        }
    }

    public bool IsAlive(ushort id) => _alive.Contains(id);
    public int Score(ushort id) => _scores.TryGetValue(id, out var s) ? s : 0;
    public int SpawnSide(ushort id) => Math.Max(0, _players.IndexOf(id)) % 2;

    public void Join(ushort id) {
        if (_players.Contains(id)) return;
        _players.Add(id);
        // Joining mid-round means waiting for the next one; free fight has no rounds to wait for.
        if (_style == MatchStyle.Free || Phase == Phase.Idle) _alive.Add(id);
        if (Phase == Phase.Idle) Restart();
        Changed?.Invoke();
    }

    public void Leave(ushort id) {
        if (!_players.Remove(id)) return;
        _alive.Remove(id);
        _scores.Remove(id);
        if (Winner == id || Phase == Phase.MatchOver) {
            // A finished match doesn't carry over: otherwise the survivor's next point would win instantly.
            Winner = null;
            _scores.Clear();
            if (Phase == Phase.MatchOver) SetPhase(Phase.Idle, 0f);
        }
        if (_players.Count == 0 || (_players.Count < 2 && _style == MatchStyle.Rounds)) SetPhase(Phase.Idle, 0f);
        else if (Phase == Phase.Idle) Restart();
        else if (Phase == Phase.Fighting && _style == MatchStyle.Rounds && _alive.Count <= 1) SetPhase(Phase.RoundOver, _roundOverSeconds);
        Changed?.Invoke();
    }

    public bool ReportKnockout(ushort victim, ushort? attacker) {
        if (Phase != Phase.Fighting || !_alive.Contains(victim)) return false;
        if (_style == MatchStyle.Free) {
            Changed?.Invoke(); // the victim's game respawns them at the bench
            return true;
        }

        _alive.Remove(victim);
        // A point needs a living attacker in the match; hazards, falls and unknown players score nothing.
        if (attacker is { } a && a != victim && _alive.Contains(a)) {
            _scores[a] = Score(a) + 1;
            if (_scores[a] >= _roundsToWin) {
                Winner = a;
                _alive.Clear();
                SetPhase(Phase.MatchOver, _matchOverSeconds);
                Changed?.Invoke();
                return true;
            }
        }
        if (_alive.Count <= 1) SetPhase(Phase.RoundOver, _roundOverSeconds);
        Changed?.Invoke();
        return true;
    }

    public bool Tick(float dt) {
        if (Phase is Phase.Idle || (Phase == Phase.Fighting && _style == MatchStyle.Rounds)) return false;
        if (_style == MatchStyle.Free && Phase == Phase.Fighting) return false;
        PhaseTimeLeft -= dt;
        if (PhaseTimeLeft > 0f) return false;

        switch (Phase) {
            case Phase.Countdown:
                SetPhase(Phase.Fighting, 0f);
                break;
            case Phase.MatchOver:
                _scores.Clear();
                Winner = null;
                StartCountdown();
                break;
            default:
                StartCountdown();
                break;
        }
        Changed?.Invoke();
        return true;
    }

    private void Restart() {
        if (_style == MatchStyle.Free) {
            foreach (var id in _players) _alive.Add(id);
            SetPhase(_players.Count > 0 ? Phase.Fighting : Phase.Idle, 0f);
        } else if (_players.Count >= 2) {
            StartCountdown();
        } else {
            SetPhase(Phase.Idle, 0f);
        }
    }

    private void StartCountdown() {
        Round++;
        _alive.Clear();
        foreach (var id in _players) _alive.Add(id);
        SetPhase(Phase.Countdown, _countdownSeconds);
    }

    private void SetPhase(Phase phase, float seconds) {
        Phase = phase;
        PhaseTimeLeft = seconds;
    }
}
