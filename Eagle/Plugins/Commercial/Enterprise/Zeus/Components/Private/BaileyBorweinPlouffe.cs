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
using Eagle._Components.Public;

/// <summary>
/// Implements the Bailey-Borwein-Plouffe (BBP) algorithm for computing
/// arbitrary hexadecimal digits of the fractional part of pi without
/// computing the preceding digits.  It uses fixed-point arithmetic with
/// adaptive precision. Only a window shared by both integer bounds is
/// returned. Accumulators and retry state are local to each request.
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

    /// <summary>
    /// Returns a certified, nonnegative integer representing the window.
    /// Uses native residues where safe. The iteration budget includes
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

            BigInteger lower = BigInteger.Zero;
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

            int discard = guardDigits * 4;
            BigInteger first = lower >> discard;
            BigInteger final = (lower + 4L * (last + 1)) >> discard;

            ThrowIfNotReady(interpreter);

            if (first == final)
                return first & ((BigInteger.One << (4 * count)) - 1);

            guardDigits = checked(guardDigits + DefaultGuardDigits);
        }

        throw new ArithmeticException("cannot certify pi digits");
    }

    ///////////////////////////////////////////////////////////////////////////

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
