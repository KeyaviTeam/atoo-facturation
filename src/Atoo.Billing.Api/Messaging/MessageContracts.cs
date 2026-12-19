using System.Text.Json;
using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Application;

namespace Atoo.Billing.Api.Messaging;

// Le contenu (« data ») des messages que la facturation reçoit, d'après
// atoo-contracts. Seuls les champs UTILES ici sont lus ; les autres sont
// ignorés (règle 6 des contrats : un champ inconnu ne fait jamais échouer).
//
// Chaque message est VÉRIFIÉ avant de toucher au compte : identifiants non
// vides, référence au bon format, devise XOF, montants bornés. Un autre
// service peut avoir un bogue ; la facturation ne doit pas l'inscrire.

/// <summary>Lecture et vérification du contenu des messages.</summary>
internal static class MessageData
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // Un champ du contrat marqué non nul qui arrive à null : message invalide.
        RespectNullableAnnotations = true,
        // Un champ du contrat absent : message invalide (règle 5 : tous les champs sont toujours envoyés).
        RespectRequiredConstructorParameters = true,
    };

    public static T Read<T>(MessageEnvelope envelope)
    {
        try
        {
            return envelope.Data.Deserialize<T>(Json) ?? throw new InvalidMessageException("data vide.");
        }
        catch (JsonException error)
        {
            // Le message de JsonException cite le champ fautif, jamais sa valeur.
            throw new InvalidMessageException($"data illisible pour {envelope.Type} : {error.Path}", error);
        }
    }

    public static Guid Id(Guid value, string field) =>
        value != Guid.Empty ? value : throw new InvalidMessageException($"{field} vide.");

    public static Guid? OptionalId(Guid? value, string field) =>
        value == Guid.Empty ? throw new InvalidMessageException($"{field} vide.") : value;

    public static string Reference(string value) =>
        StayReference.IsValid(value) ? value : throw new InvalidMessageException("reference au mauvais format.");

    /// <summary>La facturation ne tient ses comptes qu'en francs CFA.</summary>
    public static void Xof(string currency)
    {
        if (currency != BillingRules.Currency)
        {
            throw new InvalidMessageException("Devise autre que XOF.");
        }
    }

    public static long Amount(long value, string field, bool allowZero = true) =>
        value >= (allowZero ? 0 : 1) && value <= BillingRules.MaxAmount
            ? value
            : throw new InvalidMessageException($"{field} hors bornes.");

    public static CounterMethod Method(string value) => value switch
    {
        "MOBILE_MONEY" => CounterMethod.MobileMoney,
        "CARD" => CounterMethod.Card,
        "CASH" => CounterMethod.Cash,
        "BANK_TRANSFER" => CounterMethod.BankTransfer,
        _ => throw new InvalidMessageException("method inconnue."),
    };

    /// <summary>Un nom affiché (voyageur, hôtel) : coupé s'il est trop long, plutôt que de bloquer le compte.</summary>
    public static string Name(string value) =>
        string.IsNullOrWhiteSpace(value) ? throw new InvalidMessageException("Nom vide.")
        : value.Trim().Length <= BillingRules.PayerNameMaxLength ? value.Trim()
        : value.Trim()[..BillingRules.PayerNameMaxLength];
}

/// <summary><c>reservation.confirmed.v1</c></summary>
internal sealed record ReservationConfirmedV1(
    Guid ReservationId, string Reference, Guid EstablishmentId, Guid? ClientSubject,
    DateOnly CheckIn, DateOnly CheckOut, long TotalAmount, string Currency,
    ReservationConfirmedV1.Person Contact, ReservationConfirmedV1.Hotel Establishment)
{
    /// <summary>
    /// <c>email</c> et <c>phone</c> ne servent qu'à envoyer la facture : même
    /// absents, ils n'empêchent pas d'ouvrir le compte (valeur par défaut <c>null</c>).
    /// </summary>
    public sealed record Person(string Name, string? Email = null, string? Phone = null);

    public sealed record Hotel(string Name);

    public ConfirmedStay ToFact()
    {
        MessageData.Xof(Currency);
        if (CheckOut <= CheckIn)
        {
            throw new InvalidMessageException("checkOut doit suivre checkIn.");
        }
        return new ConfirmedStay(
            MessageData.Id(ReservationId, "reservationId"), MessageData.Reference(Reference), MessageData.Id(EstablishmentId, "establishmentId"),
            MessageData.OptionalId(ClientSubject, "clientSubject"), MessageData.Name(Contact.Name), MessageData.Name(Establishment.Name),
            MessageData.Amount(TotalAmount, "totalAmount"), CheckIn, CheckOut,
            // Mal écrits, ils sont simplement oubliés : une adresse fausse ne
            // doit pas empêcher d'ouvrir le compte, elle empêche seulement
            // l'envoi de la facture par e-mail.
            BillingRules.ContactEmail(Contact.Email), BillingRules.ContactPhone(Contact.Phone));
    }
}

/// <summary><c>reservation.cancelled.v1</c></summary>
internal sealed record ReservationCancelledV1(
    Guid ReservationId, Guid EstablishmentId, DateTimeOffset CancelledAt, long PaidAmount, long RefundAmount, string Currency)
{
    public (Guid Hotel, CancelledStay Fact) ToFact()
    {
        MessageData.Xof(Currency);
        var paid = MessageData.Amount(PaidAmount, "paidAmount");
        var refund = MessageData.Amount(RefundAmount, "refundAmount");
        if (refund > paid)
        {
            throw new InvalidMessageException("refundAmount supérieur à paidAmount.");
        }
        return (MessageData.Id(EstablishmentId, "establishmentId"),
            new CancelledStay(MessageData.Id(ReservationId, "reservationId"), paid, refund, CancelledAt));
    }
}

/// <summary><c>stay.checked_in.v1</c></summary>
internal sealed record StayCheckedInV1(Guid ReservationId, Guid EstablishmentId, DateTimeOffset CheckedInAt);

/// <summary><c>stay.checked_out.v1</c></summary>
internal sealed record StayCheckedOutV1(Guid ReservationId, Guid EstablishmentId, DateTimeOffset CheckedOutAt);

/// <summary><c>stay.extended.v1</c></summary>
/// <remarks>
/// <c>departureAt</c> (l'heure de départ) n'est pas lu : la facturation ne
/// tient que le jour de départ. <c>addedNights</c> et <c>addedAmount</c> sont
/// vérifiés mais seul <c>totalAmount</c> fait foi pour le compte.
/// </remarks>
internal sealed record StayExtendedV1(
    Guid ReservationId, string Reference, Guid EstablishmentId, DateOnly CheckOut,
    bool LateCheckout, int AddedNights, long AddedAmount, long TotalAmount, string Currency, DateOnly? CheckIn = null)
{
    public ExtendedStay ToFact()
    {
        MessageData.Xof(Currency);
        MessageData.Amount(AddedAmount, "addedAmount");
        if (AddedNights < 0)
        {
            throw new InvalidMessageException("addedNights négatif.");
        }
        if (AddedAmount > TotalAmount)
        {
            throw new InvalidMessageException("addedAmount supérieur à totalAmount.");
        }
        if (CheckIn is { } arrival && arrival >= CheckOut)
        {
            throw new InvalidMessageException("checkOut doit suivre checkIn.");
        }
        return new ExtendedStay(
            MessageData.Id(ReservationId, "reservationId"), MessageData.Reference(Reference), MessageData.Id(EstablishmentId, "establishmentId"),
            CheckOut, MessageData.Amount(TotalAmount, "totalAmount"), CheckIn);
    }
}

/// <summary><c>payment.succeeded.v1</c></summary>
internal sealed record PaymentSucceededV1(
    Guid PaymentId, Guid ReservationId, string Channel, string Method, string? Provider, string? ProviderReference,
    long Amount, string Currency, string Reference)
{
    public ReceivedPayment ToFact()
    {
        MessageData.Xof(Currency);
        var channel = Channel switch
        {
            "ONLINE" => PaymentChannel.Online,
            "COUNTER" => PaymentChannel.Counter,
            _ => throw new InvalidMessageException("channel inconnu."),
        };
        var provider = Provider is null
            ? null
            : BillingRules.NormalizeProvider(Provider) ?? throw new InvalidMessageException("provider au mauvais format.");
        if (ProviderReference is { Length: > BillingRules.ExternalReferenceMaxLength })
        {
            throw new InvalidMessageException("providerReference trop longue.");
        }
        return new ReceivedPayment(
            MessageData.Id(PaymentId, "paymentId"), MessageData.Id(ReservationId, "reservationId"), MessageData.Reference(Reference),
            channel, MessageData.Method(Method), provider, ProviderReference, MessageData.Amount(Amount, "amount", allowZero: false));
    }
}

/// <summary><c>payment.refunded.v1</c></summary>
internal sealed record PaymentRefundedV1(Guid RefundId, Guid ReservationId, long Amount, string Currency, string Method, string Reference)
{
    public SentRefund ToFact()
    {
        MessageData.Xof(Currency);
        return new SentRefund(
            MessageData.Id(RefundId, "refundId"), MessageData.Id(ReservationId, "reservationId"), MessageData.Reference(Reference),
            MessageData.Method(Method), MessageData.Amount(Amount, "amount", allowZero: false));
    }
}

/// <summary><c>staff.access.updated.v1</c></summary>
internal sealed record StaffAccessUpdatedV1(Guid EstablishmentId, Guid Subject, bool Owner, string[] Permissions, bool Revoked, long Revision)
{
    public StaffAccessUpdate ToFact() =>
        new(MessageData.Id(EstablishmentId, "establishmentId"), MessageData.Id(Subject, "subject"), Owner, Permissions, Revoked, Revision);
}
