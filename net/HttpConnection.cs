using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace Hearth.Net
{
    public delegate void ProgressHandler(long done, long total);

    /// <summary>Progress and cancellation for one upload or download. Progress is reported on whatever thread does the transfer.</summary>
    public sealed class Transfer
    {
        public ProgressHandler Progress;
        public volatile bool Cancelled;
        public long Done;
        public long Total;
        private DateTime lastReport = DateTime.MinValue;

        public void Report(long done, long total)
        {
            Done = done;
            if (total >= 0) Total = total;
            ProgressHandler p = Progress;
            if (p == null) return;
            DateTime now = DateTime.UtcNow;
            if ((now - lastReport).TotalMilliseconds < 80 && !(Total > 0 && done >= Total)) return;
            lastReport = now;
            p(Done, Total);
        }
    }

    public sealed class HttpResult
    {
        public int Status;
        public Dictionary<string, string> Headers = new Dictionary<string, string>();
        public List<string> SetCookies = new List<string>();
        public byte[] Body = new byte[0];

        public string Text
        {
            get { return Encoding.UTF8.GetString(Body); }
        }

        public string Header(string name)
        {
            string v;
            return Headers.TryGetValue(name.ToLowerInvariant(), out v) ? v : "";
        }
    }

    /// <summary>
    /// A small HTTP/1.1 client over Transport streams. Written rather than using
    /// HttpWebRequest so the same code runs over the OS TLS or the built-in TLS,
    /// keeps the Secure session cookie working over plain http for local servers,
    /// and shares one wire layer with the WebSocket.
    /// </summary>
    public sealed class HttpConnection
    {
        public readonly string Host;
        public readonly int Port;
        public readonly bool Tls;
        public readonly string BaseUrl;
        public string Cookie = "";
        public int TimeoutMs = 30000;

        private readonly Stack<Stream> idle = new Stack<Stream>();
        private readonly object idleLock = new object();
        private readonly Dictionary<Stream, long> idleSince = new Dictionary<Stream, long>();
        // A pooled socket is reused for a request that cannot be retried only if it went
        // idle for less than this. 30 s is a policy choice, not a measurement: below any
        // plausible keep-alive (Fastify defaults to 72 s), above the gap between a burst of
        // reactions or a typed message, so routine traffic keeps the pool instead of paying
        // a fresh handshake each time.
        private const int FreshForUnsafeMs = 30000;

        public HttpConnection(string baseUrl)
        {
            Uri uri = new Uri(baseUrl.TrimEnd('/'));
            Host = uri.Host;
            Tls = uri.Scheme == "https";
            Port = uri.Port;
            BaseUrl = uri.Scheme + "://" + uri.Authority;
        }

        public string HostHeader
        {
            get
            {
                bool dflt = (Tls && Port == 443) || (!Tls && Port == 80);
                return dflt ? Host : Host + ":" + Port;
            }
        }

        public static void SetReadTimeout(Stream s, int ms)
        {
            OwnTlsStream own = s as OwnTlsStream;
            if (own != null)
            {
                own.SetReadTimeout(ms);
            }
            else
            {
                s.ReadTimeout = ms;
            }
        }

        public HttpResult Request(string method, string path, string contentType, byte[] body)
        {
            return Request(method, path, contentType, body, null);
        }

        /// <summary>
        /// Sends one request. When sink is given, a successful body is written to it
        /// instead of being buffered (large downloads).
        /// </summary>
        public HttpResult Request(string method, string path, string contentType, byte[] body, Stream sink)
        {
            return Core(method, path, contentType, body, null, 0, sink, null, ReplaySafe(method));
        }

        /// <summary>
        /// As above. replay false: never send the request a second time when a pooled connection breaks.
        /// For requests that must not run twice (posting a message): the server may already have acted
        /// on the first one, and the caller decides whether to repeat it.
        /// </summary>
        public HttpResult Request(string method, string path, string contentType, byte[] body, Stream sink, bool replay)
        {
            return Core(method, path, contentType, body, null, 0, sink, null, replay && ReplaySafe(method));
        }

        /// <summary>
        /// Streaming request: the body comes from a stream (not buffered) and a successful response body
        /// goes to sink. Transfer reports progress and can cancel.
        /// </summary>
        public HttpResult Request(string method, string path, string contentType, Stream bodyStream, long bodyLength, Stream sink, Transfer transfer)
        {
            return Core(method, path, contentType, null, bodyStream, bodyLength, sink, transfer, ReplaySafe(method));
        }

        /// <summary>
        /// Only a request with no side effects may be re-sent automatically.
        /// This is deliberately not bypassable through the replay parameter: an endpoint
        /// that needs safe retries should become idempotent (clientId) rather than have
        /// replay re-enabled here. Uploads therefore lose automatic replay on purpose:
        /// a dropped upload fails, and the caller re-sends it with the same clientId,
        /// which the server deduplicates.
        /// </summary>
        private static bool ReplaySafe(string method)
        {
            return string.Equals(method, "GET", StringComparison.Ordinal) ||
                string.Equals(method, "HEAD", StringComparison.Ordinal);
        }

        private HttpResult Core(string method, string path, string contentType, byte[] body, Stream bodyStream, long bodyLength, Stream sink, Transfer t, bool replay)
        {
            // A pooled connection may have been closed by the server; retry once
            // on a fresh one in that case (only when the body can be replayed).
            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool pooled;
                // A retry skips the pool entirely: a socket closed ten seconds ago is still
                // "fresh" by the window below, and reusing it would repeat the failure.
                Stream s = Take(!replay || attempt > 0, attempt > 0, out pooled);
                long sinkStart = sink != null && sink.CanSeek ? sink.Position : -1;
                try
                {
                    HttpResult r = Exchange(s, method, path, contentType, body, bodyStream, bodyLength, sink, t);
                    if (KeepAlive(r))
                    {
                        Give(s);
                    }
                    else
                    {
                        s.Close();
                    }
                    return r;
                }
                catch (Exception)
                {
                    try { s.Close(); } catch (Exception) { }
                    bool replayable = bodyStream == null || bodyStream.CanSeek;
                    bool sinkOk = sink == null || (sinkStart >= 0 && sink.CanSeek);
                    if (replay && pooled && attempt == 0 && replayable && sinkOk && (t == null || !t.Cancelled))
                    {
                        if (bodyStream != null) bodyStream.Position = 0;
                        if (sink != null) { sink.Position = sinkStart; sink.SetLength(sinkStart); }
                        continue;
                    }
                    throw;
                }
            }
            throw new IOException("unreachable");
        }

        private static bool KeepAlive(HttpResult r)
        {
            return !string.Equals(r.Header("connection"), "close", StringComparison.OrdinalIgnoreCase) &&
                (r.Header("content-length").Length > 0 || r.Header("transfer-encoding").Length > 0);
        }

        private Stream Take(bool freshOnly, bool forceNew, out bool pooled)
        {
            // A forced call never borrows from the pool: used for retries, where a socket
            // that looks fresh by the idle window may still have been closed by the server.
            if (forceNew)
            {
                pooled = false;
                return Transport.Open(Host, Port, Tls, 10000);
            }
            // Stale sockets are closed after the lock is released: a TLS shutdown is not
            // something to hold the pool lock for, because every request wants that lock.
            List<Stream> drop = null;
            Stream picked = null;
            lock (idleLock)
            {
                while (idle.Count > 0)
                {
                    Stream s = idle.Pop();
                    long since;
                    bool known = idleSince.TryGetValue(s, out since);
                    idleSince.Remove(s);
                    // uint arithmetic: TickCount wraps every 49.7 days and the difference
                    // stays correct across the wrap.
                    bool stale = known && unchecked((uint)(Environment.TickCount - (int)since)) > FreshForUnsafeMs;
                    if (freshOnly && stale)
                    {
                        if (drop == null)
                        {
                            drop = new List<Stream>();
                        }
                        drop.Add(s);
                        continue;
                    }
                    picked = s;
                    break;
                }
            }
            if (drop != null)
            {
                foreach (Stream s in drop)
                {
                    try { s.Close(); } catch (Exception) { }
                }
            }
            if (picked != null)
            {
                pooled = true;
                return picked;
            }
            pooled = false;
            return Transport.Open(Host, Port, Tls, 10000);
        }

        private void Give(Stream s)
        {
            lock (idleLock)
            {
                if (idle.Count < 4)
                {
                    idleSince[s] = Environment.TickCount;
                    idle.Push(s);
                    return;
                }
            }
            s.Close();
        }

        public void CloseAll()
        {
            lock (idleLock)
            {
                while (idle.Count > 0)
                {
                    try { idle.Pop().Close(); } catch (Exception) { }
                }
                idleSince.Clear();
            }
        }

        private HttpResult Exchange(Stream s, string method, string path, string contentType, byte[] body, Stream bodyStream, long bodyLength, Stream sink, Transfer t)
        {
            SetReadTimeout(s, TimeoutMs);
            StringBuilder head = new StringBuilder();
            head.Append(method).Append(' ').Append(path).Append(" HTTP/1.1\r\n");
            head.Append("Host: ").Append(HostHeader).Append("\r\n");
            head.Append("User-Agent: Hearth-Win/1.0\r\n");
            head.Append("Accept: */*\r\n");
            head.Append("Connection: keep-alive\r\n");
            if (Cookie.Length > 0)
            {
                head.Append("Cookie: ").Append(Cookie).Append("\r\n");
            }
            if (body != null || bodyStream != null)
            {
                long len = body != null ? body.Length : bodyLength;
                head.Append("Content-Type: ").Append(contentType).Append("\r\n");
                head.Append("Content-Length: ").Append(len).Append("\r\n");
            }
            else if (method != "GET" && method != "HEAD")
            {
                head.Append("Content-Length: 0\r\n");
            }
            head.Append("\r\n");
            byte[] headBytes = Encoding.ASCII.GetBytes(head.ToString());
            s.Write(headBytes, 0, headBytes.Length);
            if (body != null && body.Length > 0)
            {
                s.Write(body, 0, body.Length);
            }
            else if (bodyStream != null)
            {
                byte[] chunk = new byte[32768];
                long sent = 0;
                int n;
                while ((n = bodyStream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    if (t != null && t.Cancelled) throw new IOException("cancelled");
                    s.Write(chunk, 0, n);
                    sent += n;
                    if (t != null) t.Report(sent, bodyLength);
                }
            }
            s.Flush();

            HttpResult result = new HttpResult();
            string line = ReadLine(s);
            if (line == null)
            {
                throw new IOException("The server closed the connection.");
            }
            string[] parts = line.Split(' ');
            if (parts.Length < 2 || !int.TryParse(parts[1], out result.Status))
            {
                throw new IOException("Bad HTTP response: " + line);
            }
            while (true)
            {
                line = ReadLine(s);
                if (line == null)
                {
                    throw new IOException("The connection closed in the headers.");
                }
                if (line.Length == 0)
                {
                    break;
                }
                int colon = line.IndexOf(':');
                if (colon <= 0)
                {
                    continue;
                }
                string name = line.Substring(0, colon).Trim().ToLowerInvariant();
                string value = line.Substring(colon + 1).Trim();
                if (name == "set-cookie")
                {
                    result.SetCookies.Add(value);
                }
                else if (result.Headers.ContainsKey(name))
                {
                    result.Headers[name] += ", " + value;
                }
                else
                {
                    result.Headers[name] = value;
                }
            }
            foreach (string c in result.SetCookies)
            {
                string pair = c.Split(';')[0].Trim();
                if (pair.StartsWith("hearth_session="))
                {
                    Cookie = pair.Length > "hearth_session=".Length ? pair : "";
                }
            }

            if (method == "HEAD" || result.Status == 204 || result.Status == 304)
            {
                return result;
            }
            Stream dest = (sink != null && result.Status >= 200 && result.Status < 300) ? sink : null;
            MemoryStream mem = new MemoryStream();
            Stream outS = dest != null ? dest : mem;

            // progress belongs to the direction that carries the data: an upload's small reply must not rewrite it
            Transfer rt = bodyStream != null ? null : t;
            string te = result.Header("transfer-encoding").ToLowerInvariant();
            string cl = result.Header("content-length");
            if (te.IndexOf("chunked") >= 0)
            {
                while (true)
                {
                    string sizeLine = ReadLine(s);
                    if (sizeLine == null)
                    {
                        throw new IOException("Connection closed in a chunk.");
                    }
                    int semi = sizeLine.IndexOf(';');
                    if (semi >= 0)
                    {
                        sizeLine = sizeLine.Substring(0, semi);
                    }
                    int size = Convert.ToInt32(sizeLine.Trim(), 16);
                    if (size == 0)
                    {
                        // trailers
                        while (true)
                        {
                            string trailer = ReadLine(s);
                            if (trailer == null || trailer.Length == 0)
                            {
                                break;
                            }
                        }
                        break;
                    }
                    CopyExactly(s, outS, size, rt, -1);
                    ReadLine(s); // CRLF after the chunk
                }
            }
            else if (cl.Length > 0)
            {
                CopyExactly(s, outS, long.Parse(cl), rt, long.Parse(cl));
            }
            else
            {
                byte[] buf = new byte[8192];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    outS.Write(buf, 0, n);
                }
            }
            if (dest == null)
            {
                result.Body = mem.ToArray();
            }
            return result;
        }

        private static void CopyExactly(Stream from, Stream to, long count, Transfer t, long total)
        {
            byte[] buf = new byte[32768];
            long done = 0;
            while (count > 0)
            {
                if (t != null && t.Cancelled) throw new IOException("cancelled");
                int n = from.Read(buf, 0, (int)Math.Min(buf.Length, count));
                if (n <= 0)
                {
                    throw new IOException("The connection closed before the body was complete.");
                }
                to.Write(buf, 0, n);
                count -= n;
                done += n;
                if (t != null && total >= 0) t.Report(done, total);
            }
        }

        /// <summary>Reads up to CRLF, one byte at a time through a tiny buffer.</summary>
        public static string ReadLine(Stream s)
        {
            StringBuilder sb = new StringBuilder();
            byte[] one = new byte[1];
            while (true)
            {
                int n = s.Read(one, 0, 1);
                if (n <= 0)
                {
                    return sb.Length == 0 ? null : sb.ToString();
                }
                if (one[0] == (byte)'\n')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] == '\r')
                    {
                        sb.Length--;
                    }
                    return sb.ToString();
                }
                sb.Append((char)one[0]);
            }
        }
    }
}
