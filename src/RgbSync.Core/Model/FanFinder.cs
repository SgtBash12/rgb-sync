namespace RgbSync.Core.Model;

/// <summary>One fan (or pump) found on a header: its place on the case map and its LEDs, relative to the header.</summary>
public sealed record FoundFan(string DeviceName, string DeviceLocation, int ZoneIndex, int Offset, int Count, string Slot);

/// <summary>
/// Guided fan setup. Walks every addressable header in order and lights one fan's worth of LEDs at a time.
/// The person says where the lit fan sits, or that nothing lit up (end of that header's chain).
/// Positions are stored relative to the header, so they survive OpenRGB resizing the zones afterwards.
/// </summary>
public sealed class FanFinder
{
    private readonly List<(RgbDevice Device, RgbZone Zone)> _headers;
    private readonly List<FoundFan> _found = new();
    private readonly Stack<(int Header, int Offset, int Count, bool Assigned)> _history = new();

    public FanFinder(IEnumerable<RgbDevice> devices, int ledsPerFan = DefaultLayout.LedsPerFan)
    {
        _headers = devices
            .Where(d => d.Kind == RgbDeviceKind.Motherboard || d.Kind == RgbDeviceKind.LedStrip)
            .SelectMany(d => d.Zones.Where(z => z.Resizable).Select(z => (d, z)))
            .ToList();
        DefaultCount = Math.Clamp(ledsPerFan, 1, 64);
        Count = DefaultCount;
    }

    public int DefaultCount { get; }
    public int HeaderIndex { get; private set; }
    /// <summary>First LED of the current guess, relative to the header.</summary>
    public int Offset { get; private set; }
    public int Count { get; private set; }

    public int HeaderCount => _headers.Count;
    public bool Done => HeaderIndex >= _headers.Count;
    public IReadOnlyList<FoundFan> Found => _found;
    public RgbDevice? Device => Done ? null : _headers[HeaderIndex].Device;
    public RgbZone? Zone => Done ? null : _headers[HeaderIndex].Zone;
    /// <summary>Fans already found on the current header.</summary>
    public int FanOnHeader => _found.Count(f => !Done && f.ZoneIndex == Zone!.Index && f.DeviceName == Device!.Name && f.DeviceLocation == Device.Location) + 1;

    /// <summary>The LEDs to light now (device-level start and count), or null when finished.</summary>
    public (int Device, int Start, int Count)? Target
    {
        get
        {
            if (Done) return null;
            var (d, z) = _headers[HeaderIndex];
            int start = z.Start + Offset;
            int count = Math.Min(Count, z.LedCount - Offset);
            return count > 0 ? (d.Index, start, count) : null;
        }
    }

    /// <summary>The lit LEDs are this fan.</summary>
    public void Assign(string slot)
    {
        if (Done) return;
        var (d, z) = _headers[HeaderIndex];
        _history.Push((HeaderIndex, Offset, Count, true));
        _found.Add(new FoundFan(d.Name, d.Location, z.Index, Offset, Count, slot));
        Offset += Count;
        Count = DefaultCount;
        if (Offset >= z.LedCount) NextHeader();
    }

    /// <summary>Nothing lit up: the chain on this header has ended.</summary>
    public void NothingLit()
    {
        if (Done) return;
        _history.Push((HeaderIndex, Offset, Count, false));
        NextHeader();
    }

    /// <summary>Only part of a fan lit, or it spilled into the next one: adjust the size or slide the window.</summary>
    public void Resize(int delta) => Count = Math.Clamp(Count + delta, 1, 64);
    public void Shift(int delta) => Offset = Math.Max(0, Offset + delta);

    public bool CanUndo => _history.Count > 0;

    public void Undo()
    {
        if (_history.Count == 0) return;
        var (h, o, c, assigned) = _history.Pop();
        if (assigned) _found.RemoveAt(_found.Count - 1);
        HeaderIndex = h;
        Offset = o;
        Count = c;
    }

    private void NextHeader()
    {
        HeaderIndex++;
        Offset = 0;
        Count = DefaultCount;
    }

    /// <summary>LEDs used on each header (for resizing zones to fit after the setup).</summary>
    public IEnumerable<(RgbDevice Device, RgbZone Zone, int Used)> UsedPerHeader() =>
        _headers.Select(h => (h.Device, h.Zone,
            _found.Where(f => f.DeviceName == h.Device.Name && f.DeviceLocation == h.Device.Location && f.ZoneIndex == h.Zone.Index)
                  .Select(f => f.Offset + f.Count).DefaultIfEmpty(0).Max()));

    /// <summary>
    /// Writes the found fans into the layout, using the devices as they are now (zone starts may have moved).
    /// Every header the finder walked is replaced: its old groups are removed.
    /// </summary>
    public static void Apply(LayoutConfig layout, IReadOnlyList<RgbDevice> devices, IEnumerable<FoundFan> found,
                             IEnumerable<(string Name, string Location, int Zone)> walkedHeaders,
                             IReadOnlyList<FanSlot>? slots = null)
    {
        var fans = found.ToList();
        foreach (var byDevice in walkedHeaders.GroupBy(h => (h.Name, h.Location)))
        {
            var dev = devices.FirstOrDefault(d => d.Name == byDevice.Key.Name && d.Location == byDevice.Key.Location);
            if (dev is null) continue;
            var walked = byDevice.Select(h => h.Zone).ToHashSet();
            var dl = layout.Find(dev.Name, dev.Location);
            if (dl is null)
            {
                dl = DefaultLayout.Create(dev);
                layout.Devices.Add(dl);
            }

            // Keep only groups on zones the finder did not walk (for example the I/O cover).
            // Everything else came from the old header sizes and may now point at the wrong LEDs.
            var kept = dev.Zones.Where(z => !walked.Contains(z.Index)).ToList();
            dl.Groups.RemoveAll(g => !kept.Any(z => g.Start >= z.Start && g.Start < z.Start + z.LedCount));

            foreach (var zone in dev.Zones.Where(z => walked.Contains(z.Index)))
            {
                foreach (var f in fans.Where(f => f.DeviceName == dev.Name && f.DeviceLocation == dev.Location && f.ZoneIndex == zone.Index))
                {
                    if (DefaultLayout.FindSlot(f.Slot, slots) is not { } slot) continue;
                    int count = Math.Min(f.Count, zone.LedCount - f.Offset);
                    if (count > 0) dl.Groups.Add(DefaultLayout.RingFromSlot(slot, zone.Start + f.Offset, count));
                }
            }
            dl.Groups.Sort((a, b) => a.Start.CompareTo(b.Start));
        }
    }

    public IEnumerable<(string Name, string Location, int Zone)> WalkedHeaders() =>
        _headers.Select(h => (h.Device.Name, h.Device.Location, h.Zone.Index));
}
