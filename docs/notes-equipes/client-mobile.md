# Note à l'application client (mobile)

**En bref :** l'écran « Mon séjour » peut afficher **le compte** (ce que coûte
le séjour, ce qui est payé, ce qui reste) et, après le départ, **la facture**,
avec son PDF fabriqué par la facturation.

Adresse : `/api/v1/billing`, avec le jeton Keycloak du voyageur (realm
`client`, appli `atoo-mobile`). En local : `http://localhost:8085`.

## Le compte

```http
GET /api/v1/billing/client/stays/{reference}/folio
```

**Les totaux**

Afficher `totalCharges`, `totalPaid` et surtout `balanceDue` (« Reste à
payer »).

**Les lignes**

Afficher `entries` dans l'ordre reçu. Un montant négatif est un paiement :
l'afficher en vert, sans le signe moins (« Payé : 45 000 FCFA »).

| `kind` | Exemple d'affichage |
| --- | --- |
| `STAY` | Séjour du 03/12/2026 au 06/12/2026 — 150 000 FCFA |
| `SERVICE` | Dîner en chambre — 12 000 FCFA |
| `PAYMENT` | Paiement en ligne (WAVE) — 45 000 FCFA |
| `REFUND` | Remboursement (Mobile money) — 10 000 FCFA |
| `ADJUSTMENT` | Correction : Climatisation en panne — −7 000 FCFA |

Le libellé (`description`) est déjà en français. Il faut le rendre **comme du
texte**, jamais comme du HTML.

**Où en est le séjour (`stayStatus`)**

`CONFIRMED`, `CHECKED_IN`, `CHECKED_OUT` ou `CANCELLED`.

**Les cas particuliers**

- `404 STAY_NOT_FOUND` : la réservation n'est pas encore confirmée (le compte
  s'ouvre à la confirmation), ou elle n'est pas à ce voyageur.
- `balanceDue < 0` : « Trop-perçu : X FCFA, l'hôtel vous le remboursera ».
- `status: "INVOICED"` : le compte est clos, la facture est disponible.
- Un paiement peut mettre quelques secondes à apparaître : il arrive par
  message du service Paiement.

## La facture

```http
GET  /api/v1/billing/client/stays/{reference}/invoice   → 200 facture, ou 204 s'il n'y en a pas
POST /api/v1/billing/client/stays/{reference}/invoice   → 201 facture émise (200 si elle existait déjà)
```

**Le bouton « Obtenir ma facture »**

Le montrer quand les trois conditions sont réunies : `stayStatus ==
"CHECKED_OUT"`, `balanceDue == 0`, et le GET a répondu 204.

**Le corps du POST (facultatif)**

`{ "payerName": "Ma Société SARL", "payerTaxId": "CI-ABJ-…" }`

Il sert pour une facture au nom d'une entreprise. Sans lui, la facture est au
nom du voyageur.

**Les refus possibles**

| `code` | Message suggéré |
| --- | --- |
| `STAY_NOT_DEPARTED` | « La facture sera disponible après votre départ. » |
| `BALANCE_NOT_SETTLED` | « Réglez d'abord le reste à payer. » |
| `NOTHING_TO_INVOICE` | « Rien à facturer pour ce séjour. » |

Le `message` de l'erreur est déjà en français et peut s'afficher tel quel.

## Le PDF

La facture contient `pdfPath`. Le télécharger avec le même jeton :

```http
GET /api/v1/billing/documents/{documentId}/pdf   → 200 application/pdf (F-000001.pdf)
```

- L'appli ne dessine plus le PDF : elle l'ouvre ou le partage.
- Le voyageur ne lit que les documents de ses séjours ; tout autre document
  répond 404.
- Une facture annulée garde son PDF, qui mentionne l'avoir. L'avoir a le sien
  (`creditNote.pdfPath`).
- La facture arrive aussi par e-mail (service Notification), si l'adresse du
  voyageur est connue.

## Ce que le voyageur ne voit pas

Les numéros de transaction, qui a approuvé une correction et qui a émis la
facture sont toujours `null` dans ses réponses. C'est voulu.
