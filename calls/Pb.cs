using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Hearth.Calls
{
    /// <summary>
    /// The little bit of Protocol Buffers the call engine needs (LiveKit's native library speaks
    /// protobuf over a C interface): varints, length-delimited fields and fixed-width fields,
    /// written and read by hand so the client keeps its .NET 2.0 base-library-only footprint.
    /// </summary>
    public sealed class PbWriter
    {
        private readonly MemoryStream ms = new MemoryStream();

        public byte[] ToArray() { return ms.ToArray(); }

        private void Varint(ulong v)
        {
            while (v >= 0x80)
            {
                ms.WriteByte((byte)(v | 0x80));
                v >>= 7;
            }
            ms.WriteByte((byte)v);
        }

        private void Tag(int field, int wire) { Varint((ulong)((field << 3) | wire)); }

        public PbWriter UInt(int field, ulong v) { Tag(field, 0); Varint(v); return this; }
        public PbWriter Int32(int field, int v) { Tag(field, 0); Varint((ulong)(long)v); return this; }
        public PbWriter Bool(int field, bool v) { Tag(field, 0); Varint(v ? 1UL : 0UL); return this; }
        public PbWriter Enum(int field, int v) { return Int32(field, v); }
        public PbWriter Double(int field, double v)
        {
            Tag(field, 1);
            byte[] b = BitConverter.GetBytes(v);
            ms.Write(b, 0, b.Length);
            return this;
        }

        public PbWriter Bytes(int field, byte[] b)
        {
            Tag(field, 2);
            Varint((ulong)b.Length);
            ms.Write(b, 0, b.Length);
            return this;
        }

        public PbWriter Str(int field, string s) { return Bytes(field, Encoding.UTF8.GetBytes(s)); }
        public PbWriter Msg(int field, PbWriter m) { return Bytes(field, m.ToArray()); }
    }

    /// <summary>Reads one protobuf message: call Next(), then the accessor that matches the wire type.</summary>
    public sealed class PbReader
    {
        private readonly byte[] data;
        private int pos;
        private readonly int end;
        private int wire;

        public PbReader(byte[] data) : this(data, 0, data.Length) { }

        public PbReader(byte[] data, int offset, int length)
        {
            this.data = data;
            pos = offset;
            end = offset + length;
        }

        public int Field;

        public bool Next()
        {
            if (pos >= end) return false;
            ulong t = Varint();
            Field = (int)(t >> 3);
            wire = (int)(t & 7);
            return true;
        }

        public ulong Varint()
        {
            ulong v = 0;
            int shift = 0;
            while (true)
            {
                if (pos >= end) throw new InvalidDataException("truncated varint");
                byte b = data[pos++];
                v |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
                if (shift > 63) throw new InvalidDataException("varint too long");
            }
            return v;
        }

        public ulong UInt() { return Varint(); }
        public int Int32() { return (int)(long)Varint(); }
        public bool Bool() { return Varint() != 0; }

        public byte[] Bytes()
        {
            int len = (int)Varint();
            if (len < 0 || pos + len > end) throw new InvalidDataException("truncated field");
            byte[] b = new byte[len];
            Buffer.BlockCopy(data, pos, b, 0, len);
            pos += len;
            return b;
        }

        public string Str() { return Encoding.UTF8.GetString(Bytes()); }

        public PbReader Sub()
        {
            int len = (int)Varint();
            if (len < 0 || pos + len > end) throw new InvalidDataException("truncated message");
            PbReader r = new PbReader(data, pos, len);
            pos += len;
            return r;
        }

        public void Skip()
        {
            switch (wire)
            {
                case 0: Varint(); break;
                case 1: pos += 8; break;
                case 2: { int len = (int)Varint(); pos += len; break; }
                case 5: pos += 4; break;
                default: throw new InvalidDataException("unsupported wire type " + wire);
            }
        }
    }
}
