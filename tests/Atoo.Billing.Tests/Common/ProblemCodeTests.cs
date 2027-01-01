namespace Atoo.Billing.Tests.Common;

/// <summary>
/// Les codes d'erreur sont un contrat lu par d'autres applications et
/// d'autres services : ils ne doivent jamais changer par accident.
/// </summary>
public sealed class ProblemCodeTests
{
    /// <summary>Copie de docs/contrat-facturation.md, section « Erreurs ».</summary>
    public static TheoryData<RuleCode, string, int> Contract => new()
    {
        { RuleCode.InvalidRequest, "INVALID_REQUEST", 400 },
        { RuleCode.InvalidAmount, "INVALID_AMOUNT", 400 },
        { RuleCode.ReasonRequired, "REASON_REQUIRED", 400 },
        { RuleCode.TextTooLong, "TEXT_TOO_LONG", 400 },
        { RuleCode.SelfApprovalForbidden, "SELF_APPROVAL_FORBIDDEN", 403 },
        { RuleCode.StayNotFound, "STAY_NOT_FOUND", 404 },
        { RuleCode.AdjustmentNotFound, "ADJUSTMENT_NOT_FOUND", 404 },
        { RuleCode.InvoiceNotFound, "INVOICE_NOT_FOUND", 404 },
        { RuleCode.FolioClosed, "FOLIO_CLOSED", 409 },
        { RuleCode.BalanceNotSettled, "BALANCE_NOT_SETTLED", 409 },
        { RuleCode.NothingToInvoice, "NOTHING_TO_INVOICE", 409 },
        { RuleCode.StayNotDeparted, "STAY_NOT_DEPARTED", 409 },
        { RuleCode.AdjustmentAlreadyDecided, "ADJUSTMENT_ALREADY_DECIDED", 409 },
        { RuleCode.InvoiceAlreadyCancelled, "INVOICE_ALREADY_CANCELLED", 409 },
        { RuleCode.IdempotencyConflict, "IDEMPOTENCY_CONFLICT", 409 },
        { RuleCode.ConcurrentUpdate, "CONCURRENT_UPDATE", 409 },
        { RuleCode.ApiRateLimitExceeded, "API_RATE_LIMIT_EXCEEDED", 429 },
        { RuleCode.StayCancelled, "STAY_CANCELLED", 409 },
        { RuleCode.SettlementNotFound, "SETTLEMENT_NOT_FOUND", 404 },
        { RuleCode.NothingDue, "NOTHING_DUE", 409 },
        { RuleCode.StayNotPaid, "STAY_NOT_PAID", 409 },
        { RuleCode.PaymentMethodUnavailable, "PAYMENT_METHOD_UNAVAILABLE", 409 },
        { RuleCode.SettlementAlreadyDecided, "SETTLEMENT_ALREADY_DECIDED", 409 },
    };

    [Theory]
    [MemberData(nameof(Contract))]
    public void Chaque_regle_a_son_code_et_son_statut_HTTP(RuleCode rule, string code, int status)
    {
        Assert.Equal(code, ApiExceptionHandler.CodeOf(rule));
        Assert.Equal(status, ApiExceptionHandler.StatusOf(rule));
    }

    [Fact]
    public void Aucune_regle_n_est_oubliee_dans_le_contrat()
    {
        // Ajouter une règle sans la documenter (ni lui donner un statut) fait échouer ce test.
        var documented = Contract.Select(row => (RuleCode)row[0]).ToHashSet();
        Assert.Equal(Enum.GetValues<RuleCode>().ToHashSet(), documented);
    }
}
