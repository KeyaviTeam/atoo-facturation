using System.Security.Claims;
using Atoo.Billing.Api.Application;
using Atoo.Billing.Api.Security;

namespace Atoo.Billing.Api.Endpoints;

/// <summary>
/// Routes HTTP du service (docs/contrat-facturation.md). QUI agit est lu dans
/// le jeton ou la clé de service, jamais dans l'URL ou le corps : un voyageur
/// ne peut pas viser le compte d'un autre, un employé celui d'un autre hôtel.
/// </summary>
public static class BillingEndpoints
{
    public const string Prefix = "/api/v1/billing";

    public static IEndpointRouteBuilder MapBillingEndpoints(this IEndpointRouteBuilder routes)
    {
        MapGuestRoutes(routes.MapGroup($"{Prefix}/client/stays/{{reference}}").RequireAuthorization(AtooPolicies.Client));
        MapHotelRoutes(routes.MapGroup($"{Prefix}/hotel").RequireAuthorization(AtooPolicies.BillingCollect));
        MapManagerRoutes(routes.MapGroup($"{Prefix}/hotel").RequireAuthorization(AtooPolicies.BillingAdjust));
        MapInternalRoutes(routes.MapGroup($"{Prefix}/internal/stays/{{reference}}"));
        return routes;
    }

    private static void MapGuestRoutes(RouteGroupBuilder stay)
    {
        stay.MapGet("/folio", (string reference, ClaimsPrincipal user, FolioService folios, CancellationToken ct) =>
            folios.GetAsync(RequestGuards.ValidReference(reference), Requester.Guest(CallerIdentity.RequireSubjectId(user)), ct));

        // 204 tant qu'aucune facture n'est émise : ce n'est pas une erreur.
        stay.MapGet("/invoice", async (string reference, ClaimsPrincipal user, InvoiceService invoices, CancellationToken ct) =>
            await invoices.GetForGuestAsync(CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), ct) is { } found
                ? Results.Ok(found)
                : Results.NoContent());

        stay.MapPost("/invoice", async (
            string reference, InvoiceBody? body, ClaimsPrincipal user, InvoiceService invoices, CancellationToken ct) =>
            Issued(await invoices.IssueForGuestAsync(
                CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), body ?? new InvoiceBody(null, null), ct),
                forHotel: false));
    }

    private static void MapHotelRoutes(RouteGroupBuilder hotel)
    {
        hotel.MapGet("/stays/{reference}/folio", (string reference, ClaimsPrincipal user, FolioService folios, CancellationToken ct) =>
            folios.GetAsync(RequestGuards.ValidReference(reference), Requester.Hotel(CallerIdentity.RequireHotelId(user)), ct));

        hotel.MapPost("/stays/{reference}/payments", async (
            string reference, CounterPaymentBody? body, ClaimsPrincipal user, HttpContext http, FolioService folios, CancellationToken ct) =>
        {
            var recorded = await folios.RecordCounterPaymentAsync(
                CallerIdentity.RequireHotelId(user), CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference),
                RequestGuards.IdempotencyKey(http), RequestGuards.Body(body, "Encaissement"), ct);
            var folio = FolioView.Of(recorded.Loaded, forHotel: true);
            return recorded.Created ? Results.Created($"{http.Request.Path}/{recorded.Entry.Id}", folio) : Results.Ok(folio);
        });

        hotel.MapGet("/stays/{reference}/adjustments", (string reference, ClaimsPrincipal user, AdjustmentService adjustments, CancellationToken ct) =>
            adjustments.ListForStayAsync(CallerIdentity.RequireHotelId(user), RequestGuards.ValidReference(reference), ct));

        hotel.MapPost("/stays/{reference}/adjustments", async (
            string reference, AdjustmentBody? body, ClaimsPrincipal user, HttpContext http, AdjustmentService adjustments, CancellationToken ct) =>
        {
            var created = await adjustments.RequestAsync(
                CallerIdentity.RequireHotelId(user), CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference),
                RequestGuards.Body(body, "Correction"), ct);
            return Results.Created($"{Prefix}/hotel/adjustments/{created.Id}", created);
        });

        hotel.MapPost("/stays/{reference}/invoice", async (
            string reference, InvoiceBody? body, ClaimsPrincipal user, InvoiceService invoices, CancellationToken ct) =>
            Issued(await invoices.IssueForHotelAsync(
                CallerIdentity.RequireHotelId(user), CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference),
                body ?? new InvoiceBody(null, null), ct),
                forHotel: true));

        hotel.MapGet("/invoices", (ClaimsPrincipal user, InvoiceService invoices, CancellationToken ct) =>
            invoices.ListForHotelAsync(CallerIdentity.RequireHotelId(user), ct));

        hotel.MapGet("/invoices/{invoiceId:guid}", (Guid invoiceId, ClaimsPrincipal user, InvoiceService invoices, CancellationToken ct) =>
            invoices.GetForHotelAsync(CallerIdentity.RequireHotelId(user), invoiceId, ct));
    }

    /// <summary>Ce qui engage l'argent de l'hôtel : décider des corrections, annuler une facture.</summary>
    private static void MapManagerRoutes(RouteGroupBuilder manager)
    {
        manager.MapGet("/adjustments", (ClaimsPrincipal user, AdjustmentService adjustments, CancellationToken ct) =>
            adjustments.ListPendingAsync(CallerIdentity.RequireHotelId(user), ct));

        manager.MapPost("/adjustments/{adjustmentId:guid}/decision", (
            Guid adjustmentId, DecisionBody? body, ClaimsPrincipal user, AdjustmentService adjustments, CancellationToken ct) =>
            adjustments.DecideAsync(CallerIdentity.RequireHotelId(user), CallerIdentity.RequireSubjectId(user), adjustmentId,
                RequestGuards.Body(body, "Décision"), ct));

        manager.MapPost("/invoices/{invoiceId:guid}/credit-note", (
            Guid invoiceId, CreditNoteBody? body, ClaimsPrincipal user, InvoiceService invoices, CancellationToken ct) =>
            invoices.IssueCreditNoteAsync(CallerIdentity.RequireHotelId(user), CallerIdentity.RequireSubjectId(user), invoiceId,
                RequestGuards.Body(body, "Motif de l'avoir"), ct));
    }

    /// <summary>
    /// Routes des autres services, chacune limitée à un droit précis de la
    /// clé de service. Elles ne doivent pas être exposées sur Internet : le
    /// reverse proxy ne les publie pas (voir README, déploiement).
    /// </summary>
    private static void MapInternalRoutes(RouteGroupBuilder stay)
    {
        stay.MapPost("/payments", async (string reference, OnlinePaymentBody? body, FolioService folios, CancellationToken ct) =>
            Recorded(await folios.RecordOnlinePaymentAsync(RequestGuards.ValidReference(reference), RequestGuards.Body(body, "Paiement"), ct)))
            .RequireAuthorization(AtooPolicies.InternalPayments);

        stay.MapPost("/refunds", async (string reference, RefundBody? body, FolioService folios, CancellationToken ct) =>
            Recorded(await folios.RecordRefundAsync(RequestGuards.ValidReference(reference), RequestGuards.Body(body, "Remboursement"), ct)))
            .RequireAuthorization(AtooPolicies.InternalPayments);

        stay.MapPost("/charges", async (string reference, ChargeBody? body, FolioService folios, CancellationToken ct) =>
            Recorded(await folios.AddChargeAsync(RequestGuards.ValidReference(reference), RequestGuards.Body(body, "Service"), ct)))
            .RequireAuthorization(AtooPolicies.InternalCharges);

        stay.MapGet("/balance", (string reference, FolioService folios, CancellationToken ct) =>
            folios.GetBalanceAsync(RequestGuards.ValidReference(reference), ct))
            .RequireAuthorization(AtooPolicies.InternalRead);
    }

    /// <summary>201 pour une ligne nouvelle, 200 pour une répétition reconnue : l'appelant sait ce qui s'est passé.</summary>
    private static IResult Recorded(RecordedEntry recorded)
    {
        var view = InternalEntryView.Of(recorded.Entry, recorded.Loaded.Folio);
        return recorded.Created ? Results.Created((string?)null, view) : Results.Ok(view);
    }

    private static IResult Issued(IssuedInvoice issued, bool forHotel)
    {
        var view = InvoiceView.Of(issued.Invoice, forHotel);
        return issued.Created ? Results.Created((string?)null, view) : Results.Ok(view);
    }
}
