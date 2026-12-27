using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace WolfDeck;

internal sealed class HardwareMonitor : IDisposable
{
    private ulong lastIdle, lastTotal;
    private nint query, gpu, thermal;
    private bool initialized;

    internal Dictionary<string, TileReading> Sample(bool wantGpu, bool wantThermal)
    {
        var readings = new Dictionary<string, TileReading>();
        if (GetSystemTimes(out ulong idle, out ulong kernel, out ulong user) != 0)
        {
            ulong total = kernel + user;
            if (lastTotal != 0 && total > lastTotal && idle >= lastIdle)
                readings["cpu"] = TileReading.Number(Math.Clamp(100d * (1 - (idle - lastIdle) / (double)(total - lastTotal)), 0, 100), "%");
            lastIdle = idle;
            lastTotal = total;
        }
        var memory = new Memory { Length = (uint)Marshal.SizeOf<Memory>() };
        if (GlobalMemoryStatusEx(ref memory) != 0) readings["ram"] = TileReading.Number(memory.Load, "%");
        if (!wantGpu && !wantThermal) return readings;
        if (!initialized)
        {
            initialized = true;
            if (PdhOpenQuery(null, 0, out query) == 0)
            {
                if (PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", 0, out gpu) != 0) gpu = 0;
                if (PdhAddEnglishCounter(query, @"\Thermal Zone Information(*)\Temperature", 0, out thermal) != 0) thermal = 0;
            }
        }
        if (query == 0 || PdhCollectQueryData(query) != 0) return readings;
        if (wantGpu)
        {
            var engines = Array(gpu).Where(item => item.Name.Contains("_luid_", StringComparison.OrdinalIgnoreCase))
                .GroupBy(item => item.Name[item.Name.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase)..])
                .Select(g => g.Sum(v => v.Value)).ToArray();
            if (engines.Length != 0) readings["gpu"] = TileReading.Number(Math.Clamp(engines.Max(), 0, 100), "%");
        }
        if (wantThermal)
        {
            var temperatures = Array(thermal).Select(item => item.Value - 273.15).Where(t => t is >= -30 and <= 150).ToArray();
            if (temperatures.Length != 0) readings["temp"] = TileReading.Number(temperatures.Max(), "°C");
        }
        return readings;
    }

    private static List<(string Name, double Value)> Array(nint counter)
    {
        var values = new List<(string, double)>();
        if (counter == 0) return values;
        uint bytes = 0, count = 0;
        if (PdhGetFormattedCounterArray(counter, 0x200, ref bytes, ref count, 0) != 0x800007D2 ||
            bytes is 0 or > 1_048_576) return values;
        var memory = Marshal.AllocHGlobal((int)bytes);
        try
        {
            if (PdhGetFormattedCounterArray(counter, 0x200, ref bytes, ref count, memory) != 0) return values;
            int size = Marshal.SizeOf<CounterItem>();
            for (int i = 0; i < Math.Min(count, bytes / size); i++)
            {
                var entry = Marshal.PtrToStructure<CounterItem>(memory + i * size);
                if (entry.Status <= 1 && double.IsFinite(entry.Value) && Marshal.PtrToStringUni(entry.Name) is { } name)
                    values.Add((name, entry.Value));
            }
        }
        finally { Marshal.FreeHGlobal(memory); }
        return values;
    }

    public void Dispose()
    {
        if (query != 0) PdhCloseQuery(query);
        query = 0;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Memory
    {
        internal uint Length, Load;
        internal ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, ExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)] private struct CounterItem
    {
        internal nint Name;
        internal uint Status;
        internal double Value;
    }

    [DllImport("kernel32.dll")] private static extern int GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    [DllImport("kernel32.dll")] private static extern int GlobalMemoryStatusEx(ref Memory memory);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQuery(string? source, nuint user, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounter(nint query, string path, nuint user, out nint counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint bytes, ref uint count, nint items);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(nint query);
}
