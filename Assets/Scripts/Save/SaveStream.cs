using System;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Writes a save in a little-endian binary form. Floats and doubles are stored bit for bit,
/// so a loaded state is the saved one exactly; text formats round unless every value is
/// printed with round-trip precision.
/// </summary>
public sealed class SaveWriter : IDisposable
{
    readonly BinaryWriter writer;

    public SaveWriter(Stream stream) => writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

    public void Write(bool v) => writer.Write(v);
    public void Write(int v) => writer.Write(v);
    public void Write(long v) => writer.Write(v);
    public void Write(ulong v) => writer.Write(v);
    public void Write(float v) => writer.Write(v);
    public void Write(double v) => writer.Write(v);
    public void Write(string v)
    {
        writer.Write(v != null);
        if (v != null)
            writer.Write(v);
    }

    public void Write(Vector3 v)
    {
        writer.Write(v.x);
        writer.Write(v.y);
        writer.Write(v.z);
    }

    public void Write(Quaternion q)
    {
        writer.Write(q.x);
        writer.Write(q.y);
        writer.Write(q.z);
        writer.Write(q.w);
    }

    public void Write(Vector3D v)
    {
        writer.Write(v.x);
        writer.Write(v.y);
        writer.Write(v.z);
    }

    public void Write(QuaternionD q)
    {
        writer.Write(q.x);
        writer.Write(q.y);
        writer.Write(q.z);
        writer.Write(q.w);
    }

    /// <summary>
    /// A length-prefixed block: a reader that does not know it, or an older version of it,
    /// can skip it whole.
    /// </summary>
    public void Block(Action<SaveWriter> body)
    {
        using var buffer = new MemoryStream();
        using (var inner = new SaveWriter(buffer))
            body(inner);
        writer.Write((int)buffer.Length);
        writer.Write(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>Write <paramref name="bytes"/> as a block, as read by <see cref="SaveReader.ReadBlockBytes"/>.</summary>
    public void WriteBlock(byte[] bytes)
    {
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    public void Dispose() => writer.Dispose();
}

/// <summary>Reads what <see cref="SaveWriter"/> wrote.</summary>
public sealed class SaveReader : IDisposable
{
    readonly BinaryReader reader;

    public SaveReader(Stream stream) => reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

    /// <summary>
    /// The state version of the <see cref="ISaveable"/> block being read: what its component's
    /// <see cref="ISaveable.StateVersion"/> was when the save was written. 1 elsewhere.
    /// </summary>
    public int StateVersion { get; set; } = 1;

    /// <summary>True when the whole stream has been read.</summary>
    public bool AtEnd => reader.BaseStream.Position >= reader.BaseStream.Length;

    public bool ReadBool() => reader.ReadBoolean();
    public int ReadInt() => reader.ReadInt32();
    public long ReadLong() => reader.ReadInt64();
    public ulong ReadULong() => reader.ReadUInt64();
    public float ReadFloat() => reader.ReadSingle();
    public double ReadDouble() => reader.ReadDouble();
    public string ReadString() => reader.ReadBoolean() ? reader.ReadString() : null;
    public Vector3 ReadVector3() => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
    public Quaternion ReadQuaternion() => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
    public Vector3D ReadVector3D() => new(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());
    public QuaternionD ReadQuaternionD() => new(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());

    /// <summary>Read a block written by <see cref="SaveWriter.Block"/> with its own reader.</summary>
    public void Block(Action<SaveReader> body)
    {
        Open(ReadBlockBytes(), body);
    }

    /// <summary>The bytes of a block, to read later with <see cref="SaveReader.Open"/>.</summary>
    public byte[] ReadBlockBytes()
    {
        int length = reader.ReadInt32();
        if (length < 0)
            throw new InvalidDataException("negative save block length");
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
            throw new EndOfStreamException("save block cut short");
        return bytes;
    }

    /// <summary>Read <paramref name="bytes"/> (a block) with <paramref name="body"/>.</summary>
    public static void Open(byte[] bytes, Action<SaveReader> body, int stateVersion = 1)
    {
        using var buffer = new MemoryStream(bytes, false);
        using var inner = new SaveReader(buffer) { StateVersion = stateVersion };
        body(inner);
    }

    /// <summary>Skip a block without reading it.</summary>
    public void SkipBlock()
    {
        int length = reader.ReadInt32();
        reader.BaseStream.Seek(length, SeekOrigin.Current);
    }

    public void Dispose() => reader.Dispose();
}
