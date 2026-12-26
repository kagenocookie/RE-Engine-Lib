using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using ReeLib.Common;

namespace ReeLib.Jcns22;

// Keep the original records and all unparsed sections intact. Offsets in JCNS
// are absolute, so edited tables can be appended without moving other data.
public abstract class Record
{
    internal byte[] Raw;
    protected Record(int size) { Raw = new byte[size]; }
    internal Record(byte[] raw) { Raw = raw; }
    protected uint U32(int p) => BinaryPrimitives.ReadUInt32LittleEndian(Raw.AsSpan(p));
    protected void U32(int p, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(Raw.AsSpan(p), v);
    protected float F32(int p) => BitConverter.UInt32BitsToSingle(U32(p));
    protected void F32(int p, float v) => U32(p, BitConverter.SingleToUInt32Bits(v));
    protected Vector4 V4(int p) => new(F32(p), F32(p+4), F32(p+8), F32(p+12));
    protected void V4(int p, Vector4 v) { F32(p,v.X); F32(p+4,v.Y); F32(p+8,v.Z); F32(p+12,v.W); }
}

public class ConstraintSource22 : Record
{
    public ConstraintSource22() : base(72) { }
    internal ConstraintSource22(byte[] raw) : base(raw) { }
    private string name = "";
    public string Name { get => name; set { name = value; Hash = MurMur3HashUtils.GetHash(value); } }
    internal void LoadName(string value) => name = OriginalName = value;
    internal string? OriginalName;
    public uint Hash { get => U32(16); set => U32(16, value); }
    public byte UpdateTiming { get => Raw[24]; set => Raw[24] = value; }
    public byte Transformation { get => Raw[25]; set => Raw[25] = value; }
    public byte Axis { get => Raw[26]; set => Raw[26] = value; }
    public float FromMin { get => F32(32); set => F32(32,value); }
    public float FromMid { get => F32(36); set => F32(36,value); }
    public float FromMax { get => F32(40); set => F32(40,value); }
    public float ToMin { get => F32(44); set => F32(44,value); }
    public float ToMid { get => F32(48); set => F32(48,value); }
    public float ToMax { get => F32(52); set => F32(52,value); }
    public Vector4 Extra { get => V4(56); set => V4(56,value); }
    public override string ToString() => Name;
}

public class Constraint22 : Record
{
    public Constraint22() : base(80) { Raw[43] = 1; V4(48, new Vector4(0,0,0,1)); }
    internal Constraint22(byte[] raw) : base(raw) { }
    private string name = "";
    private string? property;
    public string Name { get => name; set { name = value; Hash = MurMur3HashUtils.GetHash(value); } }
    public string? Property { get => property; set { property = value; PropertyHash = value == null ? 0 : MurMur3HashUtils.GetHash(value); } }
    internal void LoadNames(string value, string? prop) { name = OriginalName = value; property = OriginalProperty = prop; }
    internal string? OriginalName, OriginalProperty;
    public uint Hash { get => U32(32); set => U32(32,value); }
    public uint PropertyHash { get => U32(36); set => U32(36,value); }
    public byte Flags { get => Raw[42]; set => Raw[42] = value; }
    public byte Transformation { get => Raw[43]; set => Raw[43] = value; }
    public byte Axis { get => Raw[45]; set => Raw[45] = value; }
    public Vector4 Transform { get => V4(48); set => V4(48,value); }
    public List<ConstraintSource22> Sources = new();
    public override string ToString() => Name;
}

public class ConeDriver22 : Record
{
    internal int OriginalIndex = -1;
    public ConeDriver22() : base(80) { }
    internal ConeDriver22(byte[] raw) : base(raw) { }
    private string name = "", joint = "", parentJoint = "";
    public string Name { get => name; set { name = value; NameHash = MurMur3HashUtils.GetHash(value); } }
    public string Joint { get => joint; set { joint = value; JointHash = MurMur3HashUtils.GetHash(value); } }
    public string ParentJoint { get => parentJoint; set { parentJoint = value; ParentHash = MurMur3HashUtils.GetHash(value); } }
    internal void LoadNames(string n, string j, string p) {
        name = OriginalName = n; joint = OriginalJoint = j; parentJoint = OriginalParent = p;
    }
    internal string? OriginalName, OriginalJoint, OriginalParent;
    public uint NameHash { get => U32(56); set => U32(56,value); }
    public uint JointHash { get => U32(60); set => U32(60,value); }
    public uint ParentHash { get => U32(64); set => U32(64,value); }
    public float Angle { get => F32(68); set => F32(68,value); }
    public Vector4 Direction { get => V4(24); set => V4(24,value); }
    public Vector4 Translation { get => V4(40); set => V4(40,value); }
    public override string ToString() => Name;
}

public class Jcns22Data
{
    private byte[] original = [];
    private byte[] snapshot = [];
    private int infoOffset;
    public List<Constraint22> Constraints = new();
    public List<ConeDriver22> ConeDrivers = new();

    private static long I64(byte[] b, int p) => BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(p));
    private static ushort U16(byte[] b, int p) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(p));
    private static int Offset(byte[] b, long p, int length) {
        if (p < 0 || p > b.Length - (long)length) throw new InvalidDataException($"Invalid JCNS offset {p:X} (length {length}, file {b.Length})");
        return (int)p;
    }
    private static byte[] Slice(byte[] b, long p, int len) => b.AsSpan(Offset(b,p,len),len).ToArray();
    private static string? Str(byte[] b, long p) {
        if (p == 0) return null;
        int start = Offset(b,p,2), end = start;
        while (end <= b.Length-2 && (b[end] != 0 || b[end+1] != 0)) end += 2;
        if (end > b.Length-2) throw new InvalidDataException("Unterminated JCNS string");
        return Encoding.Unicode.GetString(b,start,end-start);
    }
    public static Jcns22Data Read(FileHandler h) {
        h.Seek(0);
        var b = new byte[checked((int)h.FileSize())];
        h.Stream.ReadExactly(b);
        if (b.Length < 48 || BinaryPrimitives.ReadUInt32LittleEndian(b) != 22 ||
            BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4)) != JcnsFile.Magic)
            throw new InvalidDataException("Invalid JCNS version 22");
        int jcnsEntry = Offset(b,I64(b,32),16);
        var d = new Jcns22Data { original = b, infoOffset = Offset(b,I64(b,jcnsEntry),96) };
        int t = d.infoOffset;
        long cones = I64(b,t), constraints = I64(b,t+8);
        int nc = U16(b,t+80), nk = U16(b,t+82);
        for (int i=0; i<nc; i++) {
            var raw = Slice(b, cones + 80L*i,80);
            var c = new ConeDriver22(raw) { OriginalIndex = i };
            c.LoadNames(Str(b,I64(raw,0)) ?? "",Str(b,I64(raw,8)) ?? "",Str(b,I64(raw,16)) ?? "");
            d.ConeDrivers.Add(c);
        }
        for (int i=0; i<nk; i++) {
            var raw = Slice(b,constraints + 80L*i,80);
            var c = new Constraint22(raw);
            c.LoadNames(Str(b,I64(raw,16)) ?? "",Str(b,I64(raw,24)));
            long sources = I64(raw,8);
            for (int j=0; j<raw[41]; j++) {
                var sraw = Slice(b,sources+72L*j,72);
                var s = new ConstraintSource22(sraw);
                s.LoadName(Str(b,I64(sraw,8)) ?? "");
                c.Sources.Add(s);
            }
            d.Constraints.Add(c);
        }
        d.snapshot = d.Snapshot();
        return d;
    }

    private byte[] Snapshot() => JsonSerializer.SerializeToUtf8Bytes(
        new { Constraints, ConeDrivers }, new JsonSerializerOptions { IncludeFields = true });

    public byte[] Write() {
        if (Snapshot().AsSpan().SequenceEqual(snapshot)) return (byte[])original.Clone();
        if (Constraints.Count > ushort.MaxValue || ConeDrivers.Count > ushort.MaxValue ||
            Constraints.Any(c => c.Sources.Count > byte.MaxValue))
            throw new InvalidDataException("JCNS count exceeds format limit");
        using var stream = new MemoryStream();
        stream.Write(original);
        void Align() { while ((stream.Position & 15) != 0) stream.WriteByte(0); }
        long AddString(string? s) {
            if (s == null) return 0;
            if (s.Contains('\0')) throw new InvalidDataException("Embedded null in JCNS name");
            if ((stream.Position & 1) != 0) stream.WriteByte(0);
            long pos = stream.Position;
            stream.Write(Encoding.Unicode.GetBytes(s + "\0"));
            return pos;
        }
        static void Set64(byte[] b, int p, long v) => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(p),v);
        var coneRows = new List<byte[]>();
        var coneIndices = new Dictionary<int,int>();
        foreach (var c in ConeDrivers) {
            if (c.OriginalIndex >= 0) coneIndices[c.OriginalIndex] = coneRows.Count;
            var raw = (byte[])c.Raw.Clone();
            if (c.Name != c.OriginalName) Set64(raw,0,AddString(c.Name));
            if (c.Joint != c.OriginalJoint) Set64(raw,8,AddString(c.Joint));
            if (c.ParentJoint != c.OriginalParent) Set64(raw,16,AddString(c.ParentJoint));
            coneRows.Add(raw);
        }
        var rows = new List<byte[]>();
        foreach (var c in Constraints) {
            var raw = (byte[])c.Raw.Clone();
            if (raw[40] > 0) {
                var drivers = new byte[raw[40] * 8];
                for (int j=0; j<raw[40]; j++) {
                    int p = Offset(original,I64(raw,0)+8L*j,8);
                    original.AsSpan(p,8).CopyTo(drivers.AsSpan(j*8));
                    int oldIndex = BinaryPrimitives.ReadUInt16LittleEndian(drivers.AsSpan(j*8+5));
                    if (oldIndex == 255) continue;
                    if (!coneIndices.TryGetValue(oldIndex,out int newIndex))
                        throw new InvalidDataException("A constraint references a removed cone driver.");
                    BinaryPrimitives.WriteUInt16LittleEndian(drivers.AsSpan(j*8+5),(ushort)newIndex);
                }
                Align();
                Set64(raw,0,stream.Position);
                stream.Write(drivers);
            }
            if (c.Name != c.OriginalName) {
                Set64(raw,16,AddString(c.Name));
            }
            if (c.Property != c.OriginalProperty) {
                Set64(raw,24,AddString(c.Property));
            }
            var sourceRows = new List<byte[]>();
            foreach (var s in c.Sources) {
                var sr = (byte[])s.Raw.Clone();
                if (s.Name != s.OriginalName) {
                    Set64(sr,8,AddString(s.Name));
                }
                sourceRows.Add(sr);
            }
            Align();
            Set64(raw,8,sourceRows.Count == 0 ? 0 : stream.Position);
            raw[41] = (byte)sourceRows.Count;
            foreach (var sr in sourceRows) stream.Write(sr);
            rows.Add(raw);
        }
        Align(); long coneOffset = stream.Position;
        foreach (var r in coneRows) stream.Write(r);
        Align(); long constraintOffset = stream.Position;
        foreach (var r in rows) stream.Write(r);
        var result = stream.ToArray();
        // Rebuild the output target table from the edited outputs and drivers.
        int deps = U16(result,infoOffset+84);
        long depTable = I64(result,infoOffset+72);
        var oldInfo = new Dictionary<uint,byte[]>();
        for (int i=0; i<deps; i++) {
            int entry = Offset(result,depTable+16L*i,16);
            long pos = I64(result,entry);
            if (pos != 0) {
                uint target = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(Offset(result,pos,4)));
                oldInfo.TryAdd(target,result.AsSpan(entry,16).ToArray());
            }
        }
        var targets = new Dictionary<uint,List<uint>>();
        for (int i=0; i<rows.Count; i++) {
            var row = rows[i];
            uint target = BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(32));
            if (row[43] is >= 7 and <= 10 && Constraints[i].Property != null)
                target = MurMur3HashUtils.GetHash(Constraints[i].Name + "." + Constraints[i].Property);
            if (!targets.TryGetValue(target,out var drivers)) targets[target] = drivers = new();
            for (int j=0; j<row[40]; j++) {
                int p = Offset(result,I64(row,0)+8L*j,8);
                int index = BinaryPrimitives.ReadUInt16LittleEndian(result.AsSpan(p+5));
                if (index >= coneRows.Count) continue;
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(coneRows[index].AsSpan(60));
                if (!drivers.Contains(id)) drivers.Add(id);
            }
            for (int j=0; j<row[41]; j++) {
                // Source IDs are read from the newly written source table.
                int p = Offset(result,I64(row,8)+72L*j,72);
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(p+16));
                if (!drivers.Contains(id)) drivers.Add(id);
            }
        }
        if (targets.Count > ushort.MaxValue || targets.Values.Any(x => x.Count > 255))
            throw new InvalidDataException("JCNS target table exceeds format limit");
        stream.Position = stream.Length;
        foreach (var pair in targets) {
            Align();
            using var w = new BinaryWriter(stream,Encoding.Unicode,true);
            w.Write(pair.Key);
            foreach (uint id in pair.Value) w.Write(id);
        }
        Align();
        long targetTable = stream.Position;
        using (var w = new BinaryWriter(stream,Encoding.Unicode,true)) {
            // Each target hash list was aligned to 16 bytes.
            long pos = result.Length;
            foreach (var pair in targets) {
                pos = (pos + 15) & ~15L;
                var entry = oldInfo.GetValueOrDefault(pair.Key) ?? new byte[16];
                Set64(entry,0,pos);
                entry[8] = (byte)pair.Value.Count;
                w.Write(entry);
                pos += 4L * (pair.Value.Count+1);
            }
        }
        result = stream.ToArray();
        Set64(result,infoOffset,coneRows.Count == 0 ? 0 : coneOffset);
        Set64(result,infoOffset+8,rows.Count == 0 ? 0 : constraintOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(infoOffset+80),(ushort)coneRows.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(infoOffset+82),(ushort)rows.Count);
        Set64(result,infoOffset+72,targets.Count == 0 ? 0 : targetTable);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(infoOffset+84),(ushort)targets.Count);
        return result;
    }
}
