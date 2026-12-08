using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using RgbSync.Core.Inputs;

namespace RgbSync.App;

/// <summary>
/// Reads GPU temperature and load (from nvidia-smi, which comes with the NVIDIA driver) and CPU load
/// (from a Windows performance counter). Needs no admin rights and no kernel driver.
/// CPU temperature is deliberately not read: on Windows that needs a third-party kernel driver.
/// </summary>
public sealed class SystemMetrics : IMetricSource, IDisposable
{
    private Timer? _timer;
    private PerformanceCounter? _cpu;
    private double? _gpuTemp, _gpuLoad, _cpuLoad;
    private int _busy;

    public bool Running => _timer != null;

    public double? Read(MetricKind kind) => kind switch
    {
        MetricKind.GpuTemperature => _gpuTemp,
        MetricKind.GpuLoad => _gpuLoad,
        MetricKind.CpuLoad => _cpuLoad,
        _ => null,
    };

    public void Start()
    {
        if (_timer != null) return;
        try
        {
            _cpu = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total");
            _cpu.NextValue();
        }
        catch
        {
            try
            {
                _cpu = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                _cpu.NextValue();
            }
            catch { _cpu = null; }
        }
        _timer = new Timer(_ => Poll(), null, 0, 2000);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
        _cpu?.Dispose();
        _cpu = null;
        _gpuTemp = _gpuLoad = _cpuLoad = null;
    }

    public void Dispose() => Stop();

    private void Poll()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            try { _cpuLoad = _cpu is null ? null : Math.Clamp(_cpu.NextValue(), 0, 100); } catch { _cpuLoad = null; }
            ReadNvidia();
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private void ReadNvidia()
    {
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi", "--query-gpu=temperature.gpu,utilization.gpu --format=csv,noheader,nounits")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return;
            string line = p.StandardOutput.ReadLine() ?? "";
            p.WaitForExit(1500);
            var parts = line.Split(',');
            if (parts.Length >= 2
                && double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var t)
                && double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var u))
            {
                _gpuTemp = t;
                _gpuLoad = u;
            }
        }
        catch
        {
            _gpuTemp = _gpuLoad = null;
        }
    }
}
