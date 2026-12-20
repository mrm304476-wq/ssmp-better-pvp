using System;
using System.Linq;
using GlobalEnums;
using HarmonyLib;
using UnityEngine;

namespace BetterPvP;

// An invisible enemy-layer body on every other player, so your game treats hitting them like hitting an enemy:
// harpoon latches, pogo, sprint-attack launches, Witch heal, Claw Mirror. Damage is still decided by SSMP on their side.
internal class PlayerBody : MonoBehaviour, IHitResponder {
    private const string BodyName = "Better PvP Body";

    public bool HitOncePerAttack => true;

    public IHitResponder.HitResponse Hit(HitInstance hit) {
        if (!Plugin.Enabled.Value || !FromLocalPlayer(hit.Source) || ToolSync.IsCogfly(hit.RepresentingTool)) return IHitResponder.Response.None;
        var dummy = TestDummy.Active;
        if (dummy && dummy!.Owns(transform) && !dummy.TakeHit()) return IHitResponder.Response.None;
        var player = transform.parent.gameObject;
        if (CanHurt(player)) {
            HitFx.Play(player);
            if (IsClawline(hit)) SendClawline(player);
        }
        return IHitResponder.Response.DamageEnemy;
    }

    private static bool IsClawline(HitInstance hit) {
        if (hit.IsHarpoon) return true;
        var clip = HeroController.instance.GetComponent<tk2dSpriteAnimator>().CurrentClip;
        return clip != null && clip.name.StartsWith("Harpoon");
    }

    private static void SendClawline(GameObject playerObject) {
        var client = Arena.ArenaClientAddon.Instance!;
        var target = client.Api.ClientManager.Players.FirstOrDefault(p => p.PlayerObject == playerObject);
        if (target != null) client.SendDirectHit(target.Id);
    }

    // Another player's Clawline hit you. It goes through the normal damage path, so i-frames, parries and arena rules apply.
    internal static void TakeDirectHit(ushort attackerId) {
        var hero = HeroController.SilentInstance;
        var attacker = Arena.ArenaClientAddon.Instance?.Api.ClientManager.GetPlayer(attackerId);
        if (!Plugin.Enabled.Value || !hero || attacker is not { IsInLocalScene: true } || !attacker.PlayerObject) return;
        var source = attacker.PlayerObject!;
        if (!source.GetComponent<SSMP.Util.EffectOwnerComponent>()) source.AddComponent<SSMP.Util.EffectOwnerComponent>().Owner = source;
        var side = source.transform.position.x > hero!.transform.position.x ? CollisionSide.right : CollisionSide.left;
        hero.TakeDamage(source, side, 1, HazardType.ENEMY);
    }

    // PvP on and not a teammate, the same rule SSMP uses for damage.
    private static bool CanHurt(GameObject playerObject) {
        if (Arena.ArenaClientAddon.Instance is not { IsConnected: true } client) return false;
        var manager = client.Api.ClientManager;
        if (!manager.ServerSettings.IsPvpEnabled) return false;
        var mine = manager.PlayerManager.LocalPlayerTeam;
        var other = manager.Players.FirstOrDefault(p => p.PlayerObject == playerObject);
        return other == null || other.Team != mine || mine.ToString() == "None"; // null = the test dummy
    }

    // Other players' attacks are copied onto your screen too; only your own may count.
    internal static bool FromLocalPlayer(GameObject? source) =>
        source && !source!.GetComponentInParent<RemoteAttack>(true)
               && !source.transform.root.GetComponentInChildren<PlayerBody>(true)
               && !source.GetComponentsInParent<MonoBehaviour>(true).Any(c => c && c.GetType().Name == "RemoteAttackComponent");

    internal static void AddTo(GameObject? playerObject) {
        var hero = HeroController.SilentInstance;
        if (!playerObject || !hero || playerObject!.transform.Find(BodyName)) return;
        var heroBox = hero!.GetComponent<Collider2D>();
        var body = new GameObject(BodyName) { layer = (int) PhysLayers.ENEMIES };
        body.SetActive(false);
        body.transform.SetParent(playerObject.transform, false);
        var box = body.AddComponent<BoxCollider2D>();
        box.isTrigger = true;
        box.size = heroBox.bounds.size;
        box.offset = heroBox.offset;
        body.AddComponent<PlayerBody>();
        body.SetActive(true);
    }

    internal static void Patch(Harmony harmony) {
        var spawn = AccessTools.Method(typeof(SSMP.Util.EffectOwnerComponent).Assembly.GetType("SSMP.Game.Client.PlayerManager"), "SpawnPlayer")
                    ?? throw new MissingMethodException("PlayerManager", "SpawnPlayer");
        harmony.Patch(spawn, postfix: new HarmonyMethod(typeof(PlayerBody), nameof(AfterSpawn)));
        // SSMP sets up damage on every attack it plays for another player, including loose ones like thrown pins.
        var setDamage = AccessTools.Method(spawn.DeclaringType!.Assembly.GetType("SSMP.Animation.DamageAnimationEffect"), "SetDamageHeroState",
                            new[] { typeof(GameObject), typeof(bool), typeof(int) })
                        ?? throw new MissingMethodException("DamageAnimationEffect", "SetDamageHeroState");
        harmony.Patch(setDamage, postfix: new HarmonyMethod(typeof(RemoteAttack), nameof(RemoteAttack.Mark)));
        harmony.Patch(AccessTools.Method(typeof(DamageEnemies), nameof(DamageEnemies.DoDamage), new[] { typeof(GameObject), typeof(bool) }),
            postfix: new HarmonyMethod(typeof(PlayerBody), nameof(AfterDoDamage)));
    }

    private static void AfterSpawn(object playerData) =>
        AddTo(AccessTools.Property(playerData.GetType(), "PlayerObject").GetValue(playerData) as GameObject);

    private static readonly AccessTools.FieldRef<DamageEnemies, Action?> WillDamageEnemy =
        AccessTools.FieldRefAccess<DamageEnemies, Action?>("WillDamageEnemy");
    private static readonly AccessTools.FieldRef<DamageEnemies, Action<HealthManager, HitInstance>?> WillDamageEnemyOptions =
        AccessTools.FieldRefAccess<DamageEnemies, Action<HealthManager, HitInstance>?>("WillDamageEnemyOptions");
    private static readonly System.Reflection.MethodInfo DashRecoil = AccessTools.Method(typeof(DashStabNailAttack), "DoRecoilHit");

    // The game only runs its "you hit an enemy" reactions when the target has a HealthManager, so run them here.
    private static void AfterDoDamage(DamageEnemies __instance, GameObject target) {
        if (!Plugin.Enabled.Value || !target || !target.GetComponent<PlayerBody>() || !FromLocalPlayer(__instance.gameObject)
            || ToolSync.IsCogfly(__instance.RepresentingTool)) return;
        if (__instance.dealtDamageFSM) __instance.dealtDamageFSM.SendEventSafe(__instance.dealtDamageFSMEvent);
        __instance.DealtDamage?.Invoke();
        WillDamageEnemy(__instance)?.Invoke();
        // The sprint attack's launch listens for a HealthManager we don't have, so call it directly.
        foreach (var dash in WillDamageEnemyOptions(__instance)?.GetInvocationList().Select(d => d.Target).OfType<DashStabNailAttack>()
                             ?? Enumerable.Empty<DashStabNailAttack>()) {
            DashRecoil.Invoke(dash, null);
        }
    }
}

// Marks attacks SSMP plays for other players, so they never count as yours.
internal class RemoteAttack : MonoBehaviour {
    internal static void Mark(GameObject target) {
        if (target && !target.GetComponent<RemoteAttack>()) target.AddComponent<RemoteAttack>();
    }
}
