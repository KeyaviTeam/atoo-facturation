namespace Atoo.Billing.Api.Domain;

/// <summary>Format des références de réservation acceptées (routes et messages).</summary>
public static partial class StayReference
{
    /// <summary>Lettres, chiffres, tirets et soulignés, 64 caractères au plus.</summary>
    public static bool IsValid(string? reference) => reference is not null && Pattern().IsMatch(reference);

    /// <summary>
    /// Forme enregistrée et comparée en base : en majuscules. « atoo-2026-1 »
    /// et « ATOO-2026-1 » désignent la même réservation, donc le même compte.
    /// </summary>
    public static string Key(string reference) => reference.ToUpperInvariant();

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial System.Text.RegularExpressions.Regex Pattern();
}
