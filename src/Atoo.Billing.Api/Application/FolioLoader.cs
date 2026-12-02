using Atoo.Billing.Api.Domain;
using Atoo.Billing.Api.Persistence;
using Atoo.Billing.Api.Stays;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Billing.Api.Application;

/// <summary>
/// Qui demande à voir un compte. Un voyageur ne voit que les siens, un
/// employé que ceux de son hôtel, un service interne (déjà authentifié par
/// sa clé et limité par ses droits) tous.
/// </summary>
public sealed record Requester(Guid? GuestId, Guid? HotelId)
{
    public static Requester Guest(Guid guestId) => new(guestId, null);

    public static Requester Hotel(Guid hotelId) => new(null, hotelId);

    public static readonly Requester Service = new(null, null);

    public bool MaySee(Guid guestId, Guid establishmentId) =>
        (GuestId is null || GuestId == guestId) && (HotelId is null || HotelId == establishmentId);
}

/// <summary>Le compte chargé, et le séjour tel que Réservation vient de le décrire (s'il a répondu).</summary>
/// <param name="Stay"><c>null</c> : Réservation n'a pas répondu, le compte est celui du dernier passage.</param>
public sealed record LoadedFolio(Folio Folio, StaySnapshot? Stay)
{
    /// <summary>Le prix du séjour vient d'être vérifié auprès de Réservation.</summary>
    public bool IsUpToDate => Stay is not null;
}

/// <summary>
/// Trouve le compte d'un séjour, l'ouvre à la première demande, et le remet
/// à jour d'après Réservation. Toutes les opérations passent par ici : la
/// règle « qui voit quoi » n'est écrite qu'une fois.
/// </summary>
/// <remarks>
/// <para>
/// <b>Réservation en panne.</b> Un compte déjà ouvert reste lisible et
/// utilisable (encaisser, recevoir un paiement) avec le dernier prix connu ;
/// la réponse le signale (<c>upToDate: false</c>). Seules les opérations qui
/// exigent le prix exact, la facture surtout, refusent alors d'avancer.
/// </para>
/// <para>
/// <b>Une lecture peut écrire.</b> Si Réservation annonce un nouveau prix
/// (prolongation), la lecture ajoute la ligne d'écart. C'est voulu : le
/// compte affiché est toujours celui qui sera facturé.
/// </para>
/// </remarks>
public sealed partial class FolioLoader(
    BillingDbContext db,
    IStayDirectory stays,
    TimeProvider clock,
    ILogger<FolioLoader> logger)
{
    /// <param name="requireCurrentStay">Exiger une réponse de Réservation (facture, départ).</param>
    public async Task<LoadedFolio> LoadAsync(string reference, Requester requester, bool requireCurrentStay, CancellationToken ct)
    {
        var key = StayReference.Key(reference);
        var folio = await db.Folios.Include(f => f.Entries).SingleOrDefaultAsync(f => f.ReservationReference == key, ct);

        // Un compte connu qui n'est pas le sien : refusé sans même déranger
        // Réservation, et avec la même réponse qu'un compte inexistant.
        if (folio is not null && !requester.MaySee(folio.GuestId, folio.EstablishmentId))
        {
            throw StayNotFound();
        }

        StaySnapshot? stay;
        try
        {
            stay = await stays.FindAsync(reference, ct);
        }
        catch (RuleException unavailable) when (unavailable.Code == RuleCode.ReservationServiceUnavailable && folio is not null && !requireCurrentStay)
        {
            return new LoadedFolio(folio, null);
        }

        if (stay is null)
        {
            // Réservation ne connaît plus ce séjour alors qu'un compte existe :
            // on garde le compte lisible (l'argent reçu reste vrai), mais on
            // n'avance sur rien qui exige le séjour.
            if (folio is null || requireCurrentStay)
            {
                throw StayNotFound();
            }
            LogStayVanished(logger, key);
            return new LoadedFolio(folio, null);
        }

        if (!requester.MaySee(stay.GuestId, stay.EstablishmentId))
        {
            throw StayNotFound();
        }

        if (folio is null)
        {
            folio = Folio.Open(stay, clock.GetUtcNow());
            db.Folios.Add(folio);
        }
        else if (folio.GuestId != stay.GuestId || folio.EstablishmentId != stay.EstablishmentId)
        {
            // Le séjour aurait changé de voyageur ou d'hôtel : ce n'est pas
            // prévu, et deviner lequel croire serait dangereux. On s'arrête.
            LogOwnerChanged(logger, key);
            throw new RuleException(RuleCode.ReservationServiceUnavailable,
                "Les informations de cette réservation ne concordent plus. L'équipe technique est prévenue.");
        }
        else
        {
            folio.SyncWith(stay, clock.GetUtcNow());
        }

        // Rien n'est écrit si rien n'a changé.
        await db.SaveChangesAsync(ct);
        return new LoadedFolio(folio, stay);
    }

    public static RuleException StayNotFound() => new(RuleCode.StayNotFound, "Réservation introuvable.");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Réservation {Reference} inconnue du service Réservation alors qu'un compte existe.")]
    private static partial void LogStayVanished(ILogger logger, string reference);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Réservation {Reference} : voyageur ou hôtel différent de celui du compte.")]
    private static partial void LogOwnerChanged(ILogger logger, string reference);
}
