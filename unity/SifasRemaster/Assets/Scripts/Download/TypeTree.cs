// Generic type-tree object reader/writer (same rules as UnityPy 1.10 TypeTreeHelper.read_value): structs ->
// Dictionary<string, object> (JsonObject keeps field order), vectors/maps -> List<object> (vector<UInt8> -> byte[]),
// TypelessData -> byte[], string -> string, primitives -> their .NET type. Align after a node with flag 0x4000
// (and after vector/map/string data when the Array child has it).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SifasDownload
{
    public static class TypeTree
    {
        public static object Read(TypeTreeNode root, byte[] data, bool bigEndian = false)
        {
            var r = new EndianReader(data, 0, bigEndian);
            var v = Value(root, r);
            if (r.Pos != data.Length) throw new InvalidDataException("type tree " + root.Type + ": read " + r.Pos + " of " + data.Length + " bytes");
            return v;
        }

        static bool IsArrayParent(TypeTreeNode n) { return n.Children.Count > 0 && n.Children[0].Type == "Array"; }

        static object Value(TypeTreeNode n, EndianReader r)
        {
            bool align = n.Align;
            object v;
            switch (n.Type)
            {
                case "SInt8": v = (sbyte)r.U8(); break;
                case "UInt8": case "char": v = r.U8(); break;
                case "short": case "SInt16": v = r.I16(); break;
                case "UInt16": case "unsigned short": v = r.U16(); break;
                case "int": case "SInt32": v = r.I32(); break;
                case "UInt32": case "unsigned int": case "Type*": v = r.U32(); break;
                case "long long": case "SInt64": v = r.I64(); break;
                case "UInt64": case "unsigned long long": case "FileSize": v = (ulong)r.I64(); break;
                case "float": v = BitConverter.ToSingle(BitConverter.GetBytes(r.U32()), 0); break;
                case "double": { long l = r.I64(); v = BitConverter.Int64BitsToDouble(l); break; }
                case "bool": v = r.U8() != 0; break;
                case "string":
                    {
                        int len = r.I32();
                        v = Encoding.UTF8.GetString(r.B, r.Pos, len); r.Pos += len;
                        r.Pos = (r.Pos + 3) & ~3;
                        break;
                    }
                case "TypelessData":
                    {
                        int len = r.I32();
                        var b = new byte[len]; Buffer.BlockCopy(r.B, r.Pos, b, 0, len); r.Pos += len;
                        v = b; break;
                    }
                default:
                    if (IsArrayParent(n))
                    {
                        var arr = n.Children[0];
                        if (arr.Align) align = true;
                        var elem = arr.Children[1];
                        int size = r.I32();
                        if ((elem.Type == "UInt8" || elem.Type == "char") && elem.Children.Count == 0 && n.Type != "map")
                        {
                            var b = new byte[size]; Buffer.BlockCopy(r.B, r.Pos, b, 0, size); r.Pos += size;
                            v = b;
                        }
                        else
                        {
                            var l = new List<object>(size);
                            for (int i = 0; i < size; i++) l.Add(Value(elem, r));
                            v = l;
                        }
                    }
                    else
                    {
                        var o = new JsonObject();
                        foreach (var c in n.Children) o[c.Name] = Value(c, r);
                        v = o;
                    }
                    break;
            }
            if (align) r.Pos = (r.Pos + 3) & ~3;
            return v;
        }

        public static byte[] Write(TypeTreeNode root, object value)
        {
            var w = new LeWriter();
            Put(root, value, w);
            return w.ToArray();
        }

        static void Put(TypeTreeNode n, object v, LeWriter w)
        {
            bool align = n.Align;
            switch (n.Type)
            {
                case "SInt8": w.U8((byte)Convert.ToSByte(v)); break;
                case "UInt8": case "char": w.U8(Convert.ToByte(v)); break;
                case "short": case "SInt16": w.U16((ushort)Convert.ToInt16(v)); break;
                case "UInt16": case "unsigned short": w.U16(Convert.ToUInt16(v)); break;
                case "int": case "SInt32": w.U32((uint)Convert.ToInt32(v)); break;
                case "UInt32": case "unsigned int": case "Type*": w.U32(Convert.ToUInt32(v)); break;
                case "long long": case "SInt64": w.U64((ulong)Convert.ToInt64(v)); break;
                case "UInt64": case "unsigned long long": case "FileSize": w.U64(Convert.ToUInt64(v)); break;
                case "float": w.U32(BitConverter.ToUInt32(BitConverter.GetBytes(Convert.ToSingle(v)), 0)); break;
                case "double": w.U64((ulong)BitConverter.DoubleToInt64Bits(Convert.ToDouble(v))); break;
                case "bool": w.U8((bool)v ? (byte)1 : (byte)0); break;
                case "string":
                    {
                        var b = Encoding.UTF8.GetBytes((string)v);
                        w.U32((uint)b.Length); w.Bytes(b); w.Align();
                        break;
                    }
                case "TypelessData":
                    {
                        var b = (byte[])v; w.U32((uint)b.Length); w.Bytes(b); break;
                    }
                default:
                    if (IsArrayParent(n))
                    {
                        var arr = n.Children[0];
                        if (arr.Align) align = true;
                        var elem = arr.Children[1];
                        var b = v as byte[];
                        if (b != null) { w.U32((uint)b.Length); w.Bytes(b); }
                        else
                        {
                            var l = (List<object>)v;
                            w.U32((uint)l.Count);
                            foreach (var x in l) Put(elem, x, w);
                        }
                    }
                    else
                    {
                        var o = (Dictionary<string, object>)v;
                        foreach (var c in n.Children) Put(c, o[c.Name], w);
                    }
                    break;
            }
            if (align) w.Align();
        }
    }

    public class LeWriter
    {
        readonly MemoryStream m = new MemoryStream();
        public long Length { get { return m.Length; } }
        public void U8(byte v) { m.WriteByte(v); }
        public void U16(ushort v) { m.WriteByte((byte)v); m.WriteByte((byte)(v >> 8)); }
        public void U32(uint v) { m.WriteByte((byte)v); m.WriteByte((byte)(v >> 8)); m.WriteByte((byte)(v >> 16)); m.WriteByte((byte)(v >> 24)); }
        public void U64(ulong v) { U32((uint)v); U32((uint)(v >> 32)); }
        public void Bytes(byte[] b) { m.Write(b, 0, b.Length); }
        public void Bytes(byte[] b, int off, int len) { m.Write(b, off, len); }
        public void Align() { while (m.Length % 4 != 0) m.WriteByte(0); }
        public byte[] ToArray() { return m.ToArray(); }
    }
}
