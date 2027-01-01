# Contrat du service Facturation

Préfixe de toutes les routes : `/api/v1/billing`. En local : `http://localhost:5082`.

> **En cours de réalignement** sur l'architecture commune (étape 1). Déjà fait :
> jetons Keycloak, en-tête `X-Establishment-Id` pour le personnel, routes
> internes sous `/api/v1/internal/billing`, corps d'erreur commun,
> `X-Trace-Id`, séjours, paiements et remboursements reçus par messages
> RabbitMQ, plus d'encaissement ici (la caisse passe par Paiement), factures
> et avoirs annoncés par `invoice.generated` et servis en PDF. Voir le README.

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
- **Erreurs** : le corps commun à tous les services d'Atoo et à l'ancien
  backend (voir « Codes d'erreur »). L'application réagit d'après `code` ;
  `message` s'affiche tel quel, en français, et ne s'analyse jamais.
- **Trace** : l'en-tête `X-Trace-Id` est repris s'il est fourni (lettres,
  chiffres, `. _ : -`, 64 caractères au plus), sinon créé. Il revient dans
  chaque réponse et dans chaque corps d'erreur : c'est lui qu'un ticket de
  support doit citer.
- **Corps de requête** : 16 Ko au plus.
- **Navigateur (CORS)** : seules les origines configurées sont admises. En-têtes
  permis : `Authorization`, `Content-Type`, `X-Establishment-Id`,
  `X-Trace-Id`. En-têtes lisibles par l'appli : `X-Trace-Id`, `Retry-After`,
  `Content-Disposition` (nom du PDF).

## Qui appelle quoi

| Appelant | Comment il prouve qui il est | Routes |
| --- | --- | --- |
| Voyageur (appli mobile) | Jeton `CLIENT` | `client/…` |
| Employé avec `billing.collect` | Jeton `EMPLOYEE` | `hotel/…` (lecture, caisse, demandes de correction, factures) |
| Gérant avec `billing.adjust`, ou propriétaire | Jeton `EMPLOYEE` | en plus : décisions, avoirs |
| Voyageur, ou employé avec `billing.collect` | Jeton `CLIENT` ou `EMPLOYEE` | `documents/{id}/pdf` |
| Services du séjour | Jeton de compte de service, droit `charges` | `internal/…/charges` |
| Hébergement | Jeton de compte de service, droit `read` | `internal/…/balance` |

Paiement n'appelle plus aucune route : paiements et remboursements arrivent
par messages (voir « Messages reçus »).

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
  "stayStatus": "CHECKED_IN",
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
  ],
  "pendingCash": null
}
```

**Espèces annoncées (`pendingCash`)**

`null`, ou `{ "id": "…", "amount": 10000, "announcedAt": "…" }` quand le
voyageur a annoncé des espèces que la réception n'a pas encore confirmées.
Elles ne comptent pas dans `totalPaid` ni dans `balanceDue`.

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

- `channel` vaut `ONLINE` (payé dans l'appli) ou `COUNTER` (encaissé à la
  réception) ; il est `null` sur les lignes qui ne sont pas des paiements.
  Les deux sont rapportés par le service Paiement (message `payment.succeeded`).
- `method` : au comptoir, `CASH`, `CARD`, `MOBILE_MONEY` ou `BANK_TRANSFER` ;
  en ligne, le nom du prestataire (`WAVE`, `ORANGE_MONEY`…).
- `externalReference` (numéro de reçu, de transaction) et `recordedBy`
  (le gérant qui a approuvé une correction) : **toujours `null` pour le
  voyageur**. Un paiement n'a pas de `recordedBy` : le message de Paiement ne
  dit pas quel employé a encaissé.

**Où en est le séjour (`stayStatus`)**

`CONFIRMED` (réservation confirmée), `CHECKED_IN` (arrivé), `CHECKED_OUT`
(parti) ou `CANCELLED` (annulé). Il suit les messages d'Hébergement.

**Le prix du séjour**

Il est fixé par `reservation.confirmed` : c'est la ligne `STAY` d'ouverture.
Aucun message ne le modifie ensuite. À l'annulation, une seconde ligne `STAY`
(« Annulation : frais retenus (…) » ou « Annulation sans frais ») ramène le
prix à ce que l'hôtel garde. Les lignes déjà écrites ne changent jamais.

Le compte n'existe qu'une fois la réservation confirmée : avant, toutes les
routes répondent 404 `STAY_NOT_FOUND`.

## Routes du voyageur

Jeton `CLIENT`. Le séjour doit être à lui.

| Méthode | Route | Réponse |
| --- | --- | --- |
| GET | `client/stays/{reference}/folio` | 200 compte (vue voyageur) |
| GET | `client/stays/{reference}/invoice` | 200 facture en cours, ou **204** s'il n'y en a pas |
| POST | `client/stays/{reference}/invoice` | 201 facture émise, ou 200 si elle l'était déjà |
| POST | `client/stays/{reference}/settlements` | 200 compte à jour (vue voyageur) |

**Régler le reste (POST settlements)**

Corps : `{ "method": "WAVE" }` ou `{ "method": "CASH" }`. Le montant est
toujours tout le reste dû (`balanceDue`) au moment de la demande.

Le reste dû a deux parts : `stayDue` (le séjour) et `servicesDue` (le reste).
Le séjour se paie en ligne par le service Paiement (solde de la réservation),
jamais ici : sinon Hébergement le réclamerait encore et refuserait le départ.
`servicesOnline` dit si les services peuvent se payer en ligne.

- `WAVE` : **simulé** tant qu'aucun agrégateur n'est branché. Accepté
  seulement si le service tourne avec `Billing:SimulatedOnlinePayments=true`
  (serveur de dev) ; sinon 409 `PAYMENT_METHOD_UNAVAILABLE`. Il faut que le
  séjour soit payé ; sinon 409 `STAY_NOT_PAID`. Le reste est
  réglé tout de suite par une ligne `PAYMENT` « Paiement en ligne (MOCK) »,
  `method: MOCK`. Des espèces annoncées en attente sont alors retirées.
- `CASH` : annonce des espèces remises à la réception. Le compte ne bouge
  pas : `pendingCash` apparaît, jusqu'à la décision de l'hôtel. Annoncer
  de nouveau renvoie la même annonce. Si le compte baisse autrement (Wave,
  encaissement, annulation), l'annonce suit le reste dû, et tombe à zéro.

Refus : 409 `NOTHING_DUE` (rien à payer), `FOLIO_CLOSED`, `STAY_CANCELLED` ;
400 `INVALID_REQUEST` (autre `method`).

**Émettre sa facture (POST)**

Le corps est facultatif : `{ "payerName": "…", "payerTaxId": "…" }`.

- Sans `payerName`, la facture est au nom du voyageur.
- `payerTaxId` (numéro de compte contribuable d'une entreprise) est facultatif.

Conditions, dans l'ordre :

1. Le voyageur est parti. Sinon : 409 `STAY_NOT_DEPARTED`.
2. Il y a quelque chose à facturer. Sinon : 409 `NOTHING_TO_INVOICE`.
3. Tout est réglé. Sinon : 409 `BALANCE_NOT_SETTLED`.

« Parti » veut dire que le message `stay.checked_out` a été reçu.

## Routes de l'hôtel

Jeton `EMPLOYEE` avec `billing.collect`, ou propriétaire. Le séjour doit être
de l'hôtel de l'en-tête `X-Establishment-Id`.

| Méthode | Route | Corps | Réponse |
| --- | --- | --- | --- |
| GET | `hotel/stays/{reference}/folio` | — | 200 compte (vue hôtel) |
| GET | `hotel/stays/{reference}/adjustments` | — | 200 demandes de correction du séjour |
| POST | `hotel/stays/{reference}/adjustments` | `{ "amount": -7000, "reason": "Climatisation en panne" }` | 201 demande (`PENDING`) |
| POST | `hotel/stays/{reference}/invoice` | `{ "payerName"?: "…", "payerTaxId"?: "…" }` | 201 facture, ou 200 si elle existait |
| GET | `hotel/settlements` | — | 200 espèces annoncées en attente (200 au plus, les plus anciennes d'abord) |
| POST | `hotel/settlements/{id}/decision` | `{ "received": true, "counterAmount"?: 80000 }` | 200 règlement décidé |
| GET | `hotel/services` | — | 200 services par séjour (200 séjours au plus) |
| POST | `hotel/stays/{reference}/services/payments` | `{ "paymentId": "…", "amount": 17000, "method": "CASH", "externalReference"?: "…" }` | 201 services du séjour à jour, ou 200 si déjà enregistré |
| GET | `hotel/invoices` | — | 200 les 500 dernières factures de l'hôtel (résumé) |
| GET | `hotel/invoices/{id}` | — | 200 facture complète |

**Encaissement du séjour au comptoir** : il n'y a pas de route ici. La réception
encaisse le prix du séjour via le service Paiement, qui annonce l'argent reçu par
`payment.succeeded` avec `channel: COUNTER` ; la ligne apparaît alors dans le
compte. L'ancienne route `POST hotel/stays/{reference}/payments` répond 404.

**Espèces annoncées**

Chaque élément : `id`, `reference`, `guestName`, `method` (`CASH`),
`amount`, `status`, `createdAt`, `decidedAt`, et le compte du séjour
(`totalCharges`, `totalPaid`, `balanceDue`). `received: true` inscrit une
ligne `PAYMENT` « Encaissement à la réception (Espèces) », `channel: COUNTER`,
`recordedBy` = l'employé ; `received: false` n'inscrit rien et le voyageur
peut régler à nouveau. Déjà décidé : 409 `SETTLEMENT_ALREADY_DECIDED` ;
règlement d'un autre hôtel : 404 `SETTLEMENT_NOT_FOUND`.

`counterAmount` : la part des espèces qui paie le séjour lui-même. Business
l'encaisse ensuite par le service Paiement, et elle arrive ici par
`payment.succeeded` : elle n'est donc pas inscrite par cette route, seul le
reste (les services) l'est. Sans cela, Hébergement ne saurait pas que le séjour
est payé. Négatif ou supérieur au montant annoncé : 400 `INVALID_AMOUNT`.

**Services à payer**

Hébergement ne connaît que le prix du séjour. Les services livrés (et les
corrections approuvées) n'existent que dans ce compte : Business les lit ici et
les ajoute à ce qu'il réclame au client.

- Chaque séjour : `reference`, `guestName`, `due` (à encaisser pour les
  services), `lines` (`id`, `kind` = `SERVICE` ou `ADJUSTMENT`, `description`,
  `amount`, `due`, `createdAt`) et `payments` (`id`, `amount` positif, `method`,
  `externalReference`, `paidAt`). La somme des `due` des lignes vaut le `due` du
  séjour ; un paiement partiel solde les lignes les plus anciennes d'abord.
- `due` ne contient jamais le prix du séjour, et ne dépasse jamais le reste dû
  du compte.
- La liste contient les séjours en cours qui ont au moins un service, les départs
  depuis moins de 24 heures, et les départs non réglés depuis moins de 30 jours.
  Les séjours annulés n'y sont pas.

**Encaisser des services** inscrit une ligne `PAYMENT`, `channel: COUNTER`,
`recordedBy` = l'employé. `paymentId` est un UUID choisi par l'appli : le même
envoi répété rend la même ligne (200), avec un autre montant 409
`IDEMPOTENCY_CONFLICT`. `externalReference` est obligatoire pour `MOBILE_MONEY`
et `BANK_TRANSFER`. Plus que le reste des services : 400 `INVALID_AMOUNT`. Rien à
payer : 409 `NOTHING_DUE`. Des espèces annoncées dans l'appli suivent le reste dû.

Le prix du séjour ne s'encaisse jamais par cette route : Hébergement ne le
saurait pas et refuserait le départ.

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
  "pdfPath": "/api/v1/billing/documents/0193a1c2-…/pdf",
  "creditNote": null,
  "lines": [
    { "position": 1, "kind": "STAY", "description": "Séjour du 03/12/2026 au 06/12/2026", "amount": 150000, "date": "…" }
  ]
}
```

- `status` vaut `ISSUED` ou `CANCELLED`. Quand la facture est annulée,
  `creditNote` vaut `{ "number": "AV-000001", "issuedAt": "…", "reason": "…", "pdfPath": "…" }`.
- `pdfPath` : le PDF de la facture ; `creditNote.pdfPath` : celui de l'avoir
  (voir « Le PDF »).
- `issuedBy` : `null` pour le voyageur.
- Les lignes sont **toutes** celles du compte, paiements compris, dans l'ordre
  du compte.

Le résumé (`hotel/invoices`) contient `id`, `number`, `status`, `reference`,
`payerName`, `totalCharges`, `issuedAt` et `creditNoteNumber`.

## Le PDF

| Méthode | Route | Réponse |
| --- | --- | --- |
| GET | `documents/{documentId}/pdf` | 200 `application/pdf`, nom `F-000001.pdf` ou `AV-000001.pdf` |

- `documentId` est l'identifiant de la facture, ou celui de l'avoir. C'est le
  chemin donné par `pdfPath` et par `downloadPath` dans `invoice.generated`.
- Le voyageur lit les documents de ses séjours ; l'employé avec
  `billing.collect` (ou le propriétaire), ceux de l'hôtel de l'en-tête
  `X-Establishment-Id`. Tout autre document : 404 `INVOICE_NOT_FOUND`.
- Une facture annulée reste téléchargeable : son PDF indique l'avoir qui
  l'annule.
- Le PDF est fabriqué à chaque demande à partir de la facture figée : il
  dit toujours la même chose. Il ne porte pas encore l'adresse ni les
  identifiants légaux de l'hôtel (RCCM, compte contribuable), ni de taxes.

## Routes internes (entre services)

Préfixe : `/api/v1/internal/billing`. Elles ne passent **jamais** par la
passerelle publique. L'appelant présente le jeton de son compte de service
Keycloak (`Authorization: Bearer …`, obtenu en `client_credentials`). Sans
jeton, ou un jeton qui n'est pas celui d'un service connu : 401. Un service
sans le bon droit, ou une personne : 403.

| Méthode | Route | Droit | Corps |
| --- | --- | --- | --- |
| POST | `stays/{reference}/charges` | `charges` | `{ "sourceId": "uuid", "description": "Dîner en chambre", "amount": 12000 }` |
| GET | `stays/{reference}/balance` | `read` | — |

**Ce qui vaut pour toutes ces routes**

**Un service livré (`charges`)**

- Le montant est **toujours positif**.
- **Idempotence** : `sourceId` identifie le service chez l'appelant. Un renvoi
  avec le même identifiant et le même montant répond 200 sans rien ajouter.
  Avec un autre montant : 409 `IDEMPOTENCY_CONFLICT`. L'appelant peut donc
  réessayer sans risque après une coupure.
- Refusé si le compte est facturé (409 `FOLIO_CLOSED`) : Services du séjour
  garde alors le service et le signale à la réception, qui émet un avoir.
- Refusé si le séjour est annulé (409 `STAY_CANCELLED`).

**Les réponses**

Pour `charges` : 201 (ou 200 si renvoi) avec

```json
{ "entryId": "…", "reference": "…", "status": "OPEN", "totalCharges": 162000, "totalPaid": 45000, "balanceDue": 117000 }
```

Pour `balance` : 200 avec

```json
{ "reference": "…", "status": "OPEN", "totalCharges": 162000, "totalPaid": 45000, "balanceDue": 117000 }
```

## Messages reçus (RabbitMQ)

Formats : dépôt `atoo-contracts` (enveloppe commune, version 1). Files créées
par `atoo-infra` ; le service n'en déclare aucune.

| File | Message | Ce que fait la facturation |
| --- | --- | --- |
| `billing.reservation-events` | `reservation.confirmed` | Ouvre le compte au prix `totalAmount` (`paidAmount` est ignoré : l'argent vient des messages de Paiement), et y porte l'argent arrivé avant |
| | `stay.checked_in` | Séjour `CHECKED_IN` |
| | `stay.extended` | Prix porté à `totalAmount` par une ligne `STAY` d'écart (jamais à la baisse : message ancien ou renvoi sans effet), départ avancé à `checkOut` ; avec `checkIn` (client arrivé avant sa date), l'arrivée recule et la ligne dit « Arrivée avancée au … » ; départ tardif sans prix : rien ne change (l'heure n'est pas tenue). Compte déjà facturé : file d'erreur, à renvoyer après l'avoir |
| | `stay.checked_out` | Séjour `CHECKED_OUT` : le voyageur peut émettre sa facture |
| | `reservation.cancelled` | Séjour `CANCELLED` ; prix ramené à `paidAmount − refundAmount` (frais retenus, facturables) ; plus de services. Sans compte et sans argent (annulée avant sa confirmation) : seulement notée, aucun compte ouvert |
| `billing.payment-events` | `payment.succeeded` | Ligne `PAYMENT` (`ONLINE` ou `COUNTER`) |
| | `payment.refunded` | Ligne `REFUND` |
| `billing.catalogue-events` | `staff.access.updated` | Copie locale des droits du personnel |

**Exactement une fois.** Chaque `messageId` est noté dans la même transaction
que son traitement : un message livré deux fois ne compte qu'une fois. Le même
paiement dans deux messages différents (même `paymentId`) aussi. La
confirmation à RabbitMQ n'est envoyée qu'après l'écriture en base.

**Dans le désordre.** Un paiement ou un remboursement arrivé avant
`reservation.confirmed` attend, invisible de tous, puis est porté au compte à
la confirmation. Une annulation sans argent est notée : si la confirmation
arrive après, le compte s'ouvre déjà annulé. Une arrivée, un départ ou une
annulation avec de l'argent, reçus avant la confirmation, sont réessayés plus
tard.

**File d'erreur** (`<file>.dlq`), sans nouvel essai : enveloppe illisible,
version inconnue, champ manquant ou invalide, devise autre que XOF, montant
hors bornes, ou contradiction (même paiement avec un autre montant, autre
hôtel ou autre voyageur pour la même réservation, annulation d'un séjour déjà
facturé). Rien n'est inscrit ; le message reste intact pour être examiné.

**Erreur passagère** (base indisponible…) : remis en file après une pause
croissante (1, 2, 4, 8 s…), file d'erreur après 5 échecs.

Un type que la facturation ne connaît pas est confirmé sans rien faire.

## Messages publiés (RabbitMQ)

| Exchange | Clé | Message | Quand |
| --- | --- | --- | --- |
| `atoo.billing` | `invoice.generated.v1` | `invoice.generated` | Une facture est émise (`documentType: INVOICE`), ou un avoir l'annule (`CREDIT_NOTE`) |

Format : `atoo-contracts/messages/invoice.generated/v1.schema.json`.

- **Un message par document.** Redemander une facture déjà émise n'envoie rien.
- `totalAmount` est toujours positif : pour un avoir, c'est le montant de la
  facture qu'il annule.
- `downloadPath` : `/api/v1/billing/documents/{documentId}/pdf`, à appeler
  avec un jeton (voir « Le PDF »).
- `contact` : la personne du séjour (`reservation.confirmed`), même si la
  facture est au nom d'une société. `email` et `phone` valent `null` s'ils
  étaient absents ou mal écrits à la confirmation.
- `correlationId` : le `X-Trace-Id` de la requête qui a émis le document.
- **Jamais perdu.** Le message est écrit dans l'outbox dans la même
  transaction que le document, puis envoyé avec confirmation de RabbitMQ.
  Il peut arriver deux fois : écarter les doublons par `messageId`.

## Codes d'erreur

Toute erreur a ce corps, quelle que soit la couche qui refuse :

```json
{
  "timestamp": "2026-12-04T10:00:00.000Z",
  "status": 400,
  "code": "INVALID_REQUEST",
  "message": "Référence de réservation invalide.",
  "path": "/api/v1/billing/client/stays/ATOO 1/folio",
  "traceId": "3f2b…",
  "reason": null,
  "remainingAttempts": null,
  "errors": null
}
```

`reason`, `remainingAttempts` et `errors` sont toujours `null` dans ce
service pour l'instant ; ils restent présents pour garder la même forme
partout.

**Codes communs** (les mêmes que l'ancien backend) :

| HTTP | `code` | Quand |
| --- | --- | --- |
| 400 | `INVALID_REQUEST_BODY` | Corps JSON illisible |
| 401 | `TOKEN_INVALID` | Jeton absent ou refusé (la raison n'est jamais donnée) |
| 401 | `TOKEN_EXPIRED` | Jeton expiré : rafraîchir puis réessayer |
| 403 | `FORBIDDEN_ACTOR_TYPE` | Jeton valide, mais ce type de porteur n'a rien à faire sur cette route |
| 403 | `ESTABLISHMENT_REQUIRED` | Employé sans en-tête `X-Establishment-Id` lisible |
| 403 | `ESTABLISHMENT_ACCESS_DENIED` | Aucun droit (ou droits retirés) dans cet hôtel |
| 403 | `INSUFFICIENT_PERMISSION` | Droits dans cet hôtel, mais pas cette permission |
| 404 | `NOT_FOUND` | Route inconnue |
| 405 | `METHOD_NOT_ALLOWED` | Mauvaise méthode sur une route connue |
| 413 | `PAYLOAD_TOO_LARGE` | Corps de plus de 16 Ko |
| 415 | `UNSUPPORTED_MEDIA_TYPE` | Corps qui n'est pas du JSON |
| 429 | `API_RATE_LIMIT_EXCEEDED` | Limite atteinte ; voir `Retry-After` |
| 500 | `INTERNAL_ERROR` | Erreur interne, sans détail ; citer le `traceId` |

**Codes de la facturation :**

| HTTP | `code` | Quand |
| --- | --- | --- |
| 400 | `INVALID_REQUEST` | Corps absent, référence ou identifiant mal formé |
| 400 | `INVALID_AMOUNT` | Montant absent, nul, du mauvais signe ou au-delà de 1 000 000 000 |
| 400 | `REASON_REQUIRED` | Motif absent (correction, avoir) |
| 400 | `TEXT_TOO_LONG` | Libellé 120, motif 255, payeur 200, n° contribuable 50, référence 100 caractères au plus |
| 403 | `SELF_APPROVAL_FORBIDDEN` | Approuver sa propre demande |
| 404 | `STAY_NOT_FOUND` | Réservation inconnue, ou pas à vous |
| 404 | `ADJUSTMENT_NOT_FOUND` | Demande inconnue, ou d'un autre hôtel |
| 404 | `INVOICE_NOT_FOUND` | Facture inconnue, ou d'un autre hôtel |
| 404 | `SETTLEMENT_NOT_FOUND` | Règlement inconnu, ou d'un autre hôtel |
| 409 | `FOLIO_CLOSED` | Compte facturé : émettre un avoir d'abord |
| 409 | `BALANCE_NOT_SETTLED` | Facture demandée alors qu'il reste quelque chose à payer (ou un trop-perçu) |
| 409 | `NOTHING_TO_INVOICE` | Rien à facturer |
| 409 | `STAY_NOT_DEPARTED` | Le voyageur demande sa facture avant son départ |
| 409 | `ADJUSTMENT_ALREADY_DECIDED` | Demande déjà approuvée ou refusée |
| 409 | `INVOICE_ALREADY_CANCELLED` | Avoir déjà émis |
| 409 | `IDEMPOTENCY_CONFLICT` | Service déjà rapporté (même `sourceId`) avec un autre montant |
| 409 | `CONCURRENT_UPDATE` | Trop d'écritures simultanées sur le même compte ; réessayer |
| 409 | `STAY_CANCELLED` | Service rapporté sur un séjour annulé |
| 409 | `NOTHING_DUE` | Régler alors que rien n'est dû |
| 409 | `STAY_NOT_PAID` | Payer les services en ligne alors que le séjour n'est pas payé |
| 409 | `PAYMENT_METHOD_UNAVAILABLE` | Paiement en ligne demandé sans agrégateur (ni simulation) |
| 409 | `SETTLEMENT_ALREADY_DECIDED` | Espèces déjà confirmées, refusées ou remplacées |
