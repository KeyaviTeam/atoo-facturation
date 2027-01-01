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
    ReasonRequired,
    TextTooLong,

    // Introuvables : volontairement indistincts de « ce n'est pas à vous ».
    // Répondre « existe mais interdit » apprendrait à un curieux qu'une
    // réservation ou une facture existe.
    StayNotFound,
    AdjustmentNotFound,
    InvoiceNotFound,

    /// <summary>Le compte est facturé : plus rien ne s'y ajoute avant un avoir.</summary>
    FolioClosed,

    /// <summary>Le séjour est annulé : aucun service ne s'y ajoute.</summary>
    StayCancelled,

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

    /// <summary>Règlement impossible : le reste dû est nul (ou l'hôtel doit de l'argent).</summary>
    NothingDue,

    /// <summary>Le prix du séjour n'est pas payé : il se paie par le service Paiement, avant les services.</summary>
    StayNotPaid,
    /// <summary>Ce moyen de paiement n'est pas encore ouvert (pas d'agrégateur branché).</summary>
    PaymentMethodUnavailable,
    /// <summary>Le règlement a déjà été confirmé, refusé ou remplacé.</summary>
    SettlementAlreadyDecided,
    SettlementNotFound,
    /// <summary>Même identifiant d'origine (service livré) pour une opération différente.</summary>
    IdempotencyConflict,

    /// <summary>
    /// Le compte a été modifié par d'autres plusieurs fois de suite pendant
    /// l'opération : rien n'est enregistré, l'appelant peut réessayer.
    /// </summary>
    ConcurrentUpdate,

    /// <summary>Limite générale de requêtes dépassée (même code que l'ancien backend).</summary>
    ApiRateLimitExceeded,

}

/// <summary>
/// Levée par le domaine quand une action est refusée par une règle métier.
/// La couche HTTP la traduit en réponse au format commun, avec son code.
/// </summary>
public sealed class RuleException : Exception
{
    public RuleException(RuleCode code, string message) : base(message)
    {
        Code = code;
    }

    public RuleCode Code { get; }
}
