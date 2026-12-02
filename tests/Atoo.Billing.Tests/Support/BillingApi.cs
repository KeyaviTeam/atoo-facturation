using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Atoo.Billing.Api.Stays;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace Atoo.Billing.Tests.Support;

/// <summary>
/// Le vrai service, branché sur un vrai PostgreSQL, avec deux doublures
/// seulement : le service Réservation (<see cref="FakeStays"/>) et
/// l'horloge, qu'on avance à la main.
/// </summary>
public sealed class BillingApi(PostgresFixture database) : BillingApiFactory
{
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);
    public FakeStays Stays { get; } = new();

    protected override string ConnectionString => database.ConnectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IStayDirectory>();
            services.AddSingleton<IStayDirectory>(Stays);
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

    /// <summary>Client d'un autre service, qui porte sa clé de service.</summary>
    public HttpClient ServiceClient(string serviceKey)
    {
        var http = CreateClient();
        http.DefaultRequestHeaders.Add(ReservationServiceOptions.ServiceKeyHeader, serviceKey);
        return http;
    }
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

    /// <summary>Le champ <c>code</c> d'une réponse <c>problem+json</c>.</summary>
    public static async Task<string?> ProblemCodeAsync(this HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}

/// <summary>
/// Doublure du service Réservation : il connaît des séjours, peut tomber en
/// panne, et compte les appels reçus.
/// </summary>
public sealed class FakeStays : IStayDirectory
{
    private readonly ConcurrentDictionary<string, StaySnapshot> _stays = new(StringComparer.OrdinalIgnoreCase);
    private int _calls;

    public int Calls => _calls;

    public bool IsDown { get; set; }

    public void Add(StaySnapshot stay) => _stays[stay.Reference] = stay;

    /// <summary>Réservation change le séjour (prix, départ…).</summary>
    public void Update(string reference, Func<StaySnapshot, StaySnapshot> change) => _stays[reference] = change(_stays[reference]);

    public Task<StaySnapshot?> FindAsync(string reference, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        if (IsDown)
        {
            throw new RuleException(RuleCode.ReservationServiceUnavailable, "Service Réservation coupé (test).");
        }
        return Task.FromResult(_stays.TryGetValue(reference, out var stay) ? stay : null);
    }
}
