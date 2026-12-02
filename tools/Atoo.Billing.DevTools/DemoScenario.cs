using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Atoo.Billing.DevTools;

/// <summary>
/// Un scénario complet, joué contre le service lancé en local : un séjour
/// neuf, son acompte Wave, un dîner, une correction à quatre yeux, le solde
/// à la caisse, la facture et l'avoir ; on vérifie au passage que chacun
/// reste dans son périmètre. Chaque étape s'affiche.
/// </summary>
/// <remarks>
/// Il passe par l'API, comme le feront les applications et les autres
/// services : rien n'est écrit « par derrière » dans la base.
/// </remarks>
internal sealed class DemoScenario(string serviceUrl, string secret) : IDisposable
{
    private const string Api = "/api/v1/billing";

    private readonly List<HttpClient> _clients = [];

    /// <summary>Un séjour neuf à chaque démo : le compte repart de zéro.</summary>
    private readonly string _reference = $"{DevData.DemoRunPrefix}{Guid.NewGuid():N}"[..20].ToUpperInvariant();

    public static async Task<int> RunAsync(string serviceUrl, string secret)
    {
        using var demo = new DemoScenario(serviceUrl, secret);
        try
        {
            await demo.PlayAsync();
            Console.WriteLine();
            Console.WriteLine("✔ Démonstration réussie : compte, paiements, corrections, facture, avoir et cloisonnement fonctionnent.");
            return 0;
        }
        catch (DemoFailure failure)
        {
            Console.WriteLine($"✘ {failure.Message}");
            return 1;
        }
        catch (HttpRequestException error)
        {
            Console.WriteLine($"✘ Service injoignable sur {serviceUrl} : est-il lancé ? ({error.Message})");
            return 1;
        }
    }

    private async Task PlayAsync()
    {
        var guest = Person(DevData.Guest);
        var receptionist = Person(DevData.Receptionist);
        var manager = Person(DevData.Manager);
        var payment = Service("payment");
        var stayServices = Service("stay-services");
        var hotelFolio = $"{Api}/hotel/stays/{_reference}/folio";

        Step($"1. Awa ouvre « Mon séjour » ({_reference}) : son compte s'ouvre au prix du séjour");
        await ExpectBalanceAsync(guest.GetAsync($"{Api}/client/stays/{_reference}/folio"), 150_000);

        Step("2. Le service Paiement rapporte l'acompte Wave de 45 000 FCFA, puis le renvoie par erreur");
        var paymentId = Guid.NewGuid();
        await ExpectAsync(payment.PostAsJsonAsync($"{Api}/internal/stays/{_reference}/payments",
            new { paymentId, provider = "WAVE", amount = 45_000 }), HttpStatusCode.Created);
        await ExpectAsync(payment.PostAsJsonAsync($"{Api}/internal/stays/{_reference}/payments",
            new { paymentId, provider = "WAVE", amount = 45_000 }), HttpStatusCode.OK);
        await ExpectBalanceAsync(receptionist.GetAsync(hotelFolio), 105_000);
        Done("Le doublon n'a rien ajouté.");

        Step("3. Services du séjour rapporte un dîner en chambre livré : 12 000 FCFA");
        await ExpectAsync(stayServices.PostAsJsonAsync($"{Api}/internal/stays/{_reference}/charges",
            new { sourceId = Guid.NewGuid(), description = "Dîner en chambre", amount = 12_000 }), HttpStatusCode.Created);
        await ExpectBalanceAsync(receptionist.GetAsync(hotelFolio), 117_000);

        Step("4. Faute de frappe à la caisse : 1 170 000 au lieu de 117 000");
        await ExpectProblemAsync(CounterPayAsync(receptionist, 1_170_000), HttpStatusCode.Conflict, "AMOUNT_EXCEEDS_BALANCE");

        Step("5. Climatisation en panne : la réception demande une remise de 7 000 FCFA");
        var adjustment = await ReadAsync(await ExpectAsync(receptionist.PostAsJsonAsync($"{Api}/hotel/stays/{_reference}/adjustments",
            new { amount = -7_000, reason = "Climatisation en panne une nuit" }), HttpStatusCode.Created));
        var adjustmentId = adjustment.GetProperty("id").GetString();
        Done("Demande en attente ; le compte n'a pas bougé.");
        await ExpectProblemAsync(receptionist.PostAsJsonAsync($"{Api}/hotel/adjustments/{adjustmentId}/decision", new { approved = true }),
            HttpStatusCode.Forbidden, code: null);
        Done("La réception ne peut pas approuver elle-même.");
        await ExpectAsync(manager.PostAsJsonAsync($"{Api}/hotel/adjustments/{adjustmentId}/decision",
            new { approved = true, note = "Accordé" }), HttpStatusCode.OK);
        await ExpectBalanceAsync(receptionist.GetAsync(hotelFolio), 110_000);
        Done("La gérante a approuvé : remise inscrite.");

        Step("6. Awa règle le solde en espèces ; la caisse renvoie l'encaissement (réseau coupé)");
        var key = Guid.NewGuid();
        await ExpectAsync(CounterPayAsync(receptionist, 110_000, key), HttpStatusCode.Created);
        await ExpectAsync(CounterPayAsync(receptionist, 110_000, key), HttpStatusCode.OK);
        await ExpectBalanceAsync(receptionist.GetAsync(hotelFolio), 0);
        Done("Encaissé une seule fois.");

        Step("7. Avant son départ, Awa ne peut pas s'émettre la facture elle-même");
        await ExpectProblemAsync(guest.PostAsJsonAsync($"{Api}/client/stays/{_reference}/invoice", new { }),
            HttpStatusCode.Conflict, "STAY_NOT_DEPARTED");

        Step("8. La réception émet la facture, au nom de l'entreprise d'Awa");
        var invoice = await ReadAsync(await ExpectAsync(receptionist.PostAsJsonAsync($"{Api}/hotel/stays/{_reference}/invoice",
            new { payerName = "Société Ivoirienne de Démonstration" }), HttpStatusCode.Created));
        var invoiceId = invoice.GetProperty("id").GetString();
        Done($"Facture {invoice.GetProperty("number").GetString()} : {invoice.GetProperty("totalCharges").GetInt64()} FCFA, "
            + $"{invoice.GetProperty("lines").GetArrayLength()} lignes.");
        await ExpectProblemAsync(stayServices.PostAsJsonAsync($"{Api}/internal/stays/{_reference}/charges",
            new { sourceId = Guid.NewGuid(), description = "Minibar", amount = 3_000 }), HttpStatusCode.Conflict, "FOLIO_CLOSED");

        Step("9. Erreur de payeur : la gérante émet un avoir, le compte se rouvre");
        var cancelled = await ReadAsync(await ExpectAsync(manager.PostAsJsonAsync($"{Api}/hotel/invoices/{invoiceId}/credit-note",
            new { reason = "Facture à établir au nom d'Awa" }), HttpStatusCode.OK));
        Done($"Avoir {cancelled.GetProperty("creditNote").GetProperty("number").GetString()}.");
        var reissued = await ReadAsync(await ExpectAsync(receptionist.PostAsJsonAsync($"{Api}/hotel/stays/{_reference}/invoice", new { }),
            HttpStatusCode.Created));
        Done($"Nouvelle facture {reissued.GetProperty("number").GetString()} au nom de {reissued.GetProperty("payerName").GetString()}.");

        Step("10. Chacun reste dans son périmètre");
        await ExpectProblemAsync(Person(DevData.Housekeeping).GetAsync(hotelFolio), HttpStatusCode.Forbidden, code: null);
        Done("Le service d'étage ne voit pas l'argent.");
        await ExpectProblemAsync(Person(DevData.OtherGuest).GetAsync($"{Api}/client/stays/{_reference}/folio"),
            HttpStatusCode.NotFound, "STAY_NOT_FOUND");
        await ExpectProblemAsync(stayServices.PostAsJsonAsync($"{Api}/internal/stays/{_reference}/payments",
            new { paymentId = Guid.NewGuid(), provider = "WAVE", amount = 1 }), HttpStatusCode.Forbidden, code: null);
        Done("La clé de Services du séjour ne rapporte pas de paiement.");
        await ExpectProblemAsync(manager.PostAsJsonAsync($"{Api}/internal/stays/{_reference}/payments",
            new { paymentId = Guid.NewGuid(), provider = "WAVE", amount = 1 }), HttpStatusCode.Unauthorized, code: null);
        Done("Même la gérante n'ouvre pas une route interne.");
    }

    private HttpClient Person(DevPerson person)
    {
        var client = NewClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", DevTokens.For(person, secret));
        return client;
    }

    private HttpClient Service(string name)
    {
        var key = DevSecrets.Read(DevSecrets.CallerKey(name))
            ?? throw new DemoFailure($"Clé du service « {name} » absente : lancez « secrets », puis relancez le service.");
        var client = NewClient();
        client.DefaultRequestHeaders.Add("X-Atoo-Service-Key", key);
        return client;
    }

    private HttpClient NewClient()
    {
        var client = new HttpClient { BaseAddress = new Uri(serviceUrl) };
        _clients.Add(client);
        return client;
    }

    private Task<HttpResponseMessage> CounterPayAsync(HttpClient client, long amount, Guid? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/hotel/stays/{_reference}/payments")
        {
            Content = JsonContent.Create(new { method = "CASH", amount }),
        };
        request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString());
        return client.SendAsync(request);
    }

    private static async Task ExpectBalanceAsync(Task<HttpResponseMessage> sending, long expected)
    {
        var folio = await ReadAsync(await ExpectAsync(sending, HttpStatusCode.OK));
        var balance = folio.GetProperty("balanceDue").GetInt64();
        if (balance != expected)
        {
            throw new DemoFailure($"Reste dû attendu {expected} FCFA, lu {balance} FCFA.");
        }
        Done($"Reste dû : {balance} FCFA.");
    }

    private static async Task<HttpResponseMessage> ExpectAsync(Task<HttpResponseMessage> sending, HttpStatusCode expected)
    {
        var response = await sending;
        if (response.StatusCode != expected)
        {
            var body = await response.Content.ReadAsStringAsync();
            throw new DemoFailure(
                $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.PathAndQuery} : " +
                $"attendu {(int)expected}, reçu {(int)response.StatusCode}. {body}");
        }
        return response;
    }

    /// <summary>Un refus attendu, avec son code d'erreur stable quand il y en a un.</summary>
    private static async Task ExpectProblemAsync(Task<HttpResponseMessage> sending, HttpStatusCode expected, string? code)
    {
        var response = await ExpectAsync(sending, expected);
        if (code is null)
        {
            return;
        }
        var problem = await ReadAsync(response);
        var actual = problem.TryGetProperty("code", out var value) ? value.GetString() : null;
        if (actual != code)
        {
            throw new DemoFailure($"Code attendu {code}, reçu {actual ?? "aucun"}.");
        }
        Done($"Refusé comme prévu : {code}.");
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private static void Step(string title)
    {
        Console.WriteLine();
        Console.WriteLine(title);
    }

    private static void Done(string line) => Console.WriteLine($"   ✔ {line}");

    public void Dispose() => _clients.ForEach(c => c.Dispose());

    /// <summary>Une étape n'a pas donné le résultat attendu : la démo s'arrête et dit laquelle.</summary>
    private sealed class DemoFailure(string message) : Exception(message);
}
