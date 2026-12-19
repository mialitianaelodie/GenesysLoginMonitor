using System.Net;

namespace GenesysLoginMonitor.Services;

public static class IpHelper
{
    // Adresses privées, locales ou non routables : impossibles à géolocaliser.
    public static bool IsPrivate(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a)) return true;
        var b = a.GetAddressBytes();
        if (b.Length == 4)
            return b[0] == 0 || b[0] == 10
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168);
        return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || (b[0] & 0xFE) == 0xFC;
    }

    // Plages réservées à la documentation : on les "géolocalise" avec un service simulé.
    public static GeoResult? Documentation(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        var b = a.GetAddressBytes();
        if (b.Length != 4) return null;
        if (b[0] == 192 && b[1] == 0 && b[2] == 2)
            return new GeoResult("Madagascar", "Analamanga", "Antananarivo", -18.8792, 47.5079, "simulated");
        if (b[0] == 198 && b[1] == 51 && b[2] == 100)
            return new GeoResult("France", "Île-de-France", "Paris", 48.8566, 2.3522, "simulated");
        if (b[0] == 203 && b[1] == 0 && b[2] == 113)
            return new GeoResult("Royaume-Uni", "Angleterre", "Londres", 51.5072, -0.1276, "simulated");
        return null;
    }
}
