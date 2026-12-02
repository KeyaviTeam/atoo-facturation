namespace Atoo.Billing.Api.Common;

/// <summary>
/// Règle métier enfreinte. Chaque code correspond à un <c>code</c> stable du
/// contrat (docs/contrat-facturation.md, « Erreurs »), que les applications
/// et les autres services lisent pour réagir.
/// </summary>
public enum RuleCode
{
    /// <summary>Requête mal formée (référence invalide, champ manquant…).</summary>
    InvalidRequest,

    // Saisie.
    InvalidAmount,
    InvalidMethod,
    ReasonRequired,
    TextTooLong,

    /// <summary>Encaissement sans en-tête <c>Idempotency-Key</c> (un UUID).</summary>
    IdempotencyKeyRequired,

    // Introuvables : volontairement indistincts de « ce n'est pas à vous ».
    // Répondre « existe mais interdit » apprendrait à un curieux qu'une
    // réservation ou une facture existe.
    StayNotFound,
    AdjustmentNotFound,
    InvoiceNotFound,

    /// <summary>Le compte est facturé : plus rien ne s'y ajoute avant un avoir.</summary>
    FolioClosed,

    /// <summary>Encaissement au comptoir supérieur au reste dû.</summary>
    AmountExceedsBalance,

    /// <summary>Facture impossible : il reste quelque chose à payer (ou à rendre).</summary>
    BalanceNotSettled,

    /// <summary>Facture impossible : rien n'a été facturé sur ce séjour.</summary>
    NothingToInvoice,

    /// <summary>Le voyageur ne peut obtenir sa facture qu'après son départ.</summary>
    StayNotDeparted,

    /// <summary>La correction a déjà été approuvée ou refusée.</summary>
    AdjustmentAlreadyDecided,

    /// <summary>Celui qui demande une correction ne peut pas l'approuver lui-même.</summary>
    SelfApprovalForbidden,

    /// <summary>Un avoir a déjà annulé cette facture.</summary>
    InvoiceAlreadyCancelled,

    /// <summary>Même clé d'idempotence (ou même identifiant de paiement) pour une opération différente.</summary>
    IdempotencyConflict,

    /// <summary>
    /// Le compte a été modifié par d'autres plusieurs fois de suite pendant
    /// l'opération : rien n'est enregistré, l'appelant peut réessayer.
    /// </summary>
    ConcurrentUpdate,

    /// <summary>Limite générale de requêtes dépassée.</summary>
    TooManyRequests,

    /// <summary>Le service Réservation ne répond pas : réessayer plus tard.</summary>
    ReservationServiceUnavailable,
}

/// <summary>
/// Levée par le domaine quand une action est refusée par une règle métier.
/// La couche HTTP la traduit en réponse <c>problem+json</c> avec son code.
/// </summary>
public sealed class RuleException : Exception
{
    public RuleException(RuleCode code, string message) : base(message)
    {
        Code = code;
    }

    public RuleCode Code { get; }
}
