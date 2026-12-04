using System;
using System.Text;

namespace Hearth.Crypto
{
    /// <summary>
    /// Unsigned big integers, little-endian limbs of 32 bits.
    ///
    /// The .NET 2.0 base library has no System.Numerics, and TLS 1.2 needs
    /// elliptic-curve arithmetic for ECDHE — Cloudflare does not offer static RSA
    /// key exchange — so the maths has to exist here. Only what the curve needs is
    /// implemented, and every operation it uses is checked against published
    /// vectors in CryptoSelfTest.
    /// </summary>
    public sealed class BigInt
    {
        private uint[] limbs; // little-endian, no trailing zero limbs

        public static readonly BigInt Zero = FromUInt(0);
        public static readonly BigInt One = FromUInt(1);

        private BigInt(uint[] limbs)
        {
            this.limbs = Trim(limbs);
        }

        public bool IsZero
        {
            get { return limbs.Length == 0; }
        }

        public bool IsEven
        {
            get { return limbs.Length == 0 || (limbs[0] & 1) == 0; }
        }

        public int BitLength
        {
            get
            {
                if (limbs.Length == 0)
                {
                    return 0;
                }
                uint top = limbs[limbs.Length - 1];
                int bits = (limbs.Length - 1) * 32;
                while (top != 0)
                {
                    bits++;
                    top >>= 1;
                }
                return bits;
            }
        }

        private static uint[] Trim(uint[] value)
        {
            int n = value.Length;
            while (n > 0 && value[n - 1] == 0)
            {
                n--;
            }
            uint[] result = new uint[n];
            Array.Copy(value, result, n);
            return result;
        }

        public static BigInt FromUInt(uint value)
        {
            return new BigInt(new uint[] { value });
        }

        public static BigInt FromHex(string hex)
        {
            if (hex.Length % 2 != 0)
            {
                hex = "0" + hex;
            }
            byte[] bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }
            return FromBytes(bytes);
        }

        /// <summary>Big-endian bytes, as they appear on the wire.</summary>
        public static BigInt FromBytes(byte[] bigEndian)
        {
            int limbCount = (bigEndian.Length + 3) / 4;
            uint[] result = new uint[limbCount];
            for (int i = 0; i < bigEndian.Length; i++)
            {
                int fromEnd = bigEndian.Length - 1 - i;
                int limb = i / 4;
                int shift = (i % 4) * 8;
                result[limb] |= (uint)bigEndian[fromEnd] << shift;
            }
            return new BigInt(result);
        }

        public byte[] ToBytes(int length)
        {
            byte[] result = new byte[length];
            for (int i = 0; i < length; i++)
            {
                int limb = i / 4;
                int shift = (i % 4) * 8;
                uint value = limb < limbs.Length ? limbs[limb] : 0;
                result[length - 1 - i] = (byte)(value >> shift);
            }
            return result;
        }

        public string ToHex()
        {
            byte[] bytes = ToBytes(limbs.Length * 4);
            StringBuilder sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
            {
                sb.Append(bytes[i].ToString("x2"));
            }
            string s = sb.ToString().TrimStart('0');
            return s.Length == 0 ? "0" : s;
        }

        public static int Compare(BigInt a, BigInt b)
        {
            if (a.limbs.Length != b.limbs.Length)
            {
                return a.limbs.Length < b.limbs.Length ? -1 : 1;
            }
            for (int i = a.limbs.Length - 1; i >= 0; i--)
            {
                if (a.limbs[i] != b.limbs[i])
                {
                    return a.limbs[i] < b.limbs[i] ? -1 : 1;
                }
            }
            return 0;
        }

        public static BigInt Add(BigInt a, BigInt b)
        {
            int n = Math.Max(a.limbs.Length, b.limbs.Length) + 1;
            uint[] result = new uint[n];
            ulong carry = 0;
            for (int i = 0; i < n; i++)
            {
                ulong sum = carry;
                if (i < a.limbs.Length)
                {
                    sum += a.limbs[i];
                }
                if (i < b.limbs.Length)
                {
                    sum += b.limbs[i];
                }
                result[i] = (uint)sum;
                carry = sum >> 32;
            }
            return new BigInt(result);
        }

        /// <summary>a - b, which requires a &gt;= b.</summary>
        public static BigInt Sub(BigInt a, BigInt b)
        {
            uint[] result = new uint[a.limbs.Length];
            long borrow = 0;
            for (int i = 0; i < a.limbs.Length; i++)
            {
                long diff = a.limbs[i] - borrow - (i < b.limbs.Length ? b.limbs[i] : 0);
                if (diff < 0)
                {
                    diff += 0x100000000L;
                    borrow = 1;
                }
                else
                {
                    borrow = 0;
                }
                result[i] = (uint)diff;
            }
            if (borrow != 0)
            {
                throw new InvalidOperationException("BigInt.Sub underflow");
            }
            return new BigInt(result);
        }

        public static BigInt Mul(BigInt a, BigInt b)
        {
            if (a.IsZero || b.IsZero)
            {
                return Zero;
            }
            uint[] result = new uint[a.limbs.Length + b.limbs.Length];
            for (int i = 0; i < a.limbs.Length; i++)
            {
                ulong carry = 0;
                ulong ai = a.limbs[i];
                for (int j = 0; j < b.limbs.Length; j++)
                {
                    ulong sum = ai * b.limbs[j] + result[i + j] + carry;
                    result[i + j] = (uint)sum;
                    carry = sum >> 32;
                }
                int k = i + b.limbs.Length;
                while (carry != 0)
                {
                    ulong sum = result[k] + carry;
                    result[k] = (uint)sum;
                    carry = sum >> 32;
                    k++;
                }
            }
            return new BigInt(result);
        }

        public static BigInt Shl(BigInt a, int bits)
        {
            if (a.IsZero || bits == 0)
            {
                return a;
            }
            int limbShift = bits / 32;
            int bitShift = bits % 32;
            uint[] result = new uint[a.limbs.Length + limbShift + 1];
            for (int i = 0; i < a.limbs.Length; i++)
            {
                ulong value = (ulong)a.limbs[i] << bitShift;
                result[i + limbShift] |= (uint)value;
                result[i + limbShift + 1] |= (uint)(value >> 32);
            }
            return new BigInt(result);
        }

        public static BigInt Shr(BigInt a, int bits)
        {
            if (bits == 0 || a.IsZero)
            {
                return a;
            }
            int limbShift = bits / 32;
            int bitShift = bits % 32;
            if (limbShift >= a.limbs.Length)
            {
                return Zero;
            }
            uint[] result = new uint[a.limbs.Length - limbShift];
            for (int i = 0; i < result.Length; i++)
            {
                ulong value = a.limbs[i + limbShift] >> bitShift;
                if (bitShift != 0 && i + limbShift + 1 < a.limbs.Length)
                {
                    value |= (ulong)a.limbs[i + limbShift + 1] << (32 - bitShift);
                }
                result[i] = (uint)value;
            }
            return new BigInt(result);
        }

        public bool Bit(int index)
        {
            int limb = index / 32;
            if (limb >= limbs.Length)
            {
                return false;
            }
            return (limbs[limb] & (1u << (index % 32))) != 0;
        }

        /// <summary>a mod m, by shift-and-subtract. Clear and correct, which matters more here than fast.</summary>
        public static BigInt Mod(BigInt a, BigInt m)
        {
            if (Compare(a, m) < 0)
            {
                return a;
            }
            BigInt remainder = Zero;
            for (int i = a.BitLength - 1; i >= 0; i--)
            {
                remainder = Shl(remainder, 1);
                if (a.Bit(i))
                {
                    remainder = Add(remainder, One);
                }
                if (Compare(remainder, m) >= 0)
                {
                    remainder = Sub(remainder, m);
                }
            }
            return remainder;
        }

        public static BigInt ModAdd(BigInt a, BigInt b, BigInt m)
        {
            return Mod(Add(a, b), m);
        }

        /// <summary>(a - b) mod m, which must cope with a &lt; b.</summary>
        public static BigInt ModSub(BigInt a, BigInt b, BigInt m)
        {
            BigInt r = Mod(a, m);
            BigInt s = Mod(b, m);
            return Compare(r, s) >= 0 ? Sub(r, s) : Sub(Add(r, m), s);
        }

        public static BigInt ModMul(BigInt a, BigInt b, BigInt m)
        {
            return Mod(Mul(Mod(a, m), Mod(b, m)), m);
        }

        /// <summary>
        /// Modular exponentiation by square-and-multiply. This is the whole of RSA
        /// verification: s^e mod n, then compare against the expected encoding.
        /// </summary>
        public static BigInt ModPow(BigInt value, BigInt exponent, BigInt modulus)
        {
            BigInt result = One;
            BigInt square = Mod(value, modulus);
            for (int i = 0; i < exponent.BitLength; i++)
            {
                if (exponent.Bit(i))
                {
                    result = ModMul(result, square, modulus);
                }
                square = ModMul(square, square, modulus);
            }
            return result;
        }

        /// <summary>
        /// Modular inverse by the binary extended GCD. Every intermediate is kept
        /// non-negative, which is why this form is used rather than the signed
        /// extended Euclidean algorithm.
        /// </summary>
        public static BigInt ModInverse(BigInt a, BigInt m)
        {
            BigInt u = Mod(a, m);
            BigInt v = m;
            BigInt x1 = One;
            BigInt x2 = Zero;
            if (u.IsZero)
            {
                throw new InvalidOperationException("no inverse");
            }
            while (!u.IsZero && !v.IsZero)
            {
                while (u.IsEven)
                {
                    u = Shr(u, 1);
                    x1 = x1.IsEven ? Shr(x1, 1) : Shr(Add(x1, m), 1);
                }
                while (v.IsEven)
                {
                    v = Shr(v, 1);
                    x2 = x2.IsEven ? Shr(x2, 1) : Shr(Add(x2, m), 1);
                }
                if (Compare(u, v) >= 0)
                {
                    u = Sub(u, v);
                    x1 = ModSub(x1, x2, m);
                }
                else
                {
                    v = Sub(v, u);
                    x2 = ModSub(x2, x1, m);
                }
            }
            BigInt result = u.IsZero ? x2 : x1;
            if (ModMul(a, result, m) != null && Compare(Mod(Mul(Mod(a, m), result), m), One) != 0)
            {
                throw new InvalidOperationException("inverse check failed");
            }
            return result;
        }
    }
}
