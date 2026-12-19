using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using GenesysLoginMonitor.Data;
using Microsoft.EntityFrameworkCore;

namespace GenesysLoginMonitor.Services;

// Service qui tourne en arrière-plan : il garde ouverte UNE connexion WebSocket vers Genesys,
// reçoit les notifications de tous les agents surveillés et se reconnecte tout seul en cas de coupure.
public class NotificationListener : BackgroundService
{
    private const string TopicPrefix = "v2.audits.entitytype.authuser.entityid.";

    private readonly IServiceScopeFactory _scopes;
    private readonly GenesysApi _api;
    private readonly GenesysOptions _opt;
    private readonly ConnectionState _state;
    private readonly ILogger<NotificationListener> _log;
    private readonly SemaphoreSlim _subLock = new(1, 1);
    private string? _channelId;

    public NotificationListener(IServiceScopeFactory scopes, GenesysApi api, GenesysOptions opt, ConnectionState state, ILogger<NotificationListener> log)
    {
        _scopes = scopes; _api = api; _opt = opt; _state = state; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var delay = 2;
        while (!ct.IsCancellationRequested)
        {
            if (!_opt.IsConfigured)
            {
                _state.Set("Non configuré (mode simulation)");
                try { await Task.Delay(TimeSpan.FromSeconds(10), ct); } catch (OperationCanceledException) { break; }
                continue;
            }

            try
            {
                _state.Set("Connexion en cours...");
                var channel = await _api.CreateChannelAsync(ct);   // nouveau canal à chaque (re)connexion
                _channelId = channel.Id;
                using var ws = new ClientWebSocket();
                await ws.ConnectAsync(new Uri(channel.ConnectUri), ct);
                await RefreshSubscriptionsAsync(ct);               // abonne tous les agents surveillés
                _state.Set("Connecté");
                delay = 2;
                await ReceiveLoopAsync(ws, ct);
                _state.Set("Déconnecté");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _log.LogWarning("Connexion de notification interrompue : {Msg}", ex.Message);
                _state.Set("Reconnexion en cours...");
            }

            _channelId = null;
            try { await Task.Delay(TimeSpan.FromSeconds(delay), ct); } catch (OperationCanceledException) { break; }
            delay = Math.Min(delay * 2, 60);   // attente progressive : 2, 4, 8... 60 secondes
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new ArraySegment<byte>(new byte[8192]);
        var started = DateTime.UtcNow;
        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            // Les canaux Genesys expirent après 24 h : on en recrée un avant.
            if (DateTime.UtcNow - started > TimeSpan.FromHours(23)) return;

            // Genesys envoie un "heartbeat" environ toutes les 30 s. Sans aucun message pendant 2 min,
            // la connexion est considérée comme morte (une exception relance alors la reconnexion).
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMinutes(2));

            using var ms = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(buffer, cts.Token);
                if (result.MessageType == WebSocketMessageType.Close) return;
                ms.Write(buffer.Array!, 0, result.Count);
            } while (!result.EndOfMessage);

            await HandleMessageAsync(Encoding.UTF8.GetString(ms.ToArray()), ct);
        }
    }

    // Public : le simulateur envoie ses faux messages par ici, comme s'ils venaient de Genesys.
    public async Task<string> HandleMessageAsync(string json, CancellationToken ct = default)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException)
        {
            _log.LogWarning("Notification JSON invalide ignorée");
            return "ignored: JSON invalide";
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return "ignored: format inattendu";

            var topic = root.TryGetProperty("topicName", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (topic == null) return "ignored: topicName manquant";
            // Ignore les heartbeats (channel.metadata) et tout sujet qui n'est pas une authentification.
            if (!topic.StartsWith(TopicPrefix, StringComparison.OrdinalIgnoreCase)) return "ignored: sujet sans rapport";
            if (!root.TryGetProperty("eventBody", out var body)) return "ignored: eventBody manquant";

            var audit = FindAudit(body, 0);
            if (audit == null) return "ignored: événement d'audit introuvable";

            using var scope = _scopes.CreateScope();
            var processor = scope.ServiceProvider.GetRequiredService<AuthEventProcessor>();
            var r = await processor.ProcessAsync(audit.Value, topic[TopicPrefix.Length..], ct);
            return r.Detail == null ? r.Outcome : $"{r.Outcome}: {r.Detail}";
        }
    }

    // L'événement peut être directement dans eventBody ou imbriqué : on cherche l'objet qui contient "action".
    private static JsonElement? FindAudit(JsonElement e, int depth)
    {
        if (depth > 4 || e.ValueKind != JsonValueKind.Object) return null;
        if (e.TryGetProperty("action", out _) && (e.TryGetProperty("remoteIp", out _) || e.TryGetProperty("message", out _))) return e;
        foreach (var p in e.EnumerateObject())
        {
            var r = FindAudit(p.Value, depth + 1);
            if (r != null) return r;
        }
        return null;
    }

    // Appelé au démarrage de la connexion et chaque fois que l'administrateur modifie la liste des agents.
    public async Task RefreshSubscriptionsAsync(CancellationToken ct = default)
    {
        if (_channelId == null) return;
        await _subLock.WaitAsync(ct);
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var ids = await db.MonitoredAgents.Select(a => a.Id).ToListAsync(ct);
            await _api.SetSubscriptionsAsync(_channelId, ids, ct);
        }
        finally { _subLock.Release(); }
    }
}
