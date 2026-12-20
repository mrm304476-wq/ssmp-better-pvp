using System.Collections.Generic;
using GlobalEnums;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BetterPvP.Arena;

// Turns Swift's room into the arena on this player's game, and puts it back exactly as it was.
// Only active states change; nothing is saved, so the next visit is a normal room.
public static class ArenaRoom {
    public static readonly string[] Layouts = { "Track 1", "Track 2", "Track 3", "Track Extra" };

    // Ground spots measured from the scene file (TileMap edges and the "terrain collider water" box, top at y 6.05).
    // Left floor x 44-88 at y 7, water x 88-184 at y 6, right floor x 184-200 at y 7 and x 200-222 at y 8.
    private static readonly Vector2[] WholeSpawns = { new(62f, 7f), new(205f, 8f) };
    private static readonly Vector2[] MiddleSpawns = { new(108f, 6.05f), new(164f, 6.05f) };
    private const float MiddleLeftWall = 100f, MiddleRightWall = 172f;
    public static readonly Vector2 BenchPoint = new(46f, 12f);

    private static readonly string[] HiddenRaceParts = {
        "Sprintmaster Runner", "Sprintmaster Companion", "sprintmaster_race_starting_line",
        "Sprintmaster Race Counter", "Leading Camlock"
    };

    private static readonly Dictionary<GameObject, bool> Original = new();
    private static readonly List<GameObject> Walls = new();
    private static readonly List<(GameObject Go, bool Active)> Wanted = new();
    private static (byte Layout, bool Middle)? _applied;
    private static int _sceneHandle;

    public static bool InScene => SceneManager.GetActiveScene().name == ArenaServerAddon.ArenaScene;
    public static bool InArena => InScene && ArenaClientAddon.Instance?.State is { Open: true };

    public static Vector2 SpawnPoint(int side, bool middle) => (middle ? MiddleSpawns : WholeSpawns)[side & 1];

    // Called every frame: Swift's own scripts switch tracks on load, so the arena layout is enforced, not set once.
    public static void Update() {
        var state = ArenaClientAddon.Instance?.State;
        if (!InScene || state is not { Open: true }) {
            if (_applied != null) Restore();
            return;
        }
        // A same-name reload (respawning at this bench) may not raise activeSceneChanged, so watch the handle too.
        var handle = SceneManager.GetActiveScene().handle;
        if (handle != _sceneHandle) {
            OnSceneChanged();
            _sceneHandle = handle;
        }
        // Rebuild only when the layout or section changes; score updates arrive constantly.
        if (_applied != (state.Layout, state.MiddleSection)) Build(state);
        foreach (var (go, active) in Wanted) {
            if (go && go.activeSelf != active) Set(go, active);
        }
    }

    // The scene is reloaded from disk on every visit, so leaving needs no restore.
    public static void OnSceneChanged() {
        Original.Clear();
        Walls.Clear();
        Wanted.Clear();
        _applied = null;
    }

    private static void Build(ArenaStatePacket state) {
        Wanted.Clear();
        var race = FindRoot("Race Group");
        if (!race) return; // not loaded yet: try again next frame
        _applied = (state.Layout, state.MiddleSection);

        var tracks = race!.transform.Find("Tracks");
        for (var i = 0; i < Layouts.Length; i++) {
            var track = tracks ? tracks!.Find(Layouts[i]) : null;
            if (!track) continue;
            var chosen = i == state.Layout;
            Wanted.Add((track!.gameObject, chosen));
            if (!chosen) continue;
            // Keep platforms, bounce pods and camera locks; drop everything that runs the race.
            foreach (Transform part in track) {
                var n = part.name;
                if (n.Contains("Race Control") || n.StartsWith("sprint_ring_marker") || n.StartsWith("sprintmaster_marker")
                    || n.StartsWith("guide_bugs")) {
                    Wanted.Add((part.gameObject, false));
                }
            }
        }
        foreach (var name in HiddenRaceParts) {
            var part = race.transform.Find(name);
            if (part) Wanted.Add((part!.gameObject, false));
        }
        var inactive = race.transform.Find("Sprintmaster Race Inactive Folder");
        if (inactive) {
            Wanted.Add((inactive!.gameObject, true)); // the bench lives in here, so the folder itself must stay on
            foreach (Transform part in inactive) Wanted.Add((part.gameObject, part.name == "Bench"));
        }

        SetWalls(state.MiddleSection);
    }

    private static void Restore() {
        foreach (var pair in Original) {
            if (pair.Key) pair.Key.SetActive(pair.Value);
        }
        SetWalls(false);
        Original.Clear();
        Wanted.Clear();
        _applied = null;
    }

    private static void Set(GameObject go, bool active) {
        if (!Original.ContainsKey(go)) Original[go] = go.activeSelf;
        go.SetActive(active);
    }

    private static void SetWalls(bool on) {
        foreach (var wall in Walls) {
            if (wall) Object.Destroy(wall);
        }
        Walls.Clear();
        if (!on) return;
        foreach (var x in new[] { MiddleLeftWall, MiddleRightWall }) {
            var wall = new GameObject("Better PvP Arena Wall") { layer = (int) PhysLayers.TERRAIN };
            wall.transform.position = new Vector3(x, 30f, 0f);
            wall.AddComponent<BoxCollider2D>().size = new Vector2(1f, 60f);
            Walls.Add(wall);
        }
    }

    private static GameObject? FindRoot(string name) {
        foreach (var go in SceneManager.GetActiveScene().GetRootGameObjects()) {
            if (go.name == name) return go;
        }
        return null;
    }
}
