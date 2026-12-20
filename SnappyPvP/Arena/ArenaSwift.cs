using System;
using HarmonyLib;
using UnityEngine;

namespace SnappyPvP.Arena;

// After the host finishes talking to Swift, the game's own yes/no box offers to open the arena.
// Hooked on NPCControlBase.EndedDialogue, which fires once the talk animation has finished.
public static class ArenaSwift {
    private static readonly AccessTools.FieldRef<DialogueYesNoBox> BoxInstance =
        AccessTools.StaticFieldRefAccess<DialogueYesNoBox>(AccessTools.Field(typeof(DialogueYesNoBox), "_instance"));

    private static readonly AccessTools.FieldRef<YesNoBox, PlayMakerFSM> HudFsm = AccessTools.FieldRefAccess<YesNoBox, PlayMakerFSM>("hudFSM");

    private static NPCControlBase? _hooked;
    private static bool _asking, _warned, _hudHidden;
    private static float _nextFind;

    public static void Update() {
        if (!ArenaRoom.InScene) {
            if (_asking) Done(); // left the room with a question open
            _hooked = null;
            _warned = false;
            return;
        }
        if (_hooked) return;
        if (_asking) Done(); // the room reloaded under an open question; its box is gone
        if (Time.unscaledTime < _nextFind) return;
        _nextFind = Time.unscaledTime + 1f;

        var runner = GameObject.Find("Race Group/Sprintmaster Runner");
        var npc = runner ? runner!.GetComponentInChildren<NPCControlBase>(true) : null;
        if (!npc) {
            // Swift is hidden while the arena is open, so only warn when it should be findable.
            if (!_warned && ArenaClientAddon.Instance?.State is not { Open: true }) {
                Plugin.Log.LogWarning("Arena: Swift's talk component not found, the arena can't be opened");
                _warned = true;
            }
            return;
        }
        _hooked = npc;
        npc!.EndedDialogue += OnTalkEnded;
        Plugin.Log.LogInfo($"Arena: hooked Swift's talk ({npc.GetType().Name})");
    }

    private static void OnTalkEnded() {
        var server = ArenaServerAddon.Instance;
        if (_asking || server is not { IsHosting: true } || server.IsOpen || !PlayerData.instance.SprintMasterExtraRaceWon) return;
        if (!BoxInstance()) {
            Plugin.Log.LogWarning("Arena: the game's yes/no box isn't loaded, can't ask");
            return;
        }
        _asking = true;
        HeroController.instance.RelinquishControl();
        var first = ArenaSettings.DefaultLayout();
        Ask("Open the arena?", () => AskLayout(first, first), Done, last: false);
    }

    // No moves to the next track; after every track has been offered once, the host can back out.
    private static void AskLayout(byte layout, byte first) =>
        Ask($"Fight on {ArenaRoom.Layouts[layout]}?",
            () => Ask("Play rounds? (No for free fight)",
                () => Open(layout, MatchStyle.Rounds),
                () => Open(layout, MatchStyle.Free), last: true),
            () => {
                var next = (byte) ((layout + 1) % ArenaRoom.Layouts.Length);
                if (next == first) Ask("Keep choosing a track?", () => AskLayout(first, first), Done, last: false);
                else AskLayout(next, first);
            },
            last: false);

    private static void Open(byte layout, MatchStyle style) {
        try {
            ArenaServerAddon.Instance?.Open(layout, style);
        } finally {
            Done();
        }
    }

    private static void Done() {
        _asking = false;
        // A chain that ends on a middle question never got the HUD back from the box, so bring it back here.
        if (_hudHidden && BoxInstance()) HudFsm(BoxInstance()).SendEventSafe("IN");
        _hudHidden = false;
        var hc = HeroController.SilentInstance;
        if (hc) hc!.RegainControl();
    }

    // Only the last box of the chain brings the HUD back, so it doesn't flash between questions.
    private static void Ask(string text, Action yes, Action no, bool last) {
        _hudHidden = !last;
        DialogueYesNoBox.Open(yes, no, last, text);
    }
}
