using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Diagnostics;

namespace Atoo.Billing.Api.Common;

/// <summary>
/// Traduit une règle métier refusée en réponse <c>application/problem+json</c>
/// avec un <c>code</c> stable, que n'importe quel langage sait lire.
/// </summary>
/// <remarks>
/// Seules les <see cref="RuleException"/> sont traduites, et leur message
/// est écrit pour être montré. Toute autre exception reste une 500 sans
/// détail : on ne renvoie jamais un message technique au client.
/// </remarks>
public sealed partial class RuleProblemHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not RuleException rule)
        {
            return false;
        }

        httpContext.Response.StatusCode = StatusOf(rule.Code);
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails =
            {
                Status = httpContext.Response.StatusCode,
                Title = rule.Message,
                Extensions = { ["code"] = CodeOf(rule.Code) },
            },
        });
    }

    /// <summary><c>AmountExceedsBalance</c> → <c>AMOUNT_EXCEEDS_BALANCE</c> : le nom de l'énumération fait le contrat.</summary>
    public static string CodeOf(RuleCode code) => WordStart().Replace(code.ToString(), "_").ToUpperInvariant();

    public static int StatusOf(RuleCode code) => code switch
    {
        RuleCode.InvalidRequest
            or RuleCode.InvalidAmount
            or RuleCode.InvalidMethod
            or RuleCode.ReasonRequired
            or RuleCode.TextTooLong
            or RuleCode.IdempotencyKeyRequired => StatusCodes.Status400BadRequest,

        // L'employé est bien authentifié et autorisé à corriger, mais pas SA
        // propre demande : c'est un refus de droit, pas un conflit d'état.
        RuleCode.SelfApprovalForbidden => StatusCodes.Status403Forbidden,

        RuleCode.StayNotFound
            or RuleCode.AdjustmentNotFound
            or RuleCode.InvoiceNotFound => StatusCodes.Status404NotFound,

        RuleCode.FolioClosed
            or RuleCode.AmountExceedsBalance
            or RuleCode.BalanceNotSettled
            or RuleCode.NothingToInvoice
            or RuleCode.StayNotDeparted
            or RuleCode.AdjustmentAlreadyDecided
            or RuleCode.InvoiceAlreadyCancelled
            or RuleCode.IdempotencyConflict
            or RuleCode.ConcurrentUpdate => StatusCodes.Status409Conflict,

        RuleCode.TooManyRequests => StatusCodes.Status429TooManyRequests,
        RuleCode.ReservationServiceUnavailable => StatusCodes.Status503ServiceUnavailable,

        // Un code ajouté sans statut : un test le signale avant la mise en ligne.
        _ => StatusCodes.Status500InternalServerError,
    };

    // Début d'un mot : une majuscule après une minuscule (Amount|Exceeds), ou une
    // majuscule seule suivie d'un mot. Le test du contrat fige la liste
    // complète : renommer un membre ne change pas un code en silence.
    [GeneratedRegex("(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex WordStart();
}
