using System.Collections.Generic;
using SSMP.Networking.Packet;

namespace BetterPvP.Arena;

public enum ArenaPacketId : byte { State, Knockout, Hello, Tools, DirectHit }

// SSMP numbers players from 0 and the host is usually 0, so "no player" travels as ushort.MaxValue.
public static class ArenaIds {
    public const ushort None = ushort.MaxValue;
    public static ushort Encode(ushort? id) => id ?? None;
    public static ushort? Decode(ushort id) => id == None ? null : id;
}

public struct ArenaPlayerInfo {
    public ushort Id;
    public string Name;
    public byte Score;
    public bool Alive;
    public byte Side;
}

// Everything a player's game needs to show the arena. The host sends the whole thing on every change.
public class ArenaStatePacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => true;

    public bool Open;
    public byte Layout;
    public MatchStyle Style;
    public byte RoundsToWin;
    public Phase Phase;
    public ushort Round;
    public float PhaseTimeLeft;
    public bool MiddleSection;
    public float Knockback, StunTime, InvulnTime;
    public bool HitFreeze;
    public ushort WinnerId = ArenaIds.None;
    public List<ArenaPlayerInfo> Players = new();

    public void WriteData(IPacket packet) {
        packet.Write(Open);
        packet.Write(Layout);
        packet.Write((byte) Style);
        packet.Write(RoundsToWin);
        packet.Write((byte) Phase);
        packet.Write(Round);
        packet.Write(PhaseTimeLeft);
        packet.Write(MiddleSection);
        packet.Write(Knockback);
        packet.Write(StunTime);
        packet.Write(InvulnTime);
        packet.Write(HitFreeze);
        packet.Write(WinnerId);
        packet.Write((byte) Players.Count);
        foreach (var p in Players) {
            packet.Write(p.Id);
            packet.Write(p.Name ?? "");
            packet.Write(p.Score);
            packet.Write(p.Alive);
            packet.Write(p.Side);
        }
    }

    public void ReadData(IPacket packet) {
        Open = packet.ReadBool();
        Layout = packet.ReadByte();
        Style = (MatchStyle) packet.ReadByte();
        RoundsToWin = packet.ReadByte();
        Phase = (Phase) packet.ReadByte();
        Round = packet.ReadUShort();
        PhaseTimeLeft = packet.ReadFloat();
        MiddleSection = packet.ReadBool();
        Knockback = packet.ReadFloat();
        StunTime = packet.ReadFloat();
        InvulnTime = packet.ReadFloat();
        HitFreeze = packet.ReadBool();
        WinnerId = packet.ReadUShort();
        var count = packet.ReadByte();
        Players = new List<ArenaPlayerInfo>(count);
        for (var i = 0; i < count; i++) {
            Players.Add(new ArenaPlayerInfo {
                Id = packet.ReadUShort(), Name = packet.ReadString(), Score = packet.ReadByte(),
                Alive = packet.ReadBool(), Side = packet.ReadByte()
            });
        }
    }
}

// A player's game reporting that they were knocked out, and by whom (ArenaIds.None = no player).
public class KnockoutPacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;
    public ushort AttackerId = ArenaIds.None;
    public void WriteData(IPacket packet) => packet.Write(AttackerId);
    public void ReadData(IPacket packet) => AttackerId = packet.ReadUShort();
}

// A hit SSMP has no damage for (the Clawline). The attacker sends the target's id; the server passes on the attacker's.
public class DirectHitPacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;
    public ushort PlayerId;
    public void WriteData(IPacket packet) => packet.Write(PlayerId);
    public void ReadData(IPacket packet) => PlayerId = packet.ReadUShort();
}

// Sent by the host's own game with a token only the host's server knows, so the server learns the host's id.
public class HelloPacket : IPacketData {
    public bool IsReliable => true;
    public bool DropReliableDataIfNewerExists => false;
    public uint Token;
    public void WriteData(IPacket packet) => packet.Write(Token);
    public void ReadData(IPacket packet) => Token = packet.ReadUInt();
}
