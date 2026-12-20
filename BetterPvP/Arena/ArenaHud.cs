using System.Linq;
using TMPro;
using UnityEngine;

namespace BetterPvP.Arena;

// Scoreboard in the top right corner and a line of text in the middle of the screen, in the game's own font.
public static class ArenaHud {
    private static TextMeshProUGUI? _scores, _centre;
    private static float _centreUntil;

    public static void ShowCentre(string text, float seconds) {
        if (!Ensure()) return;
        _centre!.text = text;
        _centreUntil = Time.unscaledTime + seconds;
    }

    public static void Update() {
        var state = ArenaClientAddon.Instance?.State;
        var showScores = ArenaRoom.InArena && state is { Style: MatchStyle.Rounds };
        if (_scores) {
            _scores!.gameObject.SetActive(showScores);
            if (showScores) {
                _scores.text = string.Join("\n", state!.Players.Select(p => $"{p.Name.ToUpperInvariant()}  {p.Score}"));
            }
        } else if (showScores) {
            Ensure();
        }
        if (_centre) _centre!.gameObject.SetActive(ArenaRoom.InArena && Time.unscaledTime < _centreUntil);
    }

    private static bool Ensure() {
        if (_scores && _centre) return true;
        var canvasGo = new GameObject("Better PvP Arena HUD");
        Object.DontDestroyOnLoad(canvasGo);
        var canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 500;
        var scaler = canvasGo.AddComponent<UnityEngine.UI.CanvasScaler>();
        scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);

        _scores = MakeText(canvasGo.transform, new Vector2(1, 1), new Vector2(-40, -40), 40, TextAlignmentOptions.TopRight);
        _centre = MakeText(canvasGo.transform, new Vector2(0.5f, 0.5f), new Vector2(0, 120), 72, TextAlignmentOptions.Center);
        _centre.gameObject.SetActive(false);
        return true;
    }

    private static TextMeshProUGUI MakeText(Transform parent, Vector2 anchor, Vector2 offset, float size, TextAlignmentOptions align) {
        var go = new GameObject("Text", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var rect = (RectTransform) go.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
        rect.anchoredPosition = offset;
        rect.sizeDelta = new Vector2(900, 400);
        var text = go.AddComponent<TextMeshProUGUI>();
        // Borrow the font the game's own UI uses, so the arena text looks native.
        var font = Object.FindObjectsByType<TMP_Text>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Select(t => t.font).FirstOrDefault(f => f && f.name.ToLowerInvariant().Contains("trajan"))
            ?? Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault();
        if (font) text.font = font;
        text.fontSize = size;
        text.alignment = align;
        text.color = Color.white;
        text.outlineWidth = 0.2f;
        text.outlineColor = Color.black;
        return text;
    }
}
