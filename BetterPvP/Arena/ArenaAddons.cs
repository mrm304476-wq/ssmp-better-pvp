using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using SSMP.Api.Client;
using SSMP.Api.Client.Networking;
using SSMP.Api.Server;
using SSMP.Api.Server.Networking;
using UnityEngine;

namespace BetterPvP.Arena;

// The host's arena settings. Plugin binds these to the config (Task 7); the server sends them to everyone.
public static class ArenaSettings {
    public static Func<int> RoundsToWin = () => 3;
    public static Func<float> CountdownSeconds = () => 3f;
    public static Func<bool> MiddleSection = () => false;
    public static Func<byte> DefaultLayout = () => 0;
    public static Func<(float Knockback, float Stun, float Invuln, bool Freeze)> HitFeel = () => (0.35f, 0.5f, 0.4f, false);
}

// Runs queued work and the match clock on Unity's main thread; SSMP's server events arrive on a network thread.
public class ArenaRunner : MonoBehaviour {
    private static readonly ConcurrentQueue<Action> Queue = new();
    public static void Post(Action action) => Queue.Enqueue(action);

    private void Update() {
        while (Queue.TryDequeue(out var action)) {
            try { action(); } catch (Exception e) { Plugin.Log.LogError($"Arena: {e}"); }
        }
        Step("match", () => ArenaServerAddon.Instance?.Tick(Time.unscaledDeltaTime));
        Step("room", ArenaRoom.Update);
        Step("swift", ArenaSwift.Update);
        Step("player", ArenaPlayer.Update);
        Step("hud", ArenaHud.Update);
        Step("tools", ToolSync.Update);
    }

    // One broken part logs once instead of every frame, and the other parts keep running.
    private static readonly HashSet<string> Failed = new();
    private static void Step(string name, Action step) {
        try {
            step();
        } catch (Exception e) {
            if (Failed.Add(name)) Plugin.Log.LogError($"Arena {name}: {e}");
        }
    }

    private void Awake() => UnityEngine.SceneManagement.SceneManager.activeSceneChanged += (_, _) => ArenaRoom.OnSceneChanged();
}

public class ArenaServerAddon : ServerAddon {
    public const string ArenaScene = "Sprintmaster_Cave";
    public static ArenaServerAddon? Instance { get; private set; }

    // Only the host's own game can know this, which is how the server learns which player is the host.
    internal readonly uint Token = NewToken();
    private int _roundsToWin;

    private static uint NewToken() {
        var bytes = new byte[4];
        using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        return Math.Max(1u, BitConverter.ToUInt32(bytes, 0)); // 0 means "not the host"
    }

    private IServerAddonNetworkSender<ArenaPacketId> _sender = null!;
    private readonly Dictionary<ushort, string> _localNames = new(); // the test dummy
    private ArenaMatch? _match;
    private byte _layout;
    private ushort? _hostId;

    public ArenaServerAddon() => Instance = this;

    public override uint ApiVersion => 1;
    protected override string Name => "BetterPvP";
    protected override string Version => Plugin.Version;
    public override bool NeedsNetwork => true;

    public bool IsHosting => ServerApi?.NetServer.IsStarted == true;
    public bool IsOpen => _match != null;
    public ushort? HostId => _hostId;
    public ArenaMatch? Match => _match;

    public override void Initialize(IServerApi api) {
        _sender = api.NetServer.GetNetworkSender<ArenaPacketId>(this);
        var receiver = api.NetServer.GetNetworkReceiver<ArenaPacketId>(this, id => id switch {
            ArenaPacketId.Knockout => new KnockoutPacket(),
            ArenaPacketId.Hello => new HelloPacket(),
            ArenaPacketId.Tools => new ToolsPacket(),
            ArenaPacketId.DirectHit => new DirectHitPacket(),
            _ => new ArenaStatePacket()
        });
        // Every player says hello once their handlers exist, so this is when they get the state (and the host's hit feel).
        receiver.RegisterPacketHandler<HelloPacket>(ArenaPacketId.Hello, (id, p) => ArenaRunner.Post(() => {
            if (p.Token == Token) _hostId = id;
            SendState(id);
        }));
        receiver.RegisterPacketHandler<KnockoutPacket>(ArenaPacketId.Knockout, (id, p) => ArenaRunner.Post(() =>
            _match?.ReportKnockout(id, ArenaIds.Decode(p.AttackerId))));

        receiver.RegisterPacketHandler<ToolsPacket>(ArenaPacketId.Tools, (id, p) => ArenaRunner.Post(() => RelayTools(id, p)));

        receiver.RegisterPacketHandler<DirectHitPacket>(ArenaPacketId.DirectHit, (id, p) => ArenaRunner.Post(() => {
            var server = ServerApi!.ServerManager;
            if (!IsHosting || !server.ServerSettings.IsPvpEnabled || server.GetPlayer(p.PlayerId) == null) return;
            _sender.SendSingleData(ArenaPacketId.DirectHit, new DirectHitPacket { PlayerId = id }, p.PlayerId);
        }));

        var server = api.ServerManager;
        server.PlayerEnterSceneEvent += p => {
            var scene = p.CurrentScene; // read now: the network thread may change it before the queued work runs
            ArenaRunner.Post(() => {
            if (scene != ArenaScene) return;
            _match?.Join(p.Id);
            SendState(p.Id); // late arrivals get the layout and score at once
            });
        };
        server.PlayerLeaveSceneEvent += p => ArenaRunner.Post(() => PlayerGone(p.Id));
        server.PlayerDisconnectEvent += p => ArenaRunner.Post(() => PlayerGone(p.Id));
        server.ServerShutdownEvent += () => ArenaRunner.Post(() => {
            _hostId = null;
            Close();
        });
    }

    // Everyone's latest tool objects travel together, so one player's update can't replace another's in the queue.
    private readonly Dictionary<ushort, ToolSender> _tools = new();

    private void RelayTools(ushort id, ToolsPacket packet) {
        if (!IsHosting || packet.Senders.Count != 1) return;
        var sender = packet.Senders[0];
        sender.Id = id; // never trust the id a client claims
        _tools[id] = sender;
        foreach (var gone in _tools.Keys.Where(k => ServerApi!.ServerManager.GetPlayer(k) == null).ToList()) _tools.Remove(gone);
        try {
            _sender.BroadcastSingleData(ArenaPacketId.Tools, new ToolsPacket { Senders = _tools.Values.ToList() });
        } catch (Exception e) {
            Plugin.Log.LogWarning($"Tool sync: not relayed: {e.Message}");
        }
    }

    public void Open(byte layout, MatchStyle style) {
        if (!IsHosting) return;
        Close();
        _layout = layout;
        _roundsToWin = Math.Max(1, Math.Min(20, ArenaSettings.RoundsToWin()));
        _match = new ArenaMatch(_roundsToWin, ArenaSettings.CountdownSeconds()) { Style = style };
        _match.Changed += Broadcast;
        foreach (var p in ServerApi!.ServerManager.Players.Where(p => p.CurrentScene == ArenaScene)) _match.Join(p.Id);
        foreach (var id in _localNames.Keys) _match.Join(id);
        Broadcast();
    }

    public void Close() {
        if (_match == null) return;
        _match.Changed -= Broadcast;
        _match = null;
        Broadcast();
    }

    // The test dummy lives only on the host's game, so the host adds it to the match directly.
    public void AddLocal(ushort id, string name) {
        _localNames[id] = name;
        _match?.Join(id);
    }

    public void RemoveLocal(ushort id) {
        _localNames.Remove(id);
        _match?.Leave(id);
    }

    public void ReportLocalKnockout(ushort victim, ushort? attacker) => _match?.ReportKnockout(victim, attacker);

    internal void Tick(float dt) => _match?.Tick(dt);

    private void PlayerGone(ushort id) {
        if (id == _hostId) Close(); // the arena only exists while the host is in the room
        else _match?.Leave(id);
    }

    // The server can stop between the check and the send, which throws; a lost update is fine, a crash loop isn't.
    private void Broadcast() {
        try {
            if (IsHosting) _sender.BroadcastSingleData(ArenaPacketId.State, BuildState());
        } catch (Exception e) {
            Plugin.Log.LogWarning($"Arena: state not sent: {e.Message}");
        }
    }

    private void SendState(ushort playerId) {
        try {
            if (IsHosting) _sender.SendSingleData(ArenaPacketId.State, BuildState(), playerId);
        } catch (Exception e) {
            Plugin.Log.LogWarning($"Arena: state not sent: {e.Message}");
        }
    }

    private ArenaStatePacket BuildState() {
        var feel = ArenaSettings.HitFeel();
        var state = new ArenaStatePacket {
            Open = _match != null, Layout = _layout, MiddleSection = ArenaSettings.MiddleSection(),
            Knockback = feel.Knockback, StunTime = feel.Stun, InvulnTime = feel.Invuln, HitFreeze = feel.Freeze
        };
        if (_match == null) return state;
        state.Style = _match.Style;
        state.RoundsToWin = (byte) _roundsToWin;
        state.Phase = _match.Phase;
        state.Round = (ushort) _match.Round;
        state.PhaseTimeLeft = _match.PhaseTimeLeft;
        state.WinnerId = ArenaIds.Encode(_match.Winner);
        foreach (var id in _match.Players) {
            state.Players.Add(new ArenaPlayerInfo {
                Id = id, Name = NameOf(id), Score = (byte) Math.Min(255, _match.Score(id)),
                Alive = _match.IsAlive(id), Side = (byte) _match.SpawnSide(id)
            });
        }
        return state;
    }

    private string NameOf(ushort id) =>
        _localNames.TryGetValue(id, out var local) ? local : ServerApi?.ServerManager.GetPlayer(id)?.Username ?? "?";
}

public class ArenaClientAddon : ClientAddon {
    public static ArenaClientAddon? Instance { get; private set; }

    private IClientAddonNetworkSender<ArenaPacketId> _sender = null!;
    private IClientApi _api = null!;

    public ArenaClientAddon() => Instance = this;

    public override uint ApiVersion => 1;
    protected override string Name => "BetterPvP";
    protected override string Version => Plugin.Version;
    public override bool NeedsNetwork => true;

    public ArenaStatePacket? State { get; private set; }
    public event Action<ArenaStatePacket?>? StateChanged;
    public bool IsConnected => _api?.NetClient.IsConnected == true;
    public IClientApi Api => _api;

    public override void Initialize(IClientApi api) {
        _api = api;
        _sender = api.NetClient.GetNetworkSender<ArenaPacketId>(this);
        var receiver = api.NetClient.GetNetworkReceiver<ArenaPacketId>(this, id => id switch {
            ArenaPacketId.Knockout => new KnockoutPacket(),
            ArenaPacketId.Hello => new HelloPacket(),
            ArenaPacketId.Tools => new ToolsPacket(),
            ArenaPacketId.DirectHit => new DirectHitPacket(),
            _ => new ArenaStatePacket()
        });
        receiver.RegisterPacketHandler<ArenaStatePacket>(ArenaPacketId.State, p => ArenaRunner.Post(() => SetState(p)));
        receiver.RegisterPacketHandler<ToolsPacket>(ArenaPacketId.Tools, p => ArenaRunner.Post(() => ToolSync.Receive(p)));
        receiver.RegisterPacketHandler<DirectHitPacket>(ArenaPacketId.DirectHit, p => ArenaRunner.Post(() => PlayerBody.TakeDirectHit(p.PlayerId)));

        api.ClientManager.ConnectEvent += () => ArenaRunner.Post(() => {
            var server = ArenaServerAddon.Instance;
            _sender.SendSingleData(ArenaPacketId.Hello, new HelloPacket { Token = server is { IsHosting: true } ? server.Token : 0 });
        });
        api.ClientManager.DisconnectEvent += () => ArenaRunner.Post(() => SetState(null));
    }

    public void SendKnockout(ushort? attackerId) {
        if (IsConnected) _sender.SendSingleData(ArenaPacketId.Knockout, new KnockoutPacket { AttackerId = ArenaIds.Encode(attackerId) });
    }

    internal void SendDirectHit(ushort targetId) {
        if (IsConnected) _sender.SendSingleData(ArenaPacketId.DirectHit, new DirectHitPacket { PlayerId = targetId });
    }

    internal void SendTools(List<ToolObject> objects) {
        if (IsConnected) _sender.SendSingleData(ArenaPacketId.Tools, new ToolsPacket { Senders = { new ToolSender { Objects = objects } } });
    }

    private void SetState(ArenaStatePacket? state) {
        State = state;
        StateChanged?.Invoke(state);
    }
}
