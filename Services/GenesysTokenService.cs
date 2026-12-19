using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace GenesysLoginMonitor.Services;

// Obtient et garde en mémoire le jeton OAuth (Client Credentials). Il est renouvelé avant son expiration.
public class GenesysTokenService
{
    private readonly IHttpClientFactory _factory;
    private readonly GenesysOptions _opt;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _token;
    private DateTime _expiresAt = DateTime.MinValue;

    public GenesysTokenService(IHttpClientFactory factory, GenesysOptions opt)
    {
        _factory = factory; _opt = opt;
    }

    public async Task<string> GetTokenAsync(CancellationToken ct = default)
    {
        if (IsValid()) return _token!;
        await _lock.WaitAsync(ct);
        try
        {
            if (IsValid()) return _token!;

            var req = new HttpRequestMessage(HttpMethod.Post, $"{_opt.LoginBase}/oauth/token");
            var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_opt.ClientId}:{_opt.ClientSecret}"));
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
            req.Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("grant_type", "client_credentials") });

            using var res = await _factory.CreateClient().SendAsync(req, ct);
            // On n'écrit jamais le secret ni le jeton dans les erreurs.
            if (!res.IsSuccessStatusCode) throw new HttpRequestException($"Échec de l'authentification Genesys (HTTP {(int)res.StatusCode}).");

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            _token = doc.RootElement.GetProperty("access_token").GetString();
            var seconds = doc.RootElement.TryGetProperty("expires_in", out var ex) ? ex.GetInt32() : 3600;
            _expiresAt = DateTime.UtcNow.AddSeconds(seconds);
            return _token!;
        }
        finally { _lock.Release(); }
    }

    // Appelé si Genesys répond 401 : le jeton sera redemandé.
    public void Invalidate() { _token = null; _expiresAt = DateTime.MinValue; }

    private bool IsValid() => _token != null && DateTime.UtcNow < _expiresAt - TimeSpan.FromSeconds(60);
}
