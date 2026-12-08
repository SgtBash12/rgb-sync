using RgbSync.Core.Model;

namespace RgbSync.Core.Hardware;

/// <summary>Hardware layer. The real implementation talks to the OpenRGB SDK server; tests use a fake.</summary>
public interface IRgbBackend : IDisposable
{
    bool IsConnected { get; }
    /// <summary>Connects and reads the device list. Throws on failure.</summary>
    void Connect();
    void Disconnect();
    IReadOnlyList<RgbDevice> GetDevices();
    /// <summary>Puts the device in a mode that accepts per-LED colours ("Direct" where available).</summary>
    void PrepareDirect(int device);
    void SetLeds(int device, ReadOnlySpan<Rgb> colors);
    void ResizeZone(int device, int zone, int ledCount);
}
