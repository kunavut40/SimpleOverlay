using System.Runtime.InteropServices;
using Microsoft.Win32;
using SimpleOverlay.Models;

namespace SimpleOverlay.Services;

/// <summary>
/// Detects exact physical cores, logical thread mappings, L3 cache size, and
/// Hybrid P-Core / E-Core topology (e.g. Intel Core i7-14700K 8P/16T + 12E/12T)
/// using Win32 GetLogicalProcessorInformationEx.
/// </summary>
public static class CpuTopologyService
{
    private const int RelationProcessorCore = 0;
    private const int RelationCache = 2;
    private const int ErrorInsufficientBuffer = 122;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(
        int relationshipType,
        IntPtr buffer,
        ref uint returnedLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct GroupAffinity
    {
        public UIntPtr Mask;
        public ushort Group;
        public ushort Reserved0;
        public ushort Reserved1;
        public ushort Reserved2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorRelationship
    {
        public byte Flags;
        public byte EfficiencyClass;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 20)]
        public byte[] Reserved;
        public ushort GroupCount;
        // Followed by GroupAffinity[GroupCount]
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CacheRelationship
    {
        public byte Level;
        public byte Associativity;
        public ushort LineSize;
        public uint CacheSize;
        public int Type;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 18)]
        public byte[] Reserved;
        public ushort GroupCount;
        public GroupAffinity GroupMask;
    }

    public static CpuTopologyInfo Detect()
    {
        string cpuName = ReadCpuName();
        int totalLogical = Environment.ProcessorCount;
        int l3CacheMB = ReadL3CacheMB();

        var rawCores = ReadPhysicalCores();
        if (rawCores.Count == 0)
        {
            // Safe fallback if API fails
            for (int i = 0; i < totalLogical; i++)
            {
                rawCores.Add((0, new[] { i }));
            }
        }

        // Detect hybrid architecture: multiple distinct EfficiencyClass values
        var distinctEff = rawCores.Select(c => c.EfficiencyClass).Distinct().OrderByDescending(x => x).ToList();
        bool isHybrid = distinctEff.Count > 1;
        byte maxEff = distinctEff.Count > 0 ? distinctEff[0] : (byte)0;

        // Secondary hybrid check (e.g., if OS didn't report EfficiencyClass differently, some cores have 2 threads and some have 1)
        if (!isHybrid)
        {
            bool hasSmt = rawCores.Any(c => c.LogicalIds.Length > 1);
            bool hasSingle = rawCores.Any(c => c.LogicalIds.Length == 1);
            if (hasSmt && hasSingle)
            {
                isHybrid = true;
            }
        }

        var cores = new List<PhysicalCoreInfo>();
        int pIdx = 0;
        int eIdx = 0;
        int cIdx = 0;

        foreach (var rc in rawCores)
        {
            bool isP = !isHybrid
                ? true
                : (distinctEff.Count > 1 ? rc.EfficiencyClass == maxEff : rc.LogicalIds.Length > 1);

            string label = isHybrid
                ? (isP ? $"P{pIdx++}" : $"E{eIdx++}")
                : $"C{cIdx++}";

            cores.Add(new PhysicalCoreInfo
            {
                CoreIndex = cores.Count,
                Label = label,
                IsPCore = isP,
                IsHybrid = isHybrid,
                EfficiencyClass = rc.EfficiencyClass,
                LogicalProcessors = rc.LogicalIds
            });
        }

        // Order P-cores first, then E-cores (clean display)
        cores = cores
            .OrderByDescending(c => c.IsPCore)
            .ThenBy(c => c.LogicalProcessors.FirstOrDefault())
            .ToList();

        return new CpuTopologyInfo
        {
            ProcessorName = cpuName,
            PhysicalCoreCount = cores.Count,
            LogicalProcessorCount = totalLogical,
            L3CacheMB = l3CacheMB,
            IsHybrid = isHybrid,
            PCoreCount = isHybrid ? cores.Count(c => c.IsPCore) : cores.Count,
            ECoreCount = isHybrid ? cores.Count(c => !c.IsPCore) : 0,
            Cores = cores
        };
    }

    private static string ReadCpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var val = key?.GetValue("ProcessorNameString")?.ToString()?.Trim();
            if (!string.IsNullOrWhiteSpace(val))
            {
                // Collapse multiple spaces
                return System.Text.RegularExpressions.Regex.Replace(val, @"\s+", " ");
            }
        }
        catch
        {
            // ignore
        }
        return "Windows Processor";
    }

    private static List<(byte EfficiencyClass, int[] LogicalIds)> ReadPhysicalCores()
    {
        var result = new List<(byte, int[])>();
        uint len = 0;
        GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref len);
        if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || len == 0)
            return result;

        IntPtr buf = Marshal.AllocHGlobal((int)len);
        try
        {
            if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buf, ref len))
                return result;

            int offset = 0;
            while (offset < len)
            {
                int relationship = Marshal.ReadInt32(buf, offset);
                int size = Marshal.ReadInt32(buf, offset + 4);
                if (size <= 0) break;

                if (relationship == RelationProcessorCore)
                {
                    // Offset +8 = ProcessorRelationship
                    byte efficiencyClass = Marshal.ReadByte(buf, offset + 9);
                    ushort groupCount = (ushort)Marshal.ReadInt16(buf, offset + 8 + 22);
                    var logicalIds = new List<int>();

                    // GroupAffinity array starts at offset + 8 + 24 = offset + 32
                    int gaOffset = offset + 32;
                    for (int g = 0; g < groupCount; g++)
                    {
                        var ga = Marshal.PtrToStructure<GroupAffinity>(IntPtr.Add(buf, gaOffset + g * Marshal.SizeOf<GroupAffinity>()));
                        ulong mask = ga.Mask.ToUInt64();
                        int groupBase = ga.Group * 64;
                        for (int bit = 0; bit < 64; bit++)
                        {
                            if ((mask & (1UL << bit)) != 0)
                            {
                                logicalIds.Add(groupBase + bit);
                            }
                        }
                    }

                    if (logicalIds.Count > 0)
                    {
                        result.Add((efficiencyClass, logicalIds.ToArray()));
                    }
                }

                offset += size;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }

        return result;
    }

    private static int ReadL3CacheMB()
    {
        uint len = 0;
        GetLogicalProcessorInformationEx(RelationCache, IntPtr.Zero, ref len);
        if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || len == 0)
            return 0;

        IntPtr buf = Marshal.AllocHGlobal((int)len);
        try
        {
            if (!GetLogicalProcessorInformationEx(RelationCache, buf, ref len))
                return 0;

            long totalL3Bytes = 0;
            int offset = 0;
            while (offset < len)
            {
                int relationship = Marshal.ReadInt32(buf, offset);
                int size = Marshal.ReadInt32(buf, offset + 4);
                if (size <= 0) break;

                if (relationship == RelationCache)
                {
                    byte level = Marshal.ReadByte(buf, offset + 8);
                    uint cacheSize = (uint)Marshal.ReadInt32(buf, offset + 12);
                    if (level == 3)
                    {
                        totalL3Bytes += cacheSize;
                    }
                }

                offset += size;
            }

            return (int)Math.Round(totalL3Bytes / (1024.0 * 1024.0));
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }
}
