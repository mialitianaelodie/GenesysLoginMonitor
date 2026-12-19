using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GenesysLoginMonitor.Data;
using GenesysLoginMonitor.Models;
using GenesysLoginMonitor.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace GenesysLoginMonitor;

public static class Endpoints
{
    public static void MapApi(this WebApplication app)
    {
        // ---------- Connexion de l'administrateur (publique) ----------
        app.MapPost("/api/login", async (LoginRequest r, HttpContext ctx, IConfiguration cfg) =>
        {
            var user = cfg["Admin:Username"]; var pass = cfg["Admin:Password"];
            if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass))
                return Results.Problem("Compte administrateur non configuré (voir README).", statusCode: 500);
            if (!(Same(r.Username, user) & Same(r.Password, pass))) return Results.Unauthorized();

            var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, user), new Claim(ClaimTypes.Role, "Admin") },
                CookieAuthenticationDefaults.AuthenticationScheme);
            await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
            return Results.Ok();
        });

        app.MapPost("/api/logout", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Ok();
        });

        // ---------- Tout le reste exige d'être connecté ----------
        var api = app.MapGroup("/api").RequireAuthorization();

        api.MapGet("/status", (ConnectionState st) => Results.Ok(new { status = st.Status }));

        // Liste des utilisateurs avec recherche et pagination
        api.MapGet("/users", async (string? search, int? page, int? pageSize, UserDirectory dir, CancellationToken ct) =>
        {
            var p = Math.Max(page ?? 1, 1);
            var size = Math.Clamp(pageSize ?? 15, 1, 100);
            List<UserInfo> all;
            try { all = await dir.GetAllAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { return Results.Problem("Impossible de récupérer les utilisateurs Genesys.", statusCode: 502); }

            IEnumerable<UserInfo> f = all;
            if (!string.IsNullOrWhiteSpace(search))
                f = f.Where(u => u.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                              || u.Email.Contains(search, StringComparison.OrdinalIgnoreCase));
            var list = f.OrderBy(u => u.Name).ToList();
            return Results.Ok(new { items = list.Skip((p - 1) * size).Take(size), total = list.Count, page = p, pageSize = size });
        });

        // Agents surveillés + dernière connexion connue de chacun (pour le tableau de bord)
        api.MapGet("/monitored", async (AppDbContext db, CancellationToken ct) =>
        {
            var agents = await db.MonitoredAgents.OrderBy(a => a.Name).ToListAsync(ct);
            var rows = new List<object>();
            foreach (var a in agents)
            {
                var last = await db.AuthEvents.Where(e => e.AgentId == a.Id)
                    .OrderByDescending(e => e.LoginDateTime).FirstOrDefaultAsync(ct);
                rows.Add(new
                {
                    id = a.Id, name = a.Name, email = a.Email,
                    ip = last?.IpAddress, country = last?.Country, region = last?.Region, city = last?.City,
                    lastLogin = last?.LoginDateTime
                });
            }
            return Results.Ok(rows);
        });

        // Remplace la liste des agents surveillés puis met à jour les abonnements Genesys
        api.MapPut("/monitored", async (List<UserInfo> agents, AppDbContext db, NotificationListener listener, CancellationToken ct) =>
        {
            var wanted = agents.Where(a => !string.IsNullOrWhiteSpace(a.Id)).DistinctBy(a => a.Id).ToList();
            var existing = await db.MonitoredAgents.ToListAsync(ct);
            db.MonitoredAgents.RemoveRange(existing.Where(e => !wanted.Any(w => w.Id == e.Id)));
            foreach (var w in wanted)
            {
                var found = existing.FirstOrDefault(e => e.Id == w.Id);
                if (found == null) db.MonitoredAgents.Add(new MonitoredAgent { Id = w.Id, Name = w.Name ?? "", Email = w.Email ?? "" });
                else { found.Name = w.Name ?? ""; found.Email = w.Email ?? ""; }
            }
            await db.SaveChangesAsync(ct);

            string? subscriptionError = null;
            try { await listener.RefreshSubscriptionsAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { subscriptionError = "Abonnement Genesys en échec : il sera retenté à la prochaine reconnexion."; }
            return Results.Ok(new { saved = true, count = wanted.Count, subscriptionError });
        });

        // Historique avec filtres (agent, nom, pays, dates), du plus récent au plus ancien
        api.MapGet("/history", async (string? agentId, string? agentName, string? country, DateTime? from, DateTime? to, int? take, AppDbContext db, CancellationToken ct) =>
        {
            var q = db.AuthEvents.AsQueryable();
            if (!string.IsNullOrWhiteSpace(agentId)) q = q.Where(e => e.AgentId == agentId);
            if (!string.IsNullOrWhiteSpace(agentName)) q = q.Where(e => e.AgentName.Contains(agentName));
            if (!string.IsNullOrWhiteSpace(country)) q = q.Where(e => e.Country != null && e.Country.Contains(country));
            if (from.HasValue) { var f = DateTime.SpecifyKind(from.Value.Date, DateTimeKind.Utc); q = q.Where(e => e.LoginDateTime >= f); }
            if (to.HasValue) { var t = DateTime.SpecifyKind(to.Value.Date.AddDays(1), DateTimeKind.Utc); q = q.Where(e => e.LoginDateTime < t); }

            var rows = await q.OrderByDescending(e => e.LoginDateTime).Take(Math.Clamp(take ?? 200, 1, 1000))
                .Select(e => new { e.AgentId, e.AgentName, e.Email, e.IpAddress, e.Country, e.Region, e.City, e.LoginDateTime })
                .ToListAsync(ct);
            return Results.Ok(rows);
        });

        // Simulateur : fabrique une vraie notification Genesys et la fait passer par le même chemin que les vraies
        api.MapPost("/simulate", async (SimulateRequest r, NotificationListener listener, CancellationToken ct) =>
        {
            string json;
            if (!string.IsNullOrEmpty(r.Raw)) json = r.Raw;
            else
            {
                var audit = new
                {
                    id = string.IsNullOrWhiteSpace(r.EventId) ? Guid.NewGuid().ToString() : r.EventId,
                    userId = r.UserId,
                    remoteIp = r.RemoteIp ?? Array.Empty<string>(),
                    serviceName = "PeoplePermissions", level = "USER",
                    eventTime = r.EventTime ?? DateTime.UtcNow.ToString("O"),
                    message = new { localizableMessageCode = r.Code ?? "USER_AUTH_SUCCESS", message = "successful authentication by user" },
                    action = r.Action ?? "Authenticate", entityType = "AuthUser",
                    entity = new { id = r.UserId, name = r.UserId }
                };
                json = JsonSerializer.Serialize(new { topicName = $"v2.audits.entitytype.authuser.entityid.{r.UserId}", version = "2", eventBody = audit });
            }
            var outcome = await listener.HandleMessageAsync(json, ct);
            return Results.Ok(new { outcome });
        });
    }

    // Comparaison de mots de passe sans fuite d'information sur le temps de calcul
    private static bool Same(string? a, string b) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a ?? "")), SHA256.HashData(Encoding.UTF8.GetBytes(b)));
}

public record LoginRequest(string? Username, string? Password);
public record SimulateRequest(string? UserId, string[]? RemoteIp, string? EventId, string? Code, string? Action, string? EventTime, string? Raw);
