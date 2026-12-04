using System.Net;
using System.Net.Http.Headers;
using Atoo.Billing.Tests.Support;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Atoo.Billing.Tests.Security;

/// <summary>Protections HTTP valables pour toutes les réponses, même les refus.</summary>
public sealed class HttpHardeningTests(BillingApiFactory factory) : IClassFixture<BillingApiFactory>
{
    [Theory]
    [InlineData("/health/live")]
    [InlineData("/api/v1/billing/session")] // sans jeton : réponse 401
    public async Task Chaque_reponse_porte_les_en_tetes_de_protection(string url)
    {
        var response = await factory.CreateClient().GetAsync(url);

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public void Kestrel_ne_s_annonce_pas_et_limite_la_taille_des_requetes()
    {
        // Le serveur de test en mémoire ne passe pas par Kestrel : il
        // n'ajoute jamais d'en-tête « Server » et n'applique aucune limite de
        // taille. Un test HTTP passerait donc toujours, même sans protection.
        // On vérifie à la place la configuration que Kestrel recevra en production.
        var kestrel = factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

        Assert.False(kestrel.AddServerHeader);
        Assert.Equal(16 * 1024, kestrel.Limits.MaxRequestBodySize);
    }

    [Fact]
    public async Task Une_origine_web_autorisee_recoit_le_feu_vert_CORS()
    {
        var response = await Preflight(BillingApiFactory.AllowedOrigin);

        Assert.Equal(BillingApiFactory.AllowedOrigin,
            response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        // Pas de cookies entre sites : l'authentification passe par l'en-tête.
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    [Fact]
    public async Task Atoo_Business_peut_envoyer_l_hotel_choisi_depuis_le_navigateur()
    {
        // Sans X-Establishment-Id autorisé, aucune route du personnel ne
        // répondrait à l'appli web : le navigateur bloquerait la requête.
        var response = await Preflight(BillingApiFactory.AllowedOrigin, "authorization,x-establishment-id,x-trace-id");

        var allowed = string.Join(",", response.Headers.GetValues("Access-Control-Allow-Headers")).ToLowerInvariant();
        Assert.Contains("x-establishment-id", allowed, StringComparison.Ordinal);
        Assert.Contains("x-trace-id", allowed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Un_en_tete_non_prevu_n_est_pas_autorise_depuis_le_navigateur()
    {
        var response = await Preflight(BillingApiFactory.AllowedOrigin, "authorization,idempotency-key");

        // ASP.NET renvoie la liste des en-têtes permis : le navigateur
        // bloque la requête car « idempotency-key » n'y figure pas.
        var allowed = response.Headers.TryGetValues("Access-Control-Allow-Headers", out var values)
            ? string.Join(",", values).ToLowerInvariant()
            : "";
        Assert.DoesNotContain("idempotency-key", allowed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task L_appli_web_peut_lire_l_identifiant_de_trace()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Origin", BillingApiFactory.AllowedOrigin);

        var response = await client.GetAsync("/api/v1/billing/session");

        var exposed = string.Join(",", response.Headers.GetValues("Access-Control-Expose-Headers"));
        Assert.Contains("X-Trace-Id", exposed, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Retry-After", exposed, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Une_origine_web_inconnue_est_refusee()
    {
        var response = await Preflight("https://site-malveillant.example");

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Un_refus_est_au_format_standard_sans_detail_interne()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Client());

        // Route inexistante : le corps d'erreur commun, sans rien d'interne.
        var response = await client.GetAsync("/api/v1/billing/inexistant");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("NOT_FOUND", await response.ProblemCodeAsync());
    }

    private async Task<HttpResponseMessage> Preflight(string origin, string headers = "authorization")
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/billing/session");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", headers);
        return await factory.CreateClient().SendAsync(request);
    }
}
