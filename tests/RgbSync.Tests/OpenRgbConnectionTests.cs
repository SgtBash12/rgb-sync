using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using RgbSync.Core.Hardware;

namespace RgbSync.Tests;

/// <summary>The real connection against a tiny OpenRGB server with no devices, which can be slow or change its device count.</summary>
public class OpenRgbConnectionTests
{
    private sealed class Server : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private TcpClient? _client;
        public volatile int DelayMs, Count;
        public volatile bool Silent;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public Server()
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    _client = await _listener.AcceptTcpClientAsync();
                    var s = _client.GetStream();
                    var header = new byte[16];
                    while (true)
                    {
                        await s.ReadExactlyAsync(header);
                        int command = BitConverter.ToInt32(header, 8);
                        await s.ReadExactlyAsync(new byte[BitConverter.ToInt32(header, 12)]);
                        if (command is not (0 or 40) || Silent) continue; // 0 = device count, 40 = protocol version
                        await Task.Delay(command == 0 ? DelayMs : 0);
                        BitConverter.GetBytes(4).CopyTo(header, 12);
                        await s.WriteAsync(header.Concat(BitConverter.GetBytes(command == 0 ? Count : 3)).ToArray());
                    }
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
            });
        }

        public void Drop() => _client!.Dispose();
        public void Dispose() { _client?.Dispose(); _listener.Stop(); }
    }

    [Fact]
    public void ABusyOpenRgbDoesNotHoldUpTheLights()
    {
        using var server = new Server();
        using var backend = new OpenRgbBackend("127.0.0.1", server.Port);
        backend.Connect();
        server.DelayMs = 1500;
        var time = Stopwatch.StartNew();
        backend.CheckAlive();
        backend.CheckAlive();
        Assert.True(time.ElapsedMilliseconds < 500, $"waited {time.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task AChangedNumberOfDevicesIsNoticed()
    {
        using var server = new Server();
        using var backend = new OpenRgbBackend("127.0.0.1", server.Port);
        backend.Connect();
        var changed = new TaskCompletionSource();
        backend.DevicesChanged += (_, _) => changed.TrySetResult();
        server.Count = 1;
        backend.CheckAlive();
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AClosedOpenRgbIsNoticed()
    {
        using var server = new Server();
        using var backend = new OpenRgbBackend("127.0.0.1", server.Port) { NoAnswerMs = 300 };
        backend.Connect();
        server.Drop();
        Exception? problem = null;
        for (int i = 0; i < 30 && problem is null; i++)
        {
            problem = Record.Exception(backend.CheckAlive);
            await Task.Delay(100);
        }
        Assert.NotNull(problem);
    }
}
