using System.Net;
using System.Text;
using System.Text.Json;
using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Api.Persistence;
using Atoo.Billing.Tests.Endpoints;
using Atoo.Billing.Tests.Support;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;

namespace Atoo.Billing.Tests.Messaging;

/// <summary>
/// Un vrai RabbitMQ (même image qu'atoo-infra), avec les files de la
/// facturation déclarées comme dans <c>atoo-infra/rabbitmq/definitions.json</c> :
/// file quorum, file d'erreur par <c>atoo.dlx</c>, 5 livraisons au plus.
/// </summary>
/// <remarks>
/// Le service, lui, ne déclare rien : c'est le test qui joue le rôle
/// d'atoo-infra. On vérifie ici le câblage (confirmation après écriture,
/// file d'erreur, nouvel essai) ; les règles métier sont dans MessageFlowTests.
/// </remarks>
public sealed class RabbitMqFixture : IAsyncLifetime
{
    public const string Password = "mot-de-passe-de-test-rabbitmq";
    public static readonly string[] Queues = ["billing.reservation-events", "billing.payment-events", "billing.catalogue-events"];

    /// <summary>Une des files qui attendent les factures dans atoo-infra (celle d'Hébergement).</summary>
    public const string InvoiceQueue = "hebergement.billing-events";

    private readonly RabbitMqContainer _container = new RabbitMqBuilder("rabbitmq:4.1-management")
        .WithUsername("billing")
        .WithPassword(Password)
        .Build();

    public string Host => _container.Hostname;
    public int Port => _container.GetMappedPublicPort(5672);

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await using var connection = await ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        await channel.ExchangeDeclareAsync("atoo.dlx", ExchangeType.Direct, durable: true);
        foreach (var queue in Queues)
        {
            await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, new Dictionary<string, object?>
            {
                ["x-queue-type"] = "quorum",
                ["x-dead-letter-exchange"] = "atoo.dlx",
                ["x-dead-letter-routing-key"] = queue,
                // Dans atoo-infra, c'est une politique (« limite-de-livraisons ») ; même effet.
                ["x-delivery-limit"] = 5,
            });
            await channel.QueueDeclareAsync($"{queue}.dlq", durable: true, exclusive: false, autoDelete: false,
                new Dictionary<string, object?> { ["x-queue-type"] = "quorum" });
            await channel.QueueBindAsync($"{queue}.dlq", "atoo.dlx", queue);
        }

        // Ce que la facturation publie : exchange atoo.billing, lu par Hébergement.
        await channel.ExchangeDeclareAsync("atoo.billing", ExchangeType.Topic, durable: true);
        await channel.QueueDeclareAsync(InvoiceQueue, durable: true, exclusive: false, autoDelete: false,
            new Dictionary<string, object?> { ["x-queue-type"] = "quorum" });
        await channel.QueueBindAsync(InvoiceQueue, "atoo.billing", "invoice.generated.v1");
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public Task<IConnection> ConnectAsync() =>
        new ConnectionFactory { HostName = Host, Port = Port, UserName = "billing", Password = Password }.CreateConnectionAsync();

    /// <summary>Réglages qui branchent le service sur ce RabbitMQ.</summary>
    public Dictionary<string, string> Settings() => new()
    {
        ["RabbitMq:Enabled"] = "true",
        ["RabbitMq:Host"] = Host,
        ["RabbitMq:Port"] = Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["RabbitMq:VirtualHost"] = "/",
        ["RabbitMq:Password"] = Password,
    };
}

[Collection(PostgresTestGroup.Name)]
public sealed class RabbitMqWiringTests(PostgresFixture database, RabbitMqFixture rabbit) : IClassFixture<RabbitMqFixture>
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Un_message_valide_est_porte_au_compte_puis_retire_de_la_file()
    {
        using var api = new BillingApi(database, rabbit.Settings());
        using var hotel = api.ClientFor(TestTokens.Employee());
        var stay = TestStays.Stay();
        var confirmed = TestMessages.Envelope("reservation.confirmed", TestMessages.Confirmed(stay));

        // Le même message livré deux fois : un seul compte, deux confirmations.
        await PublishAsync("billing.reservation-events", confirmed);
        await PublishAsync("billing.reservation-events", confirmed);

        await EventuallyAsync(async () => (await hotel.GetAsync(FolioUrl(stay))).StatusCode == HttpStatusCode.OK);
        await EventuallyAsync(async () => await CountAsync("billing.reservation-events") == 0);
        Assert.Equal(0u, await CountAsync("billing.reservation-events.dlq"));
    }

    [Fact]
    public async Task Un_message_inutilisable_part_tout_de_suite_en_file_d_erreur()
    {
        using var api = new BillingApi(database, rabbit.Settings());
        _ = api.Services; // démarre le service, donc sa lecture des files
        var garbage = Encoding.UTF8.GetBytes("{\"pas\":\"une enveloppe\"}");

        await PublishAsync("billing.payment-events", garbage);

        await EventuallyAsync(async () => await CountAsync("billing.payment-events.dlq") == 1);
        await using var connection = await rabbit.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        var parked = await channel.BasicGetAsync("billing.payment-events.dlq", autoAck: true);
        // Intact, pour que l'équipe puisse l'examiner et le rejouer.
        Assert.Equal(garbage, parked!.Body.ToArray());
    }

    [Fact]
    public async Task Une_etape_arrivee_avant_la_confirmation_est_reessayee_puis_portee()
    {
        using var api = new BillingApi(database, rabbit.Settings());
        using var hotel = api.ClientFor(TestTokens.Employee());
        var stay = TestStays.Stay();

        await PublishAsync("billing.reservation-events", TestMessages.Envelope("stay.checked_in", TestMessages.CheckedIn(stay)));
        // Laisser le premier essai échouer (compte pas encore ouvert).
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        await PublishAsync("billing.reservation-events", TestMessages.Envelope("reservation.confirmed", TestMessages.Confirmed(stay)));

        await EventuallyAsync(async () =>
        {
            var response = await hotel.GetAsync(FolioUrl(stay));
            return response.StatusCode == HttpStatusCode.OK
                && (await response.ReadAsync<FolioView>()).StayStatus == StayStatus.CheckedIn;
        });
        Assert.Equal(0u, await CountAsync("billing.reservation-events.dlq"));
    }

    [Fact]
    public async Task Une_facture_emise_part_sur_atoo_billing_avec_les_proprietes_communes()
    {
        var hotel = Guid.NewGuid();
        using var s = new BillingScenario(database, hotel: hotel, settings: rabbit.Settings());
        s.MoveStaffTo(hotel);
        await s.SettleAsync();
        var invoice = await (await s.HotelIssueInvoice()).ReadAsync<InvoiceView>();

        // La tâche d'envoi attend 2 s entre deux lots, sur l'horloge du test.
        BasicGetResult? delivered = null;
        await EventuallyAsync(async () =>
        {
            s.Api.Clock.Advance(OutboxPublisherPoll);
            delivered = await TakeInvoiceMessageAsync(invoice.Id);
            return delivered is not null;
        });

        var properties = delivered!.BasicProperties;
        Assert.Equal(("invoice.generated", "application/json", DeliveryModes.Persistent),
            (properties.Type, properties.ContentType, properties.DeliveryMode));
        using var envelope = JsonDocument.Parse(delivered.Body.ToArray());
        Assert.Equal(properties.MessageId, envelope.RootElement.GetProperty("messageId").GetString());
        Assert.Equal(properties.CorrelationId, envelope.RootElement.GetProperty("correlationId").GetString());

        // Marqué envoyé : il ne repartira pas.
        await using var db = database.NewContext();
        var row = await db.Outbox.SingleAsync(m => m.MessageId == Guid.Parse(properties.MessageId!));
        Assert.NotNull(row.PublishedAt);
    }

    [Fact]
    public async Task Un_message_qu_aucune_file_n_attend_reste_dans_l_outbox_pour_plus_tard()
    {
        using var api = new BillingApi(database, rabbit.Settings());
        var lost = OutboxMessage.Create(Guid.NewGuid(), "atoo.billing", "personne.v1", "invoice.generated", "essai-perdu", "{}",
            api.Clock.GetUtcNow());
        await using (var db = database.NewContext())
        {
            db.Outbox.Add(lost);
            await db.SaveChangesAsync();
        }
        _ = api.Services; // démarre le service, donc sa tâche d'envoi

        OutboxMessage? row = null;
        await EventuallyAsync(async () =>
        {
            api.Clock.Advance(OutboxPublisherPoll);
            await using var db = database.NewContext();
            row = await db.Outbox.AsNoTracking().SingleAsync(m => m.MessageId == lost.MessageId);
            return row.Attempts > 0;
        });

        Assert.Null(row!.PublishedAt);
        Assert.Equal("aucune file ne l'attend", row.LastError);
        Assert.True(row.NextAttemptAt > row.CreatedAt);
    }

    private static readonly TimeSpan OutboxPublisherPoll = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Vide la file des factures jusqu'à trouver celle-ci (la base de test
    /// est partagée : d'autres factures peuvent attendre dans l'outbox).
    /// </summary>
    private async Task<BasicGetResult?> TakeInvoiceMessageAsync(Guid documentId)
    {
        await using var connection = await rabbit.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        while (await channel.BasicGetAsync(RabbitMqFixture.InvoiceQueue, autoAck: true) is { } message)
        {
            using var envelope = JsonDocument.Parse(message.Body.ToArray());
            if (envelope.RootElement.GetProperty("data").TryGetProperty("documentId", out var id) && id.GetGuid() == documentId)
            {
                return message;
            }
        }
        return null;
    }

    private static string FolioUrl(ConfirmedStay stay) => $"{BillingScenario.Prefix}/hotel/stays/{stay.Reference}/folio";

    private async Task PublishAsync(string queue, byte[] body)
    {
        await using var connection = await rabbit.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        await channel.BasicPublishAsync(exchange: "", routingKey: queue, mandatory: true,
            new BasicProperties { Persistent = true, ContentType = "application/json" }, body);
    }

    private async Task<uint> CountAsync(string queue)
    {
        await using var connection = await rabbit.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        return (await channel.QueueDeclarePassiveAsync(queue)).MessageCount;
    }

    private static async Task EventuallyAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTimeOffset.UtcNow + Patience;
        while (!await condition())
        {
            Assert.True(DateTimeOffset.UtcNow < deadline, "Condition jamais atteinte.");
            await Task.Delay(200);
        }
    }
}
