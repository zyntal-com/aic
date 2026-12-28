using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using AiCoding.Ui;
using Microsoft.Win32;

namespace AiCoding;

enum Level { Good, Busy, Critical }

/// <param name="Part">From 0 to 1.</param>
sealed record Meter(string Name, double Part, string Detail, Level Level);

/// <summary>
/// Watches the PC in the background: processor, memory, graphics card and disk. Everything comes from Windows itself,
/// and is measured every two seconds.
/// </summary>
sealed partial class SystemStats : IDisposable
{
    const double Gb = 1 << 30;
    readonly Options _options;
    readonly string[] _drives;
    readonly Action<string> _warn;
    readonly double _graphicsTotal = GraphicsMemory();
    readonly GraphicsCounters? _graphics;
    readonly Timer _timer;
    readonly Dictionary<string, int> _criticalFor = [];
    readonly HashSet<string> _warned = [];
    (ulong Idle, ulong Total) _before;
    int _measuring;

    /// <summary>The latest measurement.</summary>
    public IReadOnlyList<Meter> Meters { get; private set; } = [];

    /// <param name="folders">The disks of these folders are watched.</param>
    /// <param name="warn">Gets the text when something is nearly full.</param>
    public SystemStats(Options options, IEnumerable<string> folders, Action<string> warn)
    {
        (_options, _warn) = (options, warn);
        _drives = [.. folders.Select(Path.GetPathRoot).OfType<string>().Where(r => r.Length == 3).Distinct(StringComparer.OrdinalIgnoreCase)];
        try { _graphics = new(); } catch (Exception e) when (e is InvalidOperationException or DllNotFoundException) { /* then without the graphics card */ }
        _timer = new Timer(_ => Measure(), null, 0, 2000);
    }

    public void Dispose()
    {
        using var ended = new ManualResetEvent(false);
        if (_timer.Dispose(ended)) ended.WaitOne(2000);
        _graphics?.Dispose();
    }

    void Measure()
    {
        // A slow disk must not make the measurements pile up.
        if (Interlocked.Exchange(ref _measuring, 1) == 1) return;
        try
        {
            if (!_options.SystemStats && !_options.SystemWarnings) { Meters = []; return; }
            var meters = new List<Meter>();
            if (GetSystemTimes(out var idle, out var kernel, out var user))
            {
                // The kernel time includes the idle time.
                var (now, last) = ((Idle: idle, Total: kernel + user), _before);
                _before = now;
                if (last.Total != 0 && now.Total > last.Total) meters.Add(Rate("cpu", 1 - (now.Idle - last.Idle) / (double)(now.Total - last.Total), "", canWarn: false));
            }
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (GlobalMemoryStatusEx(ref memory)) meters.Add(Rate("ram", 1 - memory.Free / (double)memory.Total, $"{(memory.Total - memory.Free) / Gb:F1} of {memory.Total / Gb:F0} GB"));
            if (_graphics?.Read() is { } card)
            {
                // The model takes a fixed part of it on purpose, so this one may be fuller than the others before it is a problem.
                if (_graphicsTotal > 0) meters.Add(Rate("vram", card.Memory / _graphicsTotal, $"{card.Memory / Gb:F1} of {_graphicsTotal / Gb:F0} GB", extra: 0.05));
                meters.Add(Rate("gpu", card.Load, "", canWarn: false));
            }
            foreach (var root in _drives)
                try
                {
                    var drive = new DriveInfo(root);
                    if (drive.IsReady) meters.Add(Disk(root[..2], drive.AvailableFreeSpace / Gb, drive.TotalSize / Gb));
                }
                catch (IOException) { /* a disk that was taken out */ }
            Meters = meters;
            if (_options.SystemWarnings) foreach (var meter in meters) Warn(meter);
        }
        finally { Volatile.Write(ref _measuring, 0); }
    }

    Meter Rate(string name, double part, string detail, bool canWarn = true, double extra = 0)
    {
        part = Math.Clamp(part, 0, 1);
        var red = Math.Min(0.98, _options.RedFrom / 100.0 + extra);
        // A processor or graphics card that works hard is doing its job, so that never becomes red.
        return new(name, part, detail, part >= red && canWarn ? Level.Critical : part >= red - 0.15 ? Level.Busy : Level.Good);
    }

    /// <summary>For a disk it matters how much is free, and not which part: 5% of a large disk is still plenty.</summary>
    public static Meter Disk(string name, double free, double total) =>
        new(name, total <= 0 ? 0 : 1 - free / total, $"{free:F0} GB free", free < Math.Min(15, total * 0.1) ? Level.Critical : free < Math.Min(40, total * 0.2) ? Level.Busy : Level.Good);

    /// <summary>Says it once, when it stays critical, and again only after it was really better in between.</summary>
    void Warn(Meter meter)
    {
        if (meter.Level != Level.Critical)
        {
            _criticalFor[meter.Name] = 0;
            if (meter.Level == Level.Good) _warned.Remove(meter.Name);
            return;
        }
        if ((_criticalFor[meter.Name] = _criticalFor.GetValueOrDefault(meter.Name) + 1) < 3 || !_warned.Add(meter.Name)) return;
        _warn(meter.Name switch
        {
            "ram" => $"The memory of this PC is almost full: {meter.Detail}. The largest programs are {Largest()}. Closing one of them prevents that everything becomes slow.",
            "vram" => $"The memory of the graphics card is almost full: {meter.Detail}. When it runs over, the model becomes many times slower. Close other AI programs or games, or choose a smaller context in /settings.",
            _ => $"Disk {meter.Name} is almost full: {meter.Detail}. Models take the most room: you can remove those that you do not use in /model.",
        });
    }

    static string Largest()
    {
        var sizes = new Dictionary<string, long>();
        foreach (var process in Process.GetProcesses())
            using (process)
                try { sizes[process.ProcessName] = sizes.GetValueOrDefault(process.ProcessName) + process.WorkingSet64; }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { /* just ended, or not ours to see */ }
        return string.Join(", ", sizes.OrderByDescending(p => p.Value).Take(3).Select(p => $"{p.Key} ({p.Value / Gb:F1} GB)"));
    }

    // ---- For the screen ----

    static string Colour(Level level) => level switch { Level.Critical => Color.Error, Level.Busy => Color.Warning, _ => Color.Good };

    static string Bar(Meter meter, int size)
    {
        var full = Math.Clamp((int)Math.Round(meter.Part * size), 0, size);
        return $"{Colour(meter.Level)}{new string('▰', full)}{Color.Dim}{new string('▱', size - full)}";
    }

    /// <summary>All meters in one line, as detailed as the room allows.</summary>
    public string Line(int room)
    {
        var meters = Meters;
        if (!_options.SystemStats || meters.Count == 0) return "";
        string Join(IEnumerable<string> parts) => string.Join($"{Color.Dim}  ", parts);
        string Value(Meter m) => m.Name.EndsWith(':') ? m.Detail.Replace(" free", "") : $"{m.Part * 100:F0}%";
        string[] ways =
        [
            Join(meters.Select(m => $"{Color.Dim}{m.Name} {Bar(m, 5)} {Colour(m.Level)}{Value(m)}")),
            Join(meters.Select(m => $"{Color.Dim}{m.Name} {Colour(m.Level)}{Value(m)}")),
            // Little room: only what needs attention.
            Join(meters.Where(m => m.Level != Level.Good && m.Name is not ("cpu" or "gpu")).Select(m => $"{Color.Dim}{m.Name} {Colour(m.Level)}{Value(m)}")),
        ];
        return ways.FirstOrDefault(w => Screen.VisibleWidth(w) <= room) ?? "";
    }

    /// <summary>For /stats.</summary>
    public IEnumerable<string> Describe() => Meters.Select(m => $"{m.Name,-6}{Bar(m, 24)} {Colour(m.Level)}{m.Part * 100,4:F0}%  {Color.Off}{m.Detail}")
        .Append("").Append($"{Color.Dim}largest programs: {Largest()}");

    // ---- Windows ----

    static double GraphicsMemory()
    {
        // The old way to ask (Win32_VideoController) never gives more than 4 GB.
        var most = 0L;
        try
        {
            using var cards = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var name in cards?.GetSubKeyNames().Where(n => n.Length == 4) ?? [])
                using (var card = cards!.OpenSubKey(name)) most = Math.Max(most, card?.GetValue("HardwareInformation.qwMemorySize") switch
                {
                    long size => size,
                    // Some drivers write the same number in another form.
                    byte[] { Length: 8 } bytes => BitConverter.ToInt64(bytes),
                    byte[] { Length: 4 } bytes => BitConverter.ToUInt32(bytes),
                    int size => (uint)size,
                    _ => 0,
                });
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException) { /* then without a percentage */ }
        return most;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Total, Free, TotalPage, FreePage, TotalVirtual, FreeVirtual, FreeExtended;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    /// <summary>The same numbers that Task Manager shows for the graphics card, through the performance counters of Windows.</summary>
    sealed unsafe partial class GraphicsCounters : IDisposable
    {
        nint _query;
        readonly nint _memory, _load;

        [StructLayout(LayoutKind.Sequential)]
        struct Item { public char* Name; public uint Status; public double Value; }

        public GraphicsCounters()
        {
            if (PdhOpenQueryW(0, 0, out _query) != 0) throw new InvalidOperationException();
            // The English names, as Windows translates them.
            if (PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", 0, out _memory) != 0 | PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", 0, out _load) != 0)
            {
                Dispose();
                throw new InvalidOperationException();
            }
            _ = PdhCollectQueryData(_query);
        }

        public (double Memory, double Load)? Read()
        {
            if (_query == 0 || PdhCollectQueryData(_query) != 0) return null;
            // With two cards, the one in use is the one that matters.
            var memory = Items(_memory).Select(i => i.Value).DefaultIfEmpty().Max();
            // Every program has its own number per part of the card. The busiest part is what Task Manager shows.
            var load = Items(_load).GroupBy(i => i.Name[(i.Name.IndexOf("luid", StringComparison.Ordinal) is > 0 and var at ? at : 0)..]).Select(g => g.Sum(i => i.Value)).DefaultIfEmpty().Max();
            return (memory, Math.Min(1, load / 100));
        }

        static List<(string Name, double Value)> Items(nint counter)
        {
            uint size = 0;
            const uint asDouble = 0x200, moreData = 0x800007D2;
            if (PdhGetFormattedCounterArrayW(counter, asDouble, ref size, out _, null) != moreData) return [];
            var buffer = new byte[size];
            var result = new List<(string, double)>();
            fixed (byte* start = buffer)
            {
                if (PdhGetFormattedCounterArrayW(counter, asDouble, ref size, out var count, start) != 0) return [];
                var items = (Item*)start;
                for (var i = 0; i < count; i++) if (items[i].Status is 0 or 1) result.Add((new string(items[i].Name), items[i].Value));
            }
            return result;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _query, 0) is var query and not 0) _ = PdhCloseQuery(query);
        }

        [LibraryImport("pdh.dll")]
        private static partial uint PdhOpenQueryW(nint source, nint data, out nint query);
        [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial uint PdhAddEnglishCounterW(nint query, string path, nint data, out nint counter);
        [LibraryImport("pdh.dll")]
        private static partial uint PdhCollectQueryData(nint query);
        [LibraryImport("pdh.dll")]
        private static partial uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, byte* buffer);
        [LibraryImport("pdh.dll")]
        private static partial uint PdhCloseQuery(nint query);
    }
}
