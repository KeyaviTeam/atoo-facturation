using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Billing.Api.Application;

/// <summary>
/// Qui demande à voir un compte. Un voyageur ne voit que les siens, un
/// employé que ceux de son hôtel, un service interne (déjà authentifié par
/// son jeton et limité par ses droits) tous.
/// </summary>
public sealed record Requester(Guid? GuestId, Guid? HotelId)
{
    public static Requester Guest(Guid guestId) => new(guestId, null);

    public static Requester Hotel(Guid hotelId) => new(null, hotelId);

    public static readonly Requester Service = new(null, null);

    /// <summary>Un compte sans voyageur (réservation prise sans compte) n'est visible que de l'hôtel.</summary>
    public bool MaySee(Folio folio) =>
        (GuestId is null || GuestId == folio.GuestId) && (HotelId is null || HotelId == folio.EstablishmentId);
}

/// <summary>
/// Trouve le compte d'un séjour. Toutes les opérations passent par ici : la
/// règle « qui voit quoi » n'est écrite qu'une fois.
/// </summary>
/// <remarks>
/// Le compte est ouvert par le message <c>reservation.confirmed</c> : une
/// réservation pas encore confirmée (ou inconnue) est « introuvable ».
/// </remarks>
public sealed class FolioLoader(BillingDbContext db)
{
    public async Task<Folio> LoadAsync(string reference, Requester requester, CancellationToken ct)
    {
        var key = StayReference.Key(reference);
        var folio = await db.Folios.Include(f => f.Entries).SingleOrDefaultAsync(f => f.ReservationReference == key, ct);

        // Le compte d'un autre : même réponse qu'un compte inexistant, pour ne
        // rien apprendre à un curieux.
        return folio is not null && requester.MaySee(folio) ? folio : throw StayNotFound();
    }

    public static RuleException StayNotFound() => new(RuleCode.StayNotFound, "Réservation introuvable.");
}
