using GlobalEnums;
using System;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using SSMP.Util;
using UnityEngine;

namespace BetterPvP;

// Makes hits from other SSMP players light and fast; hits from enemies stay vanilla.
[BepInPlugin("betterpvp", "Better PvP", Version)]
[BepInDependency("ssmp")]
[BepInIncompatibility("snappypvp")] // the old name: both at once would patch everything twice
public class Plugin : BaseUnityPlugin {
    // Also the SSMP addon version: everyone in a lobby needs the same one, so bump it when the arena messages change.
    public const string Version = "1.4.0";
    internal static ConfigEntry<bool> Enabled = null!;
    internal static ConfigEntry<bool> HitFreeze = null!;
    internal static ConfigEntry<float> Knockback = null!;
    internal static ConfigEntry<float> StunTime = null!;
    internal static ConfigEntry<float> InvulnTime = null!;
    internal static ConfigEntry<int> PuffSize = null!;
    internal static BepInEx.Logging.ManualLogSource Log = null!;


    private void Awake() {
        Log = Logger;
        Enabled = Config.Bind("General", "Enabled", true, "Turn the whole mod on or off.");
        HitFreeze = Config.Bind("Player Hits", "Hit Freeze", false, "Keep the vanilla freeze frame and screen shake on player hits.");
        Knockback = Config.Bind("Player Hits", "Knockback", 0.35f, new ConfigDescription("Knockback strength, 1 = vanilla.", new AcceptableValueRange<float>(0f, 3f)));
        StunTime = Config.Bind("Player Hits", "Stun Time", 0.5f, new ConfigDescription("How long you lose control after a hit, 1 = vanilla.", new AcceptableValueRange<float>(0.05f, 3f)));
        InvulnTime = Config.Bind("Player Hits", "Invulnerability Seconds", 0.4f, new ConfigDescription("Invulnerability after a player hit. Vanilla is about 1.3.", new AcceptableValueRange<float>(0f, 3f)));
        PuffSize = Config.Bind("Player Hits", "Puff Particles", 10, "Number of particles in the white hit puff.");

        // Arena settings only count on the host's game; the host sends them to everyone.
        var rounds = Config.Bind("Arena", "Rounds To Win", 3, new ConfigDescription("Round wins needed to win a match.", new AcceptableValueRange<int>(1, 20)));
        var countdown = Config.Bind("Arena", "Countdown Seconds", 3f, new ConfigDescription("Countdown before each round.", new AcceptableValueRange<float>(0f, 10f)));
        var section = Config.Bind("Arena", "Section", "Whole", new ConfigDescription("Whole room, or Middle to wall off the ends.", new AcceptableValueList<string>("Whole", "Middle")));
        var layout = Config.Bind("Arena", "Default Layout", "Track 1", new ConfigDescription("First track Swift offers.", new AcceptableValueList<string>(Arena.ArenaRoom.Layouts)));
        Arena.ArenaSettings.RoundsToWin = () => rounds.Value;
        Arena.ArenaSettings.CountdownSeconds = () => countdown.Value;
        Arena.ArenaSettings.MiddleSection = () => section.Value == "Middle";
        Arena.ArenaSettings.DefaultLayout = () => (byte) Math.Max(0, Array.IndexOf(Arena.ArenaRoom.Layouts, layout.Value));
        Arena.ArenaSettings.HitFeel = () => (Knockback.Value, StunTime.Value, InvulnTime.Value, HitFreeze.Value);

        var testDummy = Config.Bind("Testing", "Test Dummy", false, "While hosting or connected, put a sparring dummy in Bone Bottom. Only you can see it.");

        Harmony.CreateAndPatchAll(typeof(HeroPatches));
        RemoteFlash.Patch(new Harmony("betterpvp.remote"));
        try {
            PlayerBody.Patch(new Harmony("betterpvp.body"));
        } catch (Exception e) {
            Logger.LogError($"Player bodies are off, so harpoon and sprint launches won't work on players: {e}");
        }
        try {
            ClashBox.Patch(new Harmony("betterpvp.clash"));
        } catch (Exception e) {
            Logger.LogError($"Parries are off: {e}");
        }
        Logger.LogInfo("Better PvP loaded");

        try {
            ToolSync.Patch(new Harmony("betterpvp.tools"));
        } catch (Exception e) {
            Logger.LogError($"Tool sync is off: {e}");
        }
        try {
            var bind = typeof(SSMP.Util.EffectOwnerComponent).Assembly.GetType("SSMP.Animation.Effects.BindBurst");
            var witch = AccessTools.Method(bind, "SetWitchDamagers") ?? throw new MissingMethodException("BindBurst", "SetWitchDamagers");
            new Harmony("betterpvp.balance").Patch(witch, postfix: new HarmonyMethod(typeof(Balance), nameof(Balance.WitchHeal)));
        } catch (Exception e) {
            Logger.LogError($"Witch heal balance is off: {e}");
        }
        // Server first: a client addon without its server half would make the host's own join fail.
        try {
            gameObject.AddComponent<Arena.ArenaRunner>();
            SSMP.Api.Server.ServerAddon.RegisterAddon(new Arena.ArenaServerAddon());
            SSMP.Api.Client.ClientAddon.RegisterAddon(new Arena.ArenaClientAddon());
        } catch (Exception e) {
            Logger.LogError($"Arena is off: {e}");
        }

        if (!testDummy.Value) return;
        try {
            // Looks up every SSMP member the dummy needs now, so a mismatch shows up at launch.
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(TestDummy).TypeHandle);
            gameObject.AddComponent<TestDummy>();
            Logger.LogInfo("Test dummy ready");
        } catch (Exception e) {
            Logger.LogError($"Test dummy is off, SSMP internals changed: {e}");
        }
    }
}

[HarmonyPatch]
internal static class HeroPatches {
    // True only while the game is handling a hit from another player.
    internal static bool InPlayerHit;

    private static float _origVel, _origDur, _origInvul, _origDown, _origWait, _origUp, _origSpeed;
    private static bool _haveOrig;
    private static GameObject? _savedSingle, _savedDouble;

    private static readonly AccessTools.FieldRef<HeroController, GameObject> SinglePrefab =
        AccessTools.FieldRefAccess<HeroController, GameObject>("takeHitSingleEffectPrefab");
    private static readonly AccessTools.FieldRef<HeroController, GameObject> DoublePrefab =
        AccessTools.FieldRefAccess<HeroController, GameObject>("takeHitDoubleEffectPrefab");

    // RECOIL_DURATION can still hold the tuned value from the last player hit.
    internal static float VanillaStun(HeroController hc) => _haveOrig ? _origDur : hc.RECOIL_DURATION;

    internal static bool IsPlayerHit(GameObject? go) => go && go!.GetComponent<EffectOwnerComponent>();

    [HarmonyPrefix, HarmonyPatch(typeof(HeroController), nameof(HeroController.TakeDamage))]
    private static bool Before(HeroController __instance, GameObject go, int damageAmount, HazardType hazardType, DamagePropertyFlags damagePropertyFlags) {
        if (ClashBox.WasParried(go)) return false; // you parried this attack, so its hit is cancelled
        if (Arena.ArenaPlayer.BlockHit(__instance, go, damageAmount, hazardType, damagePropertyFlags)) return false; // arena knockouts aren't deaths
        var hc = __instance;
        if (!_haveOrig) {
            _origVel = hc.RECOIL_VELOCITY; _origDur = hc.RECOIL_DURATION; _origInvul = hc.INVUL_TIME;
            _origDown = hc.DAMAGE_FREEZE_DOWN; _origWait = hc.DAMAGE_FREEZE_WAIT;
            _origUp = hc.DAMAGE_FREEZE_UP; _origSpeed = hc.DAMAGE_FREEZE_SPEED;
            _haveOrig = true;
        }

        InPlayerHit = Plugin.Enabled.Value && IsPlayerHit(go);
        // RECOIL_DURATION is read every frame while recoiling, so it stays set until the next hit decides again.
        hc.RECOIL_DURATION = InPlayerHit ? _origDur * HitFeel.Stun : _origDur;
        if (!InPlayerHit) return true;

        hc.RECOIL_VELOCITY = _origVel * HitFeel.Knockback;
        hc.INVUL_TIME = HitFeel.Invuln;
        if (!HitFeel.Freeze) {
            hc.DAMAGE_FREEZE_DOWN = 0f; hc.DAMAGE_FREEZE_WAIT = 0f;
            hc.DAMAGE_FREEZE_UP = 0f; hc.DAMAGE_FREEZE_SPEED = 1f;
        }

        _savedSingle = SinglePrefab(hc);
        _savedDouble = DoublePrefab(hc);
        SinglePrefab(hc) = DoublePrefab(hc) = WhitePuff.Prefab;
        return true;
    }

    // Everything above is read synchronously inside TakeDamage (StartRecoil runs to its first yield), so restore here.
    [HarmonyPostfix, HarmonyPatch(typeof(HeroController), nameof(HeroController.TakeDamage))]
    private static void After(HeroController __instance) {
        if (!InPlayerHit) return;
        var hc = __instance;
        InPlayerHit = false;

        hc.RECOIL_VELOCITY = _origVel; hc.INVUL_TIME = _origInvul;
        hc.DAMAGE_FREEZE_DOWN = _origDown; hc.DAMAGE_FREEZE_WAIT = _origWait;
        hc.DAMAGE_FREEZE_UP = _origUp; hc.DAMAGE_FREEZE_SPEED = _origSpeed;
        SinglePrefab(hc) = _savedSingle!;
        DoublePrefab(hc) = _savedDouble!;

        if (hc.cState.recoilFrozen || hc.cState.recoiling) hc.SpriteFlash.FlashEnemyHit();
    }

    // Close the patch window even if TakeDamage throws, so enemy hits never get player-hit tuning.
    [HarmonyFinalizer, HarmonyPatch(typeof(HeroController), nameof(HeroController.TakeDamage))]
    private static Exception? Finally(HeroController __instance, Exception? __exception) {
        if (InPlayerHit) After(__instance);
        return __exception;
    }

    // The damage effect FSM does the screen shake, red flash and vignette that make hits feel heavy.
    [HarmonyPrefix, HarmonyPatch(typeof(PlayMakerFSM), nameof(PlayMakerFSM.SendEvent), typeof(string))]
    private static bool BlockDamageFsm(PlayMakerFSM __instance, string eventName) {
        if (!InPlayerHit || HitFeel.Freeze || eventName != "DAMAGE") return true;
        var hc = HeroController.instance;
        return !hc || __instance != hc.damageEffectFSM;
    }
}

// Small white burst used in place of the vanilla hit particles.
internal static class WhitePuff {
    private static GameObject? _prefab;

    internal static GameObject Prefab => _prefab ? _prefab! : _prefab = Build();

    private static GameObject Build() {
        var go = new GameObject("BetterPvP White Puff");
        go.SetActive(false);
        UnityEngine.Object.DontDestroyOnLoad(go);

        var ps = go.AddComponent<ParticleSystem>();
        var main = ps.main;
        main.duration = 0.3f;
        main.loop = false;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.15f, 0.35f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(5f, 12f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.3f, 0.6f);
        main.startColor = Color.white;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.playOnAwake = true;
        main.stopAction = ParticleSystemStopAction.Callback;
        go.AddComponent<RecycleWhenStopped>();
        var emission = ps.emission;
        emission.rateOverTime = 0f;
        emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short) Mathf.Max(1, Plugin.PuffSize.Value)) });
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Circle;
        shape.radius = 0.2f;
        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0f));

        var renderer = go.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = new Material(Shader.Find("Sprites/Default")) { mainTexture = SoftDot() };
        renderer.sortingFudge = -10f; // draw in front of the player it spawns on
        return go;
    }

    private static Texture2D SoftDot() {
        const int n = 32;
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        for (var y = 0; y < n; y++) {
            for (var x = 0; x < n; x++) {
                var edge = 1f - new Vector2(x - (n - 1) / 2f, y - (n - 1) / 2f).magnitude / (n / 2f);
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(edge * 3f)));
            }
        }
        tex.Apply();
        return tex;
    }
}

internal class RecycleWhenStopped : MonoBehaviour {
    private void OnParticleSystemStopped() => gameObject.Recycle();
}

// The sound ordinary enemies make when your needle hits them.
internal static class EnemyHitSound {
    private const string ProfilePath = "Assets/Data Assets/Profiles/Hit Effects/Regular Hit Effect.asset";
    private static readonly AccessTools.FieldRef<EnemyHitEffectsProfile, EnemyHitEffectsProfile.ProfileSection> FullEffects =
        AccessTools.FieldRefAccess<EnemyHitEffectsProfile, EnemyHitEffectsProfile.ProfileSection>("FullEffects");
    private static AudioEvent[] _sounds = Array.Empty<AudioEvent>();
    private static bool _warned;

    internal static AudioEvent[] Get() {
        if (_sounds.Any(s => s.Clip)) return _sounds;
        // The game's global settings keep this bundle loaded, even in rooms without enemies.
        var bundle = AssetBundle.GetAllLoadedAssetBundles().FirstOrDefault(b => b.Contains(ProfilePath));
        var profile = bundle ? bundle!.LoadAsset<EnemyHitEffectsProfile>(ProfilePath) : null;
        if (profile) _sounds = FullEffects(profile!).DamageSounds;
        if (!_sounds.Any(s => s.Clip) && !_warned) {
            _warned = true;
            Plugin.Log.LogWarning("Enemy hit sound not found, player hits will be silent");
        }
        return _sounds;
    }

    internal static void Play(Vector3 position) {
        foreach (var sound in Get()) sound.SpawnAndPlayOneShot(position);
    }
}

// The flash, puff and sound on a player who was hit. Your own hits show at once; their hurt animation arriving
// afterwards is the same hit, so it is ignored.
internal static class HitFx {
    private static readonly System.Collections.Generic.Dictionary<GameObject, float> Last = new();

    internal static void Play(GameObject player) {
        if (Last.TryGetValue(player, out var at) && Time.unscaledTime - at < 0.35f) return;
        Last[player] = Time.unscaledTime;
        if (player.TryGetComponent<SpriteFlash>(out var flash)) flash.FlashEnemyHit();
        WhitePuff.Prefab.Spawn(player.transform.position);
        EnemyHitSound.Play(player.transform.position);
    }
}

// Show and play the hit on your screen when another player starts their hurt animation.
internal static class RemoteFlash {
    private static int _recoilClip = -1;
    private static FieldInfo? _playerManagerField;
    private static MethodInfo? _getPlayerObject;

    internal static void Patch(Harmony harmony) {
        var asm = typeof(EffectOwnerComponent).Assembly;
        var animManager = asm.GetType("SSMP.Animation.AnimationManager");
        var clipEnum = asm.GetType("SSMP.Animation.AnimationClip");
        var target = animManager == null ? null : AccessTools.Method(animManager, "UpdatePlayerAnimation");
        _playerManagerField = animManager == null ? null : AccessTools.Field(animManager, "_playerManager");
        _getPlayerObject = _playerManagerField == null ? null : AccessTools.Method(_playerManagerField.FieldType, "GetPlayerObject");

        if (target == null || clipEnum == null || _getPlayerObject == null) {
            BepInEx.Logging.Logger.CreateLogSource("Better PvP").LogWarning("SSMP internals changed, remote white flash is off");
            return;
        }

        _recoilClip = Convert.ToInt32(Enum.Parse(clipEnum, "Recoil"));
        harmony.Patch(target, postfix: new HarmonyMethod(typeof(RemoteFlash), nameof(Postfix)));
    }

    private static void Postfix(object __instance, ushort id, int clipId) {
        if (clipId != _recoilClip || !Plugin.Enabled.Value) return;
        var pm = _playerManagerField!.GetValue(__instance);
        if (_getPlayerObject!.Invoke(pm, new object[] { id }) is GameObject player) HitFx.Play(player);
    }
}

// The hit feel in force: the host's while connected to a host with this mod, otherwise this player's own config.
internal static class HitFeel {
    private static Arena.ArenaStatePacket? Host => Arena.ArenaClientAddon.Instance is { IsConnected: true } a ? a.State : null;
    internal static float Knockback => Safe(Host?.Knockback, 0f, 3f, Plugin.Knockback.Value);
    internal static float Stun => Safe(Host?.StunTime, 0.05f, 3f, Plugin.StunTime.Value);
    internal static float Invuln => Safe(Host?.InvulnTime, 0f, 3f, Plugin.InvulnTime.Value);

    // The host's numbers come over the network, so keep them in the same ranges the config allows.
    private static float Safe(float? host, float min, float max, float local) =>
        host is { } v && !float.IsNaN(v) && !float.IsInfinity(v) ? Mathf.Clamp(v, min, max) : local;
    internal static bool Freeze => Host?.HitFreeze ?? Plugin.HitFreeze.Value;
}

// PvP damage changes on top of SSMP's defaults.
internal static class Balance {
    private const int WitchHealMasks = 2;

    internal static void WitchHeal(GameObject __0) {
        foreach (var damage in __0.GetComponentsInChildren<DamageHero>(true)) damage.damageDealt = WitchHealMasks;
    }
}
