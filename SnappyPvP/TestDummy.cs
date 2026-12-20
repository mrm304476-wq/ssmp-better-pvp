using System.Linq;
using System;
using System.Collections;
using System.Reflection;
using BepInEx.Bootstrap;
using GlobalEnums;
using HarmonyLib;
using CrestType = SSMP.Internals.CrestType;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SnappyPvP;

// A fake SSMP player in Bone Bottom for testing hits alone. It only exists on this machine.
internal class TestDummy : MonoBehaviour {
    private const string SceneName = "Bonetown";
    private static readonly Vector2 BoneBottomHome = new(224f, 6f); // open flat ground left of the bench
    private const int ArenaHealth = 5; // hits it takes to knock out in an arena round
    private const ushort Id = 65000; // far above any real player ID
    private const float SwingEvery = 2f, SwingRange = 10f, ReturnAfter = 1.5f;

    private static readonly Assembly Ssmp = typeof(EffectOwnerComponent).Assembly;
    private static readonly Type ManagerType = FindType("SSMP.Game.Client.ClientManager");
    private static readonly Type PlayersType = FindType("SSMP.Game.Client.PlayerManager");
    private static readonly Type AnimationsType = FindType("SSMP.Animation.AnimationManager");
    private static readonly Type DataType = FindType("SSMP.Game.Client.ClientPlayerData");
    private static readonly Type ClipType = FindType("SSMP.Animation.AnimationClip");

    private static readonly FieldInfo GameManagerField = Field(FindType("SSMP.SSMPPlugin"), "_gameManager");
    private static readonly FieldInfo ClientManagerField = Field(FindType("SSMP.Game.GameManager"), "_clientManager");
    private static readonly FieldInfo PlayersField = Field(ManagerType, "_playerManager");
    private static readonly FieldInfo AnimationsField = Field(ManagerType, "_animationManager");
    private static readonly FieldInfo DataField = Field(ManagerType, "_playerData");
    private static readonly FieldInfo NetClientField = Field(ManagerType, "_netClient");
    private static readonly FieldInfo SettingsField = Field(ManagerType, "_serverSettings");
    private static readonly FieldInfo PrefabField = Field(PlayersType, "_playerContainerPrefab");
    private static readonly PropertyInfo ConnectedProp = Prop(NetClientField.FieldType, "IsConnected");
    private static readonly PropertyInfo NeedleDamageProp = Prop(SettingsField.FieldType, "NeedleDamage");
    private static readonly PropertyInfo ContainerProp = Prop(DataType, "PlayerContainer");
    private static readonly MethodInfo SpawnMethod = Method(PlayersType, "SpawnPlayer");
    private static readonly MethodInfo RecycleMethod = Method(PlayersType, "RecyclePlayer");
    private static readonly MethodInfo ScaleMethod = Method(PlayersType, "UpdateScale");
    private static readonly MethodInfo AnimateMethod = Method(AnimationsType, "UpdatePlayerAnimation");
    private static readonly MethodInfo EffectMethod = Method(AnimationsType, "OnPlayerAnimationUpdate");
    private static readonly int Idle = Clip("Idle"), Slash = Clip("Slash"), Recoil = Clip("Recoil"), Pin = Clip("ToolStraightPin");

    private object? _client, _data;
    private GameObject? _container;
    internal static TestDummy? Active;
    private int _attacks;
    private Vector2 _home;
    private bool _inArena;
    private int _health, _round = -1;
    private float _nextSwing, _idleAt, _stunUntil, _invulnUntil, _returnAt, _velocity;

    private void Update() {
        try {
            Tick();
        } catch (Exception e) {
            Plugin.Log.LogError($"Test dummy stopped: {e}");
            try { Remove(); } catch (Exception inner) { Plugin.Log.LogError(inner); }
            enabled = false;
        }
    }

    private void Tick() {
        var hero = HeroController.SilentInstance;
        _client ??= FindClient();
        // It also fights in Swift's arena while this game hosts it, so rounds can be tested alone.
        var arena = Arena.ArenaRoom.InArena && Arena.ArenaServerAddon.Instance is { IsHosting: true, IsOpen: true };
        var wanted = _client != null && hero && hero!.isHeroInPosition && !hero.cState.transitioning
                     && (SceneManager.GetActiveScene().name == SceneName || arena)
                     && (bool) ConnectedProp.GetValue(NetClientField.GetValue(_client))
                     && PrefabField.GetValue(PlayersField.GetValue(_client)) is GameObject prefab && prefab;

        // SSMP takes the container back on scene changes and disconnects, so ask it rather than trusting our copy.
        var alive = _data != null && ContainerProp.GetValue(_data) is GameObject c && c && c == _container;
        if (!wanted || !alive) {
            if (_data != null) Remove();
            if (wanted) Spawn(hero!);
            return;
        }

        var fighting = !_inArena || FollowArena();
        var now = Time.time;
        var pos = _container!.transform.position;
        if (now < _stunUntil) {
            pos.x += _velocity * Time.deltaTime;
        } else if (now > _returnAt) {
            pos.x = Mathf.MoveTowards(pos.x, _home.x, 6f * Time.deltaTime);
        }
        _container.transform.position = pos;

        if (_idleAt > 0f && now >= _idleAt) {
            _idleAt = 0f;
            Animate(Idle);
        }

        if (fighting && now >= _nextSwing && now >= _stunUntil && Mathf.Abs(hero!.transform.position.x - pos.x) < SwingRange) {
            _nextSwing = now + SwingEvery;
            Swing(hero);
        }
    }

    private static object? FindClient() {
        if (!Chainloader.PluginInfos.TryGetValue("ssmp", out var info) || !info.Instance) return null;
        var game = GameManagerField.GetValue(info.Instance);
        return game == null ? null : ClientManagerField.GetValue(game);
    }

    private void Spawn(HeroController hero) {
        _data = Activator.CreateInstance(DataType);
        Prop(DataType, "Id").SetValue(_data, Id);
        Prop(DataType, "Username").SetValue(_data, "Dummy");
        Prop(DataType, "IsInLocalScene").SetValue(_data, true);
        ((IDictionary) DataField.GetValue(_client))[Id] = _data;

        _inArena = SceneManager.GetActiveScene().name != SceneName;
        _home = _inArena ? Arena.ArenaRoom.SpawnPoint(1, Arena.ArenaClientAddon.Instance!.State!.MiddleSection) : BoneBottomHome;
        var at = Feet(hero, _home);
        SpawnMethod.Invoke(PlayersField.GetValue(_client), new[] { _data, new SSMP.Math.Vector2(at.x, at.y), true });
        _container = (GameObject) ContainerProp.GetValue(_data);

        Active = this; // SpawnPlayer already gave it a PlayerBody, which reports hits here

        _stunUntil = _invulnUntil = _returnAt = _idleAt = 0f;
        _nextSwing = Time.time + SwingEvery;
        Animate(Idle);
        _round = -1;
        _health = ArenaHealth;
        if (_inArena) Arena.ArenaServerAddon.Instance!.AddLocal(Id, "DUMMY");
        Plugin.Log.LogInfo(_inArena ? "Test dummy joined the arena" : "Test dummy spawned in Bone Bottom");
    }

    private void Remove() {
        Active = null;
        if (_inArena) Arena.ArenaServerAddon.Instance?.RemoveLocal(Id);
        _inArena = false;
        var players = (IDictionary) DataField.GetValue(_client);
        if (players.Contains(Id)) {
            RecycleMethod.Invoke(PlayersField.GetValue(_client), new object[] { Id });
            players.Remove(Id);
        }
        _data = null;
        _container = null;
    }

    private void Swing(HeroController hero) {
        // Never let the dummy kill you: a death on a real save drops your rosaries.
        // In the arena a lethal hit is a knockout, not a death, so it may hit you as hard as it likes.
        var safe = (byte) NeedleDamageProp.GetValue(SettingsField.GetValue(_client)) * 2;
        if (!_inArena && PlayerData.instance.health <= safe) hero.RefillHealthToMax();
        if (!_inArena && PlayerData.instance.health <= safe) return;

        ScaleMethod.Invoke(PlayersField.GetValue(_client),
            new object[] { Id, hero.transform.position.x < _container!.transform.position.x });
        // Every third attack is a Straight Pin, so tool parries can be tested too.
        // Zero bytes mean a plain slash, and an unpoisoned pin thrown from the ground.
        var pin = ++_attacks % 3 == 0;
        EffectMethod.Invoke(AnimationsField.GetValue(_client),
            new object[] { Id, pin ? Pin : Slash, 0, pin ? new byte[] { 0, 0, 0 } : new byte[] { 0 } });
        _idleAt = Time.time + 0.4f;
    }

    internal bool Owns(Transform t) => _container && t.IsChildOf(_container!.transform);

    internal bool TakeHit() {
        var now = Time.time;
        if (now < _invulnUntil || (_inArena && !FollowArena())) return false;
        if (_inArena && --_health <= 0) {
            var server = Arena.ArenaServerAddon.Instance;
            server?.ReportLocalKnockout(Id, server.HostId);
            if (Arena.ArenaClientAddon.Instance?.State is { Style: Arena.MatchStyle.Free }) {
                _health = ArenaHealth; // free fight: straight back to the bench, like a player
                SnapTo(Arena.ArenaRoom.BenchPoint);
                return true;
            }
        }

        var hero = HeroController.instance;
        var stun = HeroPatches.VanillaStun(hero) * HitFeel.Stun;
        _velocity = hero.RECOIL_VELOCITY * HitFeel.Knockback
                    * Mathf.Sign(_container!.transform.position.x - hero.transform.position.x);
        _stunUntil = _idleAt = now + stun;
        _invulnUntil = now + HitFeel.Invuln;
        _returnAt = now + ReturnAfter;
        Animate(Recoil); // RemoteFlash turns this into the white flash, as it does for a real player
        return true;
    }

    // Follows the host's match: back to its spawn with full health each round, to the bench when knocked out.
    // Returns whether it may fight right now.
    private bool FollowArena() {
        var state = Arena.ArenaClientAddon.Instance?.State;
        if (state == null) return false;
        if (state.Phase == Arena.Phase.Idle) _round = -1; // a reopened arena starts again at round 1
        // The host's server knows about the dummy before the state saying so arrives; wait for it.
        if (!state.Players.Any(p => p.Id == Id)) return false;
        var me = state.Players.First(p => p.Id == Id);
        if (state.Phase == Arena.Phase.Countdown && state.Round != _round) {
            _round = state.Round;
            _health = ArenaHealth;
            SnapTo(Arena.ArenaRoom.SpawnPoint(me.Side, state.MiddleSection));
        }
        if (state.Style == Arena.MatchStyle.Rounds && !me.Alive && state.Phase is Arena.Phase.Fighting or Arena.Phase.RoundOver
            && _home != Arena.ArenaRoom.BenchPoint) {
            SnapTo(Arena.ArenaRoom.BenchPoint);
        }
        return me.Alive && state.Phase == Arena.Phase.Fighting || state.Style == Arena.MatchStyle.Free;
    }

    private void SnapTo(Vector2 ground) {
        _home = ground;
        _stunUntil = _invulnUntil = _returnAt = 0f;
        _container!.transform.position = Feet(HeroController.instance, ground);
    }

    // A ground spot to a position for the player object, which sits at the same height above its feet as the hero.
    private static Vector3 Feet(HeroController hero, Vector2 ground) =>
        new(ground.x, ground.y + hero.transform.position.y - hero.GetComponent<Collider2D>().bounds.min.y, 0f);

    private void Animate(int clip) =>
        AnimateMethod.Invoke(AnimationsField.GetValue(_client), new object[] { Id, clip, 0, CrestType.Hunter });

    private static Type FindType(string name) => Ssmp.GetType(name) ?? throw new MissingMemberException(name);
    private static FieldInfo Field(Type t, string n) => AccessTools.Field(t, n) ?? throw new MissingMemberException(t.Name, n);
    private static PropertyInfo Prop(Type t, string n) => AccessTools.Property(t, n) ?? throw new MissingMemberException(t.Name, n);
    private static MethodInfo Method(Type t, string n) => AccessTools.Method(t, n) ?? throw new MissingMemberException(t.Name, n);
    private static int Clip(string name) => Convert.ToInt32(Enum.Parse(ClipType, name));
}
