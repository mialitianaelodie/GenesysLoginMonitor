using GenesysLoginMonitor.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace GenesysLoginMonitor.Services;

// État de la connexion au service de notifications, affiché sur le tableau de bord.
public class ConnectionState
{
    private readonly IHubContext<DashboardHub> _hub;
    public string Status { get; private set; } = "Démarrage...";

    public ConnectionState(IHubContext<DashboardHub> hub) { _hub = hub; }

    public void Set(string status)
    {
        if (status == Status) return;
        Status = status;
        _ = Task.Run(async () =>
        {
            try { await _hub.Clients.All.SendAsync("status", status); } catch { /* le navigateur n'est peut-être pas connecté */ }
        });
    }
}
