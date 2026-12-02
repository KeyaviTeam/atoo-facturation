using System.Text;
using Atoo.Billing.DevTools;

// Outils de développement du service Facturation. Voir le README, section
// « Tester en local sans Spring ».
//
//   secrets           crée les secrets de développement qui manquent
//   reservation       lance le faux service Réservation (port 8091)
//   jeton <rôle>      affiche un jeton de test (voyageur, receptionniste…)
//   demo [adresse]    joue un scénario complet contre le service lancé

Console.OutputEncoding = Encoding.UTF8;

var command = args.FirstOrDefault()?.ToLowerInvariant();
if (command is "secrets" or "secret")
{
    return DevSecrets.CreateMissing();
}

var secret = DevSecrets.Read(DevSecrets.JwtKey);
var outgoing = DevSecrets.Read(DevSecrets.OutgoingKey);
if (command is "reservation" or "jeton" or "demo" && !(DevSecrets.IsUsable(secret) && DevSecrets.IsUsable(outgoing)))
{
    Console.WriteLine("Secrets de développement absents.");
    Console.WriteLine("Lancez d'abord : dotnet run --project tools/Atoo.Billing.DevTools -- secrets");
    return 1;
}

switch (command)
{
    case "reservation":
        return await FakeReservationService.RunAsync(args[1..], outgoing!);

    case "jeton":
        var person = args.Length > 1 ? DevData.FindPerson(args[1]) : null;
        if (person is null)
        {
            Console.WriteLine("Rôle attendu : " + string.Join(", ", DevData.People.Select(p => p.Role)));
            return 1;
        }
        Console.WriteLine(DevTokens.For(person, secret!));
        return 0;

    case "demo":
        return await DemoScenario.RunAsync(args.Length > 1 ? args[1] : "http://localhost:5082", secret!);

    default:
        Console.WriteLine("Commandes : secrets | reservation | jeton <rôle> | demo [adresse-du-service]");
        return command is null ? 0 : 1;
}
