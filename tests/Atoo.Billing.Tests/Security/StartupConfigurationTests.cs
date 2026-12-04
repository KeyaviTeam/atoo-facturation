using Atoo.Billing.Api.Common;
using Atoo.Billing.Api.Operations;
using Atoo.Billing.Api.Security;
using Atoo.Billing.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Atoo.Billing.Tests.Security;

/// <summary>
/// Une configuration Keycloak incohérente empêche le démarrage : mieux vaut
/// un service arrêté qu'une porte entrouverte.
/// </summary>
/// <remarks>
/// On appelle directement le validateur que l'hôte .NET exécute au
/// démarrage (<see cref="IStartupValidator"/>), sans lancer de serveur.
/// </remarks>
public sealed class StartupConfigurationTests
{
    private static void ValidateStartup(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Atoo:Keycloak:BusinessIssuer"] = TestTokens.BusinessIssuer,
                ["Atoo:Keycloak:ClientIssuer"] = TestTokens.ClientIssuer,
                ["Atoo:Keycloak:Services:sejour-service:0"] = ServiceScopes.Charges,
                ["RabbitMq:Host"] = "rabbitmq.atoo.test",
                ["RabbitMq:VirtualHost"] = "atoo",
                ["RabbitMq:Password"] = "mot-de-passe-de-test",
            }.Concat(settings).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value))
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMetrics();
        services.AddSingleton<BillingMetrics>();
        services.AddAtooAuthentication(configuration);
        services.AddBilling(configuration);

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IStartupValidator>().Validate();
    }

    [Fact]
    public void Une_configuration_correcte_demarre()
    {
        ValidateStartup([]);
    }

    [Theory]
    [InlineData("Atoo:Keycloak:BusinessIssuer", "")]
    [InlineData("Atoo:Keycloak:ClientIssuer", "")]
    [InlineData("Atoo:Keycloak:BusinessIssuer", "pas-une-adresse")]
    [InlineData("Atoo:Keycloak:BusinessIssuer", "ftp://keycloak.atoo.test/realms/business")]
    // Sans « /realms/… », ce n'est pas l'adresse d'un realm.
    [InlineData("Atoo:Keycloak:BusinessIssuer", "https://keycloak.atoo.test")]
    // Un « / » final change l'émetteur : tous les jetons seraient refusés.
    [InlineData("Atoo:Keycloak:BusinessIssuer", "https://keycloak.atoo.test/realms/business/")]
    // Les deux realms confondus : un voyageur passerait pour du personnel.
    [InlineData("Atoo:Keycloak:ClientIssuer", TestTokens.BusinessIssuer)]
    public void Une_adresse_de_realm_invalide_empeche_le_demarrage(string key, string value)
    {
        var error = Assert.Throws<OptionsValidationException>(() => ValidateStartup(new() { [key] = value }));

        Assert.Contains("Atoo:Keycloak", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Un_realm_en_HTTP_empeche_le_demarrage_hors_developpement_local()
    {
        // Clés du realm lisibles et modifiables en chemin : refus net au démarrage.
        Assert.Throws<OptionsValidationException>(() =>
            ValidateStartup(new() { ["Atoo:Keycloak:BusinessIssuer"] = "http://keycloak.atoo.test/realms/business" }));
    }

    [Fact]
    public void Un_realm_en_HTTP_est_accepte_quand_le_developpement_local_le_demande()
    {
        ValidateStartup(new()
        {
            ["Atoo:Keycloak:RequireHttpsMetadata"] = "false",
            ["Atoo:Keycloak:BusinessIssuer"] = "http://localhost:8180/realms/business",
            ["Atoo:Keycloak:ClientIssuer"] = "http://localhost:8180/realms/client",
        });
    }

    [Fact]
    public void Un_droit_de_service_inconnu_empeche_le_demarrage()
    {
        Assert.Throws<OptionsValidationException>(() =>
            ValidateStartup(new() { ["Atoo:Keycloak:Services:sejour-service:0"] = "admin" }));
    }

    [Fact]
    public void Un_client_qui_serait_a_la_fois_appli_et_service_empeche_le_demarrage()
    {
        // Sinon un jeton du personnel ouvrirait les routes internes.
        Assert.Throws<OptionsValidationException>(() =>
            ValidateStartup(new() { ["Atoo:Keycloak:Services:atoo-business:0"] = ServiceScopes.Read }));
    }

    [Fact]
    public void Paiement_n_a_plus_aucun_droit_sur_les_routes_internes()
    {
        // Paiements et remboursements arrivent par messages : le droit
        // « payments » n'existe plus, le réclamer empêche le démarrage.
        Assert.Throws<OptionsValidationException>(() =>
            ValidateStartup(new() { ["Atoo:Keycloak:Services:paiement-service:0"] = "payments" }));
    }

    [Theory]
    [InlineData("RabbitMq:Host", "")]
    [InlineData("RabbitMq:VirtualHost", "")]
    [InlineData("RabbitMq:Password", "")]
    [InlineData("RabbitMq:Port", "0")]
    [InlineData("RabbitMq:Prefetch", "500")]
    public void Une_connexion_RabbitMQ_incomplete_empeche_le_demarrage(string key, string value)
    {
        var error = Assert.Throws<OptionsValidationException>(() => ValidateStartup(new() { [key] = value }));

        Assert.Contains("RabbitMq", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("mot-de-passe-de-test", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Sans_RabbitMQ_active_la_connexion_n_est_pas_exigee()
    {
        ValidateStartup(new() { ["RabbitMq:Enabled"] = "false", ["RabbitMq:Host"] = "", ["RabbitMq:Password"] = "" });
    }
}
