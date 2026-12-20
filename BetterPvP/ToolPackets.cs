using System.Collections.Generic;
using SSMP.Networking.Packet;

namespace BetterPvP;

// One live damaging tool object: which object it is, which part of it hurts, and where it is.
public struct ToolObject {
    public int Key;
    public string Root, Path;
    public float X, Y, Angle, ScaleX, ScaleY;
}

public class ToolSender {
    public ushort Id;
    public List<ToolObject> Objects = new();
}

// A full snapshot, so a lost or replaced packet is corrected by the next one.
// Players send only their own entry; the server sends everyone's together.
public class ToolsPacket : IPacketData {
    public bool IsReliable => false;
    public bool DropReliableDataIfNewerExists => true;
    public List<ToolSender> Senders = new();

    public void WriteData(IPacket packet) {
        packet.Write((byte) Senders.Count);
        foreach (var s in Senders) {
            packet.Write(s.Id);
            packet.Write((byte) s.Objects.Count);
            foreach (var o in s.Objects) {
                packet.Write(o.Key);
                packet.Write(o.Root ?? "");
                packet.Write(o.Path ?? "");
                packet.Write(o.X);
                packet.Write(o.Y);
                packet.Write(o.Angle);
                packet.Write(o.ScaleX);
                packet.Write(o.ScaleY);
            }
        }
    }

    public void ReadData(IPacket packet) {
        var senders = packet.ReadByte();
        Senders = new List<ToolSender>(senders);
        for (var i = 0; i < senders; i++) {
            var sender = new ToolSender { Id = packet.ReadUShort() };
            var count = packet.ReadByte();
            for (var j = 0; j < count; j++) {
                sender.Objects.Add(new ToolObject {
                    Key = packet.ReadInt(), Root = packet.ReadString(), Path = packet.ReadString(),
                    X = packet.ReadFloat(), Y = packet.ReadFloat(), Angle = packet.ReadFloat(),
                    ScaleX = packet.ReadFloat(), ScaleY = packet.ReadFloat()
                });
            }
            Senders.Add(sender);
        }
    }
}
