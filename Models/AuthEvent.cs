namespace GenesysLoginMonitor.Models;

// Une connexion réussie d'un agent (une ligne d'historique).
public class AuthEvent
{
    public int Id { get; set; }                 // clé interne
    public string EventId { get; set; } = "";   // identifiant unique de l'événement Genesys
    public string AgentId { get; set; } = "";
    public string AgentName { get; set; } = "";
    public string Email { get; set; } = "";
    public string? IpAddress { get; set; }
    public string? Country { get; set; }
    public string? Region { get; set; }
    public string? City { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public DateTime LoginDateTime { get; set; } // date de la connexion (UTC)
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow; // date d'enregistrement (UTC)
}
