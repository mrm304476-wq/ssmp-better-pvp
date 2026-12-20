using System;
using System.Collections.Generic;
using System.IO;
using SSMP.Networking.Packet;
using Vector2 = SSMP.Math.Vector2;
using Vector3 = SSMP.Math.Vector3;

// Test-only IPacket backed by a MemoryStream, enough to round-trip the arena packets.
public class MemoryPacket : IPacket {
    private readonly MemoryStream _stream = new();
    private readonly BinaryWriter _w;
    private BinaryReader? _r;
    public MemoryPacket() => _w = new BinaryWriter(_stream);
    public MemoryPacket Rewind() { _stream.Position = 0; _r = new BinaryReader(_stream); return this; }
    public bool AtEnd => _stream.Position == _stream.Length;
    public void Write(byte value) => _w.Write(value);
    public void Write(ushort value) => _w.Write(value);
    public void Write(uint value) => _w.Write(value);
    public void Write(ulong value) => _w.Write(value);
    public void Write(sbyte value) => _w.Write(value);
    public void Write(short value) => _w.Write(value);
    public void Write(int value) => _w.Write(value);
    public void Write(long value) => _w.Write(value);
    public void Write(float value) => _w.Write(value);
    public void Write(double value) => _w.Write(value);
    public void Write(bool value) => _w.Write(value);
    public void Write(string value) => _w.Write(value);
    public void Write(Vector2 value) { _w.Write(value.X); _w.Write(value.Y); }
    public void Write(Vector3 value) => throw new NotSupportedException();
    public void Write(byte[] values) => _w.Write(values);
    public byte ReadByte() => _r!.ReadByte();
    public ushort ReadUShort() => _r!.ReadUInt16();
    public uint ReadUInt() => _r!.ReadUInt32();
    public ulong ReadULong() => _r!.ReadUInt64();
    public sbyte ReadSByte() => _r!.ReadSByte();
    public short ReadShort() => _r!.ReadInt16();
    public int ReadInt() => _r!.ReadInt32();
    public long ReadLong() => _r!.ReadInt64();
    public float ReadFloat() => _r!.ReadSingle();
    public double ReadDouble() => _r!.ReadDouble();
    public bool ReadBool() => _r!.ReadBoolean();
    public string ReadString() => _r!.ReadString();
    public Vector2 ReadVector2() => new(_r!.ReadSingle(), _r.ReadSingle());
    public Vector3 ReadVector3() => throw new NotSupportedException();
    public byte[] ReadBytes(int length) => _r!.ReadBytes(length);
    public void WriteBitFlag<TEnum>(ISet<TEnum> set) where TEnum : Enum => throw new NotSupportedException();
    public ISet<TEnum> ReadBitFlag<TEnum>() where TEnum : Enum => throw new NotSupportedException();
}
