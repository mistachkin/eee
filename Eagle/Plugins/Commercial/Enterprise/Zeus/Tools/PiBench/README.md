# Zeus BBP measurements

Linux x64, Intel Xeon Platinum 8573C, SDK 10.0.100, runtime 10.0.0.
Zeus and Eagle: Release, NetStandard21, patch level disabled.
Eagle manifest: f97357e9c0032d9abac6f4ada82fc885fd3d03a5.
Base: fa5483873ea57498eb6295526e2b7e658a137b08 (PR 1 runner).
v2, v3 and v4 are the cumulative changes in PRs 2, 3 and 4.

Each cell is median milliseconds per call across seven samples after
one warm-up call. Allocation is median current-thread bytes per call,
not peak memory. See samples.csv for repetitions and raw values.
Runs were sequential on a shared machine, without CPU pinning. These
are kernel calls via reflection with a null interpreter, including
formatting and string comparison. They exclude plugin load, command
dispatch and actual interpreter readiness polling.

Position | Count | Base | v2 | v3 | v4 | Speedup | Bytes base / v4
---:|---:|---:|---:|---:|---:|---:|---:
1 | 16 | 0.11036 | 0.09326 | 0.02115 | 0.02241 | 4.92x | 39464 / 10584
1 | 4096 | 143.31750 | 135.88270 | 51.42290 | 50.87630 | 2.82x | 215281752 / 81732800
1000 | 16 | 2.09040 | 2.06206 | 1.57364 | 1.08342 | 1.93x | 603544 / 489768
100000 | 1 | 284.85150 | 280.28980 | 167.17620 | 40.61460 | 7.01x | 90316736 / 392
100000 | 16 | 281.52580 | 294.10190 | 208.06350 | 130.79400 | 2.15x | 102366384 / 48009464
100000 | 256 | 434.33480 | 413.96030 | 338.03540 | 252.38840 | 1.72x | 271738448 / 192436664

Build the runner with the .NET 10 SDK in this directory:

    dotnet build -c Release
    export DOTNET_TieredCompilation=0
    dotnet bin/Release/net10.0/PiBench.dll /path/Eagle.dll /path/Zeus.dll

For the final revision append --verify ref.txt to run integration and
full-window differential checks. Generate ref.txt independently using
Python with mpmath 1.3.0 (test data only):

    from mpmath import mp
    mp.prec = 410000
    with open("ref.txt", "w") as f:
        f.write(f"{int(mp.pi * 16**101000):X}"[1:])

The benchmark deliberately uses GetDigits even for count 1. The numeric
GetDigit shortcut is tested separately. The sharp difference between
one and sixteen digits reflects the bounded UInt64 accumulator; longer
windows still use BigInteger division. No parallelism or caching.
