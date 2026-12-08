using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace RgbSync.Core.Hue;

public sealed record HueGroup(string Id, string Name, string Type, IReadOnlyList<string> LightIds);
public sealed record HueLight(string Id, string Name, bool Reachable, bool HasColor);

public sealed class HueLinkButtonException() : Exception("Press the round button on the Hue Bridge, then try again within 30 seconds.");

/// <summary>Talks to a Hue Bridge on the home network (classic local API). Nothing goes through the internet except "Find bridge".</summary>
public sealed class HueClient(HttpClient http, string bridgeIp, string username = "")
{
    public string Username { get; private set; } = username;
    private string Base => $"http://{bridgeIp}/api";

    /// <summary>Asks Philips' discovery service for bridges on this network.</summary>
    public static async Task<IReadOnlyList<string>> DiscoverAsync(HttpClient http, CancellationToken ct = default)
    {
        var arr = await http.GetFromJsonAsync<JsonArray>("https://discovery.meethue.com/", ct) ?? new JsonArray();
        return arr.Select(n => n?["internalipaddress"]?.GetValue<string>()).OfType<string>().ToList();
    }

    /// <summary>Pairs with the bridge. Throws <see cref="HueLinkButtonException"/> until its button has been pressed.</summary>
    public async Task<string> PairAsync(CancellationToken ct = default)
    {
        var res = await http.PostAsJsonAsync(Base, new { devicetype = "rgbsync#pc" }, ct);
        var arr = await res.Content.ReadFromJsonAsync<JsonArray>(cancellationToken: ct) ?? new JsonArray();
        var first = arr.FirstOrDefault();
        if (first?["success"]?["username"]?.GetValue<string>() is { } user)
        {
            Username = user;
            return user;
        }
        if (first?["error"]?["type"]?.GetValue<int>() == 101) throw new HueLinkButtonException();
        throw new InvalidOperationException("The bridge said: " + (first?["error"]?["description"]?.GetValue<string>() ?? "no answer"));
    }

    public async Task<IReadOnlyList<HueGroup>> GetGroupsAsync(CancellationToken ct = default)
    {
        var obj = await GetObjectAsync("groups", ct);
        return obj.Select(kv => new HueGroup(
                kv.Key,
                kv.Value?["name"]?.GetValue<string>() ?? kv.Key,
                kv.Value?["type"]?.GetValue<string>() ?? "",
                kv.Value?["lights"]?.AsArray().Select(l => l?.GetValue<string>()).OfType<string>().ToList() ?? new List<string>()))
            .Where(g => g.Type is "Room" or "Zone" or "Entertainment")
            .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<IReadOnlyList<HueLight>> GetLightsAsync(CancellationToken ct = default)
    {
        var obj = await GetObjectAsync("lights", ct);
        return obj.Select(kv => new HueLight(
                kv.Key,
                kv.Value?["name"]?.GetValue<string>() ?? kv.Key,
                kv.Value?["state"]?["reachable"]?.GetValue<bool>() ?? false,
                kv.Value?["state"]?["xy"] is not null))
            .ToList();
    }

    /// <summary>Sets one lamp. <paramref name="brightness"/> 0 turns it off. The lamp fades over <paramref name="fadeSeconds"/>.</summary>
    public async Task SetLightAsync(string id, (double X, double Y) xy, int brightness, double fadeSeconds, CancellationToken ct = default)
    {
        int tt = (int)Math.Round(Math.Clamp(fadeSeconds, 0, 10) * 10);
        object body = brightness <= 0
            ? new { on = false, transitiontime = tt }
            : new { on = true, xy = new[] { xy.X, xy.Y }, bri = brightness, transitiontime = tt };
        var res = await http.PutAsJsonAsync($"{Base}/{Username}/lights/{Uri.EscapeDataString(id)}/state", body, ct);
        res.EnsureSuccessStatusCode();
        var arr = await res.Content.ReadFromJsonAsync<JsonArray>(cancellationToken: ct);
        if (arr?.FirstOrDefault()?["error"]?["description"]?.GetValue<string>() is { } err)
            throw new InvalidOperationException("The bridge said: " + err);
    }

    private async Task<JsonObject> GetObjectAsync(string what, CancellationToken ct)
    {
        var node = await http.GetFromJsonAsync<JsonNode>($"{Base}/{Username}/{what}", ct);
        if (node is JsonArray arr && arr.FirstOrDefault()?["error"]?["description"]?.GetValue<string>() is { } err)
            throw new InvalidOperationException("The bridge said: " + err + ". Pair RgbSync with the bridge again.");
        return node as JsonObject ?? new JsonObject();
    }
}
