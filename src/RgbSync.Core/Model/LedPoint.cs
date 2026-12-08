namespace RgbSync.Core.Model;

/// <summary>
/// One physical LED placed on the case map. X and Y are normalised to [0,1]:
/// X = 0 is the rear of the case and X = 1 the front (as seen through the side window), Y = 0 is the top.
/// </summary>
/// <param name="Device">OpenRGB device index.</param>
/// <param name="Led">LED index within the device (across all zones).</param>
/// <param name="Angle">Position around a fan ring in [0,1), or 0 for LEDs that are not on a ring.</param>
/// <param name="Group">Name of the group (for example "Front fan 1").</param>
/// <param name="IsRing">True when the LED is part of a fan or pump ring.</param>
public readonly record struct LedPoint(int Device, int Led, double X, double Y, double Angle, string Group, bool IsRing);
