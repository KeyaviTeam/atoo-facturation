using Atoo.Billing.Api.Domain;

namespace Atoo.Billing.Api.Common;

/// <summary>Contrôles d'entrée partagés par les routes.</summary>
internal static class RequestGuards
{
    /// <summary>
    /// La référence part dans l'URL d'un autre service et dans nos requêtes :
    /// on la refuse si elle contient autre chose que lettres, chiffres, « - » et « _ ».
    /// </summary>
    public static string ValidReference(string reference) =>
        StayReference.IsValid(reference)
            ? reference
            : throw new RuleException(RuleCode.InvalidRequest, "Référence de réservation invalide.");

    /// <summary>Corps absent : refus clair plutôt qu'une erreur technique.</summary>
    public static T Body<T>(T? body, string what) where T : class =>
        body ?? throw new RuleException(RuleCode.InvalidRequest, $"{what} requis.");
}
