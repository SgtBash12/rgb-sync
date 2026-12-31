using System.Text;

namespace RgbSync.Core.Model;

/// <summary>Plain-text summary of which fan is on which ARGB header, for copying into a chat or a file.</summary>
public static class FanMapReport
{
    public static string Build(IReadOnlyList<RgbDevice> devices, LayoutConfig layout)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Control Center fan map");
        bool any = false;
        foreach (var dev in devices.Where(d => d.Kind is RgbDeviceKind.Motherboard or RgbDeviceKind.LedStrip))
        {
            var dl = layout.Find(dev.Name, dev.Location);
            var headers = dev.Zones.Where(z => z.Resizable).ToList();
            if (headers.Count == 0) continue;
            any = true;
            sb.AppendLine();
            sb.AppendLine(dev.Name);
            foreach (var z in headers)
            {
                var groups = (dl?.Groups ?? new List<LedGroup>())
                    .Where(g => g.Start >= z.Start && g.Start < z.Start + Math.Max(z.LedCount, 1) && z.LedCount > 0)
                    .OrderBy(g => g.Start)
                    .ToList();
                sb.Append($"  {z.Name} ({z.LedCount} LEDs)");
                if (groups.Count == 0)
                {
                    sb.AppendLine(": nothing connected");
                    continue;
                }
                sb.AppendLine(":");
                for (int i = 0; i < groups.Count; i++)
                {
                    var g = groups[i];
                    int from = g.Start - z.Start + 1;
                    sb.AppendLine($"    {i + 1}. {g.Name}, LEDs {from}-{from + g.Count - 1}");
                }
            }
        }
        if (!any) sb.AppendLine("No ARGB headers found (is OpenRGB connected?).");
        return sb.ToString();
    }
}
