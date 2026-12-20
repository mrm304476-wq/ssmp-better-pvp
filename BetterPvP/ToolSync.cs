using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace BetterPvP;

// SSMP only sends pins, tacks and a few effects. This mirrors the other damaging tools: your game reports where
// each one is, and other players' games show a copy that can hurt them and be parried.
internal static class ToolSync {
    // Game-internal names of the tools SSMP does not send. Cogwork Flier is left out on purpose.
    private static readonly HashSet<string> Synced = new() {
        "Sting Shard", "Curve Claws", "Curve Claws Upgraded", "Shakra Ring", "Pimpilo", "Conch Drill", "Cogwork Saw",
        "WebShot Weaver", "WebShot Architect", "WebShot Forge", "Screw Attack", "Rosary Cannon", "Lightning Rod"
    };
    private const string Cogfly = "Cogwork Flier";
    private const float SendEvery = 0.05f, Forget = 0.5f;
    private const int MaxObjects = 40, CopyDamage = 1;

    private static readonly List<DamageEnemies> Damagers = new();
    private static readonly Dictionary<(ushort, int), (GameObject Go, float Seen)> Copies = new();
    private static readonly HashSet<string> Missing = new(), Sent = new();
    private static System.Reflection.MethodInfo? _setDamage;
    private static float _nextSend;
    private static bool _sentSomething;

    internal static bool IsCogfly(ToolItem? tool) => tool && tool!.name == Cogfly;

    internal static void Patch(Harmony harmony) {
        _setDamage = AccessTools.Method(typeof(SSMP.Util.EffectOwnerComponent).Assembly.GetType("SSMP.Animation.DamageAnimationEffect"),
                         "SetDamageHeroState", new[] { typeof(GameObject), typeof(bool), typeof(int) })
                     ?? throw new MissingMethodException("DamageAnimationEffect", "SetDamageHeroState");
        harmony.Patch(AccessTools.Method(typeof(DamageEnemies), "Awake"), postfix: new HarmonyMethod(typeof(ToolSync), nameof(Track)));
    }

    private static void Track(DamageEnemies __instance) => Damagers.Add(__instance);

    internal static void Update() {
        var client = Arena.ArenaClientAddon.Instance;
        if (client is not { IsConnected: true }) {
            Clear();
            return;
        }
        foreach (var key in Copies.Where(c => Time.unscaledTime - c.Value.Seen > Forget || !c.Value.Go).Select(c => c.Key).ToList()) {
            Remove(key);
        }
        if (Time.unscaledTime < _nextSend || !HeroController.SilentInstance) return;
        _nextSend = Time.unscaledTime + SendEvery;
        Damagers.RemoveAll(d => !d);
        IgnoreCogflies();

        var objects = new List<ToolObject>();
        foreach (var d in Damagers) {
            var tool = d.RepresentingTool;
            if (!d.isActiveAndEnabled || !tool || !Synced.Contains(tool.name) || d.GetComponentInParent<RemoteAttack>(true)) continue;
            var root = RootOf(d.transform);
            if (objects.Count >= MaxObjects) break;
            var name = Clean(root.name);
            if (Sent.Add(name)) Plugin.Log.LogInfo($"Tool sync: sending {name} ({tool.name})");
            var scale = root.lossyScale;
            objects.Add(new ToolObject {
                Key = d.GetInstanceID(), Root = name, Path = PathTo(root, d.transform),
                X = root.position.x, Y = root.position.y, Angle = root.eulerAngles.z, ScaleX = scale.x, ScaleY = scale.y
            });
        }
        // One empty snapshot after the last object, so copies vanish at once.
        if (objects.Count > 0 || _sentSomething) client.SendTools(objects);
        _sentSomething = objects.Count > 0;
    }

    internal static void Receive(ToolsPacket packet) {
        var client = Arena.ArenaClientAddon.Instance;
        if (client is not { IsConnected: true }) return;
        var manager = client.Api.ClientManager;
        var mine = manager.PlayerManager.LocalPlayerTeam;
        foreach (var sender in packet.Senders) {
            // Our own entry comes back too; it isn't in the player list, so it is skipped here.
            var player = manager.Players.FirstOrDefault(p => p.Id == sender.Id);
            if (player == null) continue;
            var hurts = manager.ServerSettings.IsPvpEnabled && (player.Team != mine || mine.ToString() == "None");
            var alive = new HashSet<int>();
            if (player.IsInLocalScene) {
                foreach (var o in sender.Objects) {
                    alive.Add(o.Key);
                    Show((sender.Id, o.Key), o, hurts);
                }
            }
            foreach (var key in Copies.Keys.Where(k => k.Item1 == sender.Id && !alive.Contains(k.Item2)).ToList()) Remove(key);
        }
    }

    private static void Show((ushort, int) key, ToolObject o, bool hurts) {
        if (!Copies.TryGetValue(key, out var copy) || !copy.Go) {
            var go = Build(o);
            if (!go) return;
            copy = (go!, 0f);
        }
        var t = copy.Go.transform;
        t.position = new Vector3(o.X, o.Y, t.position.z);
        t.eulerAngles = new Vector3(0f, 0f, o.Angle);
        t.localScale = new Vector3(o.ScaleX, o.ScaleY, 1f);
        var damager = o.Path.Length == 0 ? t : t.Find(o.Path);
        // Only on a change: setting it again would re-arm a copy you already parried.
        if (damager && hurts != (bool) damager!.GetComponent<DamageHero>()) {
            _setDamage!.Invoke(null, new object[] { damager.gameObject, hurts, CopyDamage });
        }
        Copies[key] = (copy.Go, Time.unscaledTime);
    }

    // A picture-and-hitbox copy of the sender's object: every game script is removed before it can run.
    private static GameObject? Build(ToolObject o) {
        var template = Resources.FindObjectsOfTypeAll<DamageEnemies>()
            .Where(d => d && !d.GetComponentInParent<RemoteAttack>(true))
            .Select(d => RootOf(d.transform)).FirstOrDefault(r => Clean(r.name) == o.Root);
        if (!template) {
            if (Missing.Add(o.Root)) Plugin.Log.LogWarning($"Tool sync: {o.Root} isn't loaded on this game, it can't be shown");
            return null;
        }
        var holder = new GameObject("Better PvP Tool Holder");
        holder.SetActive(false); // nothing wakes up while we strip it
        var copy = UnityEngine.Object.Instantiate(template!.gameObject, holder.transform);
        copy.name = "Better PvP Tool " + o.Root;
        // Several passes, because a script another one requires can't go first.
        for (var pass = 0; pass < 3; pass++) {
            foreach (var script in copy.GetComponentsInChildren<MonoBehaviour>(true)) {
                if (script && !script.GetType().Name.StartsWith("tk2d")) UnityEngine.Object.DestroyImmediate(script);
            }
        }
        foreach (var body in copy.GetComponentsInChildren<Rigidbody2D>(true)) body.bodyType = RigidbodyType2D.Kinematic;
        foreach (var part in copy.GetComponentsInChildren<Transform>(true)) part.gameObject.layer = (int) GlobalEnums.PhysLayers.HERO_ATTACK;
        var damager = o.Path.Length == 0 ? copy.transform : copy.transform.Find(o.Path);
        if (damager) {
            for (var t = damager; t; t = t!.parent) {
                t!.gameObject.SetActive(true);
                if (t == copy.transform) break;
            }
            foreach (var box in damager!.GetComponents<Collider2D>()) {
                box.enabled = true;
                box.isTrigger = true;
            }
        }
        copy.SetActive(true);
        copy.transform.SetParent(null, true);
        UnityEngine.Object.Destroy(holder);
        return copy;
    }

    // Cogflies must leave players alone: they can't see or touch any player's body.
    private static void IgnoreCogflies() {
        var flies = Damagers.Where(d => d.isActiveAndEnabled && IsCogfly(d.RepresentingTool)).ToList();
        if (flies.Count == 0) return;
        var bodies = UnityEngine.Object.FindObjectsByType<PlayerBody>(FindObjectsSortMode.None);
        foreach (var fly in flies) {
            foreach (var part in RootOf(fly.transform).GetComponentsInChildren<Collider2D>(true)) {
                foreach (var body in bodies) Physics2D.IgnoreCollision(part, body.GetComponent<Collider2D>());
            }
        }
    }

    // The top of the tool's own object: stops below the hero for attacks that are attached to it.
    private static Transform RootOf(Transform t) {
        while (t.parent && !t.parent.GetComponent<HeroController>() && !t.parent.GetComponent<ObjectPool>()
               && !t.parent.name.StartsWith("Better PvP Tool Holder")) t = t.parent;
        return t;
    }

    private static string Clean(string name) => name.Replace("(Clone)", "").Trim();

    private static string PathTo(Transform root, Transform t) {
        var parts = new List<string>();
        for (; t != root; t = t.parent) parts.Insert(0, t.name);
        return string.Join("/", parts);
    }

    private static void Remove((ushort, int) key) {
        if (Copies.TryGetValue(key, out var copy) && copy.Go) UnityEngine.Object.Destroy(copy.Go);
        Copies.Remove(key);
    }

    private static void Clear() {
        foreach (var key in Copies.Keys.ToList()) Remove(key);
    }
}
