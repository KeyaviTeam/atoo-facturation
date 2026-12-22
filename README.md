# Atoo — service Facturation

Microservice C# (.NET 10) qui tient **le compte de chaque séjour** : ce que le
séjour coûte, ce qui a été payé, ce qui reste dû. Il émet les **factures** et
les **avoirs** de l'hôtel.

- **Un compte (folio) par réservation.** Il s'ouvre à la réception du message
  `reservation.confirmed`, au prix de la réservation. Chaque mouvement est une
  ligne :
  - `STAY` : le séjour ;
  - `SERVICE` : un service livré ;
  - `PAYMENT` : un paiement ;
  - `REFUND` : un remboursement ;
  - `ADJUSTMENT` : une correction.

  Le reste dû est **calculé** à partir des lignes, jamais stocké. Une ligne ne
  se modifie ni ne s'efface : une erreur se corrige par une nouvelle ligne.
- **Corrections à quatre yeux.** La réception demande une remise ou un ajout.
  Seul un gérant l'approuve, et jamais celui qui l'a demandée.
- **Factures figées.** Une facture copie les lignes du compte au moment où elle
  est émise, puis ne bouge plus. Elle est numérotée **par hôtel, sans trou**
  (`F-000001`, `F-000002`…). Une facture erronée est annulée par un **avoir**
  (`AV-000001`), qui rouvre le compte.
- **Pas de calcul de taxes** pour l'instant. Le **PDF** des factures et avoirs
  est fabriqué ici (QuestPDF), à chaque demande, à partir de la facture figée.
  Licence QuestPDF « Community » : gratuite tant qu'Atoo réalise moins d'1 M$
  de chiffre d'affaires annuel ; à revoir au-delà.
- Chaque facture et chaque avoir est **annoncé** par `invoice.generated`
  (outbox) : Notification l'envoie au client, Hébergement l'affiche.
- **Ce service ne touche pas l'argent.**
  - **Paiement** annonce chaque paiement et chaque remboursement par message.
  - **Hébergement** annonce confirmation, arrivée, départ et annulation par
    message, et lit ici le reste dû.
  - La réception encaisse au comptoir via **Paiement**, qui l'annonce aussi
    par message (`payment.succeeded`, canal `COUNTER`).
  - **Services du séjour** rapporte ici les services livrés.

Contrat complet : [docs/contrat-facturation.md](docs/contrat-facturation.md).
Ce qu'il faut aux autres équipes : [docs/notes-equipes/](docs/notes-equipes/README.md).

## État

| Partie | État |
| --- | --- |
| Compte du séjour : lecture (voyageur, hôtel), ouvert et suivi par messages | fait, testé |
| Encaissements au comptoir reçus de Paiement (plus de caisse ici) | fait, testé |
| Paiements et remboursements par messages ; services livrés par route interne | fait, testé |
| Annulation : frais retenus facturables, plus de services | fait, testé |
| Messages RabbitMQ reçus : une seule fois, dans le désordre, file d'erreur | fait, testé, vérifié contre atoo-infra |
| Corrections demandées par la réception, approuvées par un gérant | fait, testé |
| Factures numérotées sans trou, avoirs, réouverture du compte | fait, testé |
| Sondes, limite de requêtes, métriques | fait, testé |
| Identité Keycloak (voyageur, personnel, services), droits du personnel par hôtel | fait, testé, vérifié contre atoo-infra |
| Corps d'erreur commun, identifiant de trace `X-Trace-Id` | fait, testé |
| Factures et avoirs annoncés (`invoice.generated`, outbox) et servis en PDF | fait, testé |
| `establishmentId` dans `payment.succeeded` et `payment.refunded` | **demandé** à l'équipe Paiement |
| Taxes (TVA, taxe de séjour) | **plus tard**, à définir avec les hôtels |

## Lancer en local

Le service se branche sur **l'infra commune** (dépôt `atoo-infra`, cloné à
côté de celui-ci) : PostgreSQL (port 5433, base `billing`), Keycloak (8180),
RabbitMQ. Il écoute sur **http://localhost:5082**.

`tools/Atoo.Billing.DevTools` fait le lien. Il lit les mots de passe **de
test** dans le `.env` d'atoo-infra, sans jamais les afficher ni les recopier
dans ce dépôt. C'est un **outil de développement uniquement** : le service ne
le référence pas et il n'est pas copié dans l'image Docker (des tests le
vérifient).

```powershell
# L'infra commune (dans le dépôt atoo-infra).
docker compose up -d

# Une fois, puis à chaque changement du .env d'atoo-infra : la connexion
# à la base (compte billing_app) et le mot de passe RabbitMQ (compte billing)
# dans les secrets locaux du service.
dotnet run --project tools/Atoo.Billing.DevTools -- secrets

# Créer ou mettre à jour les tables (compte billing_flyway, le seul qui peut).
dotnet tool restore
dotnet run --project tools/Atoo.Billing.DevTools -- migrer

# Les droits des employés de test dans l'hôtel de démonstration (voir plus bas).
dotnet run --project tools/Atoo.Billing.DevTools -- droits receptionniste
dotnet run --project tools/Atoo.Billing.DevTools -- droits gerant

# Le service, qui lit aussi ses files RabbitMQ.
dotnet run --project src/Atoo.Billing.Api
# → http://localhost:5082/health/ready
```

Pour faire vivre un séjour sans les autres services, `publier` envoie leurs
messages dans le RabbitMQ local, avec le compte et l'exchange de leur vrai
producteur (donc par le vrai routage d'atoo-infra) :

```powershell
# Acompte Wave reçu AVANT la confirmation : il attend, invisible.
dotnet run --project tools/Atoo.Billing.DevTools -- publier paiement DEMO-1 30000
# Séjour de client.test (deux nuits dès aujourd'hui) : ouvre le compte.
dotnet run --project tools/Atoo.Billing.DevTools -- publier confirmation DEMO-1 100000
dotnet run --project tools/Atoo.Billing.DevTools -- publier arrivee DEMO-1
# Départ : client.test peut émettre sa facture.
dotnet run --project tools/Atoo.Billing.DevTools -- publier depart DEMO-1
# Ou bien : annulation (30 000 payés, 20 000 rendus) puis le remboursement.
dotnet run --project tools/Atoo.Billing.DevTools -- publier annulation DEMO-1 30000 20000
dotnet run --project tools/Atoo.Billing.DevTools -- publier remboursement DEMO-1 20000
```

Pour un vrai jeton du Keycloak local (Postman, Bruno, une appli en cours ; il
expire en 15 minutes) :

```powershell
dotnet run --project tools/Atoo.Billing.DevTools -- jeton receptionniste
```

| Rôle | Compte Keycloak | Peut |
| --- | --- | --- |
| `voyageur` | `client.test` (realm `client`, appli `atoo-mobile`) | ses séjours créés par `publier confirmation` |
| `receptionniste` | `reception.test` (realm `business`, appli `atoo-business`) | `billing.collect` : voir les comptes, demander une correction, facturer |
| `gerant` | `gerant.test` | propriétaire : tout, y compris approuver et émettre un avoir |
| `agent` | `admin.test` (appli `atoo-backoffice`) | **rien ici** |
| `paiement` | compte de service `paiement-service` | **rien ici** (il passe par messages) |
| `sejour` | compte de service `sejour-service` | rapporter les services livrés |
| `hebergement` | compte de service `hebergement-service` | lire le reste dû |

Un employé n'a de droits que ceux que la facturation connaît pour lui. En
production, ils arrivent par le message `staff.access.updated` ; en local,
`droits <rôle>` les écrit, et `droits <rôle> -r` les retire. Les appels du
personnel portent l'en-tête `X-Establishment-Id` avec l'hôtel de
démonstration, `6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b` (le même que dans les
outils de Communication et de Services du séjour).

Une même référence désigne toujours la même réservation : on peut enchaîner
les commandes ci-dessus. Prendre une nouvelle référence pour repartir d'un
compte vierge.

## Exploitation

- **Sondes.** Ce sont les seules routes sans jeton.
  - `/health/live` : le processus répond (aucune dépendance vérifiée).
  - `/health/ready` : la base répond ; 503 sinon.
- **Limite de requêtes.** Au-delà, la réponse est 429 `API_RATE_LIMIT_EXCEEDED` avec
  `Retry-After`.
  - Par personne vérifiée : 120 par minute, avec une rafale de 60.
  - Par service appelant (son client Keycloak) : 600 par minute.
  - Par adresse IP sans jeton valide : 30 par minute.
- **Erreurs.** Toutes ont le corps commun d'Atoo (`code`, `message`,
  `traceId`…), le même que l'ancien backend : voir le contrat, « Codes
  d'erreur ». Une erreur interne ne renvoie jamais de détail technique.
- **Trace.** L'en-tête `X-Trace-Id` est repris s'il est sûr (sinon un
  identifiant neuf est créé), renvoyé dans chaque réponse et écrit dans chaque
  ligne de journal de la requête. Pour retrouver une erreur signalée, chercher
  son `traceId` dans les journaux.
- **Métriques** (OpenTelemetry). Elles ne sont exportées que si
  `OTEL_EXPORTER_OTLP_ENDPOINT` est défini, et aucune ne contient d'identifiant
  de personne. S'y ajoutent celles d'ASP.NET Core.
  - `atoo.billing.entries.recorded` (par type de ligne) ;
  - `atoo.billing.invoices.issued` ;
  - `atoo.billing.credit_notes.issued` ;
  - `atoo.billing.messages` (par type et résultat : `processed`, `duplicate`,
    `ignored`, `rejected`, `retried`) ;
  - `atoo.billing.messages.published` (par type et résultat : `published`,
    `failed`) ;
  - `atoo.billing.tokens.rejected`.
- **Messages en attente d'envoi.** Un message qui ne part pas (RabbitMQ
  arrêté, aucune file liée) reste dans `outbox_events` avec son motif
  (`last_error`) et est réessayé après 2 s, 4 s, 8 s… jusqu'à 5 minutes.
  Pour voir ce qui attend :
  `SELECT type, attempts, last_error, created_at FROM outbox_events WHERE published_at IS NULL;`
- **Routes internes.** `/api/v1/internal/**` n'est **jamais** publié par la
  passerelle : seuls les autres services, sur le réseau interne, l'appellent.
  Le jeton de compte de service protège déjà ces routes ; la passerelle est une
  seconde barrière.

## Base de données

Le service a sa base, `billing`, sur le PostgreSQL commun, avec deux comptes :

- `billing_flyway` est propriétaire des tables : il sert **uniquement** aux
  migrations ;
- `billing_app` est le compte du service : il lit et écrit, mais ne peut ni
  créer ni supprimer une table. Une injection SQL ne pourrait donc pas changer
  le schéma.

Les tables :

- `folio` ;
- `folio_entry` ;
- `adjustment_request` ;
- `invoice` et `invoice_line` ;
- `document_sequence` ;
- `staff_access` : la copie locale des droits du personnel ;
- `early_movement` : paiements et remboursements arrivés avant la
  confirmation de leur réservation (salle d'attente, vidée à la confirmation) ;
- `early_cancellation` : réservations annulées avant leur confirmation, sans
  compte ni argent ;
- `processed_messages` : les messages déjà traités ;
- `outbox_events` : les messages à publier, écrits avec le document qu'ils
  annoncent ; gardés une semaine après leur envoi.

Aucune clé étrangère ne pointe vers une autre base : hôtels, voyageurs,
employés et réservations sont désignés par leurs identifiants publics.

La base garantit elle-même :

- **Le sens des montants.** Un paiement est négatif ; un service ou un
  remboursement est positif ; un séjour ou une correction n'est jamais nul.
  Les montants sont plafonnés.
- **Jamais deux fois le même mouvement.** La « clé d'origine » est unique :
  `payment:{id}`, `refund:{id}`, `service:{id}`…
- **Une seule facture en cours par compte**, et des numéros uniques par hôtel.
- **Aucune écriture sur une version périmée.** Elle repose sur la colonne
  `xmin` et sur le numéro de révision du compte. Deux paiements écrits au
  même instant ne s'écrasent pas : la seconde est rejouée sur le compte à jour.
- **Une numérotation sans trou.** Le compteur de `document_sequence` avance
  dans la même transaction que la facture. Si l'émission échoue, le numéro
  n'est pas consommé.
- **Des droits jamais remontés dans le temps.** Une mise à jour de
  `staff_access` n'est appliquée que si sa révision est plus récente.

Pour ajouter une migration :

```powershell
dotnet ef migrations add <Nom> --project src/Atoo.Billing.Api --output-dir Persistence/Migrations
```

Relire le SQL produit avant de l'appliquer.

## Tests

```powershell
dotnet test
```

Docker doit tourner : les tests de bout en bout démarrent un vrai PostgreSQL 17
et un vrai RabbitMQ 4.1 (Testcontainers). Les jetons de test ont exactement le contenu de ceux du
Keycloak local (relevé sur de vrais jetons), signés avec une clé de test. Ils
couvrent :

- les règles du compte, des corrections et des factures ;
- le cloisonnement (voyageur, hôtel, ATOO, services) ;
- chaque route, appelée par chaque type de porteur ;
- les droits du personnel : en-tête d'hôtel, permission, propriétaire,
  retrait immédiat, révisions en retard ;
- les paiements et émissions simultanés ;
- les renvois (idempotence) ;
- les messages : doublons, ordre d'arrivée, traitements simultanés,
  contradictions, contenus piégés, et le câblage RabbitMQ (confirmation, file
  d'erreur, nouvel essai) ;
- les messages publiés : contenu du contrat, un seul par document, envoi
  réel sur `atoo.billing`, message sans destinataire gardé pour plus tard ;
- le PDF : qui peut le lire, facture, avoir, facture de plusieurs pages ;
- les jetons piégés : signature, algorithme (`none`, HS256 avec la clé
  publique), expiration, type, realm, appli, rôle, compte de service.

**Vérifier avec l'infra commune.** Les tests ne parlent pas au vrai Keycloak.
Après un changement de l'identité, lancer le service comme plus haut et
appeler `/api/v1/billing/session` avec un jeton de chaque rôle (`jeton …`) :
la réponse dit pour qui le service vous prend (`kind`, `subject`, `service`).

## Configuration

| Clé (variable d'environnement) | Rôle |
| --- | --- |
| `ConnectionStrings__Billing` | Base PostgreSQL, compte `billing_app`. Obligatoire, jamais dans un fichier. |
| `Atoo__Keycloak__BusinessIssuer` | Adresse du realm du personnel et des services (`…/realms/business`), sans `/` final. Obligatoire. |
| `Atoo__Keycloak__ClientIssuer` | Adresse du realm des voyageurs (`…/realms/client`). Obligatoire, différente de la précédente. |
| `Atoo__Keycloak__RequireHttpsMetadata` | `true` (défaut) : realms en HTTPS seulement, sinon le service refuse de démarrer. `false` en local uniquement. |
| `Atoo__Keycloak__StaffApplications__0` | Appli du personnel acceptée (`atoo-business`). |
| `Atoo__Keycloak__GuestApplications__0` | Appli des voyageurs acceptée (`atoo-mobile`). |
| `Atoo__Keycloak__Services__<client>__0` | Droit d'un service appelant : `charges` ou `read`. Par défaut : `sejour-service` → `charges`, `hebergement-service` → `read`. |
| `Atoo__Cors__AllowedOrigins__0` | Origine web autorisée (Atoo Business). Liste vide : aucun navigateur. |
| `RabbitMq__Host`, `RabbitMq__Port` (5672), `RabbitMq__VirtualHost` | Le RabbitMQ commun. Obligatoires. |
| `RabbitMq__UserName` (`billing`), `RabbitMq__Password` | Compte du service. Mot de passe obligatoire, secret, jamais dans un fichier. |
| `RabbitMq__Prefetch` | Messages en cours par file, de 10 à 50 (défaut 20). |
| `RabbitMq__Enabled` | `false` : aucune file lue (tests seulement). |
| `Atoo__RateLimit__PermitsPerMinute`, `__Burst`, `__AnonymousPermitsPerMinute`, `__InternalPermitsPerMinute` | Limite de requêtes. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Collecteur de métriques. Absent : rien n'est exporté. |

Une configuration incomplète ou incohérente empêche le démarrage. Le message
est clair et ne contient jamais la valeur d'un secret.

## Sécurité

**Les jetons.** Ils sont émis par Keycloak et vérifiés avec les clés publiques
du realm (lues à son adresse, puis gardées en cache) :

- RS256 uniquement (ni `none`, ni HMAC) ;
- émetteur vérifié : chaque realm a sa vérification ;
- expiration obligatoire, avec 30 s de tolérance ;
- jeton d'accès seulement (`typ` = `Bearer`), jamais d'identité ni de
  rafraîchissement ;
- `sub` au format UUID ;
- l'appli qui a demandé le jeton (`azp`) et le rôle doivent correspondre :

| Qui | Realm | Appli (`azp`) | Condition |
| --- | --- | --- | --- |
| Voyageur | `client` | `atoo-mobile` | rôle `client` |
| Personnel | `business` | `atoo-business` | rôle `hotel-staff` |
| Service | `business` | un service listé | compte de service de ce client (`service-account-<client>`) |

Tout le reste est refusé, y compris le back-office ATOO. Le service est fermé
par défaut : toute route exige un jeton, sauf les sondes. Le jeton n'est jamais
accepté dans l'URL, et un refus n'explique pas ce qui cloche.

**Les droits du personnel.** Le jeton dit **qui** est l'employé ; la copie
locale des droits (`staff_access`) dit **ce qu'il peut faire, et où**.

- L'appli envoie l'hôtel dans l'en-tête `X-Establishment-Id`. Sans droits
  connus pour cette personne dans cet hôtel : 403. Un hôtel n'est donc jamais
  pris dans le jeton ni cru sur parole.
- `billing.collect` : voir les comptes, demander une correction, facturer,
  télécharger les PDF.
- `billing.adjust` : approuver les corrections et émettre les avoirs.
- Le propriétaire de l'hôtel a les deux.
- Un retrait de droits vaut tout de suite, même si le jeton est encore valide.

**Les appels entre services.** Chaque service présente le jeton de son compte
de service Keycloak (`client_credentials`).

- Chaque service n'a que son droit : Hébergement ne peut que lire le reste
  dû. Paiement n'a plus aucune route : un paiement ne peut être inscrit que
  par message.
- Un jeton de personne n'ouvre jamais une route interne, même celui d'un
  propriétaire. Un jeton de service n'ouvre jamais une route de personne.

**Les données.**

- Qui agit est lu dans le jeton, jamais dans l'URL ni dans le corps.
- Un séjour d'un autre voyageur ou d'un autre hôtel est « introuvable », jamais
  « interdit ».
- Le voyageur ne voit ni les références de paiement ni qui a approuvé une
  correction.
- Chaque message est vérifié avant de toucher au compte : identifiants,
  référence, dates, devise XOF, montants bornés, taille (64 Ko). Un message
  qui contredit le compte n'est jamais « arrangé » : il part en file d'erreur.
- Le corps d'un message n'est jamais écrit dans les journaux.
- E-mail et téléphone du voyageur ne sont gardés que pour accompagner
  l'annonce d'une facture ; aucune route ne les affiche.
- Les textes sont rendus tels quels : les applications les affichent comme du
  texte, jamais comme du HTML.

## Déploiement (VPS, environnement dev)

Sur la branche `dev`, le `Jenkinsfile` lance les tests, publie l'image
`ghcr.io/keyaviteam/atoo-facturation` (tags `dev` et `dev-<commit>`) puis
relance le service dans la plateforme d'atoo-infra
(`/docker/atoo/dev/platform`, service `facturation`, profil `dotnet`).

- **Migrations** : l'image contient un bundle EF (`/app/efbundle`). Le
  conteneur `facturation-migrations` le lance à chaque déploiement avec le compte
  `billing_flyway` ; le service ne démarre qu'après leur réussite et tourne
  avec `billing_app`. En local, `DevTools migrer` reste le moyen habituel.
- **Configuration** : les variables du service sont posées dans
  `atoo-infra/deploy/dev/compose.yaml` (secrets dans le `.env` du VPS).
- Mode d'emploi complet : `atoo-infra/docs/deploiement-dev.md`.
