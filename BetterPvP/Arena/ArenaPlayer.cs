using GlobalEnums;
using System.Linq;
using UnityEngine;

namespace BetterPvP.Arena;

// This player's side of a match: knockouts instead of deaths, round starts, the countdown and waiting at the bench.
public static class ArenaPlayer {
    private static int _lastRound = -1;
    private static Phase _lastPhase;
    private static bool _locked;
    private static float _stateTime;
    private static ArenaStatePacket? _seen;

    private static ArenaPlayerInfo? Me {
        get {
            var addon = ArenaClientAddon.Instance;
            var name = addon?.Api?.ClientManager.Username;
            // SSMP refuses duplicate usernames, so the name finds this player in the list.
            return addon?.State?.Players.Where(p => p.Name == name).Select(p => (ArenaPlayerInfo?) p).FirstOrDefault();
        }
    }

    // From HeroPatches before any damage: true means the hit must not happen.
    public static bool BlockHit(HeroController hc, GameObject? go, int damage, HazardType hazard, DamagePropertyFlags flags) {
        if (!ArenaRoom.InArena) return false;
        var state = ArenaClientAddon.Instance!.State!;
        if (state.Style == MatchStyle.Rounds && (state.Phase != Phase.Fighting || Me is not { Alive: true })) return true;
        var enemyLike = hazard is HazardType.ENEMY or HazardType.NON_HAZARD or HazardType.EXPLOSION;
        // The game ignores these hits itself (i-frames, parries, recoil); leave them to it.
        if (enemyLike && !hc.CanTakeDamage()) return false;
        if (!enemyLike) {
            // A hazard would send you to the scene's own respawn point; in the arena, back to your spot instead.
            if (!hc.WillDamageCauseDeath(EffectiveDamage(damage, hazard, flags))) {
                MoveTo(state.Style == MatchStyle.Rounds && Me is { } m ? ArenaRoom.SpawnPoint(m.Side, state.MiddleSection) : ArenaRoom.BenchPoint);
                return true;
            }
        } else if (!hc.WillDamageCauseDeath(damage)) {
            return false;
        }

        // A knockout, not a death: nothing is lost, and the host scores it.
        if (state.Style == MatchStyle.Free) {
            MoveTo(ArenaRoom.BenchPoint);
            hc.RefillAll();
        } else {
            ArenaClientAddon.Instance.SendKnockout(AttackerOf(go));
        }
        return true;
    }

    public static void Update() {
        var hc = HeroController.SilentInstance;
        var state = ArenaClientAddon.Instance?.State;
        if (!hc || !ArenaRoom.InArena || state == null) {
            Unlock(hc);
            _lastRound = -1;
            _seen = null;
            return;
        }

        if (!ReferenceEquals(state, _seen)) {
            _seen = state;
            _stateTime = Time.unscaledTime;
            OnState(hc!, state);
        }
        if (state.Style == MatchStyle.Rounds && state.Phase == Phase.Countdown) {
            var left = Mathf.CeilToInt(state.PhaseTimeLeft - (Time.unscaledTime - _stateTime));
            ArenaHud.ShowCentre(left > 0 ? left.ToString() : "FIGHT", 0.6f);
        }
    }

    private static void OnState(HeroController hc, ArenaStatePacket state) {
        if (state.Style == MatchStyle.Free || state.Phase is Phase.Idle or Phase.MatchOver) Unlock(hc);
        if (state.Style == MatchStyle.Free) return;
        var me = Me;
        if (state.Phase == Phase.Countdown && state.Round != _lastRound && me is { } m) {
            _lastRound = state.Round;
            // Someone who joined during the countdown sits this round out at the bench.
            MoveTo(m.Alive ? ArenaRoom.SpawnPoint(m.Side, state.MiddleSection) : ArenaRoom.BenchPoint);
            hc.RefillAll();
            Lock(hc);
        } else if (state.Phase == Phase.Fighting && _lastPhase != Phase.Fighting && me is { Alive: true }) {
            Unlock(hc);
            ArenaHud.ShowCentre("FIGHT", 0.8f);
        } else if (me is { Alive: false } && state.Phase is Phase.Fighting or Phase.RoundOver && !_locked) {
            MoveTo(ArenaRoom.BenchPoint); // knocked out or joined mid-round: wait at the bench
            Lock(hc);
        }
        if (state.Phase == Phase.MatchOver && _lastPhase != Phase.MatchOver) {
            var winner = state.Players.Where(p => p.Id == state.WinnerId).Select(p => p.Name).FirstOrDefault();
            ArenaHud.ShowCentre(winner != null ? $"{winner.ToUpperInvariant()} WINS" : "MATCH OVER", 3.5f);
        }
        _lastPhase = state.Phase;
    }

    // Mirrors HeroController.TakeDamage's hazard table, which rewrites the damage before it is taken.
    private static int EffectiveDamage(int damage, HazardType hazard, DamagePropertyFlags flags) {
        if ((flags & DamagePropertyFlags.HazardDamageOverride) != 0) return damage;
        return hazard switch {
            HazardType.SPIKES or HazardType.ACID or HazardType.COAL or HazardType.COAL_SPIKES or HazardType.ZAP => 1,
            HazardType.LAVA or HazardType.STEAM => 2,
            HazardType.RESPAWN_PIT => 0,
            _ => (flags & (DamagePropertyFlags.Flame | DamagePropertyFlags.Void)) != 0 ? 2 : damage
        };
    }

    // The attack's "Player Container <id>" ancestor names its owner; loose tools fall back to the nearest player.
    private static ushort? AttackerOf(GameObject? go) {
        for (var t = go ? go!.transform : null; t; t = t!.parent) {
            if (t!.name.StartsWith("Player Container ") && ushort.TryParse(t.name.Substring(17), out var id)) return id;
        }
        if (!go || !go!.GetComponentInParent<RemoteAttack>(true)) return null;
        var players = ArenaClientAddon.Instance!.Api.ClientManager.Players.Where(p => p.IsInLocalScene && p.PlayerObject);
        var nearest = players.OrderBy(p => (p.PlayerObject!.transform.position - go.transform.position).sqrMagnitude).FirstOrDefault();
        return nearest?.Id;
    }

    private static void MoveTo(Vector2 ground) {
        var hc = HeroController.instance;
        var feet = hc.GetComponent<Collider2D>().bounds.min.y;
        var pos = hc.transform.position;
        hc.transform.position = new Vector3(ground.x, ground.y + (pos.y - feet) + 0.1f, pos.z);
        hc.Body.linearVelocity = Vector2.zero;
        hc.CancelDamageRecoil();
        GameManager.instance.cameraCtrl.PositionToHeroInstant(true); // a long jump shouldn't glide the camera across the room
    }

    private static void Lock(HeroController hc) {
        if (_locked) return;
        _locked = true;
        hc.RelinquishControl();
    }

    private static void Unlock(HeroController? hc) {
        if (!_locked) return;
        _locked = false;
        // Don't hand control back in the middle of a scene transition; the game does that itself.
        if (hc && !hc!.cState.transitioning) hc.RegainControl();
    }
}
