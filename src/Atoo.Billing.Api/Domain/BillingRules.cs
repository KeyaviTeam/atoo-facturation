namespace Atoo.Billing.Api.Domain;

/// <summary>Moyens de paiement à la réception (sans prestataire en ligne).</summary>
public enum CounterMethod
{
    Cash,
    Card,
    MobileMoney,
    BankTransfer,
}

/// <summary>Limites et lectures de saisie, en un seul endroit (le contrat les reprend).</summary>
public static partial class BillingRules
{
    /// <summary>
    /// Le franc CFA n'a pas de centimes : tous les montants sont des entiers
    /// (<c>long</c>). Aucun nombre à virgule n'entre jamais dans un calcul
    /// d'argent, donc aucun arrondi.
    /// </summary>
    public const string Currency = "XOF";

    /// <summary>
    /// Plafond d'une ligne : un milliard de FCFA. Il ne gêne aucun hôtel ; il
    /// arrête une faute de frappe (des zéros en trop) et tout risque de
    /// dépassement de capacité dans les sommes.
    /// </summary>
    public const long MaxAmount = 1_000_000_000;

    public const int DescriptionMaxLength = 120;
    public const int ReasonMaxLength = 255;
    public const int PayerNameMaxLength = 200;
    public const int PayerTaxIdMaxLength = 50;

    /// <summary>Référence d'un encaissement au comptoir (numéro de ticket de carte, de virement…).</summary>
    public const int ExternalReferenceMaxLength = 100;

    /// <summary>Montant strictement positif, sous le plafond.</summary>
    public static long PositiveAmount(long? value) =>
        value is >= 1 and <= MaxAmount
            ? value.Value
            : throw new RuleException(RuleCode.InvalidAmount, "Montant attendu : un nombre entier de FCFA, entre 1 et 1 000 000 000.");

    /// <summary>Montant d'une correction : à ajouter (positif) ou à retirer (négatif), jamais nul.</summary>
    public static long SignedAmount(long? value) =>
        value is { } amount && amount != 0 && Math.Abs(amount) <= MaxAmount
            ? amount
            : throw new RuleException(RuleCode.InvalidAmount,
                "Montant de correction attendu : un entier non nul, positif pour ajouter, négatif pour retirer.");

    /// <summary>Texte obligatoire, nettoyé des espaces autour.</summary>
    public static string Required(string? text, int maxLength, RuleCode whenMissing, string label)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            throw new RuleException(whenMissing, $"{label} : à renseigner.");
        }
        return Bounded(value, maxLength, label);
    }

    /// <summary>Texte facultatif : vide devient <c>null</c>.</summary>
    public static string? Optional(string? text, int maxLength, string label)
    {
        var value = text?.Trim();
        return string.IsNullOrEmpty(value) ? null : Bounded(value, maxLength, label);
    }

    /// <summary>Lit le moyen de paiement tel que les applications l'écrivent (<c>MOBILE_MONEY</c>).</summary>
    public static CounterMethod ParseCounterMethod(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "CASH" => CounterMethod.Cash,
        "CARD" => CounterMethod.Card,
        "MOBILE_MONEY" => CounterMethod.MobileMoney,
        "BANK_TRANSFER" => CounterMethod.BankTransfer,
        _ => throw new RuleException(RuleCode.InvalidMethod, "Moyen de paiement inconnu : CASH, CARD, MOBILE_MONEY ou BANK_TRANSFER."),
    };

    /// <summary>
    /// Prestataire d'un paiement en ligne, donné par le service Paiement
    /// (<c>WAVE</c>…). La liste n'est pas figée ici : chaque nouveau
    /// prestataire est l'affaire du service Paiement. On exige seulement un
    /// nom court en majuscules, qui ne peut rien injecter dans un libellé.
    /// </summary>
    public static string ParseProvider(string? value)
    {
        var provider = value?.Trim().ToUpperInvariant();
        return provider is not null && ProviderPattern().IsMatch(provider)
            ? provider
            : throw new RuleException(RuleCode.InvalidMethod, "Prestataire attendu : un nom court en lettres (WAVE, ORANGE_MONEY…).");
    }

    public static string LabelOf(CounterMethod method) => method switch
    {
        CounterMethod.Cash => "Espèces",
        CounterMethod.Card => "Carte bancaire",
        CounterMethod.MobileMoney => "Mobile money",
        CounterMethod.BankTransfer => "Virement",
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, "Moyen de paiement inconnu."),
    };

    /// <summary>Écriture des moyens et prestataires dans le contrat : <c>MOBILE_MONEY</c>.</summary>
    public static string CodeOf(CounterMethod method) => method switch
    {
        CounterMethod.Cash => "CASH",
        CounterMethod.Card => "CARD",
        CounterMethod.MobileMoney => "MOBILE_MONEY",
        CounterMethod.BankTransfer => "BANK_TRANSFER",
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, "Moyen de paiement inconnu."),
    };

    private static string Bounded(string value, int maxLength, string label) =>
        value.Length <= maxLength
            ? value
            : throw new RuleException(RuleCode.TextTooLong, $"{label} : {maxLength} caractères au plus.");

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Z][A-Z0-9_]{1,29}$")]
    private static partial System.Text.RegularExpressions.Regex ProviderPattern();
}
