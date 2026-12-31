using RgbSync.Core.Hardware;
using RgbSync.Core.Model;

namespace RgbSync.Tests;

internal sealed class FakeBackend : IRgbBackend
{
    public List<RgbDevice> Devices { get; } = new();
    public Dictionary<int, Rgb[]> Sent { get; } = new();
    public List<int> Prepared { get; } = new();
    public int SendCount { get; private set; }
    public bool IsConnected { get; private set; }

    public void Connect() { if (Dead) throw new IOException("refused"); IsConnected = true; }
    public void Disconnect() => IsConnected = false;
    public IReadOnlyList<RgbDevice> GetDevices() => Devices;
    public int Afresh { get; private set; }
    public void PrepareDirect(int device, bool afresh) { Prepared.Add(device); if (afresh) Afresh++; }
    public Dictionary<int, int> SendsPerDevice { get; } = new();
    public void SetLeds(int device, ReadOnlySpan<Rgb> colors)
    {
        lock (SendsPerDevice)
        {
            Sent[device] = colors.ToArray();
            SendCount++;
            SendsPerDevice[device] = SendsPerDevice.GetValueOrDefault(device) + 1;
        }
    }
    public void ResizeZone(int device, int zone, int ledCount) { }
    /// <summary>Simulates OpenRGB being closed: the next check or send fails, like a dead socket.</summary>
    public volatile bool Dead;
    public int Refreshes { get; private set; }
    public void CheckAlive() { if (Dead) throw new IOException("connection reset"); }
    public void Refresh() => Refreshes++;
    public event EventHandler? DevicesChanged;
    public void RaiseDevicesChanged() => DevicesChanged?.Invoke(this, EventArgs.Empty);
    public void Dispose() { }

    public static FakeBackend ChristiansPc()
    {
        var b = new FakeBackend();
        b.Devices.Add(new RgbDevice(0, "Corsair Vengeance RGB RS DDR5", "I2C: PawnIO, address 0x18", RgbDeviceKind.Ram, 10,
            new[] { new RgbZone(0, "DRAM", 0, 10, 10, 10) }));
        b.Devices.Add(new RgbDevice(1, "Corsair Vengeance RGB RS DDR5", "I2C: PawnIO, address 0x19", RgbDeviceKind.Ram, 10,
            new[] { new RgbZone(0, "DRAM", 0, 10, 10, 10) }));
        b.Devices.Add(new RgbDevice(2, "Gigabyte GeForce RTX 5070 Ti Aero OC", "I2C: NVIDIA", RgbDeviceKind.Gpu, 1,
            new[] { new RgbZone(0, "GPU", 0, 1, 1, 1) }));
        b.Devices.Add(new RgbDevice(3, "B860 AORUS ELITE WIFI7 ICE", "HID: usb", RgbDeviceKind.Motherboard, 13 + 48 + 36 + 36,
            new[]
            {
                new RgbZone(0, "I/O Cover", 0, 13, 13, 13),
                new RgbZone(1, "ARGB_V2_1", 13, 48, 0, 1024),
                new RgbZone(2, "ARGB_V2_2", 61, 36, 0, 1024),
                new RgbZone(3, "ARGB_V2_3", 97, 36, 0, 1024),
            }));
        b.Devices.Add(new RgbDevice(4, "Corsair Strafe MK.2", "HID: usb2", RgbDeviceKind.Keyboard, 120,
            new[] { new RgbZone(0, "Keyboard", 0, 120, 120, 120) }));
        return b;
    }
}
