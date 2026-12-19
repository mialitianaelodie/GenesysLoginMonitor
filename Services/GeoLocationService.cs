using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace GenesysLoginMonitor.Services;

// Status : ok, simulated, missing, invalid, private, unavailable, ratelimited, unknown
public record GeoResult(string? Country, string? Region, string? City, double? Latitude, double? Longitude, string Status)
{
    public static GeoResult Unknown(string status) => new(null, null, null, null, null, status);
}

public interface IGeoLocationService
{
    Task<GeoResult> LocateAsync(string? ip, CancellationToken ct = default);
}

public class GeoLocationService : IGeoLocationService
{
    private readonly IHttpClientFactory _factory;
    private readonly IMemoryCache _cache;
    private readonly GeoOptions _opt;
    private readonly ILogger<GeoLocationService> _log;

    public GeoLocationService(IHttpClientFactory factory, IMemoryCache cache, GeoOptions opt, ILogger<GeoLocationService> log)
    {
        _factory = factory; _cache = cache; _opt = opt; _log = log;
    }

    public async Task<GeoResult> LocateAsync(string? ip, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ip)) return GeoResult.Unknown("missing");
        if (!IPAddress.TryParse(ip.Trim(), out var addr)) return GeoResult.Unknown("invalid");
        if (IpHelper.IsPrivate(addr)) return GeoResult.Unknown("private");

        var sim = IpHelper.Documentation(addr);
        if (sim != null) return sim;

        var key = "geo:" + addr;
        if (_cache.TryGetValue(key, out GeoResult? cached) && cached != null) return cached;

        try
        {
            var http = _factory.CreateClient();
            http.Timeout = TimeSpan.FromSeconds(8);
            var url = _opt.UrlTemplate.Replace("{ip}", Uri.EscapeDataString(addr.ToString()));
            using var res = await http.GetAsync(url, ct);
            if ((int)res.StatusCode == 429) return GeoResult.Unknown("ratelimited");
            if (!res.IsSuccessStatusCode) return GeoResult.Unknown("unavailable");

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var r = doc.RootElement;
            if (r.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.False)
                return GeoResult.Unknown("unknown");
            if (r.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.True)
            {
                var reason = Str(r, "reason") ?? "";
                return GeoResult.Unknown(reason.Contains("rate", StringComparison.OrdinalIgnoreCase) ? "ratelimited" : "unknown");
            }

            // Les noms de champs varient selon les fournisseurs : on accepte les plus courants.
            var result = new GeoResult(Str(r, "country") ?? Str(r, "country_name"), Str(r, "region"), Str(r, "city"),
                                       Num(r, "latitude"), Num(r, "longitude"), "ok");
            _cache.Set(key, result, TimeSpan.FromHours(1));
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.LogWarning("Géolocalisation indisponible : {Msg}", ex.Message);
            return GeoResult.Unknown("unavailable");
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
