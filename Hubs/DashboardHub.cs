using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace GenesysLoginMonitor.Hubs;

// Canal temps réel entre le serveur et le navigateur (réservé aux administrateurs connectés).
[Authorize]
public class DashboardHub : Hub { }
