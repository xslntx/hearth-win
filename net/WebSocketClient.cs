using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Hearth.Net
{
    public delegate void WsTextHandler(string text);
    public delegate void WsClosedHandler(string reason);
    public delegate void WsBinaryHandler(byte[] data);

    /// <summary>
    /// A WebSocket client (RFC 6455) over Transport streams: plain TCP for ws://
    /// and either OS TLS or the built-in TLS for wss://. The .NET 2.0 base library
    /// has no WebSocket, so the opening handshake, framing, masking, fragmentation,
    /// ping/pong and the close handshake are done here.
    ///
    /// Callbacks arrive on the reader thread; marshal to the UI yourself.
    /// </summary>
    public sealed class WebSocketClient
    {
        private const string Guid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

        private Stream stream;
        private Thread reader;
        private readonly object writeLock = new object();
        private volatile bool closed;
        private readonly Random rng = new Random();
        private readonly byte[] maskSource = new byte[4];

        public event WsTextHandler Text;
        public event WsBinaryHandler Binary;
        public event WsClosedHandler Closed;

        public bool IsOpen
        {
            get { return stream != null && !closed; }
        }

        /// <summary>Connect and complete the upgrade. Throws on failure.</summary>
        public void Connect(HttpConnection http, string path, int idleTimeoutMs)
        {
            Stream s = Transport.Open(http.Host, http.Port, http.Tls, 10000);
            try
            {
                HttpConnection.SetReadTimeout(s, 15000);
                byte[] keyBytes = new byte[16];
                new RNGCryptoServiceProvider().GetBytes(keyBytes);
                string key = Convert.ToBase64String(keyBytes);

                StringBuilder req = new StringBuilder();
                req.Append("GET ").Append(path).Append(" HTTP/1.1\r\n");
                req.Append("Host: ").Append(http.HostHeader).Append("\r\n");
                req.Append("Upgrade: websocket\r\n");
                req.Append("Connection: Upgrade\r\n");
                req.Append("Sec-WebSocket-Key: ").Append(key).Append("\r\n");
                req.Append("Sec-WebSocket-Version: 13\r\n");
                req.Append("Origin: ").Append(http.BaseUrl).Append("\r\n");
                req.Append("User-Agent: Hearth-Win/1.0\r\n");
                if (http.Cookie.Length > 0)
                {
                    req.Append("Cookie: ").Append(http.Cookie).Append("\r\n");
                }
                req.Append("\r\n");
                byte[] rb = Encoding.ASCII.GetBytes(req.ToString());
                s.Write(rb, 0, rb.Length);
                s.Flush();

                string status = HttpConnection.ReadLine(s);
                if (status == null || status.IndexOf(" 101") < 0)
                {
                    throw new IOException("The server refused the realtime connection (" +
                        (status ?? "closed") + ").");
                }
                string accept = "";
                while (true)
                {
                    string line = HttpConnection.ReadLine(s);
                    if (line == null || line.Length == 0)
                    {
                        break;
                    }
                    if (line.ToLowerInvariant().StartsWith("sec-websocket-accept:"))
                    {
                        accept = line.Substring(line.IndexOf(':') + 1).Trim();
                    }
                }
                byte[] expect = SHA1.Create().ComputeHash(Encoding.ASCII.GetBytes(key + Guid));
                if (accept != Convert.ToBase64String(expect))
                {
                    throw new IOException("The realtime handshake answer was wrong.");
                }
                HttpConnection.SetReadTimeout(s, idleTimeoutMs);
            }
            catch (Exception)
            {
                try { s.Close(); } catch (Exception) { }
                throw;
            }
            stream = s;
            reader = new Thread(new ThreadStart(ReadLoop));
            reader.IsBackground = true;
            reader.Name = "hearth-ws";
            reader.Start();
        }

        public void SendText(string text)
        {
            SendFrame(0x1, Encoding.UTF8.GetBytes(text));
        }

        public void SendBinary(byte[] data)
        {
            SendFrame(0x2, data);
        }

        public void Close()
        {
            if (closed || stream == null)
            {
                return;
            }
            try
            {
                SendFrame(0x8, new byte[] { 0x03, 0xE8 });
            }
            catch (Exception) { }
            Shutdown("closed by the client");
        }

        private void Shutdown(string reason)
        {
            bool first = false;
            lock (writeLock)
            {
                if (!closed)
                {
                    closed = true;
                    first = true;
                }
            }
            try { stream.Close(); } catch (Exception) { }
            if (first && Closed != null)
            {
                Closed(reason);
            }
        }

        private void SendFrame(int opcode, byte[] payload)
        {
            lock (writeLock)
            {
                if (closed)
                {
                    throw new IOException("The realtime connection is closed.");
                }
                MemoryStream ms = new MemoryStream();
                ms.WriteByte((byte)(0x80 | opcode));
                if (payload.Length < 126)
                {
                    ms.WriteByte((byte)(0x80 | payload.Length));
                }
                else if (payload.Length <= 0xFFFF)
                {
                    ms.WriteByte(0x80 | 126);
                    ms.WriteByte((byte)(payload.Length >> 8));
                    ms.WriteByte((byte)payload.Length);
                }
                else
                {
                    ms.WriteByte(0x80 | 127);
                    long len = payload.Length;
                    for (int i = 7; i >= 0; i--)
                    {
                        ms.WriteByte((byte)(len >> (8 * i)));
                    }
                }
                rng.NextBytes(maskSource);
                ms.Write(maskSource, 0, 4);
                byte[] masked = new byte[payload.Length];
                for (int i = 0; i < payload.Length; i++)
                {
                    masked[i] = (byte)(payload[i] ^ maskSource[i & 3]);
                }
                ms.Write(masked, 0, masked.Length);
                byte[] all = ms.ToArray();
                stream.Write(all, 0, all.Length);
                stream.Flush();
            }
        }

        private void ReadLoop()
        {
            MemoryStream message = new MemoryStream();
            int messageOpcode = 0;
            string why = "connection lost";
            try
            {
                while (!closed)
                {
                    byte[] h = ReadExactly(2);
                    bool fin = (h[0] & 0x80) != 0;
                    int opcode = h[0] & 0x0F;
                    bool masked = (h[1] & 0x80) != 0;
                    long len = h[1] & 0x7F;
                    if (len == 126)
                    {
                        byte[] e = ReadExactly(2);
                        len = (e[0] << 8) | e[1];
                    }
                    else if (len == 127)
                    {
                        byte[] e = ReadExactly(8);
                        len = 0;
                        for (int i = 0; i < 8; i++)
                        {
                            len = (len << 8) | e[i];
                        }
                    }
                    byte[] mask = masked ? ReadExactly(4) : null;
                    if (len > 64L * 1024 * 1024)
                    {
                        throw new IOException("frame too large");
                    }
                    byte[] payload = ReadExactly((int)len);
                    if (mask != null)
                    {
                        for (int i = 0; i < payload.Length; i++)
                        {
                            payload[i] ^= mask[i & 3];
                        }
                    }
                    if (opcode == 0x8)
                    {
                        try { SendFrame(0x8, payload); } catch (Exception) { }
                        why = "closed by the server";
                        break;
                    }
                    if (opcode == 0x9)
                    {
                        SendFrame(0xA, payload);
                        continue;
                    }
                    if (opcode == 0xA)
                    {
                        continue;
                    }
                    if (opcode == 0x1 || opcode == 0x2)
                    {
                        message.SetLength(0);
                        messageOpcode = opcode;
                    }
                    message.Write(payload, 0, payload.Length);
                    if (fin)
                    {
                        if (messageOpcode == 0x1 && Text != null)
                        {
                            Text(Encoding.UTF8.GetString(message.ToArray()));
                        }
                        else if (messageOpcode == 0x2 && Binary != null)
                        {
                            Binary(message.ToArray());
                        }
                        message.SetLength(0);
                    }
                }
            }
            catch (Exception ex)
            {
                why = ex is IOException ? "connection lost" : ex.Message;
            }
            Shutdown(why);
        }

        private byte[] ReadExactly(int count)
        {
            byte[] b = new byte[count];
            int got = 0;
            while (got < count)
            {
                int n = stream.Read(b, got, count - got);
                if (n <= 0)
                {
                    throw new IOException("closed");
                }
                got += n;
            }
            return b;
        }
    }
}
