using System.Security.Claims;
using Atoo.Billing.Api.Application;
using Atoo.Billing.Api.Common;
using Atoo.Billing.Api.Documents;
using Atoo.Billing.Api.Security;

namespace Atoo.Billing.Api.Endpoints;

/// <summary>
/// Routes HTTP du service (docs/contrat-facturation.md). QUI agit est lu dans
/// le jeton Keycloak vérifié, jamais dans l'URL ou le corps : un voyageur ne
/// peut pas viser le compte d'un autre. L'hôtel d'un employé vient de
/// l'en-tête X-Establishment-Id, mais n'est lu qu'après vérification de ses
/// droits sur cet hôtel (StaffPermissionHandler).
/// </summary>
public static class BillingEndpoints
{
    public const string Prefix = "/api/v1/billing";

    /// <summary>
    /// Routes des autres services, sous <c>/api/v1/internal/**</c> : la passerelle
    /// refuse ce préfixe (403), elles ne sont donc jamais publiées sur Internet.
    /// </summary>
    public const string InternalPrefix = "/api/v1/internal/billing";

    /// <summary>Le chemin du PDF d'un document, tel qu'annoncé dans <c>invoice.generated</c> (<c>downloadPath</c>).</summary>
    public static string DocumentPdfPath(Guid documentId) => $"{Prefix}/documents/{documentId}/pdf";

    public static IEndpointRouteBuilder MapBillingEndpoints(this IEndpointRouteBuilder routes)
    {
        MapDocumentRoutes(routes.MapGroup($"{Prefix}/documents").RequireAuthorization(AtooPolicies.DocumentReader));
        MapGuestRoutes(routes.MapGroup($"{Prefix}/client/stays/{{reference}}").RequireAuthorization(AtooPolicies.Client));
        MapHotelRoutes(routes.MapGroup($"{Prefix}/hotel").RequireAuthorization(AtooPolicies.BillingCollect));
        MapManagerRoutes(routes.MapGroup($"{Prefix}/hotel").RequireAuthorization(AtooPolicies.BillingAdjust));
        MapInternalRoutes(routes.MapGroup($"{InternalPrefix}/stays/{{reference}}"));
        return routes;
    }

    private static void MapGuestRoutes(RouteGroupBuilder stay)
    {
        stay.MapGet("/folio", (string reference, ClaimsPrincipal user, FolioService folios, CancellationToken ct) =>
            folios.GetAsync(RequestGuards.ValidReference(reference), Requester.Guest(CallerIdentity.RequireSubjectId(user)), ct));

        // Régler le reste : en ligne (simulé) ou espèces à confirmer par l'hôtel. Renvoie le compte à jour.
        stay.MapPost("/settlements", (string reference, SettlementBody? body, ClaimsPrincipal user, SettlementService settlements, CancellationToken ct) =>
            settlements.RequestAsync(CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference),
                RequestGuards.Body(body, "Règlement"), ct));

        // 204 tant qu'aucune facture n'est émise : ce n'est pas une erreur.
        stay.MapGet("/invoice", async (string reference, ClaimsPrincipal user, InvoiceService invoices, CancellationToken ct) =>
            await invoices.GetForGuestAsync(CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), ct) is { } found
                ? Results.Ok(found)
                : Results.NoContent());

        stay.MapPost("/invoice", async (
            string reference, InvoiceBody? body, ClaimsPrincipal user, HttpContext http, InvoiceService invoices, CancellationToken ct) =>
            Issued(await invoices.IssueForGuestAsync(
                CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), body ?? new InvoiceBody(null, null),
                TraceIds.Of(http), ct),
                forHotel: false));
    }

    /// <summary>
    /// Le PDF d'une facture ou d'un avoir, par l'identifiant donné dans
    /// <c>invoice.generated</c>. Une seule route pour les deux publics : le
    /// voyageur ne reçoit que ses documents, l'employé ceux de son hôtel ;
    /// tout autre document est « introuvable ».
    /// </summary>
    private static void MapDocumentRoutes(RouteGroupBuilder documents)
    {
        documents.MapGet("/{documentId:guid}/pdf", async (
            Guid documentId, ClaimsPrincipal user, HttpContext http, InvoiceService invoices, CancellationToken ct) =>
        {
            var requester = CallerIdentity.Kind(user) == CallerKinds.Guest
                ? Requester.Guest(CallerIdentity.RequireSubjectId(user))
                : Requester.Hotel(CallerIdentity.RequireHotelId(http));
            var document = await invoices.GetDocumentAsync(documentId, requester, ct);
            return Results.File(DocumentPdf.Render(document), "application/pdf", DocumentPdf.FileName(document));
        });
    }

    private static void MapHotelRoutes(RouteGroupBuilder hotel)
    {
        hotel.MapGet("/stays/{reference}/folio", (string reference, ClaimsPrincipal user, HttpContext http, FolioService folios, CancellationToken ct) =>
            folios.GetAsync(RequestGuards.ValidReference(reference), Requester.Hotel(CallerIdentity.RequireHotelId(http)), ct));

        hotel.MapGet("/stays/{reference}/adjustments", (string reference, ClaimsPrincipal user, HttpContext http, AdjustmentService adjustments, CancellationToken ct) =>
            adjustments.ListForStayAsync(CallerIdentity.RequireHotelId(http), RequestGuards.ValidReference(reference), ct));

        hotel.MapPost("/stays/{reference}/adjustments", async (
            string reference, AdjustmentBody? body, ClaimsPrincipal user, HttpContext http, AdjustmentService adjustments, CancellationToken ct) =>
        {
            var created = await adjustments.RequestAsync(
                CallerIdentity.RequireHotelId(http), CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference),
                RequestGuards.Body(body, "Correction"), ct);
            return Results.Created($"{Prefix}/hotel/adjustments/{created.Id}", created);
        });

        hotel.MapPost("/stays/{reference}/invoice", async (
            string reference, InvoiceBody? body, ClaimsPrincipal user, HttpContext http, InvoiceService invoices, CancellationToken ct) =>
            Issued(await invoices.IssueForHotelAsync(
                CallerIdentity.RequireHotelId(http), CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference),
                body ?? new InvoiceBody(null, null), TraceIds.Of(http), ct),
                forHotel: true));

        // Espèces annoncées dans l'appli : la réception confirme les avoir reçues (ou non).
        hotel.MapGet("/settlements", (ClaimsPrincipal user, HttpContext http, SettlementService settlements, CancellationToken ct) =>
            settlements.ListPendingAsync(CallerIdentity.RequireHotelId(http), ct));

        hotel.MapPost("/settlements/{settlementId:guid}/decision", (
            Guid settlementId, SettlementDecisionBody? body, ClaimsPrincipal user, HttpContext http, SettlementService settlements, CancellationToken ct) =>
            settlements.DecideAsync(CallerIdentity.RequireHotelId(http), CallerIdentity.RequireSubjectId(user), settlementId,
                RequestGuards.Body(body, "Décision"), ct));

        // Services livrés : ce qui reste à payer par séjour, et leur encaissement à la réception.
        hotel.MapGet("/services", (ClaimsPrincipal user, HttpContext http, FolioService folios, CancellationToken ct) =>
            folios.ListServicesAsync(CallerIdentity.RequireHotelId(http), ct));

        hotel.MapPost("/stays/{reference}/services/payments", async (
            string reference, ServicePaymentBody? body, ClaimsPrincipal user, HttpContext http, FolioService folios, CancellationToken ct) =>
        {
            var recorded = await folios.PayServicesAsync(
                CallerIdentity.RequireHotelId(http), CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference),
                RequestGuards.Body(body, "Encaissement"), ct);
            var view = StayServicesView.Of(recorded.Folio);
            return recorded.Created ? Results.Created((string?)null, view) : Results.Ok(view);
        });

        hotel.MapGet("/invoices", (ClaimsPrincipal user, HttpContext http, InvoiceService invoices, CancellationToken ct) =>
            invoices.ListForHotelAsync(CallerIdentity.RequireHotelId(http), ct));

        hotel.MapGet("/invoices/{invoiceId:guid}", (Guid invoiceId, ClaimsPrincipal user, HttpContext http, InvoiceService invoices, CancellationToken ct) =>
            invoices.GetForHotelAsync(CallerIdentity.RequireHotelId(http), invoiceId, ct));
    }

    /// <summary>Ce qui engage l'argent de l'hôtel : décider des corrections, annuler une facture.</summary>
    private static void MapManagerRoutes(RouteGroupBuilder manager)
    {
        manager.MapGet("/adjustments", (ClaimsPrincipal user, HttpContext http, AdjustmentService adjustments, CancellationToken ct) =>
            adjustments.ListPendingAsync(CallerIdentity.RequireHotelId(http), ct));

        manager.MapPost("/adjustments/{adjustmentId:guid}/decision", (
            Guid adjustmentId, DecisionBody? body, ClaimsPrincipal user, HttpContext http, AdjustmentService adjustments, CancellationToken ct) =>
            adjustments.DecideAsync(CallerIdentity.RequireHotelId(http), CallerIdentity.RequireSubjectId(user), adjustmentId,
                RequestGuards.Body(body, "Décision"), ct));

        manager.MapPost("/invoices/{invoiceId:guid}/credit-note", (
            Guid invoiceId, CreditNoteBody? body, ClaimsPrincipal user, HttpContext http, InvoiceService invoices, CancellationToken ct) =>
            invoices.IssueCreditNoteAsync(CallerIdentity.RequireHotelId(http), CallerIdentity.RequireSubjectId(user), invoiceId,
                RequestGuards.Body(body, "Motif de l'avoir"), TraceIds.Of(http), ct));
    }

    /// <summary>
    /// Routes des autres services (jeton Keycloak de compte de service),
    /// chacune limitée à un droit précis. Sous /api/v1/internal : la
    /// passerelle ne les publie jamais. Paiements et remboursements n'ont
    /// plus de route : ils arrivent par messages (Messaging/).
    /// </summary>
    private static void MapInternalRoutes(RouteGroupBuilder stay)
    {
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
        var view = InternalEntryView.Of(recorded.Entry, recorded.Folio);
        return recorded.Created ? Results.Created((string?)null, view) : Results.Ok(view);
    }

    private static IResult Issued(IssuedInvoice issued, bool forHotel)
    {
        var view = InvoiceView.Of(issued.Invoice, forHotel);
        return issued.Created ? Results.Created((string?)null, view) : Results.Ok(view);
    }
}
