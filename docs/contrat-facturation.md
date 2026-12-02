# Contrat du service Facturation

Préfixe de toutes les routes : `/api/v1/billing`. En local : `http://localhost:5082`.

## Conventions

- **Montants** : des entiers, en FCFA (XOF). Jamais de décimales.
- **Signe des montants** : positif quand le voyageur doit, négatif quand il a
  payé. Un paiement de 45 000 s'écrit donc `-45000` dans le compte.
- **Reste dû** : `balanceDue = totalCharges - totalPaid`.
  - `totalCharges` additionne le séjour, les services et les corrections.
  - `totalPaid` additionne les paiements moins les remboursements.
- **Énumérations** : en majuscules (`PAYMENT`, `INVOICED`, `MOBILE_MONEY`).
- **Dates** : `checkIn` et `checkOut` au format `2026-12-03` ; les instants au
  format ISO 8601 avec fuseau.
- **Référence de réservation** : lettres, chiffres, `-` et `_`, 64 caractères
  au plus. La casse est ignorée : `atoo-1` et `ATOO-1` désignent le même compte.
- **Erreurs** : format ProblemDetails (`application/problem+json`), avec un
  champ `code` stable. L'application choisit son message d'après `code`,
  jamais d'après `detail`.
- **Corps de requête** : 16 Ko au plus.

## Qui appelle quoi

| Appelant | Comment il prouve qui il est | Routes |
| --- | --- | --- |
| Voyageur (appli mobile) | Jeton `CLIENT` | `client/…` |
| Employé avec `billing.collect` | Jeton `EMPLOYEE` | `hotel/…` (lecture, caisse, demandes de correction, factures) |
| Gérant avec `billing.adjust`, ou propriétaire | Jeton `EMPLOYEE` | en plus : décisions, avoirs |
| Service Paiement | Clé de service, droit `payments` | `internal/…/payments`, `internal/…/refunds` |
| Services du séjour | Clé de service, droit `charges` | `internal/…/charges` |
| Réservation | Clé de service, droit `read` | `internal/…/balance` |

Le back-office ATOO n'a accès à rien.

Un séjour qui n'est pas au voyageur, ou pas à l'hôtel de l'employé, renvoie
404 `STAY_NOT_FOUND`, jamais 403. Cela ne révèle pas que la réservation existe.

## Le compte (folio)

```json
{
  "reference": "ATOO-2026-0042",
  "status": "OPEN",
  "currency": "XOF",
  "totalCharges": 162000,
  "totalPaid": 45000,
  "balanceDue": 117000,
  "guestName": "Awa Traoré",
  "stayFrom": "2026-12-03",
  "stayTo": "2026-12-06",
  "upToDate": true,
  "entries": [
    {
      "id": "…",
      "kind": "STAY",
      "amount": 150000,
      "description": "Séjour du 03/12/2026 au 06/12/2026",
      "channel": null,
      "method": null,
      "externalReference": null,
      "recordedBy": null,
      "createdAt": "…"
    },
    {
      "id": "…",
      "kind": "PAYMENT",
      "amount": -45000,
      "description": "Paiement en ligne (WAVE)",
      "channel": "ONLINE",
      "method": "WAVE",
      "externalReference": null,
      "recordedBy": null,
      "createdAt": "…"
    }
  ]
}
```

**Le statut du compte**

- `status` vaut `OPEN` (on peut y ajouter des lignes) ou `INVOICED` (une
  facture est en cours : le compte est figé).

**Le type de ligne (`kind`)**

- `STAY` : le séjour.
- `SERVICE` : un service livré.
- `PAYMENT` : un paiement.
- `REFUND` : un remboursement.
- `ADJUSTMENT` : une correction approuvée.

**Le paiement**

- `channel` vaut `ONLINE` (rapporté par Paiement) ou `COUNTER` (encaissé à la
  réception) ; il est `null` sur les lignes qui ne sont pas des paiements.
- `method` : au comptoir, `CASH`, `CARD`, `MOBILE_MONEY` ou `BANK_TRANSFER` ;
  en ligne, le nom du prestataire (`WAVE`, `ORANGE_MONEY`…).
- `externalReference` (numéro de reçu, de transaction) et `recordedBy`
  (l'employé qui a encaissé) : **toujours `null` pour le voyageur**.

**La fraîcheur (`upToDate`)**

`upToDate: false` veut dire que Réservation n'a pas répondu. Le compte affiché
est le dernier connu. L'application peut l'afficher avec un petit « peut ne
pas être à jour ».

**Le prix du séjour**

À chaque lecture, le prix est relu chez Réservation. S'il a changé (une nuit
de plus, une chambre différente) et que le compte est ouvert, une ligne
`STAY` d'écart est ajoutée. Son libellé se termine par « : changement de
prix ». Les lignes déjà écrites ne changent jamais.

## Routes du voyageur

Jeton `CLIENT`. Le séjour doit être à lui.

| Méthode | Route | Réponse |
| --- | --- | --- |
| GET | `client/stays/{reference}/folio` | 200 compte (vue voyageur) |
| GET | `client/stays/{reference}/invoice` | 200 facture en cours, ou **204** s'il n'y en a pas |
| POST | `client/stays/{reference}/invoice` | 201 facture émise, ou 200 si elle l'était déjà |

**Émettre sa facture (POST)**

Le corps est facultatif : `{ "payerName": "…", "payerTaxId": "…" }`.

- Sans `payerName`, la facture est au nom du voyageur.
- `payerTaxId` (numéro de compte contribuable d'une entreprise) est facultatif.

Conditions, dans l'ordre :

1. Le voyageur est parti. Sinon : 409 `STAY_NOT_DEPARTED`.
2. Il y a quelque chose à facturer. Sinon : 409 `NOTHING_TO_INVOICE`.
3. Tout est réglé. Sinon : 409 `BALANCE_NOT_SETTLED`.

Il faut aussi que Réservation réponde : la facture est toujours faite sur le
prix à jour. Sinon : 503 `RESERVATION_SERVICE_UNAVAILABLE`.

## Routes de l'hôtel

Jeton `EMPLOYEE` avec `billing.collect`, ou propriétaire. Le séjour doit être
de l'hôtel du jeton (`establishmentPublicId`).

| Méthode | Route | Corps | Réponse |
| --- | --- | --- | --- |
| GET | `hotel/stays/{reference}/folio` | — | 200 compte (vue hôtel) |
| POST | `hotel/stays/{reference}/payments` | `{ "method": "CASH", "amount": 117000, "reference": "Reçu 0042" }` + en-tête `Idempotency-Key` | 201 compte, ou 200 si renvoi |
| GET | `hotel/stays/{reference}/adjustments` | — | 200 demandes de correction du séjour |
| POST | `hotel/stays/{reference}/adjustments` | `{ "amount": -7000, "reason": "Climatisation en panne" }` | 201 demande (`PENDING`) |
| POST | `hotel/stays/{reference}/invoice` | `{ "payerName"?: "…", "payerTaxId"?: "…" }` | 201 facture, ou 200 si elle existait |
| GET | `hotel/invoices` | — | 200 les 500 dernières factures de l'hôtel (résumé) |
| GET | `hotel/invoices/{id}` | — | 200 facture complète |

**Encaissement au comptoir**

- L'en-tête `Idempotency-Key` est **obligatoire** : un UUID neuf par
  encaissement, renvoyé tel quel si l'application réessaie (réseau coupé,
  double appui). Sans lui : 400 `IDEMPOTENCY_KEY_REQUIRED`.
  - Même clé, même montant : 200, rien n'est ajouté.
  - Même clé, autre montant : 409 `IDEMPOTENCY_CONFLICT`.
- `method` vaut `CASH`, `CARD`, `MOBILE_MONEY` ou `BANK_TRANSFER`.
- `reference` (numéro de reçu, de transaction) est facultatif, 100 caractères
  au plus.
- Le montant ne peut pas dépasser le reste dû. Sinon : 409
  `AMOUNT_EXCEEDS_BALANCE`. C'est un garde-fou contre la faute de frappe ;
  pour rendre la monnaie, on encaisse le reste dû.
- Le compte doit être ouvert. Sinon : 409 `FOLIO_CLOSED`.

**Demande de correction**

- `amount` est non nul : négatif pour une remise, positif pour un ajout
  (casse, minibar oublié).
- `reason` est obligatoire, 255 caractères au plus.
- Le compte ne bouge pas tant qu'un gérant n'a pas décidé.

**Facture émise par l'hôtel**

Mêmes conditions que pour le voyageur, sauf qu'**il n'est pas nécessaire
d'attendre le départ** : la réception facture souvent au moment du départ.

## Routes du gérant

Jeton `EMPLOYEE` avec `billing.adjust`, ou propriétaire.

| Méthode | Route | Corps | Réponse |
| --- | --- | --- | --- |
| GET | `hotel/adjustments` | — | 200 demandes en attente de l'hôtel (200 au plus, les plus anciennes d'abord) |
| POST | `hotel/adjustments/{id}/decision` | `{ "approved": true, "note": "Accordé" }` | 200 demande décidée |
| POST | `hotel/invoices/{id}/credit-note` | `{ "reason": "Facture à établir au nom d'Awa" }` | 200 facture annulée, avec son avoir |

**Décision sur une correction**

- Celui qui a demandé ne peut pas approuver. Sinon : 403
  `SELF_APPROVAL_FORBIDDEN`. Un gérant qui demande lui-même une correction a
  donc besoin d'un second gérant.
- Une demande déjà décidée renvoie 409 `ADJUSTMENT_ALREADY_DECIDED`.
- Le compte doit être ouvert pour approuver. Sinon : 409 `FOLIO_CLOSED` ;
  dans ce cas, émettre d'abord un avoir.
- `note` est facultative.

**Avoir**

- Le motif est obligatoire.
- L'avoir prend le numéro suivant de l'hôtel (`AV-000001`…).
- La facture passe à `CANCELLED` et le compte redevient `OPEN`. Une nouvelle
  facture prendra un **nouveau** numéro : un numéro n'est jamais réutilisé.
- Une facture déjà annulée renvoie 409 `INVOICE_ALREADY_CANCELLED`.

## La facture

```json
{
  "id": "…",
  "number": "F-000001",
  "status": "ISSUED",
  "reference": "ATOO-2026-0042",
  "payerName": "Société Ivoirienne de Démonstration",
  "payerTaxId": null,
  "guestName": "Awa Traoré",
  "establishmentName": "Hôtel Ivoire Lagune",
  "stayFrom": "2026-12-03",
  "stayTo": "2026-12-06",
  "currency": "XOF",
  "totalCharges": 155000,
  "totalPaid": 155000,
  "issuedAt": "…",
  "issuedBy": "…",
  "creditNote": null,
  "lines": [
    { "position": 1, "kind": "STAY", "description": "Séjour du 03/12/2026 au 06/12/2026", "amount": 150000, "date": "…" }
  ]
}
```

- `status` vaut `ISSUED` ou `CANCELLED`. Quand la facture est annulée,
  `creditNote` vaut `{ "number": "AV-000001", "issuedAt": "…", "reason": "…" }`.
- `issuedBy` : `null` pour le voyageur.
- Les lignes sont **toutes** celles du compte, paiements compris, dans l'ordre
  du compte. Le PDF peut afficher les prestations, puis les paiements, puis le
  « Net à payer : 0 FCFA ».
- La facture contient tout ce qu'il faut pour le PDF : il n'y a rien d'autre à
  demander.

Le résumé (`hotel/invoices`) contient `id`, `number`, `status`, `reference`,
`payerName`, `totalCharges`, `issuedAt` et `creditNoteNumber`.

## Routes internes (entre services)

Elles ne passent **jamais** par le reverse proxy public. L'appelant présente
l'en-tête `X-Atoo-Service-Key`. Sans clé, ou avec une clé inconnue : 401. Une
clé sans le bon droit : 403.

| Méthode | Route | Droit | Corps |
| --- | --- | --- | --- |
| POST | `internal/stays/{reference}/payments` | `payments` | `{ "paymentId": "uuid", "provider": "WAVE", "amount": 45000 }` |
| POST | `internal/stays/{reference}/refunds` | `payments` | `{ "refundId": "uuid", "provider": "WAVE", "amount": 10000 }` |
| POST | `internal/stays/{reference}/charges` | `charges` | `{ "sourceId": "uuid", "description": "Dîner en chambre", "amount": 12000 }` |
| GET | `internal/stays/{reference}/balance` | `read` | — |

**Ce qui vaut pour toutes ces routes**

- Le montant est **toujours positif** : c'est le type de route qui donne le
  sens.
- **Idempotence** : `paymentId`, `refundId` et `sourceId` identifient le
  mouvement chez l'appelant. Un renvoi avec le même identifiant et le même
  montant répond 200 sans rien ajouter. Avec un autre montant : 409
  `IDEMPOTENCY_CONFLICT`. L'appelant peut donc réessayer sans risque après une
  coupure.
- `provider` : majuscules, chiffres et `_`, de 2 à 30 caractères (`WAVE`,
  `ORANGE_MONEY`, `MTN_MOMO`).

**Ce qui est propre à chaque route**

- Un **paiement en ligne** est accepté même si le compte est facturé ou si le
  voyageur paie trop : l'argent est déjà encaissé, le compte doit le refléter.
  Un trop-perçu apparaît comme un reste dû négatif ; l'hôtel le rembourse (via
  Paiement), et le remboursement revient ici.
- Un **service** est refusé si le compte est facturé (409 `FOLIO_CLOSED`).
  Services du séjour doit alors garder le service et le signaler à la
  réception, qui émet un avoir.

**Les réponses**

Pour `payments`, `refunds` et `charges` : 201 (ou 200 si renvoi) avec

```json
{ "entryId": "…", "reference": "…", "status": "OPEN", "totalCharges": 162000, "totalPaid": 45000, "balanceDue": 117000 }
```

Pour `balance` : 200 avec

```json
{ "reference": "…", "status": "OPEN", "totalCharges": 162000, "totalPaid": 45000, "balanceDue": 117000, "upToDate": true }
```

## Ce que la facturation demande à Réservation

`GET {ReservationService:BaseUrl}/api/v1/internal/reservations/{reference}`,
avec l'en-tête `X-Atoo-Service-Key`. Voir [notes-equipes/reservation.md](notes-equipes/reservation.md).

## Codes d'erreur

| HTTP | `code` | Quand |
| --- | --- | --- |
| 400 | `INVALID_REQUEST` | Corps illisible, référence ou identifiant mal formé |
| 400 | `INVALID_AMOUNT` | Montant absent, nul, du mauvais signe ou au-delà de 1 000 000 000 |
| 400 | `INVALID_METHOD` | Moyen de paiement ou prestataire inconnu |
| 400 | `REASON_REQUIRED` | Motif absent (correction, avoir) |
| 400 | `TEXT_TOO_LONG` | Libellé 120, motif 255, payeur 200, n° contribuable 50, référence 100 caractères au plus |
| 400 | `IDEMPOTENCY_KEY_REQUIRED` | Encaissement sans `Idempotency-Key` (UUID) |
| 401 | — | Jeton ou clé de service absent ou invalide |
| 403 | — | Permission manquante |
| 403 | `SELF_APPROVAL_FORBIDDEN` | Approuver sa propre demande |
| 404 | `STAY_NOT_FOUND` | Réservation inconnue, ou pas à vous |
| 404 | `ADJUSTMENT_NOT_FOUND` | Demande inconnue, ou d'un autre hôtel |
| 404 | `INVOICE_NOT_FOUND` | Facture inconnue, ou d'un autre hôtel |
| 409 | `FOLIO_CLOSED` | Compte facturé : émettre un avoir d'abord |
| 409 | `AMOUNT_EXCEEDS_BALANCE` | Encaissement supérieur au reste dû |
| 409 | `BALANCE_NOT_SETTLED` | Facture demandée alors qu'il reste quelque chose à payer (ou un trop-perçu) |
| 409 | `NOTHING_TO_INVOICE` | Rien à facturer |
| 409 | `STAY_NOT_DEPARTED` | Le voyageur demande sa facture avant son départ |
| 409 | `ADJUSTMENT_ALREADY_DECIDED` | Demande déjà approuvée ou refusée |
| 409 | `INVOICE_ALREADY_CANCELLED` | Avoir déjà émis |
| 409 | `IDEMPOTENCY_CONFLICT` | Même clé, autre montant |
| 409 | `CONCURRENT_UPDATE` | Trop d'écritures simultanées sur le même compte ; réessayer |
| 429 | `TOO_MANY_REQUESTS` | Limite atteinte ; voir `Retry-After` |
| 503 | `RESERVATION_SERVICE_UNAVAILABLE` | Réservation ne répond pas et l'opération a besoin d'une réponse à jour |
