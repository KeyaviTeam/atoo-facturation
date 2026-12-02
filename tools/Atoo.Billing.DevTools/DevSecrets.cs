using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration.UserSecrets;

namespace Atoo.Billing.DevTools;

/// <summary>
/// Les secrets de DÉVELOPPEMENT, dans le coffre de secrets locaux partagé
/// avec le service (jamais dans un fichier du dépôt) : le secret JWT, la clé
/// que la facturation présente à Réservation, et les clés des services
/// appelants (Paiement, Services du séjour, Réservation).
/// </summary>
/// <remarks>
/// Aucune valeur n'est jamais affichée. Le service, lui, ne reçoit que
/// l'EMPREINTE des clés des appelants, comme en production.
/// </remarks>
internal static class DevSecrets
{
    public const string JwtKey = "Atoo:Jwt:Secret";
    public const string OutgoingKey = "ReservationService:ServiceKey";

    /// <summary>Clé que l'outil de démo présente en se faisant passer pour un service appelant.</summary>
    public static string CallerKey(string service) => $"DevTools:ServiceKeys:{service}";

    /// <summary>Les appelants de démonstration et leur droit, dans l'ordre de la configuration.</summary>
    public static readonly (string Name, string Scope)[] Callers =
    [
        ("payment", "payments"),
        ("stay-services", "charges"),
        ("reservation", "read"),
    ];

    /// <summary>Même minimum que le service et que Spring : 32 octets.</summary>
    public const int MinimumBytes = 32;

    public static string? Read(string key) =>
        new ConfigurationBuilder()
            .AddUserSecrets(typeof(DevSecrets).Assembly)
            .AddEnvironmentVariables()
            .Build()[key];

    public static bool IsUsable(string? secret) => secret is not null && Encoding.UTF8.GetByteCount(secret) >= MinimumBytes;

    /// <summary>
    /// Crée ce qui manque, au hasard. Ne remplace JAMAIS une valeur présente
    /// (ce serait peut-être le vrai secret de l'équipe Auth).
    /// </summary>
    public static int CreateMissing()
    {
        var missing = new Dictionary<string, string>();
        if (!IsUsable(Read(JwtKey)))
        {
            missing[JwtKey] = Random();
        }
        if (!IsUsable(Read(OutgoingKey)))
        {
            missing[OutgoingKey] = Random();
        }

        for (var index = 0; index < Callers.Length; index++)
        {
            var (name, scope) = Callers[index];
            if (IsUsable(Read(CallerKey(name))))
            {
                continue;
            }
            var key = Random();
            missing[CallerKey(name)] = key;
            missing[$"Atoo:InternalCallers:Callers:{index}:Name"] = name;
            missing[$"Atoo:InternalCallers:Callers:{index}:KeySha256"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            missing[$"Atoo:InternalCallers:Callers:{index}:Scopes:0"] = scope;
        }

        if (missing.Count == 0)
        {
            Console.WriteLine("Tous les secrets de développement sont déjà enregistrés : rien n'est changé.");
            return 0;
        }

        if (!Store(missing))
        {
            Console.WriteLine("Échec de l'enregistrement des secrets (dotnet user-secrets).");
            return 1;
        }
        Console.WriteLine($"Secrets enregistrés dans les secrets locaux (valeurs non affichées) : {string.Join(", ", missing.Keys.Where(k => !k.Contains("InternalCallers", StringComparison.Ordinal)))}.");
        Console.WriteLine("Quand l'équipe Auth donnera le vrai secret JWT, remplacez-le avec dotnet user-secrets set.");
        return 0;
    }

    /// <summary>48 octets aléatoires, en base 64 : 64 caractères.</summary>
    private static string Random() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));

    /// <summary>
    /// Un seul appel à <c>dotnet user-secrets set</c>, les valeurs passées en
    /// JSON sur l'entrée standard : rien sur la ligne de commande (visible
    /// par les autres programmes), rien d'affiché.
    /// </summary>
    private static bool Store(Dictionary<string, string> values)
    {
        var id = typeof(DevSecrets).Assembly.GetCustomAttribute<UserSecretsIdAttribute>()!.UserSecretsId;
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "user-secrets", "set", "--id", id })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        process.StandardInput.Write(JsonSerializer.Serialize(values));
        process.StandardInput.Close();
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0;
    }
}
