using System;

namespace Hearth.Crypto
{
    /// <summary>An affine point on P-256, or the point at infinity.</summary>
    public sealed class EcPoint
    {
        public readonly BigInt X;
        public readonly BigInt Y;
        public readonly bool Infinity;

        public static readonly EcPoint AtInfinity = new EcPoint(null, null, true);

        public EcPoint(BigInt x, BigInt y)
            : this(x, y, false)
        {
        }

        private EcPoint(BigInt x, BigInt y, bool infinity)
        {
            X = x;
            Y = y;
            Infinity = infinity;
        }
    }

    /// <summary>
    /// NIST P-256 (secp256r1) scalar multiplication, enough for TLS 1.2's ECDHE
    /// key exchange. Affine coordinates with a modular inverse per addition: the
    /// slow way, and the easy one to check by hand, which is what matters at this
    /// size. Verified against the published multiples of the base point.
    /// </summary>
    public static class EcP256
    {
        // Curve: y^2 = x^3 - 3x + b over GF(p).
        public static readonly BigInt P =
            BigInt.FromHex("ffffffff00000001000000000000000000000000ffffffffffffffffffffffff");
        public static readonly BigInt B =
            BigInt.FromHex("5ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b");
        public static readonly BigInt N =
            BigInt.FromHex("ffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551");
        public static readonly BigInt Gx =
            BigInt.FromHex("6b17d1f2e12c4247f8bce6e563a440f277037d812deb33a0f4a13945d898c296");
        public static readonly BigInt Gy =
            BigInt.FromHex("4fe342e2fe1a7f9b8ee7eb4a7c0f9e162bce33576b315ececbb6406837bf51f5");

        public static EcPoint BasePoint()
        {
            return new EcPoint(Gx, Gy);
        }

        public static EcPoint Add(EcPoint a, EcPoint b)
        {
            if (a.Infinity)
            {
                return b;
            }
            if (b.Infinity)
            {
                return a;
            }
            if (BigInt.Compare(a.X, b.X) == 0)
            {
                if (BigInt.Compare(a.Y, b.Y) != 0 || BigInt.Compare(a.Y, BigInt.Zero) == 0)
                {
                    return EcPoint.AtInfinity;
                }
                return Double(a);
            }
            // lambda = (y2 - y1) / (x2 - x1)
            BigInt numerator = BigInt.ModSub(b.Y, a.Y, P);
            BigInt denominator = BigInt.ModInverse(BigInt.ModSub(b.X, a.X, P), P);
            BigInt lambda = BigInt.ModMul(numerator, denominator, P);
            BigInt x3 = BigInt.ModSub(BigInt.ModSub(BigInt.ModMul(lambda, lambda, P), a.X, P), b.X, P);
            BigInt y3 = BigInt.ModSub(BigInt.ModMul(lambda, BigInt.ModSub(a.X, x3, P), P), a.Y, P);
            return new EcPoint(x3, y3);
        }

        public static EcPoint Double(EcPoint a)
        {
            if (a.Infinity || BigInt.Compare(a.Y, BigInt.Zero) == 0)
            {
                return EcPoint.AtInfinity;
            }
            // lambda = (3x^2 - 3) / 2y, since a = -3
            BigInt three = BigInt.FromUInt(3);
            BigInt numerator = BigInt.ModSub(
                BigInt.ModMul(three, BigInt.ModMul(a.X, a.X, P), P), three, P);
            BigInt denominator = BigInt.ModInverse(BigInt.ModMul(BigInt.FromUInt(2), a.Y, P), P);
            BigInt lambda = BigInt.ModMul(numerator, denominator, P);
            BigInt x3 = BigInt.ModSub(BigInt.ModMul(lambda, lambda, P), BigInt.ModMul(BigInt.FromUInt(2), a.X, P), P);
            BigInt y3 = BigInt.ModSub(BigInt.ModMul(lambda, BigInt.ModSub(a.X, x3, P), P), a.Y, P);
            return new EcPoint(x3, y3);
        }

        public static EcPoint Multiply(BigInt scalar, EcPoint point)
        {
            EcPoint result = EcPoint.AtInfinity;
            EcPoint addend = point;
            for (int i = 0; i < scalar.BitLength; i++)
            {
                if (scalar.Bit(i))
                {
                    result = Add(result, addend);
                }
                addend = Double(addend);
            }
            return result;
        }

        /// <summary>The ECDHE shared secret: the x coordinate of scalar·point, as 32 bytes.</summary>
        public static byte[] SharedSecret(BigInt privateKey, EcPoint theirPublic)
        {
            EcPoint shared = Multiply(privateKey, theirPublic);
            if (shared.Infinity)
            {
                throw new InvalidOperationException("ECDHE produced the point at infinity");
            }
            return shared.X.ToBytes(32);
        }
    }
}
