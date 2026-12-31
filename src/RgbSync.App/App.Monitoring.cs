using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using RgbSync.Core.Fans;
using RgbSync.Core.Model;
using RgbSync.Core.Monitoring;

namespace RgbSync.App;

/// <summary>2.0: readings once a second, health alerts, the desktop readout and the cooling check.</summary>
public partial class App
{
    private readonly SystemMetrics _metrics = new();
    private SensorClient? _sensors;
    private Thread? _readings;
    private readonly ManualResetEventSlim _stopReadings = new();
    private DispatcherTimer? _monitorTimer;
    private OverlayWindow? _overlay;
    private DateTime _sensorsSince = DateTime.MaxValue;
    private string? _lastSensorError;

    public MonitorHub Monitor { get; private set; } = null!;
    public FanController Fans { get; private set; } = null!;
    private readonly FanClient _fanClient = new();
    /// <summary>The PC sleeps or the helper is being replaced: the BIOS has the fans.</summary>
    private volatile bool _fansOnHold;
    private string? _lastFanProblem;

    /// <summary>The newest frame from the helper, or null when it isn't running.</summary>
    public SensorFrame? SensorFrame => _sensors?.Latest;

    public enum SensorState { NotInstalled, Starting, Outdated, NoDriver, Running }

    public SensorState Sensors => SensorFrame is not { } f ? (SensorSetup.Installed ? SensorState.Starting : SensorState.NotInstalled)
        : f.HelperVersion != Core.Monitoring.SensorFrame.BundledHelper && SensorSetup.Available ? SensorState.Outdated
        : !f.DriverInstalled ? SensorState.NoDriver
        : SensorState.Running;

    private void InitMonitoring()
    {
        Monitor = new MonitorHub(Store.Folder, Settings.Health);
        Monitor.Alert += a => Dispatcher.BeginInvoke(() => OnHealthAlert(a));
        Monitor.CheckEnded += c => Dispatcher.BeginInvoke(() => OnCheckEnded(c));
        Fans = new FanController(Settings.Cooling);
        Monitor.Health.Testing = () => Fans.Testing;
        Fans.CalibrationEnded += c => Dispatcher.BeginInvoke(() => OnCalibrationEnded(c));
        Monitor.Health.FansLearned += () => Dispatcher.BeginInvoke(SaveSettings);
        try
        {
            var boot = DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
            if (Monitor.Crashes.Begin(DateTime.UtcNow, boot, Settings.Health) is { } crash)
            {
                Log.Warn($"The PC went down without a proper shutdown at {crash.TimeUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}. {crash.Verdict}");
                Dispatcher.BeginInvoke(() => Toast.Show(this, "The PC restarted unexpectedly", crash.Verdict, warning: true,
                    ("See the last readings", () => ShowPage(AppPage.Health))), DispatcherPriority.ApplicationIdle);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Crash log", ex); }
    }

    private void StartMonitoring()
    {
        _sensors = new SensorClient(SensorSetup.RunTask);
        _sensors.Start();
        _readings = new Thread(ReadLoop) { IsBackground = true, Name = "Control Center readings" };
        _readings.Start();
        _monitorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _monitorTimer.Tick += (_, _) => MonitorTick();
        _monitorTimer.Start();
        ApplyOverlay();
    }

    private void ReadLoop()
    {
        string? lastProblem = null;
        while (!_stopReadings.Wait(1000))
        {
            try
            {
                var frame = _sensors?.Latest;
                var now = _metrics.Read(helperRuns: frame != null);
                var r = frame is null ? now : Readings.From(frame).FillFrom(now) with { TimeUtc = now.TimeUtc };
                bool nothing = r.CpuTemp is null && r.CpuLoad is null && r.GpuTemp is null && r.Fans.Count == 0;
                // The fans come first: a full disk must not stop them.
                DriveFans(frame, r);
                if (nothing) Monitor.NoReading(now.TimeUtc);
                else Monitor.Add(r);
                lastProblem = null;
            }
            catch (Exception ex)
            {
                // For example a full disk. Readings go on, and the same problem is logged once.
                if (ex.Message != lastProblem) Log.Error("Reading the sensors", ex);
                lastProblem = ex.Message;
            }
        }
    }

    /// <summary>
    /// Once a second: works out the fan speeds and sends them to the helper. When this stops for any reason, the helper
    /// gives the fans back to the BIOS after five seconds.
    /// </summary>
    private void DriveFans(SensorFrame? frame, Readings r)
    {
        var known = Monitor.Locked(() => Settings.Health.KnownFans.ToArray());
        bool ready = frame?.Fans != null && !_fansOnHold;
        // The cooling check compares with earlier months, so the BIOS runs the fans during it as it always did.
        var command = Fans.Next(DateTime.UtcNow, ready ? r : null, frame?.Fans, known, hold: Monitor.Check is { Running: true });
        if (command is null || !ready) _fanClient.Release();
        else _fanClient.Send(command);
        if (_fansOnHold) _fanClient.Release();
    }

    /// <summary>Gives the fans to the BIOS right now, before the PC sleeps or the helper is replaced, or takes them again.</summary>
    public void HoldFans(bool hold)
    {
        _fansOnHold = hold;
        if (hold) _fanClient.Release();
    }

    public void SetFanControl(bool on)
    {
        Fans.Locked(s => s.FanControl = on);
        if (!on) _fanClient.Release();
        Log.Info(on ? "Fan control on" : "Fan control off, the BIOS runs the fans");
        SaveSettings();
    }

    private void OnCalibrationEnded(CalibrationRun run)
    {
        Log.Info("Fan calibration: " + (run.Problem ?? "done") + string.Concat(run.Results.Select(r =>
            $"; {r.Key} top {r.Value.TopRpm:0} rpm, lowest {r.Value.LowestStable:0}%{(r.Value.Stopped ? "" : " (didn't stop)")}{(r.Value.Responds ? "" : ", doesn't follow")}")));
        SaveSettings();
        _window?.RefreshPage();
    }

    private int _monitorTicks;

    private void MonitorTick()
    {
        _overlay?.Update(Monitor.Now);
        _panel?.UpdateReadings(Monitor.Now);
        if (_monitorTicks++ % 10 != 0) return;

        var error = SensorFrame?.Error;
        if (error != null && error != _lastSensorError) Log.Warn("Sensor helper: " + error);
        _lastSensorError = error;
        var fans = SensorFrame?.Fans;
        var problem = fans?.Problem ?? (fans is { Held.Count: > 0 } ? "The BIOS gets these headers back after a restart: " + string.Join(", ", fans.Held) : null);
        if (problem != null && problem != _lastFanProblem) Log.Warn("Fans: " + problem);
        _lastFanProblem = problem;

        // Blender closed in the middle of a render: there is no "done" to wait for.
        if (Monitor.Locked(() => Monitor.Renders.Running) != null && !ProcessRuns("blender")) Monitor.Locked(() => { Monitor.Renders.Abandon(); return 0; });

        if (Monitor.Now is { CpuTemp: not null, CaseTemp: not null }) { if (_sensorsSince == DateTime.MaxValue) _sensorsSince = DateTime.UtcNow; }
        else _sensorsSince = DateTime.MaxValue;
        RemindOfCoolingCheck();
    }

    private static bool ProcessRuns(string name)
    {
        var all = Process.GetProcessesByName(name);
        foreach (var p in all) p.Dispose();
        return all.Length > 0;
    }

    private void MonitorSleeping(bool asleep)
    {
        HoldFans(asleep);
        try { Monitor.Locked(() => { if (asleep) Monitor.Crashes.Sleeping(); else Monitor.Crashes.Awake(); return 0; }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Crash log", ex); }
    }

    private void StopMonitoring()
    {
        // Closing the connection gives the fans back to the BIOS.
        _fanClient.Dispose();
        _monitorTimer?.Stop();
        _stopReadings.Set();
        _readings?.Join(2000);
        _sensors?.Dispose();
        _overlay?.Close();
        _overlay = null;
        Toast.CloseAll();
        _metrics.Dispose();
        Monitor.Dispose();
    }

    // ---------- alerts ----------

    private void OnHealthAlert(HealthAlert a)
    {
        Log.Warn($"Health alert: {a.Title}. {a.Text}");
        bool urgent = a.Kind is AlertKind.FanStopped or AlertKind.TooHot;
        if (urgent) Engine.Flash(new Rgb(255, 30, 0), 3);
        var page = a.Kind == AlertKind.FanStopped ? AppPage.Cooling : AppPage.Health;
        Toast.Show(this, a.Title, a.Text, warning: true, (page == AppPage.Cooling ? "Open Cooling" : "Open Health", () => ShowPage(page)));
        _window?.RefreshPage();
    }

    public void SendTestAlert()
    {
        Engine.Flash(new Rgb(255, 30, 0), 3);
        Toast.Show(this, "This is a test alert", "Real ones look like this, and the case pulses red as it does now.", warning: true);
    }

    // ---------- cooling check ----------

    private void RemindOfCoolingCheck()
    {
        if (!Settings.CoolingReminder || _locked || _idle || Monitor.Check is { Running: true }) return;
        // Not right after the start, not during a render, and at most once a week.
        if (_sensorsSince == DateTime.MaxValue || DateTime.UtcNow - _sensorsSince < TimeSpan.FromMinutes(20)) return;
        if (DateTime.UtcNow - Settings.LastCoolingReminderUtc < TimeSpan.FromDays(7) || Monitor.Now?.GpuLoad > 40) return;
        if (!Monitor.Locked(() => Monitor.Cooling.IsDue(DateTime.UtcNow))) return;
        Settings.LastCoolingReminderUtc = DateTime.UtcNow;
        SaveSettings();
        bool first = Monitor.Locked(() => Monitor.Cooling.Results.Count) == 0;
        Toast.Show(this, first ? "Do the first cooling check?" : "Time for the monthly cooling check",
            "It takes 10 minutes and keeps the CPU busy, so start it when you take a break." + (first ? " Later checks are compared with this one." : ""),
            warning: false, ("Start now", () => { StartCoolingCheck(); ShowPage(AppPage.Health); }), ("Later", () => { }));
    }

    public void StartCoolingCheck()
    {
        Monitor.StartCoolingCheck(DateTime.UtcNow);
        Log.Info("Cooling check started");
    }

    private void OnCheckEnded(CoolingCheckRun check)
    {
        Log.Info(check.Result is { } r ? $"Cooling check: {r.Rise:0.0} °C above the case air at {r.CpuPower:0} W" : "Cooling check stopped: " + check.Problem);
        if (check.Result != null && _window is null)
            Toast.Show(this, "Cooling check done", CoolingSummary(), warning: false, ("Show", () => ShowPage(AppPage.Health)));
        _window?.RefreshPage();
    }

    public string CoolingSummary() => Monitor.Locked(() =>
    {
        var c = Monitor.Cooling;
        if (c.Results.Count == 0) return "No cooling check yet";
        if (c.WarmerThanNew is not { } w) return "First cooling check done, the next ones are compared with it";
        return w >= CoolingHistory.CleanAt ? $"{w:0.0} °C warmer than the first check, time to clean"
            : w >= 1 ? $"{w:0.0} °C warmer than the first check" : "Last cooling check: as good as new";
    });

    // ---------- renders ----------

    private void FollowRender(string signal, string path)
    {
        if (signal != "render-started")
        {
            try { Monitor.Locked(() => Monitor.Renders.Finished(cancelled: signal == "render-failed", DateTime.UtcNow)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Saving the render", ex); } // the lights still say it's done
            _window?.RefreshPage();
            return;
        }
        string name = "";
        try { name = ReadSignal(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (name.Length == 0 && !File.Exists(path)) return; // the same file was handled a moment ago
        Monitor.Locked(() => { Monitor.Renders.Started(name.Length > 60 ? name[..60] : name, DateTime.UtcNow); return 0; });
    }

    /// <summary>The text in a signal file. Any program can write one, so only the start is read, and only one plain line of it.</summary>
    private static string ReadSignal(string path)
    {
        using var reader = new StreamReader(path);
        var text = new char[256];
        int n = reader.ReadBlock(text);
        var line = new string(text, 0, n).Trim().Split('\n')[0];
        return new string(line.Where(c => !char.IsControl(c)).ToArray()).Trim();
    }

    // ---------- desktop readout ----------

    public void SetOverlay(bool on)
    {
        Settings.OverlayEnabled = on;
        SaveSettings();
        ApplyOverlay();
        _panel?.Refresh();
    }

    public void ApplyOverlay()
    {
        if (!Settings.OverlayEnabled)
        {
            _overlay?.Close();
            _overlay = null;
            return;
        }
        if (_overlay is null)
        {
            _overlay = new OverlayWindow();
            _overlay.Show();
        }
        _overlay.Corner = Settings.OverlayCorner;
        _overlay.Update(Monitor.Now);
    }

    public void ShowPage(AppPage page)
    {
        ShowWindow();
        _window?.Open(page);
    }
}

public enum AppPage { Overview, Lighting, Cooling, History, Health, Automation, Settings }
