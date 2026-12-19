namespace GenesysLoginMonitor.Services;

// Liste des utilisateurs : ceux de Genesys si les identifiants sont configurés, sinon 5 agents fictifs de démonstration.
public class UserDirectory
{
    private readonly GenesysApi _api;
    private readonly GenesysOptions _opt;

    private static readonly List<UserInfo> Demo = new()
    {
        new("11111111-0000-4000-8000-000000000001", "Rakoto Jean",    "rakoto.jean@example.com"),
        new("11111111-0000-4000-8000-000000000002", "Rasoa Marie",    "rasoa.marie@example.com"),
        new("11111111-0000-4000-8000-000000000003", "Hery Andry",     "hery.andry@example.com"),
        new("11111111-0000-4000-8000-000000000004", "Nirina Lalao",   "nirina.lalao@example.com"),
        new("11111111-0000-4000-8000-000000000005", "Tahina Fidy",    "tahina.fidy@example.com"),
    };

    public UserDirectory(GenesysApi api, GenesysOptions opt) { _api = api; _opt = opt; }

    public Task<List<UserInfo>> GetAllAsync(CancellationToken ct = default) =>
        _opt.IsConfigured ? _api.GetAllUsersAsync(ct) : Task.FromResult(Demo);
}
