using Atoo.Billing.Api.Stays;

namespace Atoo.Billing.Api.Common;

/// <summary>Contrôles d'entrée partagés par les routes.</summary>
internal static class RequestGuards
{
    /// <summary>Nom de l'en-tête qui rend un encaissement rejouable sans doublon.</summary>
    public const string IdempotencyHeader = "Idempotency-Key";

    /// <summary>
    /// La référence part dans l'URL d'un autre service et dans nos requêtes :
    /// on la refuse si elle contient autre chose que lettres, chiffres, « - » et « _ ».
    /// </summary>
    public static string ValidReference(string reference) =>
        StayReference.IsValid(reference)
            ? reference
            : throw new RuleException(RuleCode.InvalidRequest, "Référence de réservation invalide.");

    /// <summary>
    /// La clé d'idempotence d'un encaissement : un UUID neuf par geste de
    /// l'employé, renvoyé tel quel si l'appli réessaie (réseau coupé, double
    /// appui). Obligatoire : sans elle, un nouvel essai compterait deux fois
    /// le même billet.
    /// </summary>
    public static Guid IdempotencyKey(HttpContext http) =>
        Guid.TryParse(http.Request.Headers[IdempotencyHeader].ToString(), out var key) && key != Guid.Empty
            ? key
            : throw new RuleException(RuleCode.IdempotencyKeyRequired,
                $"En-tête {IdempotencyHeader} requis : un UUID neuf par encaissement, le même si l'on réessaie.");

    /// <summary>Corps absent : refus clair plutôt qu'une erreur technique.</summary>
    public static T Body<T>(T? body, string what) where T : class =>
        body ?? throw new RuleException(RuleCode.InvalidRequest, $"{what} requis.");
}
