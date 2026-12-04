using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Atoo.Billing.DevTools;

/// <summary>
/// Publie dans le RabbitMQ local les messages que les autres services
/// enverront, pour faire vivre un séjour sans eux. Chaque message part avec
/// le compte RabbitMQ de son vrai producteur (hebergement, paiement), sur son
/// vrai exchange : il suit donc le routage d'atoo-infra jusqu'aux files de
/// la facturation, comme en vrai.
/// </summary>
/// <remarks>
/// L'identifiant de réservation est tiré de la référence : la même référence
/// donne toujours la même réservation, d'une commande à l'autre.
/// </remarks>
internal static class DevMessages
{
    public const string Usage =
        "publier confirmation <RÉF> [prix] | arrivee <RÉF> | depart <RÉF> | annulation <RÉF> <payé> <rendu> "
        + "| paiement <RÉF> <montant> | remboursement <RÉF> <montant>";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<int> PublishAsync(string[] args, IReadOnlyDictionary<string, string> env)
    {
        var kind = args.ElementAtOrDefault(0)?.ToLowerInvariant();
        var reference = args.ElementAtOrDefault(1)?.ToUpperInvariant();
        if (kind is null || reference is null)
        {
            Console.WriteLine("Usage : " + Usage);
            return 1;
        }
        var reservationId = ReservationIdOf(reference);
        long Amount(int index) => long.Parse(args.ElementAtOrDefault(index) ?? throw new InvalidOperationException("Montant manquant. " + Usage),
            CultureInfo.InvariantCulture);

        var (producer, exchange, type, data) = kind switch
        {
            "confirmation" => ("hebergement", "atoo.reservation", "reservation.confirmed", await ConfirmedAsync(reference, reservationId, args, env)),
            "arrivee" => ("hebergement", "atoo.reservation", "stay.checked_in", (object)new
            {
                reservationId, establishmentId = DevData.HotelId, checkedInAt = DateTimeOffset.UtcNow,
                checkOut = DateOnly.FromDateTime(DateTime.Today.AddDays(2)), rooms = Array.Empty<object>(),
            }),
            "depart" => ("hebergement", "atoo.reservation", "stay.checked_out", new
            {
                reservationId, establishmentId = DevData.HotelId, checkedOutAt = DateTimeOffset.UtcNow,
            }),
            "annulation" => ("hebergement", "atoo.reservation", "reservation.cancelled", new
            {
                reservationId, reference, establishmentId = DevData.HotelId, cancelledBy = "CLIENT", reason = "Test local",
                cancelledAt = DateTimeOffset.UtcNow, paidAmount = Amount(2), refundAmount = Amount(3), currency = "XOF",
            }),
            "paiement" => ("paiement", "atoo.payment", "payment.succeeded", new
            {
                paymentId = Guid.NewGuid(), reservationId, type = "DEPOSIT", channel = "ONLINE", method = "MOBILE_MONEY",
                provider = "WAVE", providerReference = "DEV-" + Guid.NewGuid().ToString("N")[..8], amount = Amount(2),
                currency = "XOF", succeededAt = DateTimeOffset.UtcNow, reference, clientSubject = (Guid?)null,
            }),
            "remboursement" => ("paiement", "atoo.payment", "payment.refunded", new
            {
                refundId = Guid.NewGuid(), reservationId, paymentId = (Guid?)null, amount = Amount(2), currency = "XOF",
                method = "MOBILE_MONEY", reason = "Test local", refundedAt = DateTimeOffset.UtcNow, reference,
                clientSubject = (Guid?)null,
            }),
            _ => throw new InvalidOperationException("Message inconnu. Usage : " + Usage),
        };

        var messageId = Guid.NewGuid();
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            messageId, type, version = 1, occurredAt = DateTimeOffset.UtcNow,
            producer = producer + "-service", correlationId = "dev-" + messageId.ToString("N")[..12], data,
        }, Json);

        var factory = new ConnectionFactory
        {
            HostName = "localhost",
            Port = int.Parse(env.GetValueOrDefault("RABBITMQ_AMQP_PORT", "5672"), CultureInfo.InvariantCulture),
            VirtualHost = env.GetValueOrDefault("RABBITMQ_VHOST", "atoo-dev"),
            UserName = producer,
            Password = DevInfra.Require(env, $"RMQ_{producer.ToUpperInvariant()}_PASSWORD"),
            ClientProvidedName = "billing-devtools",
        };
        await using var connection = await factory.CreateConnectionAsync();
        // Confirmations de publication : on sait que RabbitMQ a bien routé le message.
        await using var channel = await connection.CreateChannelAsync(new CreateChannelOptions(
            publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true));
        try
        {
            await channel.BasicPublishAsync(exchange, $"{type}.v1", mandatory: true,
                new BasicProperties { Persistent = true, ContentType = "application/json", MessageId = messageId.ToString() }, body);
        }
        catch (PublishException)
        {
            Console.WriteLine($"{type}.v1 refusé ou sans file de destination (exchange {exchange}).");
            return 1;
        }
        Console.WriteLine($"{type}.v1 publié pour {reference} (réservation {reservationId}).");
        return 0;
    }

    /// <summary>Séjour de client.test dans l'hôtel de démonstration : deux nuits à partir d'aujourd'hui.</summary>
    private static async Task<object> ConfirmedAsync(string reference, Guid reservationId, string[] args, IReadOnlyDictionary<string, string> env)
    {
        var price = args.Length > 2 ? long.Parse(args[2], CultureInfo.InvariantCulture) : 100_000;
        return new
        {
            reservationId, reference, establishmentId = DevData.HotelId,
            clientSubject = await DevKeycloak.SubjectAsync(DevData.Guest, env),
            checkIn = DateOnly.FromDateTime(DateTime.Today), checkOut = DateOnly.FromDateTime(DateTime.Today.AddDays(2)),
            items = Array.Empty<object>(), totalAmount = price, paidAmount = 0, currency = "XOF",
            contact = new { name = "Client Test", email = "client.test@atoo.local", phone = "+2250700000000" },
            establishment = new { name = DevData.HotelName, email = "reception@atoo.local" },
        };
    }

    private static Guid ReservationIdOf(string reference) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes("atoo-dev-reservation:" + reference))[..16]);
}
