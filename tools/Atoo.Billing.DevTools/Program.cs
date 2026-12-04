using System.Text;
using Atoo.Billing.DevTools;

// Outils de développement du service Facturation, branchés sur l'infra
// commune locale (atoo-infra). Voir le README, section « Lancer en local ».
//
//   secrets              écrit la connexion à la base et le mot de passe RabbitMQ
//   migrer               crée ou met à jour les tables (compte billing_flyway)
//   droits <rôle> [-r]   donne (ou retire avec -r) ses droits à un employé de test
//   jeton <rôle>         affiche un vrai jeton du Keycloak local
//   publier <message>    publie un message d'Hébergement ou de Paiement dans le RabbitMQ local

Console.OutputEncoding = Encoding.UTF8;

var command = args.FirstOrDefault()?.ToLowerInvariant();
var roles = string.Join(", ", DevData.People.Select(p => p.Role));
if (command is not ("secrets" or "migrer" or "droits" or "jeton" or "publier"))
{
    Console.WriteLine("Commandes : secrets | migrer | droits <rôle> [-r] | jeton <rôle> | " + DevMessages.Usage);
    return command is null ? 0 : 1;
}

var env = DevInfra.ReadEnv();
if (env is null)
{
    return 1;
}

try
{
    switch (command)
    {
        case "secrets":
            return DevSecrets.Write(env);

        case "migrer":
            return DevDatabase.Migrate(env);

        case "droits":
            var employee = args.Length > 1 ? DevData.FindPerson(args[1]) : null;
            if (employee?.Permissions is null)
            {
                Console.WriteLine("Rôle attendu : " + string.Join(", ", DevData.People.Where(p => p.Permissions is not null).Select(p => p.Role)));
                return 1;
            }
            return await DevDatabase.GrantAsync(employee, env, revoke: args.Contains("-r"));

        case "jeton":
            var person = args.Length > 1 ? DevData.FindPerson(args[1]) : null;
            if (person is null)
            {
                Console.WriteLine("Rôle attendu : " + roles);
                return 1;
            }
            // Le jeton seul sur la sortie : utilisable tel quel dans un script.
            // Il expire en 15 minutes (réglage des realms d'atoo-infra).
            Console.WriteLine(await DevKeycloak.TokenAsync(person, env));
            return 0;

        default: // publier
            return await DevMessages.PublishAsync(args[1..], env);
    }
}
catch (Exception error) when (error is InvalidOperationException or FormatException or HttpRequestException
    or Npgsql.NpgsqlException or RabbitMQ.Client.Exceptions.BrokerUnreachableException)
{
    // Messages sans secret : noms de variables, codes d'erreur Keycloak, PostgreSQL ou RabbitMQ.
    Console.WriteLine(error.Message);
    return 1;
}
