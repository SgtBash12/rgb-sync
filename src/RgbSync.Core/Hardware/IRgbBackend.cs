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
    /// <param name="afresh">The hardware may have lost its state, so set it up again even if it looks right.</param>
    void PrepareDirect(int device, bool afresh);
    void SetLeds(int device, ReadOnlySpan<Rgb> colors);
    void ResizeZone(int device, int zone, int ledCount);
    /// <summary>Asks the other side for a small reply without waiting for it. Throws when an earlier check found the connection gone.</summary>
    void CheckAlive();
    /// <summary>Reads the device list again.</summary>
    void Refresh();
    /// <summary>The device list changed (for example after a rescan). May be raised on any thread.</summary>
    event EventHandler? DevicesChanged;
}
