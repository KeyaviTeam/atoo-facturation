# Note à Atoo Business (web)

**En bref :** l'hôtel a quatre écrans : le compte d'un séjour, la caisse, les
corrections à approuver, les factures et avoirs. Adresse :
`/api/v1/billing`, avec le jeton employé. En local : `http://localhost:5082`.
L'origine web doit figurer dans `Atoo__Cors__AllowedOrigins`.

## Qui voit quoi

| Permission | Écrans |
| --- | --- |
| `billing.collect` (réception) | compte du séjour, caisse, demander une correction, facturer, liste des factures |
| `billing.adjust` (gérant) | en plus : corrections à approuver, émettre un avoir |
| propriétaire | tout |

Cachez ce qu'une personne ne peut pas faire. Le service refuse de toute façon
(403).

## Le compte d'un séjour (fiche réservation)

```http
GET /api/v1/billing/hotel/stays/{reference}/folio
```

C'est la même forme que pour le voyageur, avec deux champs en plus :

- `externalReference` : numéro de reçu ou de transaction ;
- `recordedBy` : l'employé qui a encaissé.

`upToDate: false` veut dire que Réservation n'a pas répondu : le compte est
celui du dernier passage.

## La caisse

```http
POST /api/v1/billing/hotel/stays/{reference}/payments
Idempotency-Key: <uuid>
Content-Type: application/json

{ "method": "CASH", "amount": 117000, "reference": "Reçu 0042" }
```

**La clé d'idempotence**

- **Un UUID neuf à l'ouverture de la fenêtre d'encaissement**, gardé tant
  qu'elle est ouverte.
- En cas d'erreur réseau ou de double clic, renvoyez **la même** clé : 200,
  l'argent n'est compté qu'une fois.
- Nouvelle fenêtre, nouvelle clé.

**Les champs**

- `method` : `CASH` (espèces), `CARD` (carte), `MOBILE_MONEY`,
  `BANK_TRANSFER` (virement).
- Proposer le reste dû comme montant par défaut. Au-delà :
  `AMOUNT_EXCEEDS_BALANCE`. Pour rendre la monnaie, on encaisse le reste dû.
- `reference` est facultatif, 100 caractères au plus.

**La réponse**

201, avec le compte à jour.

## Les corrections

**La réception demande**

```http
POST /api/v1/billing/hotel/stays/{reference}/adjustments
{ "amount": -7000, "reason": "Climatisation en panne une nuit" }
```

- Le montant est négatif pour une remise, positif pour un ajout.
- Le motif est obligatoire.
- La demande part en `PENDING` : le compte ne bouge pas encore.
- Historique du séjour : `GET …/stays/{reference}/adjustments`.

**Le gérant décide**

```http
GET  /api/v1/billing/hotel/adjustments                      → demandes en attente
POST /api/v1/billing/hotel/adjustments/{id}/decision        { "approved": true, "note": "Accordé" }
```

`SELF_APPROVAL_FORBIDDEN` : on ne valide pas sa propre demande. Message
suggéré : « Un autre gérant doit valider cette correction. »

## Les factures

**Émettre**

```http
POST /api/v1/billing/hotel/stays/{reference}/invoice
{ "payerName": "Société X", "payerTaxId": "…" }
```

- Le corps est facultatif ; sans lui, la facture est au nom du voyageur.
- `BALANCE_NOT_SETTLED` : il reste quelque chose à payer.

**Lister et ouvrir**

```http
GET /api/v1/billing/hotel/invoices          → les 500 dernières, résumé
GET /api/v1/billing/hotel/invoices/{id}     → facture complète (même forme que le PDF du mobile)
```

**Annuler (gérant)**

```http
POST /api/v1/billing/hotel/invoices/{id}/credit-note
{ "reason": "Facture à établir au nom d'Awa" }
```

- La facture passe à `CANCELLED` avec son avoir (`AV-000001`), et le compte
  se rouvre.
- On peut alors corriger (correction, encaissement), puis refacturer : la
  nouvelle facture prend un **nouveau** numéro.
- Afficher clairement « Annulée par l'avoir AV-… » dans la liste.

## Les erreurs à traiter

Toutes ont un `code` stable (voir le contrat). Les plus courantes à l'écran :

| `code` | Message suggéré |
| --- | --- |
| `FOLIO_CLOSED` | « Ce séjour est facturé. Émettez un avoir pour le modifier. » |
| `AMOUNT_EXCEEDS_BALANCE` | « Le montant dépasse le reste dû. » |
| `CONCURRENT_UPDATE` | « Le compte vient de changer, réessayez. » |
| `RESERVATION_SERVICE_UNAVAILABLE` | « Réservations indisponibles, réessayez dans un instant. » |

Les textes (motifs, libellés) sont à afficher comme du texte, jamais comme du
HTML.
