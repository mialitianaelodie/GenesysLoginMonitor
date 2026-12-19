using GenesysLoginMonitor;
using GenesysLoginMonitor.Data;
using GenesysLoginMonitor.Hubs;
using GenesysLoginMonitor.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Les identifiants viennent de la configuration (user-secrets ou variables d'environnement), jamais du code.
builder.Services.AddSingleton(builder.Configuration.GetSection("Genesys").Get<GenesysOptions>() ?? new GenesysOptions());
builder.Services.AddSingleton(builder.Configuration.GetSection("Geo").Get<GeoOptions>() ?? new GeoOptions());

builder.Services.AddDbContext<AppDbContext>(o =>
    o.UseSqlite(builder.Configuration.GetConnectionString("Default") ?? "Data Source=monitor.db"));
builder.Services.AddHttpClient();
builder.Services.AddMemoryCache();
builder.Services.AddSignalR();

builder.Services.AddSingleton<GenesysTokenService>();
builder.Services.AddSingleton<GenesysApi>();
builder.Services.AddSingleton<UserDirectory>();
builder.Services.AddSingleton<ConnectionState>();
builder.Services.AddSingleton<IGeoLocationService, GeoLocationService>();
builder.Services.AddScoped<AuthEventProcessor>();
builder.Services.AddSingleton<NotificationListener>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<NotificationListener>());

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.ExpireTimeSpan = TimeSpan.FromHours(8);
    o.SlidingExpiration = true;
    // Pour l'API : répondre 401 au lieu de rediriger vers une page de connexion
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAuthorization();

var app = builder.Build();

// Crée ou met à jour la base au démarrage (l'historique reste après un redémarrage).
using (var scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.Migrate();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();   // en production, tout passe en HTTPS
}

app.UseAuthentication();
app.UseAuthorization();
app.UseDefaultFiles();

// Les pages du site (sauf la page de connexion) sont réservées aux utilisateurs connectés.
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "/";
    var isPage = path == "/" || path.EndsWith(".html", StringComparison.OrdinalIgnoreCase);
    if (isPage && !path.EndsWith("login.html", StringComparison.OrdinalIgnoreCase) && !(ctx.User.Identity?.IsAuthenticated ?? false))
    {
        ctx.Response.Redirect("/login.html");
        return;
    }
    await next();
});

app.UseStaticFiles();
app.MapApi();
app.MapHub<DashboardHub>("/hub").RequireAuthorization();

app.Run();
