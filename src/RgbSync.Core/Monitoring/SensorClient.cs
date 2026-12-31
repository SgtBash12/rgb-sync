using System.IO.Pipes;
using System.Text;

namespace RgbSync.Core.Monitoring;

/// <summary>
/// Receives sensor frames from the helper over a named pipe, and connects again by itself when it goes away.
/// </summary>
public sealed class SensorClient : IDisposable
{
    private const int MaxLine = 1 << 20;

    private readonly string _pipe;
    private readonly Action? _startHelper;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;
    private volatile SensorFrame? _latest;
    private long _receivedAt;

    /// <param name="startHelper">Called when nothing answers, at most every <see cref="StartEvery"/>.</param>
    public SensorClient(Action? startHelper = null, string pipe = SensorFrame.PipeName)
    {
        _startHelper = startHelper;
        _pipe = pipe;
    }

    public TimeSpan StartEvery { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan RetryEvery { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>Readings older than this don't count: a frozen temperature is worse than none.</summary>
    public TimeSpan StaleAfter { get; init; } = TimeSpan.FromSeconds(5);

    public bool Connected { get; private set; }

    /// <summary>The newest frame, or null when there is none or it is too old.</summary>
    public SensorFrame? Latest =>
        _latest is { } f && Environment.TickCount64 - Interlocked.Read(ref _receivedAt) <= StaleAfter.TotalMilliseconds ? f : null;

    public void Start() => _loop ??= Task.Run(() => LoopAsync(_stop.Token));

    private async Task LoopAsync(CancellationToken ct)
    {
        long lastStart = long.MinValue / 2;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeClientStream(".", _pipe, PipeDirection.In, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(500, ct);
                Connected = true;
                await ReadAsync(pipe, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or InvalidDataException) { }
            Connected = false;
            if (Environment.TickCount64 - lastStart >= StartEvery.TotalMilliseconds)
            {
                lastStart = Environment.TickCount64;
                try { _startHelper?.Invoke(); } catch { /* tried again later */ }
            }
            try { await Task.Delay(RetryEvery, ct); } catch (OperationCanceledException) { break; }
        }
        Connected = false;
    }

    private async Task ReadAsync(Stream pipe, CancellationToken ct)
    {
        var buffer = new byte[16384];
        var line = new MemoryStream();
        while (true)
        {
            int n = await pipe.ReadAsync(buffer, ct);
            if (n == 0) return;
            int from = 0;
            for (int i = 0; i < n; i++)
            {
                if (buffer[i] != (byte)'\n') continue;
                line.Write(buffer, from, i - from);
                from = i + 1;
                if (SensorFrame.FromLine(Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length)) is { } frame)
                {
                    _latest = frame;
                    Interlocked.Exchange(ref _receivedAt, Environment.TickCount64);
                }
                line.SetLength(0);
            }
            line.Write(buffer, from, n - from);
            if (line.Length > MaxLine) throw new InvalidDataException("The sensor helper sent a line that is too long.");
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _loop?.Wait(2000); } catch { /* stopping */ }
        _stop.Dispose();
    }
}
