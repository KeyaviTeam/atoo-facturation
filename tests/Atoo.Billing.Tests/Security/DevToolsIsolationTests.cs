namespace Atoo.Billing.Tests.Security;

/// <summary>
/// Les outils de développement (jetons de test, messages de test) lisent
/// les mots de passe de test d'atoo-infra : ils ne doivent JAMAIS arriver en
/// production.
/// Ces tests échouent si quelqu'un les y fait entrer par mégarde.
/// </summary>
public sealed class DevToolsIsolationTests
{
    private static readonly string Root = FindRepositoryRoot();

    [Fact]
    public void L_image_Docker_ne_copie_ni_ne_publie_les_outils_de_developpement()
    {
        var dockerfile = File.ReadAllText(Path.Combine(Root, "Dockerfile"));

        Assert.DoesNotContain("tools", dockerfile, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("COPY . ", dockerfile, StringComparison.Ordinal); // copier tout le dépôt les embarquerait
        Assert.DoesNotContain("DevTools", dockerfile, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Le_service_ne_reference_pas_les_outils_de_developpement()
    {
        var project = File.ReadAllText(Path.Combine(Root, "src", "Atoo.Billing.Api", "Atoo.Billing.Api.csproj"));

        Assert.DoesNotContain("DevTools", project, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ProjectReference", project, StringComparison.Ordinal);
    }

    [Fact]
    public void Aucun_mot_de_passe_n_est_ecrit_dans_la_configuration_du_service()
    {
        // Les mots de passe viennent de l'environnement (ou des secrets
        // locaux en développement), jamais d'un fichier copié dans l'image.
        foreach (var file in Directory.GetFiles(Path.Combine(Root, "src", "Atoo.Billing.Api"), "appsettings*.json"))
        {
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            var root = json.RootElement;
            if (root.TryGetProperty("RabbitMq", out var rabbit) && rabbit.TryGetProperty("Password", out var password))
            {
                Assert.Equal("", password.GetString());
            }
            if (root.TryGetProperty("ConnectionStrings", out var connections))
            {
                foreach (var connection in connections.EnumerateObject())
                {
                    Assert.DoesNotContain("Password", connection.Value.GetString() ?? "", StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Atoo.Billing.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new InvalidOperationException("Racine du dépôt introuvable.");
    }
}
