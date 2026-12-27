/*
 * Program.cs --
 *
 * Copyright (c) 2007-2012 by Joe Mistachkin.  All rights reserved.
 *
 * See the file "license.terms" for information on usage and redistribution of
 * this file, and for a DISCLAIMER OF ALL WARRANTIES.
 *
 * RCS: @(#) $Id: $
 */

using System;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Reflection;

// Run the Release build with absolute Eagle.dll and Zeus.dll paths.
// Set DOTNET_TieredCompilation=0 for comparisons between revisions.
// This standalone tool requires .NET 10; it is not part of the plugin.
Assembly eagle = Assembly.LoadFrom(Path.GetFullPath(args[0]));
Type type = Assembly.LoadFrom(Path.GetFullPath(args[1])).GetType(
    "BaileyBorweinPlouffe", true);
MethodInfo method = type.GetMethod("GetDigits");
// Pass --verify as the third argument for integration checks only.
if (args.Length >= 3 && args[2] == "--verify")
{
    // Exercise the function swap independently of package initialization.
    Type pi = type.Assembly.GetType("Zeus.Pi", true);
    Type result = eagle.GetType("Eagle._Components.Public.Result", true);
    Type interpreter = eagle.GetType(
        "Eagle._Components.Public.Interpreter", true);
    MethodInfo create = interpreter.GetMethod("Create",
        new Type[] { result.MakeByRefType() });

    using (var owner = (IDisposable)create.Invoke(null, new object[] { null }))
    {
        if (owner == null)
            throw new InvalidOperationException("interpreter creation failed");

        object[] saved = { owner, 0L, null };
        object[] added = { owner, null, null, 0L, null };
        object[] remove = { owner, null, 0L, null };

        for (int pass = 0; pass < 2; pass++)
        {
            if (pi.GetMethod("SaveOriginalFunction").Invoke(
                    null, saved).ToString() != "Ok")
                throw new InvalidOperationException("save: " + saved[2]);

            object[] collision = { owner, 0L, null };

            if (pi.GetMethod("CreateAndAddFunction").Invoke(
                    null, added).ToString() != "Ok")
                throw new InvalidOperationException("install: " + added[4]);

            if (pi.GetMethod("SaveOriginalFunction").Invoke(
                    null, collision).ToString() != "Error")
                throw new InvalidOperationException("saved name collision");

            remove[2] = added[3];
            added[3] = 0L;

            if (pi.GetMethod("RemoveFunction").Invoke(
                    null, remove).ToString() != "Ok")
                throw new InvalidOperationException("remove: " + remove[3]);

            if (pi.GetMethod("RestoreOriginalFunction").Invoke(
                    null, saved).ToString() != "Ok")
                throw new InvalidOperationException("restore: " + saved[2]);
        }
        interpreter.GetProperty("IterationLimit").SetValue(owner, -1);
        object[] block = { owner, 1000L, 16, null };
        object[] inside = { owner, 1002L, 8, null };

        if ((string)method.Invoke(null, block) != "349F1C09B075372C" ||
            (string)method.Invoke(null, inside) != "9F1C09B0")
            throw new InvalidDataException("cached subwindow");

        interpreter.GetProperty("IterationLimit").SetValue(owner, 10);

        try
        {
            method.Invoke(null, new object[] { owner, 1000L, 1, null });
            throw new InvalidOperationException("iteration limit ignored");
        }
        catch (TargetInvocationException e)
            when (e.InnerException.Message.Contains("pi iteration limit"))
        {
            // Expected before any expensive work.
        }
    }

    // The old implementation returned C instead of D with zero guards.
    foreach (int guards in new int[] { 0, 1, 4, 8, 16 })
    {
        object[] window = { null, 47L, 1, guards };

        if ((string)method.Invoke(null, window) != "D")
            throw new InvalidDataException("uncertified digit at 47");
    }

    MethodInfo residue = type.GetMethod("Residue",
        BindingFlags.NonPublic | BindingFlags.Static);

    foreach (long d in new long[] {
        1, 4, 5, 6, 4294967294, 4294967295, 4294967296, long.MaxValue
    })
    foreach (long e in new long[] { 0, 1, 37, long.MaxValue })
    foreach (int c in new int[] { 4, -2, -1 })
    {
        long actual = (long)residue.Invoke(null, new object[] { e, d, c });
        BigInteger expected = (BigInteger.ModPow(16, e, d) * c) % d;

        if (actual != (expected.Sign < 0 ? expected + d : expected))
            throw new InvalidDataException($"residue {e}:{d}:{c}");
    }

    MethodInfo single = type.GetMethod("GetDigit");

    for (int n = 1; n <= 16; n++)
    {
        int value = (int)single.Invoke(null, new object[] { null, (long)n });

        if (value.ToString("X")[0] != "243F6A8885A308D3"[n - 1])
            throw new InvalidDataException($"digit {n}");
    }

    // An optional reference file contains uppercase fractional digits,
    // without the integer part or the radix point.
    if (args.Length == 4)
    {
        string digits = File.ReadAllText(args[3]).Trim();
        Random random = new Random(42);

        for (int i = 0; i < 500; i++)
        {
            int start = (i == 0) ? 1 : random.Next(1, 2001);
            int size = (i == 0) ? 4096 : random.Next(1, 129);
            object[] input = { null, (long)start, size, i % 10 };

            if ((string)method.Invoke(null, input) !=
                digits.Substring(start - 1, size))
                throw new InvalidDataException($"window {start}:{size}");
        }

        // Cross the prefix, classic, Bellard, parallel and width cutoffs.
        foreach (var pair in new[] {
            (1, 127), (1, 128), (1, 129), (1, 16384), (512, 16),
            (513, 16), (32768, 1), (32769, 1), (1000, 504), (1000, 505)
        })
        {
            object[] input = { null, (long)pair.Item1, pair.Item2, null };

            if ((string)method.Invoke(null, input) !=
                digits.Substring(pair.Item1 - 1, pair.Item2))
                throw new InvalidDataException($"threshold {pair}");
        }

        MethodInfo bellard = type.GetMethod("Bellard",
            BindingFlags.NonPublic | BindingFlags.Static);

        foreach (int bits in new int[] { 36, 96, 1056 })
        {
            object[] serial = { null, 39999L, bits, 1, null, null };
            object[] parallel = { null, 39999L, bits, 4, null, null };

            bellard.Invoke(null, serial);
            bellard.Invoke(null, parallel);

            if (!Equals(serial[4], parallel[4]) ||
                !Equals(serial[5], parallel[5]))
                throw new InvalidDataException($"parallel bounds {bits}");
        }

        object[] far = { null, 100000L, 256, null };

        if ((string)method.Invoke(null, far) != digits.Substring(99999, 256))
            throw new InvalidDataException("distant window");
    }

    Console.WriteLine("Integration checks passed.");
    return;
}

Console.WriteLine("position,count,iterations,msPerCall,bytesPerCall");

foreach (var item in new[] {
    (1L, 16, 1000, "243F6A8885A308D3"),
    (1L, 4096, 1, "243F6A8885A308D3"),
    (1000L, 16, 40, "349F1C09B075372C"),
    (100000L, 1, 1, "5"),
    (100000L, 16, 1, "535EA16C406363A3"),
    (100000L, 256, 1, "535EA16C406363A3")
})
{
    object[] input = { null, item.Item1, item.Item2, null };
    string expected = (string)method.Invoke(null, input);

    if (expected.Length != item.Item2 ||
        !expected.StartsWith(item.Item4, StringComparison.Ordinal))
        throw new InvalidDataException(expected);

    Stopwatch timer = new Stopwatch();

    for (int sample = 0; sample < 7; sample++)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        timer.Restart();

        for (int i = 0; i < item.Item3; i++)
        {
            if ((string)method.Invoke(null, input) != expected)
                throw new InvalidDataException("inconsistent digits");
        }

        timer.Stop();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        double ms = timer.Elapsed.TotalMilliseconds / item.Item3;
        long allocated = bytes / item.Item3;
        Console.WriteLine(FormattableString.Invariant(
            $"{item.Item1},{item.Item2},{item.Item3},{ms:F6},{allocated}"));
    }
}
