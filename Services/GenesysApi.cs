using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace GenesysLoginMonitor.Services;

public record UserInfo(string Id, string Name, string Email);
public record ChannelInfo(string Id, string ConnectUri);

// Appels à l'API REST de Genesys Cloud.
public class GenesysApi
{
    private readonly IHttpClientFactory _factory;
    private readonly GenesysTokenService _tokens;
    private readonly GenesysOptions _opt;
    private List<UserInfo>? _usersCache;
    private DateTime _usersCachedAt = DateTime.MinValue;

    public GenesysApi(IHttpClientFactory factory, GenesysTokenService tokens, GenesysOptions opt)
    {
        _factory = factory; _tokens = tokens; _opt = opt;
    }

    // Envoie une requête avec le jeton ; si le jeton est refusé (401), en demande un nouveau et réessaie une fois.
    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct, bool retry = true)
    {
        var token = await _tokens.GetTokenAsync(ct);
        var req = new HttpRequestMessage(method, _opt.ApiBase + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) req.Content = JsonContent.Create(body);

        var res = await _factory.CreateClient().SendAsync(req, ct);
        if (res.StatusCode == HttpStatusCode.Unauthorized && retry)
        {
            res.Dispose();
            _tokens.Invalidate();
            return await SendAsync(method, path, body, ct, false);
        }
        return res;
    }

    // Récupère tous les utilisateurs, page par page (100 par page), et garde le résultat 5 minutes.
    public async Task<List<UserInfo>> GetAllUsersAsync(CancellationToken ct = default)
    {
        if (_usersCache != null && DateTime.UtcNow - _usersCachedAt < TimeSpan.FromMinutes(5)) return _usersCache;

        var all = new List<UserInfo>();
        int page = 1, pageCount = 1;
        do
        {
            using var res = await SendAsync(HttpMethod.Get, $"/api/v2/users?pageSize=100&pageNumber={page}", null, ct);
            if (!res.IsSuccessStatusCode) throw new HttpRequestException($"Erreur Genesys (HTTP {(int)res.StatusCode}).");
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (root.TryGetProperty("pageCount", out var pc) && pc.ValueKind == JsonValueKind.Number) pageCount = pc.GetInt32();
            foreach (var u in root.GetProperty("entities").EnumerateArray())
            {
                var id = Str(u, "id");
                if (id == null) continue;
                all.Add(new UserInfo(id, Str(u, "name") ?? "", Str(u, "email") ?? ""));
            }
            page++;
        } while (page <= pageCount);

        _usersCache = all; _usersCachedAt = DateTime.UtcNow;
        return all;
    }

    public async Task<ChannelInfo> CreateChannelAsync(CancellationToken ct = default)
    {
        using var res = await SendAsync(HttpMethod.Post, "/api/v2/notifications/channels", null, ct);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"Création du canal impossible (HTTP {(int)res.StatusCode}).");
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        return new ChannelInfo(doc.RootElement.GetProperty("id").GetString()!, doc.RootElement.GetProperty("connectUri").GetString()!);
    }

    // PUT remplace la liste complète des abonnements du canal (une seule connexion pour tous les agents).
    public async Task SetSubscriptionsAsync(string channelId, IEnumerable<string> userIds, CancellationToken ct = default)
    {
        var body = userIds.Select(id => new { id = $"v2.audits.entitytype.AuthUser.entityid.{id}" }).ToList();
        using var res = await SendAsync(HttpMethod.Put, $"/api/v2/notifications/channels/{channelId}/subscriptions", body, ct);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"Abonnement impossible (HTTP {(int)res.StatusCode}).");
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
