using Atoo.Billing.Api.Domain;

namespace Atoo.Billing.Tests.Domain;

/// <summary>
/// Coordonnées reprises de <c>reservation.confirmed</c> : gardées si elles
/// peuvent servir à envoyer la facture, oubliées sinon (jamais d'erreur).
/// </summary>
public sealed class ContactTests
{
    [Theory]
    [InlineData("awa@example.test", "awa@example.test")]
    [InlineData("  awa.kone+hotel@mail.example.ci ", "awa.kone+hotel@mail.example.ci")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("pas-un-email", null)]
    [InlineData("awa@localhost", null)]
    [InlineData("awa@@example.test", null)]
    [InlineData("awa kone@example.test", null)]
    [InlineData("awa@example.test\nBcc: autre@example.test", null)]
    public void Un_email_inutilisable_est_oublie(string? received, string? kept)
    {
        Assert.Equal(kept, BillingRules.ContactEmail(received));
    }

    [Fact]
    public void Un_email_trop_long_est_oublie()
    {
        Assert.Null(BillingRules.ContactEmail(new string('a', 250) + "@example.test"));
    }

    [Theory]
    [InlineData("+2250707070707", "+2250707070707")]
    [InlineData(" +33612345678 ", "+33612345678")]
    [InlineData(null, null)]
    [InlineData("0707070707", null)]
    [InlineData("+0707070707", null)]
    [InlineData("+225 07 07 07 07", null)]
    [InlineData("+2250707070707070707", null)]
    public void Un_telephone_hors_E164_est_oublie(string? received, string? kept)
    {
        Assert.Equal(kept, BillingRules.ContactPhone(received));
    }
}
