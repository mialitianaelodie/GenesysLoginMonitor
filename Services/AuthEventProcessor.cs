using System.Globalization;
using System.Net;
using System.Text.Json;
using GenesysLoginMonitor.Data;
using GenesysLoginMonitor.Hubs;
using GenesysLoginMonitor.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace GenesysLoginMonitor.Services;

public record ProcessResult(string Outcome, string? Detail = null);

// Reçoit le corps d'un événement d'audit, vérifie que c'est une connexion réussie,
// trouve la localisation, enregistre et prévient le navigateur.
public class AuthEventProcessor
{
    private readonly AppDbContext _db;
    private readonly IGeoLocationService _geo;
    private readonly IHubContext<DashboardHub> _hub;
    private readonly ILogger<AuthEventProcessor> _log;

    public AuthEventProcessor(AppDbContext db, IGeoLocationService geo, IHubContext<DashboardHub> hub, ILogger<AuthEventProcessor> log)
    {
        _db = db; _geo = geo; _hub = hub; _log = log;
    }

    public async Task<ProcessResult> ProcessAsync(JsonElement audit, string? userIdHint, CancellationToken ct = default)
    {
        // 1. Est-ce une connexion réussie ?
        var action = Get(audit, "action");
        string? code = null, msg = null;
        if (audit.TryGetProperty("message", out var m))
        {
            if (m.ValueKind == JsonValueKind.Object) { code = Get(m, "localizableMessageCode"); msg = Get(m, "message"); }
            else if (m.ValueKind == JsonValueKind.String) msg = m.GetString();
        }
        bool success = string.Equals(code, "USER_AUTH_SUCCESS", StringComparison.OrdinalIgnoreCase)
            || (string.Equals(action, "Authenticate", StringComparison.OrdinalIgnoreCase)
                && msg != null && msg.Contains("successful", StringComparison.OrdinalIgnoreCase));
        if (!success) return new("ignored", "événement sans rapport avec une connexion réussie");

        // 2. Quel agent ?
        var entity = audit.TryGetProperty("entity", out var en) ? en : default;
        var userId = Get(audit, "userId") ?? Get(entity, "id") ?? userIdHint;
        if (string.IsNullOrWhiteSpace(userId)) return new("ignored", "userId manquant");
        var agent = await _db.MonitoredAgents.FindAsync(new object[] { userId }, ct);
        if (agent == null) return new("ignored", "agent non surveillé");

        // 3. Adresses IP (une, plusieurs, ou aucune)
        var ips = new List<string>();
        if (audit.TryGetProperty("remoteIp", out var rip))
        {
            if (rip.ValueKind == JsonValueKind.Array)
            {
                foreach (var x in rip.EnumerateArray())
                    if (x.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(x.GetString())) ips.Add(x.GetString()!.Trim());
            }
            else if (rip.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(rip.GetString())) ips.Add(rip.GetString()!.Trim());
        }
        // On préfère la première IP valide et publique ; sinon la première de la liste.
        var ip = ips.FirstOrDefault(i => IPAddress.TryParse(i, out var a) && !IpHelper.IsPrivate(a)) ?? ips.FirstOrDefault();

        // 4. Date et identifiant de l'événement
        var when = DateTime.UtcNow;
        if (DateTimeOffset.TryParse(Get(audit, "eventTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
            when = dto.UtcDateTime;
        var eventId = Get(audit, "id") ?? $"{userId}|{when:O}|{ip}";

        // 5. Doublon ?
        if (await _db.AuthEvents.AnyAsync(e => e.EventId == eventId, ct)) return new("duplicate");

        // 6. Localisation (ne plante jamais : renvoie "inconnu" en cas de souci)
        var geo = await _geo.LocateAsync(ip, ct);

        var ev = new AuthEvent
        {
            EventId = eventId, AgentId = agent.Id,
            AgentName = string.IsNullOrWhiteSpace(agent.Name) ? (Get(entity, "name") ?? "") : agent.Name,
            Email = agent.Email, IpAddress = ip,
            Country = geo.Country, Region = geo.Region, City = geo.City,
            Latitude = geo.Latitude, Longitude = geo.Longitude,
            LoginDateTime = when, CreatedAt = DateTime.UtcNow
        };

        // 7. Enregistrement
        try
        {
            _db.AuthEvents.Add(ev);
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            _db.Entry(ev).State = EntityState.Detached;
            if (await _db.AuthEvents.AnyAsync(e => e.EventId == eventId, ct)) return new("duplicate");
            _log.LogError("Erreur d'écriture en base de données");
            return new("error", "erreur de base de données");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError("Erreur de base de données : {Msg}", ex.Message);
            return new("error", "erreur de base de données");
        }

        // 8. On prévient le tableau de bord
        try
        {
            await _hub.Clients.All.SendAsync("authEvent",
                new { agentId = ev.AgentId, agentName = ev.AgentName, ip = ev.IpAddress, country = ev.Country, city = ev.City, loginDateTime = ev.LoginDateTime }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning("Diffusion temps réel impossible : {Msg}", ex.Message);
        }
        return new("saved", geo.Status);
    }

    private static string? Get(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
