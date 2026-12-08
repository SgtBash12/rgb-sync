namespace RgbSync.Core.Model;

/// <summary>How a fan sits as seen through the side window.</summary>
public enum SlotFacing { FacingYou, Standing, Lying }

/// <summary>Starting sets of fan places for common cases. Every place can be moved, resized, renamed or removed.</summary>
public static class CasePresets
{
    public const string Default = "Corsair FRAME 4000D (this PC)";

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<FanSlot>> All = new Dictionary<string, IReadOnlyList<FanSlot>>
    {
        [Default] = DefaultLayout.Slots,
        ["Mid-tower: 3 front, 3 top, 1 rear"] = new[]
        {
            Make("Top fan 1 (rear)", 0.22, 0.05, 120, SlotFacing.Lying),
            Make("Top fan 2 (middle)", 0.47, 0.05, 120, SlotFacing.Lying),
            Make("Top fan 3 (front)", 0.72, 0.05, 120, SlotFacing.Lying),
            Make("Pump head", 0.36, 0.24, 60, SlotFacing.FacingYou),
            Make("Rear fan", 0.03, 0.24, 120, SlotFacing.Standing),
            Make("Front fan 1 (top)", 0.97, 0.22, 120, SlotFacing.Standing),
            Make("Front fan 2 (middle)", 0.97, 0.46, 120, SlotFacing.Standing),
            Make("Front fan 3 (bottom)", 0.97, 0.70, 120, SlotFacing.Standing),
        },
        ["Compact: 2 front, 2 top, 1 rear"] = new[]
        {
            Make("Top fan 1 (rear)", 0.30, 0.05, 120, SlotFacing.Lying),
            Make("Top fan 2 (front)", 0.62, 0.05, 120, SlotFacing.Lying),
            Make("Rear fan", 0.03, 0.26, 120, SlotFacing.Standing),
            Make("Front fan 1 (top)", 0.97, 0.30, 120, SlotFacing.Standing),
            Make("Front fan 2 (bottom)", 0.97, 0.62, 120, SlotFacing.Standing),
        },
        ["Dual chamber: 3 side, 3 bottom, 3 top"] = new[]
        {
            Make("Top fan 1 (rear)", 0.22, 0.05, 120, SlotFacing.Lying),
            Make("Top fan 2 (middle)", 0.47, 0.05, 120, SlotFacing.Lying),
            Make("Top fan 3 (front)", 0.72, 0.05, 120, SlotFacing.Lying),
            Make("Side fan 1 (top)", 0.97, 0.25, 120, SlotFacing.Standing),
            Make("Side fan 2 (middle)", 0.97, 0.50, 120, SlotFacing.Standing),
            Make("Side fan 3 (bottom)", 0.97, 0.75, 120, SlotFacing.Standing),
            Make("Bottom fan 1 (rear)", 0.22, 0.95, 120, SlotFacing.Lying),
            Make("Bottom fan 2 (middle)", 0.47, 0.95, 120, SlotFacing.Lying),
            Make("Bottom fan 3 (front)", 0.72, 0.95, 120, SlotFacing.Lying),
            Make("Pump head", 0.36, 0.24, 60, SlotFacing.FacingYou),
        },
        ["Empty: I'll place everything myself"] = Array.Empty<FanSlot>(),
    };

    /// <summary>Ring size on the map for a fan size in millimetres (60 = a pump head).</summary>
    public static double Radius(int millimetres) => Math.Clamp(millimetres / 1100.0, 0.03, 0.2);

    public static FanSlot Make(string name, double x, double y, int millimetres, SlotFacing facing)
    {
        double r = Radius(millimetres), thin = 0.02;
        return facing switch
        {
            SlotFacing.Standing => new FanSlot(name, x, y, thin, r),
            SlotFacing.Lying => new FanSlot(name, x, y, r, thin),
            _ => new FanSlot(name, x, y, r, r),
        };
    }

    public static SlotFacing FacingOf(FanSlot s) =>
        s.RadiusX < 0.04 && s.RadiusY >= 0.04 ? SlotFacing.Standing
        : s.RadiusY < 0.04 && s.RadiusX >= 0.04 ? SlotFacing.Lying
        : SlotFacing.FacingYou;

    /// <summary>
    /// After a place was moved, resized or renamed, the fan rings found there follow it.
    /// Returns how many rings changed.
    /// </summary>
    public static int SyncRings(LayoutConfig layout, FanSlot old, FanSlot now)
    {
        int n = 0;
        foreach (var g in layout.Devices.SelectMany(d => d.Groups))
        {
            if (g.Shape != GroupShape.Ring || g.Name != old.Name) continue;
            g.Name = now.Name;
            g.X = now.X;
            g.Y = now.Y;
            g.RadiusX = now.RadiusX;
            g.RadiusY = now.RadiusY;
            n++;
        }
        return n;
    }

    /// <summary>A name not used by any place yet: "New fan", "New fan 2", …</summary>
    public static string FreeName(IEnumerable<FanSlot> slots, string baseName = "New fan")
    {
        var used = slots.Select(s => s.Name).ToHashSet();
        if (!used.Contains(baseName)) return baseName;
        for (int i = 2; ; i++)
            if (!used.Contains($"{baseName} {i}")) return $"{baseName} {i}";
    }

    public static int MillimetresOf(FanSlot s) => (int)Math.Round(Math.Max(s.RadiusX, s.RadiusY) * 1100 / 10.0) * 10;
}
