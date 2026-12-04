using System;
using System.IO;
using System.Text;

namespace Hearth.Legacy
{
    /// <summary>
    /// The wire format between the legacy (Windows XP and 7) call client and the server-side bridge, see
    /// docs/NATIVE-CLIENT-CALLS.md section 5. One WebSocket binary message per frame:
    /// [u8 type][u8 flags][u16 reserved][u32 sequence][u32 milliseconds][payload], big-endian.
    /// </summary>
    public static class LegacyProtocol
    {
        public const byte Hello = 1;      // JSON, both ways
        public const byte Audio = 2;      // 16 kHz mono G.711 mu-law, 20 ms (320 bytes)
        public const byte VideoUp = 3;    // one JPEG
        public const byte TileDown = 4;   // [u8 idLen][id utf8][JPEG]
        public const byte State = 5;      // JSON, both ways
        public const byte Control = 6;    // JSON, client to bridge

        public const int HeaderSize = 12;

        public static byte[] Pack(byte type, uint seq, uint ms, byte[] payload)
        {
            byte[] f = new byte[HeaderSize + payload.Length];
            f[0] = type;
            f[1] = 0;
            f[4] = (byte)(seq >> 24); f[5] = (byte)(seq >> 16); f[6] = (byte)(seq >> 8); f[7] = (byte)seq;
            f[8] = (byte)(ms >> 24); f[9] = (byte)(ms >> 16); f[10] = (byte)(ms >> 8); f[11] = (byte)ms;
            Buffer.BlockCopy(payload, 0, f, HeaderSize, payload.Length);
            return f;
        }

        public static bool Unpack(byte[] frame, out byte type, out uint seq, out uint ms, out byte[] payload)
        {
            type = 0; seq = 0; ms = 0; payload = null;
            if (frame.Length < HeaderSize) return false;
            type = frame[0];
            seq = (uint)((frame[4] << 24) | (frame[5] << 16) | (frame[6] << 8) | frame[7]);
            ms = (uint)((frame[8] << 24) | (frame[9] << 16) | (frame[10] << 8) | frame[11]);
            payload = new byte[frame.Length - HeaderSize];
            Buffer.BlockCopy(frame, HeaderSize, payload, 0, payload.Length);
            return true;
        }

        public static byte[] Json(string text) { return Encoding.UTF8.GetBytes(text); }

        public static byte[] TileFrame(string id, byte[] jpeg)
        {
            byte[] idb = Encoding.UTF8.GetBytes(id);
            byte[] p = new byte[1 + idb.Length + jpeg.Length];
            p[0] = (byte)idb.Length;
            Buffer.BlockCopy(idb, 0, p, 1, idb.Length);
            Buffer.BlockCopy(jpeg, 0, p, 1 + idb.Length, jpeg.Length);
            return p;
        }
    }

    /// <summary>G.711 mu-law (ITU-T), the simplest audio codec that is the same on every Windows and needs no native code.</summary>
    public static class MuLaw
    {
        private const int Bias = 0x84, Clip = 32635;

        public static byte Encode(short pcm)
        {
            int sample = pcm;
            int sign = (sample >> 8) & 0x80;
            if (sign != 0) sample = -sample;
            if (sample > Clip) sample = Clip;
            sample += Bias;
            int exponent = 7;
            for (int mask = 0x4000; (sample & mask) == 0 && exponent > 0; mask >>= 1) exponent--;
            int mantissa = (sample >> (exponent + 3)) & 0x0F;
            return (byte)~(sign | (exponent << 4) | mantissa);
        }

        public static short Decode(byte u)
        {
            u = (byte)~u;
            int sign = u & 0x80, exponent = (u >> 4) & 7, mantissa = u & 0x0F;
            int sample = ((mantissa << 3) + Bias) << exponent;
            sample -= Bias;
            return (short)(sign != 0 ? -sample : sample);
        }

        public static byte[] Encode(short[] pcm)
        {
            byte[] o = new byte[pcm.Length];
            for (int i = 0; i < pcm.Length; i++) o[i] = Encode(pcm[i]);
            return o;
        }

        public static short[] Decode(byte[] data)
        {
            short[] o = new short[data.Length];
            for (int i = 0; i < data.Length; i++) o[i] = Decode(data[i]);
            return o;
        }
    }
}
