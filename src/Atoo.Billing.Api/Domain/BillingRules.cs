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

    /// <summary>Référence d'un paiement chez son prestataire (numéro de transaction Wave, de ticket de carte…).</summary>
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

    /// <summary>
    /// Prestataire d'un paiement en ligne, donné par le service Paiement
    /// (<c>WAVE</c>…). La liste n'est pas figée ici : chaque nouveau
    /// prestataire est l'affaire du service Paiement. On exige seulement un
    /// nom court en majuscules, qui ne peut rien injecter dans un libellé.
    /// </summary>
    /// <returns>Le nom en majuscules, ou <c>null</c> s'il est mal écrit.</returns>
    public static string? NormalizeProvider(string value)
    {
        var provider = value.Trim().ToUpperInvariant();
        return ProviderPattern().IsMatch(provider) ? provider : null;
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

    /// <summary>Lecture d'un moyen écrit dans le contrat ; <c>null</c> s'il est inconnu.</summary>
    public static CounterMethod? CounterMethodOf(string? code) => code?.Trim().ToUpperInvariant() switch
    {
        "CASH" => CounterMethod.Cash,
        "CARD" => CounterMethod.Card,
        "MOBILE_MONEY" => CounterMethod.MobileMoney,
        "BANK_TRANSFER" => CounterMethod.BankTransfer,
        _ => null,
    };

    /// <summary>Mobile money et virement laissent un numéro : sans lui, l'hôtel ne retrouverait pas l'argent.</summary>
    public static bool NeedsReference(CounterMethod method) => method is CounterMethod.MobileMoney or CounterMethod.BankTransfer;

    /// <summary>Longueur maximale d'une adresse e-mail (RFC 5321).</summary>
    public const int EmailMaxLength = 254;

    /// <summary>Longueur maximale d'un numéro E.164 : « + » et 15 chiffres.</summary>
    public const int PhoneMaxLength = 16;

    /// <summary>
    /// Une adresse e-mail plausible : une seule « @ », pas d'espace ni de
    /// caractère de contrôle, longueur bornée. Ce n'est pas une validation
    /// complète (seul l'envoi le peut) ; elle écarte ce qui ne peut pas
    /// servir, ou qui pourrait injecter quelque chose dans un e-mail.
    /// </summary>
    /// <returns>L'adresse sans espaces autour, ou <c>null</c> si elle est absente ou mal écrite.</returns>
    public static string? ContactEmail(string? value)
    {
        var email = value?.Trim();
        return email is not null && email.Length <= EmailMaxLength && EmailPattern().IsMatch(email) ? email : null;
    }

    /// <summary>Téléphone au format international E.164 (<c>+2250707070707</c>), sinon <c>null</c>.</summary>
    public static string? ContactPhone(string? value)
    {
        var phone = value?.Trim();
        return phone is not null && PhonePattern().IsMatch(phone) ? phone : null;
    }

    private static string Bounded(string value, int maxLength, string label) =>
        value.Length <= maxLength
            ? value
            : throw new RuleException(RuleCode.TextTooLong, $"{label} : {maxLength} caractères au plus.");

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Z][A-Z0-9_]{1,29}$")]
    private static partial System.Text.RegularExpressions.Regex ProviderPattern();

    // Partie locale, « @ », domaine avec au moins un point ; ni espace, ni
    // « @ » en trop, ni caractère de contrôle (retour à la ligne…).
    [System.Text.RegularExpressions.GeneratedRegex(@"^[^@\s\p{Cc}]+@[^@\s\p{Cc}]+\.[^@\s\p{Cc}]+$")]
    private static partial System.Text.RegularExpressions.Regex EmailPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"^\+[1-9][0-9]{6,14}$")]
    private static partial System.Text.RegularExpressions.Regex PhonePattern();
}
