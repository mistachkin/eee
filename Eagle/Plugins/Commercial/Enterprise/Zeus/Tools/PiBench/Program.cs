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
using System.Reflection;

// Run the Release build with absolute Eagle.dll and Zeus.dll paths.
// Set DOTNET_TieredCompilation=0 for comparisons between revisions.
// This standalone tool requires .NET 10; it is not part of the plugin.
Assembly.LoadFrom(Path.GetFullPath(args[0]));
Type type = Assembly.LoadFrom(Path.GetFullPath(args[1])).GetType(
    "BaileyBorweinPlouffe", true);
MethodInfo method = type.GetMethod("GetDigits");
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
