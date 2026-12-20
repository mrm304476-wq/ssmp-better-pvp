using System.Collections;
using GlobalEnums;
using GlobalSettings;
using HarmonyLib;
using UnityEngine;

namespace SnappyPvP;

// Lets your needle parry other players' attacks and tools, with the game's own clash sound and spark.
// Your needle's clash part only touches enemy attacks, so each player attack gets an enemy-attack box that follows it.
internal class ClashBox : MonoBehaviour {
    private const string BoxName = "Snappy PvP Clash";
    private Collider2D _source = null!;
    private DamageHero _damage = null!;
    private BoxCollider2D _box = null!;

    // Once parried, this attack can't hurt you, even if its hit already landed this physics step.
    internal bool Parried { get; private set; }

    internal static bool WasParried(GameObject? attack) {
        var box = attack ? attack!.transform.Find(BoxName) : null;
        return box && box!.GetComponent<ClashBox>().Parried;
    }

    private static void AfterAddDamageHero(GameObject target) {
        RemoteAttack.Mark(target); // some attacks add their damage directly, skipping SetDamageHeroState
        var source = target.GetComponent<Collider2D>();
        if (!source) return;
        // SSMP reuses tool objects like pins, so a box from an earlier throw is reset rather than added again.
        var clash = target.transform.Find(BoxName)?.GetComponent<ClashBox>();
        if (!clash) {
            var go = new GameObject(BoxName) { layer = (int) PhysLayers.ENEMY_ATTACK };
            go.transform.SetParent(target.transform, false);
            clash = go.AddComponent<ClashBox>();
            clash._box = go.AddComponent<BoxCollider2D>();
            clash._box.isTrigger = true;
        }
        clash!._source = source;
        clash._damage = target.GetComponent<DamageHero>();
        clash.Parried = false;
        clash.Follow();
    }

    internal static void Patch(Harmony harmony) {
        var add = AccessTools.Method(typeof(SSMP.Util.EffectOwnerComponent).Assembly.GetType("SSMP.Animation.DamageAnimationEffect"),
            "AddDamageHeroComponent") ?? throw new System.MissingMethodException("DamageAnimationEffect", "AddDamageHeroComponent");
        harmony.Patch(add, postfix: new HarmonyMethod(typeof(ClashBox), nameof(AfterAddDamageHero)));
    }

    private void LateUpdate() => Follow();

    // Cover the attack's whole outline while it can hurt, so close calls count as parries.
    private void Follow() {
        var live = Plugin.Enabled.Value && !Parried && _source && _source.enabled && _source.gameObject.activeInHierarchy
                   && _damage && _damage.enabled;
        _box.enabled = live;
        if (!live) return;
        var bounds = _source.bounds;
        var scale = transform.lossyScale;
        transform.position = bounds.center;
        _box.size = new Vector2(bounds.size.x / Mathf.Max(Mathf.Abs(scale.x), 0.001f), bounds.size.y / Mathf.Max(Mathf.Abs(scale.y), 0.001f));
    }

    private void OnTriggerEnter2D(Collider2D needle) {
        // Same test the game uses for enemy clashes: your needle's clash part, under one of your attacks.
        if (Parried || !_box.enabled || needle.gameObject.layer != (int) PhysLayers.TINKER) return;
        var parent = needle.transform.parent;
        var slash = parent ? parent.GetComponentInChildren<DamageEnemies>() : null;
        if (!slash || slash!.doesNotParry || !PlayerBody.FromLocalPlayer(slash.gameObject)) return;

        Parried = true;
        _box.enabled = false;
        var hc = HeroController.instance;
        var at = (Vector3) (((Vector2) needle.transform.position + (Vector2) transform.position) * 0.5f);
        Effects.NailClashParrySound.SpawnAndPlayOneShot(at);
        Effects.NailClashParryEffect.Spawn(at);
        if (!needle.CompareTag("Nail Attack")) return;

        // What the game does for a needle-on-needle clash, minus the freeze and screen shake.
        hc.NailParry();
        var direction = slash.direction;
        if (direction < 45f) hc.RecoilLeft();
        else if (direction < 135f) hc.RecoilDown();
        else if (direction < 225f) hc.RecoilRight();
        else hc.DownspikeBounce(harpoonRecoil: false);
        hc.StartCoroutine(Recover(hc));
    }

    private static IEnumerator Recover(HeroController hc) {
        yield return new WaitForSeconds(0.1f);
        hc.NailParryRecover();
    }
}
