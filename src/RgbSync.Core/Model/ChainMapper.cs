namespace RgbSync.Core.Model;

/// <summary>
/// Turns a daisy-chained ARGB header (one long strip to OpenRGB) into separate fan rings on the case map.
/// </summary>
public static class ChainMapper
{
    public static int ChunkCount(RgbZone zone, int ledsPerFan) =>
        ledsPerFan <= 0 ? 0 : (zone.LedCount + ledsPerFan - 1) / ledsPerFan;

    /// <summary>LED range (device-level start and count) of chunk <paramref name="chunk"/> on the chain.</summary>
    public static (int Start, int Count) Chunk(RgbZone zone, int ledsPerFan, int chunk)
    {
        int start = zone.Start + chunk * ledsPerFan;
        int count = Math.Min(ledsPerFan, zone.Start + zone.LedCount - start);
        return (start, Math.Max(0, count));
    }

    /// <summary>
    /// Replaces every group inside the zone with one ring per chunk. <paramref name="slotNames"/>[i] names the
    /// <see cref="DefaultLayout.Slots"/> entry for chunk i; null or unknown names leave that chunk unmapped (dark).
    /// </summary>
    public static void Apply(DeviceLayout device, RgbZone zone, int ledsPerFan, IReadOnlyList<string?> slotNames)
    {
        int end = zone.Start + zone.LedCount;
        device.Groups.RemoveAll(g => g.Start >= zone.Start && g.Start < end);
        int chunks = ChunkCount(zone, ledsPerFan);
        for (int i = 0; i < chunks && i < slotNames.Count; i++)
        {
            if (slotNames[i] is not { } name || DefaultLayout.FindSlot(name) is not { } slot) continue;
            var (start, count) = Chunk(zone, ledsPerFan, i);
            if (count > 0) device.Groups.Add(DefaultLayout.RingFromSlot(slot, start, count));
        }
        device.Groups.Sort((a, b) => a.Start.CompareTo(b.Start));
    }

    /// <summary>Slot names currently assigned to each chunk of the zone (for reopening the identify step).</summary>
    public static List<string?> Current(DeviceLayout device, RgbZone zone, int ledsPerFan)
    {
        var result = new List<string?>();
        for (int i = 0; i < ChunkCount(zone, ledsPerFan); i++)
        {
            var (start, _) = Chunk(zone, ledsPerFan, i);
            var g = device.Groups.FirstOrDefault(g => g.Start == start && g.Shape == GroupShape.Ring);
            result.Add(g?.Name);
        }
        return result;
    }
}
