using System;
using System.Collections.Generic;
using System.IO;

namespace Hearth.Net
{
    /// <summary>
    /// Reads several byte arrays and streams one after another as a single read-only stream:
    /// the multipart upload body (form fields, file header, the file itself, closing boundary)
    /// without ever holding the file in memory.
    /// </summary>
    public sealed class ChainStream : Stream
    {
        private readonly List<object> parts = new List<object>(); // byte[] or Stream
        private readonly List<long> lengths = new List<long>();
        private int index;
        private long position;
        private long total;

        public void Add(byte[] data)
        {
            parts.Add(data);
            lengths.Add(data.Length);
            total += data.Length;
        }

        public void Add(Stream s, long length)
        {
            parts.Add(s);
            lengths.Add(length);
            total += length;
        }

        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return true; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { return total; } }
        public override long Position
        {
            get { return position; }
            set
            {
                if (value != 0) throw new NotSupportedException("only rewinding to the start is supported");
                position = 0;
                index = 0;
                partOffset = 0;
                foreach (object p in parts)
                {
                    Stream st = p as Stream;
                    if (st != null) st.Position = 0;
                }
            }
        }

        private long partOffset;

        public override int Read(byte[] buffer, int offset, int count)
        {
            int got = 0;
            while (got < count && index < parts.Count)
            {
                long remainingInPart = lengths[index] - partOffset;
                if (remainingInPart <= 0) { index++; partOffset = 0; continue; }
                int want = (int)Math.Min(count - got, remainingInPart);
                int n;
                byte[] arr = parts[index] as byte[];
                if (arr != null)
                {
                    Array.Copy(arr, (int)partOffset, buffer, offset + got, want);
                    n = want;
                }
                else
                {
                    n = ((Stream)parts[index]).Read(buffer, offset + got, want);
                    if (n <= 0) throw new IOException("A file changed while it was being sent.");
                }
                partOffset += n;
                got += n;
                position += n;
            }
            return got;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin)
        {
            if (origin == SeekOrigin.Begin && offset == 0) { Position = 0; return 0; }
            throw new NotSupportedException();
        }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    }
}
