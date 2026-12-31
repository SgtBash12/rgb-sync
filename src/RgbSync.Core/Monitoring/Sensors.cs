using System.Text.Json;
using System.Text.Json.Serialization;

namespace RgbSync.Core.Monitoring;

public enum HardwareGroup { Cpu, Gpu, Board, Storage, Other }

public enum SensorUnit { Temperature, Fan, Percent, Load, Power, Data, Level, Factor }

/// <summary>One raw sensor as the helper reads it. Names are the ones the sensor library uses.</summary>
public sealed record SensorValue(string Id, HardwareGroup Group, string Hardware, SensorUnit Unit, string Name, double Value);

/// <summary>What the helper sends once a second, one JSON object per line. Fan speeds go the other way, see <see cref="Fans.FanCommand"/>.</summary>
public sealed record SensorFrame
{
    /// <summary>Raised when the format changes, so an old helper is recognised and updated.</summary>
    public const int CurrentProtocol = 1;
    public const string PipeName = "RgbSync.Sensors";
    /// <summary>Version of the helper this build comes with. Raise it when the helper changes, so the app offers the update.</summary>
    public const string BundledHelper = "2";

    public int Protocol { get; init; } = CurrentProtocol;
    public string HelperVersion { get; init; } = "";
    public DateTime TimeUtc { get; init; }
    /// <summary>The PawnIO driver is installed. Without it there are no CPU, board or fan readings.</summary>
    public bool DriverInstalled { get; init; }
    public string Board { get; init; } = "";
    public string? Error { get; init; }
    /// <summary>What happens with the fans. Null from helpers before version 2.</summary>
    public Fans.FanStatus? Fans { get; init; }
    public IReadOnlyList<SensorValue> Sensors { get; init; } = Array.Empty<SensorValue>();

    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToLine() => JsonSerializer.Serialize(this, Json);

    public static SensorFrame? FromLine(string line)
    {
        try
        {
            var f = JsonSerializer.Deserialize<SensorFrame>(line, Json);
            // JSON can hold null where the types say there is none.
            return f?.Sensors is null || f.HelperVersion is null || f.Board is null
                || f.Fans is { } fans && (fans.Controlled is null || fans.Held is null)
                || f.Sensors.Any(s => s is null || s.Id is null || s.Hardware is null || s.Name is null) ? null : f;
        }
        catch (JsonException) { return null; }
    }
}

public sealed record FanReading(string Id, string Header, double Rpm, double? Percent);

public sealed record DriveReading
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public double? Temperature { get; init; }
    /// <summary>The drive's own limit where it starts to slow down, when it reports one.</summary>
    public double? WarningTemperature { get; init; }
    /// <summary>Life left in percent, from the drive's own wear counter.</summary>
    public double? LifeLeft { get; init; }
    public double? WrittenBytes { get; init; }
    public double? UsedPercent { get; init; }
    public double? TotalBytes { get; init; }
    public double? SpareLeft { get; init; }
    public double? SpareLimit { get; init; }
}

/// <summary>The readings the rest of the app uses, picked out of the raw sensors. Anything missing is null.</summary>
public sealed record Readings
{
    public DateTime TimeUtc { get; init; }
    public double? CpuTemp { get; init; }
    public double? CpuLoad { get; init; }
    public double? CpuPower { get; init; }
    public double? GpuTemp { get; init; }
    public double? GpuHotspot { get; init; }
    public double? GpuLoad { get; init; }
    public double? GpuPower { get; init; }
    /// <summary>The coolest board sensor: the closest thing to the air in the case.</summary>
    public double? CaseTemp { get; init; }
    public double? VrmTemp { get; init; }
    public IReadOnlyList<FanReading> Fans { get; init; } = Array.Empty<FanReading>();
    public IReadOnlyList<DriveReading> Drives { get; init; } = Array.Empty<DriveReading>();
    /// <summary>CPU and graphics card together, or null when either is unknown.</summary>
    public double? TotalPower => CpuPower + GpuPower;

    /// <summary>Picks the useful readings out of a helper frame. Values that can't be real are dropped.</summary>
    public static Readings From(SensorFrame f)
    {
        var s = f.Sensors;
        double? Get(HardwareGroup g, SensorUnit u, double min, double max, params string[] names)
        {
            foreach (var n in names)
                foreach (var v in s)
                    if (v.Group == g && v.Unit == u && v.Name == n && v.Value > min && v.Value < max) return v.Value;
            return null;
        }

        var controls = s.Where(v => v.Group == HardwareGroup.Board && v.Unit == SensorUnit.Percent)
            .GroupBy(v => v.Name).ToDictionary(g => g.Key, g => g.First().Value);
        var fans = s.Where(v => v.Group == HardwareGroup.Board && v.Unit == SensorUnit.Fan && v.Value is >= 0 and < 20000)
            .Select(v => new FanReading(v.Id, v.Name, v.Value, controls.TryGetValue(v.Name, out var c) ? c : null))
            .ToList();
        var caseTemps = s.Where(v => v.Group == HardwareGroup.Board && v.Unit == SensorUnit.Temperature
                                     && v.Name.StartsWith("System", StringComparison.Ordinal) && v.Value is > 5 and < 90)
            .Select(v => (double?)v.Value).ToList();

        return new Readings
        {
            TimeUtc = f.TimeUtc,
            CpuTemp = Get(HardwareGroup.Cpu, SensorUnit.Temperature, 1, 130, "CPU Package", "Core (Tctl/Tdie)", "Core Max", "Core Average")
                      ?? Get(HardwareGroup.Board, SensorUnit.Temperature, 1, 130, "CPU"),
            CpuLoad = Get(HardwareGroup.Cpu, SensorUnit.Load, -1, 101, "CPU Total"),
            CpuPower = Get(HardwareGroup.Cpu, SensorUnit.Power, 0, 1000, "CPU Package", "Package"),
            GpuTemp = Get(HardwareGroup.Gpu, SensorUnit.Temperature, 1, 130, "GPU Core"),
            GpuHotspot = Get(HardwareGroup.Gpu, SensorUnit.Temperature, 1, 130, "GPU Hot Spot"),
            GpuLoad = Get(HardwareGroup.Gpu, SensorUnit.Load, -1, 101, "GPU Core"),
            GpuPower = Get(HardwareGroup.Gpu, SensorUnit.Power, 0, 1500, "GPU Package", "GPU Power"),
            CaseTemp = caseTemps.Count > 0 ? caseTemps.Min() : null,
            VrmTemp = Get(HardwareGroup.Board, SensorUnit.Temperature, 1, 150, "VRM MOS", "VRM"),
            Fans = fans,
            Drives = s.Where(v => v.Group == HardwareGroup.Storage).GroupBy(v => DriveId(v.Id)).Select(Drive).ToList(),
        };
    }

    /// <summary>Sensor ids look like /nvme/0/temperature/0; the drive is the part in front.</summary>
    private static string DriveId(string sensorId)
    {
        var p = sensorId.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return p.Length >= 2 ? $"/{p[0]}/{p[1]}" : sensorId;
    }

    private static DriveReading Drive(IGrouping<string, SensorValue> g)
    {
        double? V(SensorUnit u, string name) => g.FirstOrDefault(v => v.Unit == u && v.Name == name)?.Value;
        double? temp = V(SensorUnit.Temperature, "Temperature");
        double? warn = V(SensorUnit.Temperature, "Warning Temperature");
        return new DriveReading
        {
            Id = g.Key,
            Name = g.First().Hardware.Trim(),
            Temperature = temp is > 0 and < 130 ? temp : null,
            WarningTemperature = warn is > 40 and < 130 ? warn : null,
            LifeLeft = V(SensorUnit.Level, "Life"),
            WrittenBytes = V(SensorUnit.Data, "Data Written"),
            UsedPercent = V(SensorUnit.Load, "Used Space"),
            TotalBytes = V(SensorUnit.Data, "Total Space"),
            SpareLeft = V(SensorUnit.Level, "Available Spare"),
            SpareLimit = V(SensorUnit.Level, "Available Spare Threshold"),
        };
    }

    /// <summary>Fills gaps from another source, for example graphics card readings when the helper isn't installed.</summary>
    public Readings FillFrom(Readings other) => this with
    {
        CpuTemp = CpuTemp ?? other.CpuTemp,
        CpuLoad = CpuLoad ?? other.CpuLoad,
        CpuPower = CpuPower ?? other.CpuPower,
        GpuTemp = GpuTemp ?? other.GpuTemp,
        GpuHotspot = GpuHotspot ?? other.GpuHotspot,
        GpuLoad = GpuLoad ?? other.GpuLoad,
        GpuPower = GpuPower ?? other.GpuPower,
        CaseTemp = CaseTemp ?? other.CaseTemp,
        VrmTemp = VrmTemp ?? other.VrmTemp,
        Fans = Fans.Count > 0 ? Fans : other.Fans,
        Drives = Drives.Count > 0 ? Drives : other.Drives,
    };
}
