using System;
using System.Collections.Generic;

namespace Hearth.Crypto
{
    /// <summary>Reads the big-endian, length-prefixed fields TLS is built from.</summary>
    public sealed class TlsReader
    {
        private readonly byte[] data;
        private int position;

        public TlsReader(byte[] data)
        {
            this.data = data;
        }

        public int Remaining
        {
            get { return data.Length - position; }
        }

        public int Position
        {
            get { return position; }
        }

        private void Need(int count)
        {
            if (count < 0 || position + count > data.Length)
            {
                throw new TlsException("handshake message is truncated");
            }
        }

        public byte UInt8()
        {
            Need(1);
            return data[position++];
        }

        public int UInt16()
        {
            Need(2);
            int value = (data[position] << 8) | data[position + 1];
            position += 2;
            return value;
        }

        public int UInt24()
        {
            Need(3);
            int value = (data[position] << 16) | (data[position + 1] << 8) | data[position + 2];
            position += 3;
            return value;
        }

        public byte[] Bytes(int count)
        {
            Need(count);
            byte[] result = new byte[count];
            Array.Copy(data, position, result, 0, count);
            position += count;
            return result;
        }

        public byte[] Vector8()
        {
            return Bytes(UInt8());
        }

        public byte[] Vector16()
        {
            return Bytes(UInt16());
        }

        public byte[] Vector24()
        {
            return Bytes(UInt24());
        }
    }

    /// <summary>Writes the same fields back out.</summary>
    public sealed class TlsWriter
    {
        private readonly List<byte> bytes = new List<byte>();

        public int Length
        {
            get { return bytes.Count; }
        }

        public TlsWriter UInt8(int value)
        {
            bytes.Add((byte)value);
            return this;
        }

        public TlsWriter UInt16(int value)
        {
            bytes.Add((byte)(value >> 8));
            bytes.Add((byte)value);
            return this;
        }

        public TlsWriter UInt24(int value)
        {
            bytes.Add((byte)(value >> 16));
            bytes.Add((byte)(value >> 8));
            bytes.Add((byte)value);
            return this;
        }

        public TlsWriter Raw(byte[] value)
        {
            if (value != null)
            {
                bytes.AddRange(value);
            }
            return this;
        }

        public TlsWriter Vector8(byte[] value)
        {
            UInt8(value.Length);
            return Raw(value);
        }

        public TlsWriter Vector16(byte[] value)
        {
            UInt16(value.Length);
            return Raw(value);
        }

        public TlsWriter Vector24(byte[] value)
        {
            UInt24(value.Length);
            return Raw(value);
        }

        public byte[] ToArray()
        {
            return bytes.ToArray();
        }
    }
}
