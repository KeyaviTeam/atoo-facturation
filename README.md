# Atoo — service Facturation

Microservice C# (.NET 10) qui tient **le compte de chaque séjour** : ce que le
séjour coûte, ce qui a été payé, ce qui reste dû. Il émet les **factures** et
les **avoirs** de l'hôtel.

- **Un compte (folio) par réservation.** Il s'ouvre tout seul la première fois
  qu'on le consulte, au prix du séjour lu chez Réservation. Chaque mouvement
  est une ligne :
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
- **Pas de calcul de taxes** pour l'instant. Le **PDF** est fabriqué par
  l'application à partir de la facture figée : ce service ne dessine rien.
- **Ce service ne touche pas l'argent.**
  - Le service **Paiement** encaisse en ligne et rapporte ici chaque paiement
    et chaque remboursement.
  - La réception note ici ce qu'elle encaisse au comptoir.
  - **Services du séjour** rapporte ici les services livrés.
  - **Réservation** lit ici le reste dû.

Contrat complet : [docs/contrat-facturation.md](docs/contrat-facturation.md).
Ce qu'il faut aux autres équipes : [docs/notes-equipes/](docs/notes-equipes/README.md).

## État

| Partie | État |
| --- | --- |
| Compte du séjour : lecture (voyageur, hôtel), synchronisation du prix avec Réservation | fait, testé |
| Encaissement au comptoir (espèces, carte, mobile money, virement), sans double compte | fait, testé |
| Paiements, remboursements et services rapportés par les autres services | fait, testé |
| Corrections demandées par la réception, approuvées par un gérant | fait, testé |
| Factures numérotées sans trou, avoirs, réouverture du compte | fait, testé |
| Sondes, limite de requêtes, métriques | fait, testé |
| Point d'accès interne chez Réservation (`/api/v1/internal/reservations/{reference}`) | **en attente** de l'équipe Réservation |
| Taxes (TVA, taxe de séjour) | **plus tard**, à définir avec les hôtels |

## Lancer en local

```powershell
# Base locale (PostgreSQL 17 dans Docker, port 5435).
docker compose up -d

# Créer ou mettre à jour les tables.
dotnet tool restore
dotnet ef database update --project src/Atoo.Billing.Api --connection "Host=localhost;Port=5435;Database=atoo_billing;Username=atoo_billing;Password=local-uniquement"

# Une seule fois : les secrets de développement (jamais affichés).
dotnet run --project tools/Atoo.Billing.DevTools -- secrets

dotnet run --project src/Atoo.Billing.Api
# → http://localhost:5082/health/live
```

Ce service a **son propre** coffre de secrets locaux. Pour le brancher sur le
backend Spring local, remplacez le secret JWT par celui de Spring :

```powershell
dotnet user-secrets set "Atoo:Jwt:Secret" "<le JWT_SECRET de Spring>" --project src/Atoo.Billing.Api
```

## Tester en local sans Spring

`tools/Atoo.Billing.DevTools` joue le rôle des services Auth, Réservation,
Paiement et Services du séjour sur le poste du développeur. C'est un **outil de
développement uniquement** : le service ne le référence pas et il n'est pas
copié dans l'image Docker (des tests le vérifient).

```powershell
# Une seule fois : secret JWT, clé vers Réservation, clés des services appelants.
dotnet run --project tools/Atoo.Billing.DevTools -- secrets

# Terminal 1 : le faux service Réservation (127.0.0.1:8091 seulement).
dotnet run --project tools/Atoo.Billing.DevTools -- reservation

# Terminal 2 : le service, branché sur ce faux service Réservation.
dotnet run --project src/Atoo.Billing.Api --launch-profile sans-spring

# Terminal 3 : le scénario complet, étape par étape (rejouable).
dotnet run --project tools/Atoo.Billing.DevTools -- demo
```

Chaque démo crée un séjour neuf (`DEMO-RUN-…`) et y déroule ceci :

1. le compte s'ouvre ;
2. Paiement rapporte un acompte Wave, puis le renvoie par erreur : il n'est
   compté qu'une fois ;
3. Services du séjour rapporte un dîner ;
4. une faute de frappe à la caisse est refusée ;
5. la réception demande une remise et la gérante l'approuve ;
6. le solde est encaissé en espèces une seule fois, malgré un renvoi ;
7. le voyageur, pas encore parti, ne peut pas s'émettre la facture ;
8. la réception émet la facture `F-000001` ;
9. la gérante émet l'avoir `AV-000001`, puis la facture `F-000002` est émise ;
10. le cloisonnement est contrôlé.

Pour obtenir un jeton valable 8 h (Postman, Bruno, une appli en cours) :

```powershell
dotnet run --project tools/Atoo.Billing.DevTools -- jeton receptionniste
```

| Rôle | Qui | Peut |
| --- | --- | --- |
| `voyageur` | Awa Traoré | `DEMO-SEJOUR` (arrivée, 150 000), `DEMO-PARTI` (partie, 80 000) |
| `voyageur2` | Jean Kouadio | `DEMO-AUTRE` |
| `receptionniste` | Koffi | voir les comptes, encaisser, demander une correction, facturer (`billing.collect`) |
| `gerant` | Mme Bamba (propriétaire) | tout, y compris approuver et émettre un avoir |
| `menage` | service d'étage | **rien ici** (pas de permission de facturation) |
| `agent` | support ATOO | **rien ici** |

Les identifiants (hôtel, personnes) sont les mêmes que dans les outils de
Communication et de Services du séjour.

## Exploitation

- **Sondes.** Ce sont les seules routes sans jeton.
  - `/health/live` : le processus répond (aucune dépendance vérifiée).
  - `/health/ready` : la base répond ; 503 sinon.
- **Limite de requêtes.** Au-delà, la réponse est 429 `TOO_MANY_REQUESTS` avec
  `Retry-After`.
  - Par compte vérifié : 120 par minute, avec une rafale de 60.
  - Par adresse IP sans jeton valide : 30 par minute.
  - Routes internes : 600 par minute et par machine appelante.
- **Métriques** (OpenTelemetry). Elles ne sont exportées que si
  `OTEL_EXPORTER_OTLP_ENDPOINT` est défini, et aucune ne contient d'identifiant
  de personne. S'y ajoutent celles d'ASP.NET Core.
  - `atoo.billing.entries.recorded` (par type de ligne) ;
  - `atoo.billing.invoices.issued` ;
  - `atoo.billing.credit_notes.issued` ;
  - `atoo.reservation_service.failures` ;
  - `atoo.billing.service_key.rejected`.
- **Routes internes.** `/api/v1/billing/internal/**` ne doit **jamais** être
  exposé par le reverse proxy public : seuls les autres services, sur le
  réseau interne, l'appellent. La clé de service protège déjà ces routes ; le
  proxy est une seconde barrière.

## Base de données

Le service a cinq tables, à lui seul :

- `folio` ;
- `folio_entry` ;
- `adjustment_request` ;
- `invoice` et `invoice_line` ;
- `document_sequence`.

Aucune clé étrangère ne pointe vers une autre base : hôtels, voyageurs,
employés et réservations sont désignés par leurs identifiants publics.

La base garantit elle-même :

- **Le sens des montants.** Un paiement est négatif ; un service ou un
  remboursement est positif ; un séjour ou une correction n'est jamais nul.
  Les montants sont plafonnés.
- **Jamais deux fois le même mouvement.** La « clé d'origine » est unique :
  `payment:{id}`, `service:{id}`, `counter:{clé d'idempotence}`…
- **Une seule facture en cours par compte**, et des numéros uniques par hôtel.
- **Aucune écriture sur une version périmée.** Elle repose sur la colonne
  `xmin` et sur le numéro de révision du compte. Deux caisses qui encaissent au
  même instant ne s'écrasent pas : la seconde est rejouée sur le compte à jour.
- **Une numérotation sans trou.** Le compteur de `document_sequence` avance
  dans la même transaction que la facture. Si l'émission échoue, le numéro
  n'est pas consommé.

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
(Testcontainers). Ils couvrent :

- les règles du compte, des corrections et des factures ;
- le cloisonnement (voyageur, hôtel, ATOO, services) ;
- chaque route, appelée par chaque type de porteur ;
- les encaissements et émissions simultanés ;
- les renvois (idempotence) ;
- la panne de Réservation ;
- les réponses piégées de Réservation ;
- les clés de service et les jetons piégés (signature, algorithme,
  expiration, type).

## Configuration

| Clé (variable d'environnement) | Rôle |
| --- | --- |
| `ConnectionStrings__Billing` | Base PostgreSQL. Obligatoire. |
| `Atoo__Jwt__Secret` | Secret HS256 partagé avec Spring, 32 octets minimum. Obligatoire, jamais dans un fichier. |
| `Atoo__Jwt__Issuer` | Émetteur attendu (`atoo-backend`). |
| `Atoo__Jwt__BackofficeMfaRequired` | Exiger le second facteur des agents ATOO, comme Spring. |
| `Atoo__Cors__AllowedOrigins__0` | Origine web autorisée (Atoo Business). Liste vide : aucun navigateur. |
| `Atoo__InternalCallers__Callers__0__Name` | Nom d'un service appelant (`payment`, `stay-services`, `reservation`). |
| `Atoo__InternalCallers__Callers__0__KeySha256` | **Empreinte** SHA-256 (hexadécimal) de sa clé, jamais la clé elle-même. |
| `Atoo__InternalCallers__Callers__0__Scopes__0` | Ce qu'il peut faire : `payments`, `charges` ou `read`. |
| `ReservationService__BaseUrl` | Adresse interne du service Réservation. Obligatoire. |
| `ReservationService__StayPath` | Chemin de lecture d'une réservation (`{reference}`). |
| `ReservationService__ServiceKey` | Clé présentée à Réservation, 32 caractères minimum. Obligatoire, secret. |
| `ReservationService__DepartedStatuses__0` | Statut « départ enregistré » (défaut `CHECKED_OUT`). |
| `ReservationService__TimeoutSeconds` | Délai d'attente, de 1 à 30 s (défaut 5). |
| `Atoo__RateLimit__PermitsPerMinute`, `__Burst`, `__AnonymousPermitsPerMinute`, `__InternalPermitsPerMinute` | Limite de requêtes. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Collecteur de métriques. Absent : rien n'est exporté. |

Une configuration incomplète empêche le démarrage. Le message est
clair et ne contient jamais la valeur d'un secret.

Pour calculer l'empreinte d'une clé (PowerShell), sans qu'elle soit écrite
dans l'historique :

```powershell
$cle = Read-Host -AsSecureString "Clé du service"
$texte = [Runtime.InteropServices.Marshal]::PtrToStringUni([Runtime.InteropServices.Marshal]::SecureStringToBSTR($cle))
[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($texte))).ToLower()
```

## Sécurité

**Les jetons des personnes.** Ce service suit les mêmes règles que les
services Communication et Services du séjour, alignées sur
`JwtService.parseAny` de Spring :

- HS256 uniquement ;
- émetteur vérifié ;
- expiration obligatoire, avec 30 s de tolérance ;
- jeton d'accès seulement ;
- `principalType` connu ;
- `sub` au format UUID.

Le service est fermé par défaut : toute route exige un jeton, sauf les sondes.
Le jeton n'est jamais accepté dans l'URL.

**Les permissions.**

- `billing.collect` : voir les comptes, encaisser, demander une correction,
  facturer.
- `billing.adjust` : approuver les corrections et émettre les avoirs.
- Le propriétaire de l'hôtel a les deux.
- Le back-office ATOO n'a accès à rien.

**Les clés de service.** Elles servent aux appels entre services.

- La clé passe dans l'en-tête `X-Atoo-Service-Key`. Le service n'en garde que
  l'empreinte et la compare en temps constant.
- Chaque appelant n'a que son droit : la clé de Services du séjour ne peut pas
  rapporter un paiement.
- Un jeton de personne n'ouvre jamais une route interne, même celui d'un
  propriétaire. Une clé de service n'ouvre jamais une route de personne.

**Les données.**

- Qui agit est lu dans le jeton, jamais dans l'URL ni dans le corps.
- Un séjour d'un autre voyageur ou d'un autre hôtel est « introuvable », jamais
  « interdit ».
- Le voyageur ne voit ni les références de paiement ni l'employé qui a
  encaissé.
- Ce que Réservation renvoie est vérifié avant usage : référence, identifiants,
  dates, devise XOF, montant borné.
- Les textes sont rendus tels quels : les applications les affichent comme du
  texte, jamais comme du HTML.
