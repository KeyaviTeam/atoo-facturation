using Atoo.Billing.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Atoo.Billing.Api.Common;

/// <summary>
/// Deux requêtes ont écrit au même instant sur le même compte : la base a
/// refusé la seconde. On la rejoue sur l'état à jour, et c'est le domaine
/// qui tranche (« le reste dû a changé », « déjà approuvée »…).
/// </summary>
/// <remarks>
/// <para>
/// Deux refus de la base sont rejoués :
/// <list type="bullet">
/// <item>la version de la ligne a changé (colonne <c>xmin</c>) : quelqu'un
/// a écrit entre notre lecture et notre écriture ;</item>
/// <item>une contrainte d'unicité : deux premières lectures ont ouvert le
/// même compte, ou le même paiement est arrivé deux fois. Rejouée, la
/// requête trouve ce que l'autre a écrit (et une répétition est reconnue).</item>
/// </list>
/// </para>
/// <para>
/// Si le compte change encore à chaque essai (beaucoup d'écritures au même
/// instant), on s'arrête avec un refus clair (<c>CONCURRENT_UPDATE</c>) :
/// rien n'a été enregistré, l'appelant réessaie.
/// </para>
/// </remarks>
internal static class ConflictRetry
{
    private const int MaxAttempts = 4;

    /// <summary>Code PostgreSQL d'une violation d'unicité.</summary>
    private const string UniqueViolation = "23505";

    public static async Task<T> RunAsync<T>(BillingDbContext db, Func<Task<T>> attempt)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                return await attempt();
            }
            catch (DbUpdateException error) when (IsRetryable(error))
            {
                // Oublier ce qui a été lu : la tentative suivante relit tout.
                db.ChangeTracker.Clear();
                if (tries == MaxAttempts)
                {
                    throw new RuleException(RuleCode.ConcurrentUpdate,
                        "Ce compte vient d'être modifié par quelqu'un d'autre. Rien n'a été enregistré : réessayez.");
                }
            }
        }
    }

    private static bool IsRetryable(DbUpdateException error) =>
        error is DbUpdateConcurrencyException
        || error.InnerException is PostgresException { SqlState: UniqueViolation };
}
