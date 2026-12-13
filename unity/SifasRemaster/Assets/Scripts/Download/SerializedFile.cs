// Unity SerializedFile (format 17 = Unity 2018.4; 17..20 parse the same way here): header, metadata (target platform,
// types with type trees, object table) and object data. Writing keeps the metadata bytes and only rewrites the target
// platform, the object table offsets/sizes and the data area (objects re-laid out, 8-byte aligned).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SifasDownload
{
    public class TypeTreeNode
    {
        public int Version, Level, TypeFlags, ByteSize, Index, MetaFlag;
        public string Type, Name;
        public readonly List<TypeTreeNode> Children = new List<TypeTreeNode>();
        public bool Align { get { return (MetaFlag & 0x4000) != 0; } }
        public override string ToString() { return Type + " " + Name; }
    }

    public class SerializedType
    {
        public int ClassId;
        public short ScriptTypeIndex = -1;
        public TypeTreeNode Root;
    }

    public class ObjectInfo
    {
        public long PathId;
        public long ByteStart;
        public uint ByteSize;
        public int TypeId;
        public SerializedType Type;
        public int TablePos;          // file position of this entry's byteStart field
        public byte[] NewData;        // replacement data (null = unchanged)
        public int ClassId { get { return Type.ClassId; } }
    }

    public class SerializedFile
    {
        public const int ClassTexture2D = 28, ClassShader = 48, ClassCubemap = 89, ClassMonoBehaviour = 114;

        public byte[] Raw;
        public uint Version, MetadataSize, FileSize, DataOffset;
        public bool BigEndian;
        public string UnityVersion;
        public int TargetPlatform;
        int targetPlatformPos = -1;
        public bool EnableTypeTree;
        public readonly List<SerializedType> Types = new List<SerializedType>();
        public readonly List<ObjectInfo> Objects = new List<ObjectInfo>();

        public static bool Looks(byte[] b)
        {
            if (b.Length < 20) return false;
            var r = new BeReader(b);
            uint ms = r.U32(), fs = r.U32(), ver = r.U32(), off = r.U32();
            return ver >= 9 && ver < 100 && fs == b.Length && off <= fs && ms < fs;
        }

        public static SerializedFile Read(byte[] b)
        {
            var sf = new SerializedFile { Raw = b };
            var h = new BeReader(b);
            sf.MetadataSize = h.U32(); sf.FileSize = h.U32(); sf.Version = h.U32(); sf.DataOffset = h.U32();
            if (sf.Version < 17 || sf.Version > 20) throw new NotSupportedException("SerializedFile version " + sf.Version);
            sf.BigEndian = h.U8() != 0;
            var r = new EndianReader(b, 20, sf.BigEndian);
            sf.UnityVersion = r.CString();
            sf.targetPlatformPos = r.Pos;
            sf.TargetPlatform = r.I32();
            sf.EnableTypeTree = r.U8() != 0;
            int typeCount = r.I32();
            for (int i = 0; i < typeCount; i++)
            {
                var t = new SerializedType { ClassId = r.I32() };
                if (sf.Version >= 16) r.U8();                  // isStrippedType
                if (sf.Version >= 17) t.ScriptTypeIndex = r.I16();
                if ((sf.Version < 16 && t.ClassId < 0) || (sf.Version >= 16 && t.ClassId == ClassMonoBehaviour)) r.Pos += 16;   // script id
                r.Pos += 16;                                    // old type hash
                if (sf.EnableTypeTree) t.Root = ReadTypeTree(r, sf.Version);
                if (sf.Version >= 21) throw new NotSupportedException("type dependencies (v21)");
                sf.Types.Add(t);
            }
            int objCount = r.I32();
            for (int i = 0; i < objCount; i++)
            {
                r.Pos = (r.Pos + 3) & ~3;
                var o = new ObjectInfo { PathId = r.I64(), TablePos = r.Pos };
                o.ByteStart = r.U32();
                o.ByteSize = r.U32();
                o.TypeId = r.I32();
                o.Type = sf.Types[o.TypeId];
                sf.Objects.Add(o);
            }
            return sf;
        }

        static TypeTreeNode ReadTypeTree(EndianReader r, uint version)
        {
            int nodeCount = r.I32(), strSize = r.I32();
            int nodeSize = version >= 19 ? 32 : 24;
            int nodesPos = r.Pos;
            int strPos = nodesPos + nodeCount * nodeSize;
            var flat = new List<TypeTreeNode>();
            for (int i = 0; i < nodeCount; i++)
            {
                r.Pos = nodesPos + i * nodeSize;
                var n = new TypeTreeNode { Version = r.U16(), Level = r.U8(), TypeFlags = r.U8() };
                uint typeOff = r.U32(), nameOff = r.U32();
                n.ByteSize = r.I32(); n.Index = r.I32(); n.MetaFlag = r.I32();
                n.Type = Str(r.B, strPos, strSize, typeOff); n.Name = Str(r.B, strPos, strSize, nameOff);
                flat.Add(n);
            }
            r.Pos = strPos + strSize;
            var stack = new Stack<TypeTreeNode>();
            TypeTreeNode root = null;
            foreach (var n in flat)
            {
                while (stack.Count > 0 && stack.Peek().Level >= n.Level) stack.Pop();
                if (stack.Count == 0) root = n; else stack.Peek().Children.Add(n);
                stack.Push(n);
            }
            return root;
        }

        static string Str(byte[] b, int strPos, int strSize, uint off)
        {
            if ((off & 0x80000000) != 0)
            {
                string s;
                return UnityCommonStrings.ByOffset.TryGetValue(off & 0x7FFFFFFF, out s) ? s : "unknown_" + (off & 0x7FFFFFFF);
            }
            int p = strPos + (int)off, e = p;
            while (b[e] != 0) e++;
            return Encoding.UTF8.GetString(b, p, e - p);
        }

        public byte[] ObjectData(ObjectInfo o)
        {
            if (o.NewData != null) return o.NewData;
            var d = new byte[o.ByteSize];
            Buffer.BlockCopy(Raw, (int)(DataOffset + o.ByteStart), d, 0, (int)o.ByteSize);
            return d;
        }

        /// <summary>Serialized file with the new target platform and any replaced objects.</summary>
        public byte[] Write(int targetPlatform)
        {
            bool relayout = false;
            foreach (var o in Objects) if (o.NewData != null) { relayout = true; break; }
            byte[] outb;
            if (!relayout)
            {
                outb = (byte[])Raw.Clone();
            }
            else
            {
                var order = new List<ObjectInfo>(Objects);
                order.Sort((a, b) => a.ByteStart.CompareTo(b.ByteStart));
                var data = new MemoryStream();
                var starts = new Dictionary<ObjectInfo, long>();
                foreach (var o in order)
                {
                    while (data.Length % 8 != 0) data.WriteByte(0);
                    starts[o] = data.Length;
                    var d = ObjectData(o);
                    data.Write(d, 0, d.Length);
                }
                outb = new byte[DataOffset + data.Length];
                Buffer.BlockCopy(Raw, 0, outb, 0, (int)DataOffset);
                Buffer.BlockCopy(data.ToArray(), 0, outb, (int)DataOffset, (int)data.Length);
                foreach (var o in Objects)
                {
                    PutU32(outb, o.TablePos, (uint)starts[o], BigEndian);
                    PutU32(outb, o.TablePos + 4, (uint)ObjectData(o).Length, BigEndian);
                }
                PutU32(outb, 4, (uint)outb.Length, true);   // header file size (big endian)
            }
            PutU32(outb, targetPlatformPos, (uint)targetPlatform, BigEndian);
            return outb;
        }

        static void PutU32(byte[] b, int pos, uint v, bool be)
        {
            if (be) { b[pos] = (byte)(v >> 24); b[pos + 1] = (byte)(v >> 16); b[pos + 2] = (byte)(v >> 8); b[pos + 3] = (byte)v; }
            else { b[pos] = (byte)v; b[pos + 1] = (byte)(v >> 8); b[pos + 2] = (byte)(v >> 16); b[pos + 3] = (byte)(v >> 24); }
        }
    }

    public class EndianReader
    {
        public readonly byte[] B; public int Pos; public readonly bool Big;
        public EndianReader(byte[] b, int pos, bool big) { B = b; Pos = pos; Big = big; }
        public byte U8() { return B[Pos++]; }
        public ushort U16() { Pos += 2; return Big ? (ushort)((B[Pos - 2] << 8) | B[Pos - 1]) : (ushort)(B[Pos - 2] | (B[Pos - 1] << 8)); }
        public short I16() { return (short)U16(); }
        public uint U32()
        {
            Pos += 4;
            return Big ? (uint)((B[Pos - 4] << 24) | (B[Pos - 3] << 16) | (B[Pos - 2] << 8) | B[Pos - 1])
                       : (uint)(B[Pos - 4] | (B[Pos - 3] << 8) | (B[Pos - 2] << 16) | (B[Pos - 1] << 24));
        }
        public int I32() { return (int)U32(); }
        public long I64() { if (Big) { long hi = U32(); return (hi << 32) | U32(); } long lo = U32(); long h2 = U32(); return (h2 << 32) | lo; }
        public string CString() { int s = Pos; while (B[Pos] != 0) Pos++; Pos++; return Encoding.UTF8.GetString(B, s, Pos - 1 - s); }
    }
}
