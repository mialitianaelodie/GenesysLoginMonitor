namespace GenesysLoginMonitor.Models;

// Un agent que l'administrateur a choisi de surveiller.
public class MonitoredAgent
{
    public string Id { get; set; } = "";     // identifiant Genesys (userId)
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
}
