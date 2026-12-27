/*
 * BaileyBorweinPlouffe.cs --
 *
 * Copyright (c) 2007-2012 by Joe Mistachkin.  All rights reserved.
 *
 * See the file "license.terms" for information on usage and redistribution of
 * this file, and for a DISCLAIMER OF ALL WARRANTIES.
 *
 * RCS: @(#) $Id: $
 */

using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Eagle._Components.Public;

/// <summary>
/// Implements the Bailey-Borwein-Plouffe (BBP) algorithm for computing
/// arbitrary hexadecimal digits of the fractional part of pi without
/// computing the preceding digits.  It uses fixed-point arithmetic with
/// adaptive precision. Only a window shared by both integer bounds is
/// returned. Bellard ranges and Chudnovsky prefixes use the same
/// certification rule. Accumulators are request-local; cached digits
/// are thread-local. Only the calling thread accesses the interpreter.
/// </summary>
internal static class BaileyBorweinPlouffe
{
    #region Private Constants
    /// <summary>
    /// Initial extra hexadecimal precision. Ambiguous windows are retried.
    /// </summary>
    private const int DefaultGuardDigits = 8;

    //
    // NOTE: Maximum outer iterations between readiness checks.
    //       A single iteration may involve large integers; the interval
    //       is a work bound, not a wall-clock guarantee.
    //
    // HACK: This is purposely not read-only.
    //
    /// <summary>
    /// The number of inner steps performed between successive cancellation
    /// and readiness checks. Nonpositive settings poll on every iteration.
    /// </summary>
    private static long ReadyStepLimit = 256;
    #endregion

    ///////////////////////////////////////////////////////////////////////////

    #region Private Static Data
    //
    // NOTE: Cached BigInteger value of sixteen, used as the base of
    //       repeated modular exponentiation in the main loop.  Caching
    //       avoids a small allocation per inner iteration.
    //
    /// <summary>
    /// The cached big-integer value sixteen, used as the base of the repeated
    /// modular exponentiation in the main loop.
    /// </summary>
    private static readonly BigInteger Sixteen = new BigInteger(16);

    ///////////////////////////////////////////////////////////////////////////

    //
    // NOTE: The "j" denominator offsets and "c" numerator coefficients of
    //       the four terms in the Bailey-Borwein-Plouffe formula:
    //
    //         pi = sum_{k>=0} (1 / 16^k)
    //                * (  4 / (8k + 1)
    //                   - 2 / (8k + 4)
    //                   - 1 / (8k + 5)
    //                   - 1 / (8k + 6) ).
    //
    /// <summary>
    /// The denominator offsets of the four terms of the BBP formula (the "j"
    /// values in 8k + j).
    /// </summary>
    private static readonly int[] J = { 1, 4, 5, 6 };

    /// <summary>
    /// The numerator coefficients of the four terms of the BBP formula (the
    /// "c" values).
    /// </summary>
    private static readonly int[] C = { +4, -2, -1, -1 };
    #endregion

    ///////////////////////////////////////////////////////////////////////////

    #region Public Methods
    /// <summary>
    /// Computes the hexadecimal expansion of the fractional part of pi,
    /// starting at the one-based position <paramref name="startIndex" /> and
    /// continuing for <paramref name="count" /> digits.  Extra internal guard
    /// digits set the initial precision. The supplied interpreter, if any, is
    /// polled periodically so the computation can be cancelled.
    /// </summary>
    /// <param name="interpreter">
    /// The interpreter polled for cancellation, or null for none.
    /// </param>
    /// <param name="startIndex">
    /// The one-based position of the first hexadecimal digit to return; must
    /// be at least one.
    /// </param>
    /// <param name="count">
    /// The number of hexadecimal digits to return; must be at least one.
    /// </param>
    /// <param name="guardDigits">
    /// The number of extra guard digits to compute internally, or null to use
    /// the default.
    /// </param>
    /// <returns>
    /// The requested hexadecimal digits of pi, left-padded with zeros to the
    /// requested count. Range and iteration checks precede allocation.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="startIndex" /> or
    /// <paramref name="count" /> is less than one, or when a non-null
    /// <paramref name="guardDigits" /> is negative.
    /// </exception>
    /// <exception cref="OverflowException">
    /// A derived index or bit width exceeds its representation.
    /// </exception>
    /// <exception cref="ScriptException">
    /// The interpreter is not ready or its iteration limit was exceeded.
    /// </exception>
    /// <exception cref="ArithmeticException">
    /// The requested window is still ambiguous after bounded retries.
    /// </exception>
    public static string GetDigits(
        Interpreter interpreter, /* in: OPTIONAL */
        long startIndex,         /* in */
        int count,               /* in */
        int? guardDigits         /* in: OPTIONAL */
        )
    {
        if (startIndex < 1)
        {
            throw new ArgumentOutOfRangeException(
                "startIndex", "startIndex must be >= 1.");
        }

        if (count < 1)
        {
            throw new ArgumentOutOfRangeException(
                "count", "count must be >= 1.");
        }

        int localGuardDigits = (guardDigits != null) ?
            (int)guardDigits : DefaultGuardDigits;

        if (localGuardDigits < 0)
        {
            throw new ArgumentOutOfRangeException(
                "guardDigits", "guardDigits must be >= 0.");
        }

        BigInteger remainder = ComputeWindow(
            interpreter, startIndex, count, localGuardDigits);

        string result = ToUpperHex(remainder);
        int length = result.Length;

        if (length < count)
        {
            //
            // NOTE: Pad on the left so the requested digit count is
            //       returned even when the leading hex digits are zero.
            //
            result = new string(
                Characters.Zero, count - length) + result;
        }
        else if (length > count)
        {
            //
            // NOTE: BigInteger's "X" formatter can prepend a leading "0"
            //       to disambiguate sign for values whose high byte has
            //       the high bit set; that (and any genuine extra hex
            //       digits) are stripped here.
            //
            result = result.Substring(length - count, count);
        }

        ThrowIfNotReady(interpreter);
        return result;
    }

    ///////////////////////////////////////////////////////////////////////////

    //
    // NOTE: Returns the single hex digit (as a value in [0, 15]) of pi at
    //       one-based position "startIndex".
    //
    /// <summary>
    /// Computes the single hexadecimal digit of the fractional part of pi at
    /// the one-based position <paramref name="startIndex" />, returned as a
    /// value in the range zero through fifteen without string conversion.
    /// </summary>
    /// <param name="interpreter">
    /// The interpreter polled for cancellation, or null for none.
    /// </param>
    /// <param name="startIndex">
    /// The one-based position of the hexadecimal digit to return.
    /// </param>
    /// <returns>
    /// The hexadecimal digit value, in the range zero through fifteen.
    /// </returns>
    public static int GetDigit(
        Interpreter interpreter, /* in: OPTIONAL */
        long startIndex          /* in */
        )
    {
        if (startIndex < 1)
        {
            throw new ArgumentOutOfRangeException(
                "startIndex", "startIndex must be >= 1.");
        }

        return (int)ComputeWindow(
            interpreter, startIndex, 1, DefaultGuardDigits);
    }
    #endregion

    ///////////////////////////////////////////////////////////////////////////

    #region Private Methods
    //
    // NOTE: Throws a ScriptException if the supplied interpreter (if any)
    //       has been asked to cancel or is otherwise not ready.
    //
    /// <summary>
    /// Throws a <see cref="ScriptException" /> when the supplied interpreter,
    /// if any, has been asked to cancel or is otherwise not ready to
    /// continue.
    /// </summary>
    /// <param name="interpreter">
    /// The interpreter to check for readiness, or null for none.
    /// </param>
    /// <exception cref="ScriptException">
    /// Thrown when the interpreter is not ready to continue.
    /// </exception>
    private static void ThrowIfNotReady(
        Interpreter interpreter /* in: OPTIONAL */
        )
    {
        Result error = null;

        if (!IsReady(interpreter, ref error))
            throw new ScriptException(error);
    }

    ///////////////////////////////////////////////////////////////////////////

    //
    // NOTE: Returns true when the supplied interpreter is null (no
    //       cancellation context) or reports itself ready to continue;
    //       otherwise sets "error" to the readiness failure and returns
    //       false.
    //
    /// <summary>
    /// Determines whether the computation may continue, which is the case when
    /// the supplied interpreter is null or reports itself ready.
    /// </summary>
    /// <param name="interpreter">
    /// The interpreter to check for readiness, or null for none.
    /// </param>
    /// <param name="error">
    /// Upon a not-ready result, receives the readiness failure.
    /// </param>
    /// <returns>
    /// Non-zero when the computation may continue; otherwise, zero.
    /// </returns>
    private static bool IsReady(
        Interpreter interpreter, /* in: OPTIONAL */
        ref Result error         /* out */
        )
    {
        return (interpreter == null) || (Interpreter.Ready(
            interpreter, null, ref error) == ReturnCode.Ok);
    }

    ///////////////////////////////////////////////////////////////////////////

    /// <summary>
    /// Computes a signed BBP component's canonical residue. Reduced
    /// 32-bit factors have a product that always fits in 64 bits.
    /// </summary>
    /// <param name="exponent">Nonnegative exponent of sixteen.</param>
    /// <param name="modulus">Positive denominator.</param>
    /// <param name="coefficient">Small signed BBP coefficient.</param>
    /// <returns>A residue in [0, modulus).</returns>
    private static long Residue(
        long exponent,
        long modulus,
        int coefficient
        )
    {
        if (modulus == 1)
            return 0;

        if (modulus > UInt32.MaxValue)
        {
            BigInteger power = BigInteger.ModPow(
                Sixteen, exponent, modulus);

            long signed = (long)((power * coefficient) % modulus);

            return (signed < 0) ? signed + modulus : signed;
        }

        ulong divisor = (ulong)modulus;
        ulong factor = 16 % divisor;
        ulong product = (ulong)Math.Abs(coefficient) % divisor;

        while (exponent != 0)
        {
            if ((exponent & 1) != 0)
                product = (product * factor) % divisor;

            exponent >>= 1;

            if (exponent != 0)
                factor = (factor * factor) % divisor;
        }

        if ((coefficient < 0) && (product != 0))
            product = divisor - product;

        return (long)product;
    }

    ///////////////////////////////////////////////////////////////////////////

    /// <summary>Bellard (1997), equation 1: signed weights.</summary>
    private static readonly int[] Weights = { -32, -1, 256, -64, -4, -4, 1 };

    /// <summary>Offsets for the two 4k and five 10k denominators.</summary>
    private static readonly int[] Offsets = { 1, 3, 1, 3, 5, 7, 9 };

    /// <summary>First position of the cached block.</summary>
    [ThreadStatic] private static long cachedStart;

    /// <summary>Zero invalidates the block during publication.</summary>
    [ThreadStatic] private static int cachedCount;

    /// <summary>At most 256 digits; never retains an interpreter.</summary>
    [ThreadStatic] private static BigInteger cachedValue;

    /// <summary>
    /// Sum floors over a disjoint half-open Bellard range. Pure arithmetic:
    /// no interpreter access, shared accumulators or floating point.
    /// </summary>
    /// <param name="begin">First term.</param>
    /// <param name="end">Exclusive upper index.</param>
    /// <param name="origin">Binary offset less the six scale bits.</param>
    /// <param name="bits">Fixed-point precision.</param>
    /// <returns>Translated lower bound for this range.</returns>
    private static BigInteger SumRange(
        long begin, long end, long origin, int bits
        )
    {
        BigInteger sum = BigInteger.Zero;

        //
        // Divide in base 2^32. Each remainder fits in 32 bits and
        // each lane sums at most 7 * 4096 digits before propagation.
        //
        int words = (bits + 31) / 32;
        ulong[] lanes = ((end <= 429496729L) && (bits <= 2048)) ?
            new ulong[words] : null;

        for (long k = begin; k < end; k++)
        {
            long exponent = origin - 10 * k;

            for (int i = 0; i < Weights.Length; i++)
            {
                long d = ((i < 2) ? 4 : 10) * k + Offsets[i];
                int c = ((k & 1) == 0) ? Weights[i] : -Weights[i];
                BigInteger numerator;
                BigInteger divisor;

                if (exponent >= 0)
                {
                    long r = Residue(exponent / 4, d,
                        c << (int)(exponent & 3));

                    if (lanes != null)
                    {
                        ulong rest = (ulong)r;
                        int shift = bits - (words - 1) * 32;

                        for (int j = 0; j < words; j++)
                        {
                            ulong wide = rest << shift;
                            ulong digit = wide / (ulong)d;

                            lanes[j] += digit;
                            rest = wide - digit * (ulong)d;
                            shift = 32;
                        }

                        continue;
                    }

                    numerator = new BigInteger(r) << bits;
                    divisor = d;
                }
                else
                {
                    int shift = checked((int)(bits + exponent));
                    numerator = new BigInteger(c) << Math.Max(0, shift);
                    divisor = new BigInteger(d) << Math.Max(0, -shift);

                    if (c < 0)
                        numerator -= divisor - 1;
                }

                sum += numerator / divisor;
            }
        }

        if (lanes != null)
        {
            BigInteger block = BigInteger.Zero;

            foreach (ulong lane in lanes)
                block = (block << 32) + lane;

            sum += block;
        }

        return sum;
    }

    ///////////////////////////////////////////////////////////////////////////

    /// <summary>
    /// Bound a scaled Bellard window. The caller polls between batches;
    /// each worker owns one range and reduction order is deterministic.
    /// </summary>
    /// <param name="owner">Optional interpreter on the calling thread.</param>
    /// <param name="position">Zero-based hex offset.</param>
    /// <param name="bits">Total precision including guards.</param>
    /// <param name="workers">Maximum simultaneous ranges.</param>
    /// <param name="lower">Inclusive lower bound on the floor.</param>
    /// <param name="upper">Inclusive upper bound on the floor.</param>
    private static void Bellard(
        Interpreter owner, long position, int bits, int workers,
        out BigInteger lower, out BigInteger upper
        )
    {
        long origin = 4 * position - 6;
        long terms = (origin + bits) / 10 + 3;
        BigInteger sum = BigInteger.Zero;
        BigInteger[] results = new BigInteger[workers];
        int chunk = (int)Math.Min(4096L, Math.Max(1L,
            System.Threading.Interlocked.Read(ref ReadyStepLimit)));

        ParallelOptions options = new ParallelOptions();

        options.TaskScheduler = TaskScheduler.Default;
        options.MaxDegreeOfParallelism = workers;

        for (long start = 0; start < terms; )
        {
            ThrowIfNotReady(owner);
            long first = start;
            int size = (int)Math.Max(1L, chunk / (1 + bits / 1024));
            int active = (int)Math.Min(workers,
                (terms - first + size - 1) / size);

            if (active == 1)
            {
                sum += SumRange(first, Math.Min(terms, first + size),
                    origin, bits);
            }
            else
            {
                Parallel.For(0, active, options,
                    delegate(int index)
                    {
                        long from = first + index * size;

                        results[index] = SumRange(from,
                            Math.Min(terms, from + size), origin, bits);
                    });

                for (int i = 0; i < active; i++)
                    sum += results[i];
            }

            start += active * size;
        }

        //
        // First omitted binary exponent <= -21. The sum of absolute
        // weights is 362; 362 * 2^-21 / (1 - 2^-10) < 1. Allow either
        // tail sign and strictly less than one unit per signed floor.
        //
        lower = sum - 1;
        upper = sum + 7 * (BigInteger)terms;
    }

    /// <summary>
    /// Binary splitting for the Chudnovsky series. Combining adjacent
    /// ranges composes their product ratios and weighted sums exactly.
    /// </summary>
    /// <param name="owner">Calling interpreter, if any.</param>
    /// <param name="a">Inclusive index.</param>
    /// <param name="b">Exclusive index.</param>
    /// <param name="p">Product numerator.</param>
    /// <param name="q">Product denominator.</param>
    /// <param name="t">Weighted sum numerator over q.</param>
    private static void Split(
        Interpreter owner, int a, int b, out BigInteger p,
        out BigInteger q, out BigInteger t
        )
    {
        if (b - a == 1)
        {
            if ((a & 63) == 0)
                ThrowIfNotReady(owner);

            BigInteger k = a;

            p = (a == 0) ? BigInteger.One :
                (6 * k - 5) * (2 * k - 1) * (6 * k - 1);
            q = (a == 0) ? BigInteger.One :
                10939058860032000L * k * k * k;
            t = p * (13591409 + 545140134 * k);

            if ((a & 1) != 0)
                t = -t;

            return;
        }

        int middle = a + (b - a) / 2;
        BigInteger rightP, rightQ, rightT;

        Split(owner, a, middle, out p, out q, out t);
        Split(owner, middle, b, out rightP, out rightQ, out rightT);
        t = t * rightQ + p * rightT;
        p *= rightP;
        q *= rightQ;
    }

    /// <summary>
    /// Enclose a scaled prefix using consecutive alternating sums and
    /// an integer square root. No floating point precision assumption.
    /// </summary>
    /// <param name="owner">Optional calling interpreter.</param>
    /// <param name="bits">Fractional bits including guards.</param>
    /// <param name="lower">Lower bound on the scaled floor.</param>
    /// <param name="upper">Upper bound on the scaled floor.</param>
    private static void Prefix(
        Interpreter owner, int bits, out BigInteger lower,
        out BigInteger upper
        )
    {
        int n = bits / 46 + 2;
        BigInteger p, q, t, u, v, w;

        Split(owner, 0, n, out p, out q, out t);
        Split(owner, n, n + 1, out u, out v, out w);

        //
        // The product ratio is below 72 / 10939058860032000;
        // the linear weight grows by less than 42x. The alternating
        // terms therefore decrease and adjacent sums bracket the limit.
        //
        BigInteger adjacent = t * v + p * w;
        t *= v;
        q *= v;

        BigInteger radicand = new BigInteger(10005) << (2 * bits);
        BigInteger root = BigInteger.One << (bits + 7);

        while (true)
        {
            ThrowIfNotReady(owner);
            BigInteger next = (root + radicand / root) >> 1;

            if (next >= root)
                break;

            root = next;
        }

        BigInteger factor = 426880 * q;

        lower = factor * root / BigInteger.Max(t, adjacent);
        upper = factor * (root + 1) / BigInteger.Min(t, adjacent);
    }

    /// <summary>
    /// Returns a certified, nonnegative integer representing the window.
    /// Selects a backend by window shape. The iteration budget includes
    /// retries; checked arithmetic rejects unrepresentable dimensions.
    /// </summary>
    /// <param name="interpreter">Optional owner for limits and readiness.</param>
    /// <param name="startIndex">One-based hexadecimal position.</param>
    /// <param name="count">Positive window width.</param>
    /// <param name="guardDigits">Nonnegative initial extra precision.</param>
    /// <returns>The requested digits as an unsigned magnitude.</returns>
    private static BigInteger ComputeWindow(
        Interpreter interpreter,
        long startIndex,
        int count,
        int guardDigits
        )
    {
        long position = startIndex - 1;
        long budget = (interpreter != null) ? interpreter.IterationLimit : -1;
        long interval = Math.Max(1L,
            System.Threading.Interlocked.Read(ref ReadyStepLimit));

        for (int attempt = 0; attempt < 5; attempt++)
        {
            ThrowIfNotReady(interpreter);

            int width = checked(count + guardDigits);
            int bits = checked(4 * width);
            long last = checked(position + width);

            if (last > (long.MaxValue - 6) / 8)
                throw new ArgumentOutOfRangeException("startIndex");

            if (budget >= 0)
            {
                if (last >= budget)
                    throw new ScriptException("pi iteration limit exceeded");

                budget -= last + 1;
            }

            bool cache = (interpreter != null) && (count <= 256) &&
                (guardDigits == DefaultGuardDigits) && (budget < 0);
            long offset = startIndex - cachedStart;

            if (cache && (offset >= 0) && (offset <= cachedCount - count))
            {
                int shift = 4 * (cachedCount - count - (int)offset);

                return (cachedValue >> shift) &
                    ((BigInteger.One << (4 * count)) - 1);
            }

            BigInteger lower, upper;

            if ((position == 0) && (count >= 128) && (width <= 65536))
            {
                Prefix(interpreter, bits, out lower, out upper);
            }
            else if ((position >= 512) && (bits <= 2048))
            {
                int workers = (position >= 32768) ?
                    Math.Min(4, Environment.ProcessorCount) : 1;

                Bellard(interpreter, position, bits, workers,
                    out lower, out upper);
            }
            else
            {
                Classic(interpreter, position, last, bits, interval,
                    out lower, out upper);
            }

            int discard = guardDigits * 4;
            BigInteger first = lower >> discard;
            BigInteger final = upper >> discard;

            ThrowIfNotReady(interpreter);

            if (first == final)
            {
                BigInteger value = first &
                    ((BigInteger.One << (4 * count)) - 1);

                if (cache)
                {
                    cachedCount = 0;
                    cachedStart = startIndex;
                    cachedValue = value;
                    cachedCount = count;
                }

                return value;
            }

            guardDigits = checked(guardDigits + DefaultGuardDigits);
        }

        throw new ArithmeticException("cannot certify pi digits");
    }

    ///////////////////////////////////////////////////////////////////////////

    /// <summary>Original certified BBP fallback for other shapes.</summary>
    /// <param name="interpreter">Optional calling interpreter.</param>
    /// <param name="position">Zero-based hex offset.</param>
    /// <param name="last">Final included index.</param>
    /// <param name="bits">Fixed-point precision.</param>
    /// <param name="interval">Readiness polling interval.</param>
    /// <param name="lower">Lower bound on the floor.</param>
    /// <param name="upper">Upper bound on the floor.</param>
    private static void Classic(
        Interpreter interpreter, long position, long last, int bits,
        long interval, out BigInteger lower, out BigInteger upper
        )
    {
        lower = BigInteger.Zero;
        ulong partial = 0;

        //
        // With at most 40 bits per quotient, 2^24 terms fit in a
        // UInt64 accumulator. Restrict all denominators to 24 bits
        // as well so the shifted numerator cannot overflow.
        //
        bool narrow = (bits <= 40) && (last < (1L << 21));
        long remaining = interval;
        int tick = Environment.TickCount;

        for (long k = 0; k <= last; k++)
        {
            if ((--remaining == 0) || ((interpreter != null) &&
                ((remaining & 15) == 0) &&
                (unchecked((uint)(Environment.TickCount - tick)) >= 25)))
            {
                ThrowIfNotReady(interpreter);
                remaining = interval;
                tick = Environment.TickCount;
            }

            for (int index = 0; index < J.Length; index++)
            {
                long denominator = 8 * k + J[index];
                int coefficient = C[index];
                BigInteger numerator;

                if (k <= position)
                {
                    //
                    // Discard only multiples of 2^bits in the
                    // quotient. The same translation applies to
                    // both bounds, including across a window wrap.
                    //
                    long residue = Residue(
                        position - k, denominator, coefficient);

                    if (residue == 0)
                        continue;

                    if (narrow)
                    {
                        partial += ((ulong)residue << bits) /
                            (ulong)denominator;

                        continue;
                    }

                    numerator = new BigInteger(residue) << bits;
                }
                else
                {
                    int shift = (int)(last - k) * 4;
                    numerator = new BigInteger(coefficient) << shift;
                }

                //
                // Division truncates toward zero. Bias negative
                // numerators to obtain mathematical floor instead.
                //
                if (numerator.Sign < 0)
                    numerator -= denominator - 1;

                lower += numerator / denominator;
            }
        }

        //
        // Each floor loses strictly less than one unit. Each
        // omitted quartet is positive (the positive term has the
        // smallest denominator and the weights sum to zero).
        // The scaled tail is below 8 / (15 * (8*(last+1)+1))
        // by the geometric series, hence below one. Thus the
        // exact floor lies in [lower, lower + 4*(last+1)].
        // Compare BEFORE masking; signed right shifts floor.
        //
        if (narrow)
            lower += partial;

        upper = lower + 4L * (last + 1);
    }

    //
    // NOTE: Returns the uppercase hexadecimal representation of "value"
    //       (sign byte stripping is handled by the caller's substring
    //       logic in GetDigits).
    //
    /// <summary>
    /// Returns the uppercase hexadecimal representation of the supplied value;
    /// any sign-byte stripping is handled by the caller.
    /// </summary>
    /// <param name="value">
    /// The value to format.
    /// </param>
    /// <returns>
    /// The uppercase hexadecimal representation of the value.
    /// </returns>
    private static string ToUpperHex(
        BigInteger value /* in */
        )
    {
        if (value.IsZero)
            return Characters.Zero.ToString();

        return value.ToString(Characters.X.ToString());
    }
    #endregion
}
