using BetterPvP;
using System;
using BetterPvP.Arena;

var failed = 0;
void Check(string name, bool ok) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}"); if (!ok) failed++; }
ArenaMatch Fighting(params ushort[] ids) {
    var m = new ArenaMatch(roundsToWin: 3, countdownSeconds: 3f);
    foreach (var id in ids) m.Join(id);
    m.Tick(3.01f);
    return m;
}

{
    var m = new ArenaMatch(3, 3f);
    m.Join(1); m.Join(2);
    Check("ArenaMatch_StartsCountdownWithTwoPlayers", m.Phase == Phase.Countdown && m.Round == 1);
}
{
    var m = Fighting(1, 2);
    var changed = m.ReportKnockout(2, 1);
    Check("ArenaMatch_KnockoutScoresAndEndsRound", changed && m.Score(1) == 1 && m.Phase == Phase.RoundOver);
}
{
    var m = Fighting(1, 2);
    for (var i = 0; i < 3; i++) {
        m.ReportKnockout(2, 1);
        if (i < 2) { m.Tick(2.01f); m.Tick(3.01f); }
    }
    var won = m.Winner == 1 && m.Phase == Phase.MatchOver;
    m.Tick(4.01f);
    Check("ArenaMatch_FirstToThreeWins", won && m.Score(1) == 0 && m.Phase == Phase.Countdown && m.Winner == null);
}
{
    var m = Fighting(1, 2);
    m.ReportKnockout(2, 1);
    m.ReportKnockout(1, 2);
    Check("ArenaMatch_SecondKnockoutSameRoundIgnored", m.Score(2) == 0 && m.Score(1) == 1);
}
{
    var m = Fighting(1, 2);
    m.Join(3);
    var waiting = !m.IsAlive(3);
    m.ReportKnockout(2, 1);
    m.Tick(2.01f);
    Check("ArenaMatch_LateJoinerWaitsForNextRound", waiting && m.Phase == Phase.Countdown && m.IsAlive(3));
}
{
    var m = Fighting(1, 2, 3);
    m.Leave(3);
    m.ReportKnockout(2, 1);
    var roundOver = m.Phase == Phase.RoundOver;
    m.Leave(2);
    Check("ArenaMatch_DisconnectLeavesOneStanding", roundOver && m.Phase == Phase.Idle && m.Score(1) == 1);
}
{
    var m = Fighting(1, 2);
    var threw = false;
    try { m.ReportKnockout(9, 1); m.ReportKnockout(2, 9); } catch { threw = true; }
    Check("ArenaMatch_UnknownPlayersIgnored", !threw && m.Score(1) == 0 && m.Score(2) == 0 && m.Phase == Phase.RoundOver);
}
{
    var m = Fighting(1, 2);
    m.ReportKnockout(2, null);
    Check("ArenaMatch_HazardKnockoutNoPoint", m.Score(1) == 0 && m.Phase == Phase.RoundOver);
}
{
    var m = new ArenaMatch(3, 3f);
    m.Join(1); m.Join(2); m.Join(3);
    Check("ArenaMatch_SpawnSidesAlternate", m.SpawnSide(1) == 0 && m.SpawnSide(2) == 1 && m.SpawnSide(3) == 0);
}
{
    var m = Fighting(1, 2);
    m.Style = MatchStyle.Free;
    var changed = m.ReportKnockout(2, 1);
    Check("ArenaMatch_FreeStyleNoScore", changed && m.Score(1) == 0 && m.IsAlive(2));
}
{
    var m = Fighting(1, 2);
    var count = 0;
    m.Changed += () => count++;
    m.ReportKnockout(2, 1);
    Check("ArenaMatch_ChangedRaised", count >= 1);
}

{
    var sent = new ArenaStatePacket {
        Open = true, Layout = 3, Style = MatchStyle.Rounds, RoundsToWin = 3, Phase = Phase.Fighting, Round = 7,
        PhaseTimeLeft = 1.5f, MiddleSection = true, Knockback = 0.35f, StunTime = 0.5f, InvulnTime = 0.4f, HitFreeze = false,
        WinnerId = 0,
        Players = {
            new ArenaPlayerInfo { Id = 1, Name = "MrMan", Score = 2, Alive = true, Side = 0 },
            new ArenaPlayerInfo { Id = 2, Name = "Friend", Score = 1, Alive = false, Side = 1 },
            new ArenaPlayerInfo { Id = 65000, Name = "DUMMY", Score = 0, Alive = true, Side = 0 }
        }
    };
    var buffer = new MemoryPacket();
    sent.WriteData(buffer);
    var got = new ArenaStatePacket();
    got.ReadData(buffer.Rewind());
    Check("ArenaPackets_StateRoundTrip", got.Open && got.Layout == 3 && got.Round == 7 && got.PhaseTimeLeft == 1.5f
        && got.MiddleSection && got.Knockback == 0.35f && got.Players.Count == 3 && got.Players[0].Name == "MrMan"
        && got.Players[1].Score == 1 && !got.Players[1].Alive && got.Players[1].Side == 1 && got.Players[2].Id == 65000
        && buffer.AtEnd);
}

{
    var m = Fighting(1, 2);
    var count = 0;
    m.Changed += () => count++;
    m.Style = MatchStyle.Free;
    Check("Fix_StyleChangeRaisesChanged", count >= 1);
}
{
    var m = Fighting(1, 2);
    for (var i = 0; i < 3; i++) { m.ReportKnockout(2, 1); if (i < 2) { m.Tick(2.01f); m.Tick(3.01f); } }
    m.Leave(1); // the winner leaves during MatchOver
    Check("Fix_WinnerClearedWhenWinnerLeaves", m.Winner == null && m.Phase == Phase.Idle);
}
{
    var m = Fighting(1, 2);
    for (var i = 0; i < 3; i++) { m.ReportKnockout(2, 1); if (i < 2) { m.Tick(2.01f); m.Tick(3.01f); } }
    m.Leave(2); // the loser leaves during MatchOver
    m.Join(3);
    Check("Fix_NoInstantWinAfterLoserLeaves", m.Score(1) == 0 && m.Phase == Phase.Countdown && m.Winner == null);
}
{
    var m = new ArenaMatch(3, 3f) { Style = MatchStyle.Free };
    m.Join(1); m.Leave(1);
    Check("Fix_FreeEmptyGoesIdle", m.Phase == Phase.Idle);
}
{
    var m = Fighting(1, 2);
    for (var i = 0; i < 3; i++) { m.ReportKnockout(2, 1); if (i < 2) { m.Tick(2.01f); m.Tick(3.01f); } }
    Check("Fix_NobodyAliveAtMatchOver", !m.IsAlive(1) && !m.IsAlive(2));
}
Check("Fix_PlayerIdSentinel", ArenaIds.Encode(null) == ArenaIds.None && ArenaIds.Decode(ArenaIds.Encode(0)) == 0
    && ArenaIds.Decode(ArenaIds.None) == null && ArenaIds.Encode(7) == 7);

{
    var sent = new ToolsPacket { Senders = {
        new ToolSender { Id = 1, Objects = { new ToolObject { Key = -5, Root = "Sting Shard", Path = "Damager", X = 1.5f, Y = -2f, Angle = 90f, ScaleX = -1f, ScaleY = 1f } } },
        new ToolSender { Id = 2 } } };
    var buffer = new MemoryPacket();
    sent.WriteData(buffer);
    var got = new ToolsPacket();
    got.ReadData(buffer.Rewind());
    var o = got.Senders[0].Objects[0];
    Check("ToolPackets_RoundTrip", got.Senders.Count == 2 && got.Senders[1].Id == 2 && got.Senders[1].Objects.Count == 0
        && o.Key == -5 && o.Root == "Sting Shard" && o.Path == "Damager" && o.X == 1.5f && o.Angle == 90f && o.ScaleX == -1f && buffer.AtEnd);
}

Console.WriteLine(failed == 0 ? "ALL PASS" : $"{failed} FAILED");
return failed == 0 ? 0 : 1;
