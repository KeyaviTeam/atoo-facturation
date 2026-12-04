using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Atoo.Billing.Api.Application;
using Atoo.Billing.Api.Security;
using Atoo.Billing.Api.Messaging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace Atoo.Billing.Tests.Support;

/// <summary>
/// Le vrai service, branché sur un vrai PostgreSQL, avec une seule doublure :
/// l'horloge, qu'on avance à la main. Les messages des autres services sont
/// remis au vrai traitement par <see cref="PublishAsync"/>.
/// </summary>
/// <param name="settings">Réglages en plus (par exemple RabbitMQ activé pour les tests de câblage).</param>
public sealed class BillingApi(PostgresFixture database, IReadOnlyDictionary<string, string>? settings = null) : BillingApiFactory
{
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    protected override string ConnectionString => database.ConnectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
        {
            builder.UseSetting(key, value);
        }
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }

    /// <summary>Client qui porte un jeton d'utilisateur (voyageur, employé).</summary>
    public HttpClient ClientFor(string token)
    {
        var http = CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    /// <summary>
    /// Client d'un employé : son jeton, l'hôtel dans l'en-tête, et ses droits
    /// enregistrés dans le service comme s'ils étaient arrivés par message.
    /// </summary>
    public HttpClient ClientFor(TestStaff staff)
    {
        if (staff.Hotel is not null)
        {
            GrantAsync(Guid.Parse(staff.Hotel), staff.Subject, staff.Permissions, staff.IsOwner).GetAwaiter().GetResult();
        }
        var http = ClientFor(staff.Token);
        if (staff.Hotel is not null)
        {
            http.DefaultRequestHeaders.Add(StaffHeaders.Establishment, staff.Hotel);
        }
        return http;
    }

    /// <summary>Révisions toujours croissantes : chaque état enregistré par un test remplace le précédent.</summary>
    private static long _revision = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Enregistre un état de droits, exactement comme le ferait le message staff.access.updated.</summary>
    public async Task<bool> GrantAsync(Guid hotel, Guid subject, string[] permissions, bool isOwner = false, bool revoked = false, long? revision = null)
    {
        using var scope = Services.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<StaffAccessService>();
        return await access.ApplyAsync(
            new StaffAccessUpdate(hotel, subject, isOwner, permissions, revoked, revision ?? Interlocked.Increment(ref _revision)),
            CancellationToken.None);
    }

    /// <summary>
    /// Remet un message au traitement, exactement comme le consommateur
    /// RabbitMQ le fait : lecture de l'enveloppe, puis traitement dans un
    /// contexte neuf. Les erreurs remontent telles quelles (le consommateur
    /// en déduit : file d'erreur ou remise en file).
    /// </summary>
    public async Task<MessageOutcome> PublishAsync(byte[] body)
    {
        var envelope = MessageEnvelope.Parse(body);
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<MessageProcessor>().ProcessAsync(envelope, CancellationToken.None);
    }

    public Task<MessageOutcome> PublishAsync(string type, object data, Guid? messageId = null) =>
        PublishAsync(TestMessages.Envelope(type, data, messageId));

    /// <summary>Client d'un autre service, qui porte le jeton de son compte de service.</summary>
    public HttpClient ServiceClient(string serviceToken) => ClientFor(serviceToken);
}

/// <summary>Lecture des réponses, avec les énumérations écrites comme le contrat l'exige (PAYMENT).</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper) },
    };

    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(Options))!;

    /// <summary>Le champ <c>code</c> du corps d'erreur commun.</summary>
    public static async Task<string?> ProblemCodeAsync(this HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}
