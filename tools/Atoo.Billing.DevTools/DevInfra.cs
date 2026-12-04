namespace Atoo.Billing.DevTools;

/// <summary>
/// L'infra commune locale (dépôt atoo-infra) : ses adresses, et les mots de
/// passe de TEST de son fichier <c>.env</c>.
/// </summary>
/// <remarks>
/// Le fichier est relu à chaque commande et ses valeurs ne sont jamais
/// affichées ni recopiées dans ce dépôt. Par défaut on le cherche à côté de
/// ce dépôt (<c>../atoo-infra/.env</c>) ; la variable <c>ATOO_INFRA_ENV</c>
/// donne un autre chemin.
/// </remarks>
internal static class DevInfra
{
    public const string Keycloak = "http://localhost:8180";
    public const string Database = "Host=localhost;Port=5433;Database=billing";

    /// <summary>Lit le .env d'atoo-infra ; <c>null</c> (et un message) s'il manque.</summary>
    public static IReadOnlyDictionary<string, string>? ReadEnv()
    {
        var path = Environment.GetEnvironmentVariable("ATOO_INFRA_ENV")
            ?? Path.Combine(FindRepositoryRoot(), "..", "atoo-infra", ".env");
        if (!File.Exists(path))
        {
            Console.WriteLine($"Fichier .env d'atoo-infra introuvable : {Path.GetFullPath(path)}");
            Console.WriteLine("Clonez atoo-infra à côté de ce dépôt, ou donnez son chemin dans ATOO_INFRA_ENV.");
            return null;
        }

        // Format KEY=VALUE ; les lignes vides et les commentaires sont ignorés.
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(path))
        {
            var text = line.Trim();
            var equals = text.IndexOf('=', StringComparison.Ordinal);
            if (text.Length == 0 || text.StartsWith('#') || equals <= 0)
            {
                continue;
            }
            values[text[..equals].Trim()] = text[(equals + 1)..].Trim().Trim('"');
        }
        return values;
    }

    /// <summary>Une valeur obligatoire du .env ; le message ne contient que son NOM.</summary>
    public static string Require(IReadOnlyDictionary<string, string> env, string name) =>
        env.TryGetValue(name, out var value) && value.Length > 0
            ? value
            : throw new InvalidOperationException($"{name} manque dans le .env d'atoo-infra.");

    /// <summary>Connexion du service : billing_app, qui lit et écrit mais ne crée rien.</summary>
    public static string AppConnection(IReadOnlyDictionary<string, string> env) =>
        $"{Database};Username=billing_app;Password={Require(env, "PG_BILLING_APP_PASSWORD")}";

    /// <summary>Connexion des migrations : billing_flyway, propriétaire des tables.</summary>
    public static string MigrationConnection(IReadOnlyDictionary<string, string> env) =>
        $"{Database};Username=billing_flyway;Password={Require(env, "PG_BILLING_FLYWAY_PASSWORD")}";

    public static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Atoo.Billing.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new InvalidOperationException("Racine du dépôt introuvable.");
    }
}
