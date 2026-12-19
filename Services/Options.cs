namespace GenesysLoginMonitor.Services;

public class GenesysOptions
{
    public string Region { get; set; } = "euw2.pure.cloud";
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";

    public string ApiBase => $"https://api.{Region}";
    public string LoginBase => $"https://login.{Region}";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

public class GeoOptions
{
    // Modèle d'URL du service de géolocalisation. {ip} est remplacé par l'adresse IP.
    public string UrlTemplate { get; set; } = "https://ipwho.is/{ip}";
}
