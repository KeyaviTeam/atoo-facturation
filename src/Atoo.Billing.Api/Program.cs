using Atoo.Billing.Api.Common;
using Atoo.Billing.Api.Diagnostics;
using Atoo.Billing.Api.Endpoints;
using Atoo.Billing.Api.Operations;
using Atoo.Billing.Api.Persistence;
using Atoo.Billing.Api.Security;

// Service « Facturation » d'Atoo : le compte de chaque séjour (nuits,
// services, paiements, corrections), et ses factures et avoirs. Seule source
// de vérité sur « combien a été payé, combien reste ». Voir README.md.

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(kestrel =>
{
    // « Server: Kestrel » n'apprend rien aux clients et renseigne un attaquant.
    kestrel.AddServerHeader = false;

    // Le service n'échange que de petits JSON. Une limite basse coupe court
    // aux corps énormes envoyés pour saturer.
    kestrel.Limits.MaxRequestBodySize = 16 * 1024;
});

builder.Services.AddAtooAuthentication(builder.Configuration);
builder.Services.AddAtooCors(builder.Configuration);
builder.Services.AddBillingDatabase(builder.Configuration);
builder.Services.AddBilling(builder.Configuration);
builder.Services.AddOperations(builder.Configuration);

var app = builder.Build();

// Identifiant de trace en premier : toutes les lignes de journal de la
// requête le portent, y compris celles des erreurs.
app.UseMiddleware<TraceIdMiddleware>();
// Erreurs au format commun d'Atoo (ApiErrors), jamais de trace de pile. Le
// gestionnaire ci-dessous ne sert que si ApiExceptionHandler n'a pas pu écrire.
app.UseExceptionHandler(new ExceptionHandlerOptions { ExceptionHandler = ApiErrors.WriteForStatusAsync });
// Les réponses sans corps (401, 403, route inconnue…) reçoivent le même format.
app.UseStatusCodePages(context => ApiErrors.WriteForStatusAsync(context.HttpContext));
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseCors();
app.UseAuthentication();
// Entre les deux : le compte est déjà lu dans le jeton vérifié (quota par
// compte), et les requêtes sans jeton valide sont freinées AVANT d'être refusées.
app.UseRateLimiter();
app.UseAuthorization();

// Sondes pour Docker et le reverse proxy : seules routes sans jeton.
app.MapHealthProbes();
app.MapSessionEndpoints();
app.MapBillingEndpoints();

app.Run();

/// <summary>Point d'entrée, rendu visible aux tests d'intégration.</summary>
public partial class Program;
