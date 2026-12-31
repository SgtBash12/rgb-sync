using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using RgbSync.Core.Monitoring;

namespace RgbSync.App;

/// <summary>
/// The readings that work without the sensor helper: the graphics card through NVIDIA's own library (it comes with the
/// driver), CPU load and drive space from Windows. No administrator rights and no extra driver.
/// </summary>
public sealed class SystemMetrics : IDisposable
{
    private PerformanceCounter? _cpu;
    private bool _cpuTried;
    private IntPtr _gpu;
    private bool _nvml;
    private DateTime _nextGpuTry = DateTime.MinValue;
    private IReadOnlyList<DriveReading> _drives = Array.Empty<DriveReading>();
    private DateTime _drivesAt = DateTime.MinValue;

    /// <summary>Reads everything once. Called once a second from the monitoring thread only.</summary>
    /// <param name="helperRuns">With the helper running only gaps are filled, so the slow parts are skipped.</param>
    public Readings Read(bool helperRuns)
    {
        double? cpu = null, temp = null, load = null, power = null;
        if (!helperRuns)
        {
            cpu = CpuLoad();
            (temp, load, power) = Gpu();
        }
        return new Readings { TimeUtc = DateTime.UtcNow, CpuLoad = cpu, GpuTemp = temp, GpuLoad = load, GpuPower = power, Drives = Drives() };
    }

    private double? CpuLoad()
    {
        if (!_cpuTried)
        {
            _cpuTried = true;
            foreach (var (category, counter) in new[] { ("Processor Information", "% Processor Utility"), ("Processor", "% Processor Time") })
            {
                try
                {
                    _cpu = new PerformanceCounter(category, counter, "_Total");
                    _cpu.NextValue(); // the first value is always 0
                    return null;
                }
                catch { _cpu = null; }
            }
        }
        try { return _cpu is null ? null : Math.Clamp(_cpu.NextValue(), 0, 100); }
        catch { return null; }
    }

    private (double?, double?, double?) Gpu()
    {
        try
        {
            if (!_nvml)
            {
                if (DateTime.UtcNow < _nextGpuTry) return default;
                _nextGpuTry = DateTime.UtcNow.AddMinutes(1);
                if (nvmlInit_v2() != 0 || nvmlDeviceGetHandleByIndex_v2(0, out _gpu) != 0) return default;
                _nvml = true;
            }
            int r = nvmlDeviceGetTemperature(_gpu, 0, out uint t);
            if (r != 0)
            {
                // The driver was updated or restarted: connect again later.
                _nvml = false;
                nvmlShutdown();
                return default;
            }
            double? load = nvmlDeviceGetUtilizationRates(_gpu, out var u) == 0 ? u.Gpu : null;
            double? power = nvmlDeviceGetPowerUsage(_gpu, out uint mw) == 0 ? mw / 1000.0 : null;
            return (t, load, power);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _nextGpuTry = DateTime.MaxValue; // no NVIDIA driver
            return default;
        }
    }

    private IReadOnlyList<DriveReading> Drives()
    {
        if (DateTime.UtcNow - _drivesAt < TimeSpan.FromMinutes(1)) return _drives;
        _drivesAt = DateTime.UtcNow;
        var list = new List<DriveReading>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize <= 0) continue;
                var letter = d.Name.TrimEnd('\\');
                list.Add(new DriveReading
                {
                    Id = d.Name,
                    Name = string.IsNullOrWhiteSpace(d.VolumeLabel) ? $"Drive {letter}" : $"{d.VolumeLabel} ({letter})",
                    TotalBytes = d.TotalSize,
                    UsedPercent = 100.0 * (d.TotalSize - d.TotalFreeSpace) / d.TotalSize,
                });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* next minute */ }
        return _drives = list;
    }

    public void Dispose()
    {
        _cpu?.Dispose();
        if (_nvml) try { nvmlShutdown(); } catch { }
        _nvml = false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Utilization { public uint Gpu, Memory; }

    // The driver installs nvml.dll in System32; it is only looked for there.
    private const string Nvml = "nvml.dll";
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int nvmlInit_v2();
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int nvmlShutdown();
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint celsius);
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization rates);
    [DllImport(Nvml), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
}
