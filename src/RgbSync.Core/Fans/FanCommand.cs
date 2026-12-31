using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace RgbSync.Core.Fans;

/// <summary>
/// What Control Center asks the helper for, once a second, one JSON object per line: a speed in percent per fan header.
/// A header that isn't in the list belongs to the BIOS. The helper checks every value itself, see <see cref="FanGuard"/>.
/// </summary>
public sealed record FanCommand
{
    public const string PipeName = "RgbSync.Fans";
    public const int MaxLine = 4096, MaxFans = 16;
    public static readonly FanCommand None = new();

    public Dictionary<string, double> Fans { get; init; } = new();

    public string ToLine() => JsonSerializer.Serialize(this);

    public static FanCommand? FromLine(string line)
    {
        try { return JsonSerializer.Deserialize<FanCommand>(line) is { Fans.Count: <= MaxFans } c ? c : null; }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// Sends fan speeds to the helper. When the connection ends, for whatever reason, the helper gives the fans back to the BIOS.
/// </summary>
public sealed class FanClient(string pipe = FanCommand.PipeName) : IDisposable
{
    private readonly object _lock = new();
    private NamedPipeClientStream? _pipe;
    private bool _closed;

    /// <summary>False when the helper isn't there; the next call tries again.</summary>
    public bool Send(FanCommand command)
    {
        lock (_lock)
        {
            if (_closed) return false;
            try
            {
                if (_pipe is null)
                {
                    var p = new NamedPipeClientStream(".", pipe, PipeDirection.Out, PipeOptions.Asynchronous);
                    try { p.Connect(200); }
                    catch { p.Dispose(); throw; }
                    _pipe = p;
                }
                using var limit = new CancellationTokenSource(1000);
                _pipe.WriteAsync(Encoding.UTF8.GetBytes(command.ToLine() + "\n"), limit.Token).AsTask().GetAwaiter().GetResult();
                return true;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
            {
                Close();
                return false;
            }
        }
    }

    /// <summary>Gives the fans back to the BIOS. <see cref="Send"/> takes them again.</summary>
    public void Release() { lock (_lock) Close(); }

    private void Close()
    {
        _pipe?.Dispose();
        _pipe = null;
    }

    public void Dispose()
    {
        lock (_lock) { Close(); _closed = true; }
    }
}
