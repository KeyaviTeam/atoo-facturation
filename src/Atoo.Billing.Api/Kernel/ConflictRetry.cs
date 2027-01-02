using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Atoo.Kernel;

/// <summary>
/// Deux requêtes ont écrit la même chose au même instant : la base a refusé
/// la seconde. On la rejoue sur l'état à jour, et c'est le domaine qui
/// tranche (par exemple « déjà acceptée par un collègue »).
/// </summary>
/// <remarks>
/// <para>
/// Toujours rejoué : la ligne a changé entre notre lecture et notre écriture
/// (colonne <c>xmin</c>). Rejoué avec <c>orDuplicate</c> : une contrainte
/// d'unicité, quand la requête relue trouvera ce que l'autre vient d'écrire.
/// Sans <c>orDuplicate</c>, l'appelant reçoit le doublon et lui donne son sens.
/// </para>
/// <para>
/// Si l'état change encore à chaque essai, on s'arrête avec un refus clair
/// (<c>CONCURRENT_UPDATE</c>) : rien n'a été enregistré, l'appelant réessaie.
/// </para>
/// </remarks>
internal static class ConflictRetry
{
    private const int MaxAttempts = 4;

    public static async Task<T> RunAsync<T>(ServiceDbContext db, Func<Task<T>> attempt, bool orDuplicate = false)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                return await attempt();
            }
            catch (DbUpdateException error) when (error is DbUpdateConcurrencyException || (orDuplicate && IsDuplicate(error)))
            {
                // Oublier ce qui a été lu : la tentative suivante relit tout.
                db.ChangeTracker.Clear();
                if (tries == MaxAttempts)
                {
                    throw new RuleException(RuleCode.ConcurrentUpdate,
                        ServiceIdentity.ConflictMessage);
                }
            }
        }
    }

    private static bool IsDuplicate(DbUpdateException error) =>
        error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
