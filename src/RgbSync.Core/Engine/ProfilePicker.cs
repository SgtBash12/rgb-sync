using RgbSync.Core.Storage;

namespace RgbSync.Core.Engine;

/// <summary>
/// Decides which automatic profile applies for the program in front. A profile picked by hand wins over the rule of the
/// program that was in front, until a different program has been in front.
/// </summary>
public sealed class ProfilePicker
{
    // Picking a profile from the tray or the desktop puts one of these in front for a moment. That isn't leaving the program.
    private static readonly HashSet<string> Shell = new(StringComparer.OrdinalIgnoreCase)
    {
        "ControlCenter", "RgbSync", "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp", "TextInputHost", "ApplicationFrameHost",
    };

    /// <summary>How recently a rule must have applied for a manual pick to override it.</summary>
    public TimeSpan Recent { get; init; } = TimeSpan.FromSeconds(30);

    private string? _ruleProgram;
    private DateTime _ruleSeen = DateTime.MinValue;
    private string? _held;

    /// <summary>The program whose rule is ignored because the person picked a profile by hand, or null.</summary>
    public string? Held => _held;

    /// <summary>
    /// The profile the rules ask for, or null for the normal profile. Call it every time the program in front is checked.
    /// </summary>
    public string? Pick(IEnumerable<AutoProfileRule> rules, string program, Func<string, bool> exists, DateTime now)
    {
        if (_held != null && !Same(program, _held) && !Shell.Contains(program)) _held = null;
        var wanted = Schedule.ProfileFor(rules, program);
        if (wanted != null && !exists(wanted)) wanted = null;
        if (wanted is null) return null;
        if (_held != null && Same(program, _held)) return null;
        _ruleProgram = program;
        _ruleSeen = now;
        return wanted;
    }

    /// <summary>The person picked a profile: keep it while the same program stays in front.</summary>
    public void PickedByHand(DateTime now)
    {
        if (_ruleProgram != null && now - _ruleSeen <= Recent) _held = _ruleProgram;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
