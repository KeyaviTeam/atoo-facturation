using System.Security.Cryptography;
using System.Text;

namespace Atoo.Billing.DevTools;

/// <summary>
/// Faux service Réservation : répond comme le point d'accès attendu entre
/// services (docs/notes-equipes/reservation.md), avec les réservations de
/// <see cref="DevData"/>.
/// </summary>
/// <remarks>
/// Il applique la même règle que le vrai devra appliquer : sans la clé de
/// service de la facturation, rien. Écoute sur 127.0.0.1 seulement : rien
/// n'est joignable depuis le réseau. Port 8091, pour tourner à côté de ceux
/// de Communication (8089) et de Services du séjour (8090).
/// </remarks>
internal static class FakeReservationService
{
    public const string Url = "http://127.0.0.1:8091";

    public static async Task<int> RunAsync(string[] args, string expectedKey)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        builder.WebHost.UseUrls(Url);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var app = builder.Build();
        var expected = Encoding.UTF8.GetBytes(expectedKey);

        app.MapGet("/api/v1/internal/reservations/{reference}", (string reference, HttpRequest request) =>
        {
            // Comparaison à temps constant : la durée ne révèle rien de la clé.
            var received = Encoding.UTF8.GetBytes(request.Headers["X-Atoo-Service-Key"].ToString());
            if (!CryptographicOperations.FixedTimeEquals(received, expected))
            {
                Log($"401  {reference} : clé de service absente ou invalide");
                return Results.Unauthorized();
            }

            var reservation = DevData.FindReservation(reference);
            if (reservation is null)
            {
                Log($"404  {reference}");
                return Results.NotFound();
            }

            Log($"200  {reference} ({reservation.Status}, {reservation.Price} FCFA)");
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            return Results.Ok(new
            {
                reference = reservation.Reference,
                establishmentPublicId = DevData.HotelId,
                establishmentName = DevData.HotelName,
                guestPublicId = reservation.Guest.Id,
                guestName = reservation.Guest.Name,
                status = reservation.Status,
                totalAmount = reservation.Price,
                currency = "XOF",
                checkIn = today,
                checkOut = today.AddDays(3),
            });
        });

        Console.WriteLine($"Faux service Réservation sur {Url} (Ctrl+C pour arrêter).");
        Console.WriteLine("Réservations : " + string.Join(", ", DevData.Reservations.Select(r => $"{r.Reference} ({r.Guest.Name}, {r.Status})"))
            + $", et toute référence {DevData.DemoRunPrefix}…");
        await app.RunAsync();
        return 0;
    }

    private static void Log(string line) => Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {line}");
}
