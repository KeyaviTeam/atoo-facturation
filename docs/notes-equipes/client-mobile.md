# Note à l'application client (mobile)

**En bref :** l'écran « Mon séjour » peut afficher **le compte** (ce que coûte
le séjour, ce qui est payé, ce qui reste) et, après le départ, **la facture**,
dont l'appli fabrique le PDF.

Adresse : `/api/v1/billing`, avec le jeton du voyageur. En local :
`http://localhost:5082`.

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
| `STAY` | Séjour du 03/12 au 06/12 — 150 000 FCFA |
| `SERVICE` | Dîner en chambre — 12 000 FCFA |
| `PAYMENT` | Paiement en ligne (WAVE) — 45 000 FCFA |
| `REFUND` | Remboursement (WAVE) — 10 000 FCFA |
| `ADJUSTMENT` | Correction : Climatisation en panne — −7 000 FCFA |

Le libellé (`description`) est déjà en français et prêt à afficher. Il faut le
rendre **comme du texte**, jamais comme du HTML.

**Les cas particuliers**

- `upToDate: false` : afficher discrètement « Montant peut-être pas à jour ».
- `balanceDue < 0` : « Trop-perçu : X FCFA, l'hôtel vous le remboursera ».
- `status: "INVOICED"` : le compte est clos, la facture est disponible.
- Le compte s'ouvre tout seul au premier appel : l'erreur « pas de compte »
  n'existe pas.

## La facture

```http
GET  /api/v1/billing/client/stays/{reference}/invoice   → 200 facture, ou 204 s'il n'y en a pas
POST /api/v1/billing/client/stays/{reference}/invoice   → 201 facture émise (200 si elle existait déjà)
```

**Le bouton « Obtenir ma facture »**

Le montrer quand les trois conditions sont réunies : le voyageur est parti,
`balanceDue == 0`, et le GET a répondu 204.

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
| `RESERVATION_SERVICE_UNAVAILABLE` | « Service momentanément indisponible, réessayez. » |

## Le PDF

L'appli le fabrique à partir de la réponse : elle contient **tout** ce qu'il
faut, sans autre appel.

- **En-tête.** `establishmentName` ; « Facture » et `number` ; `issuedAt`.
- **Payeur.** `payerName`, et `payerTaxId` s'il y en a un.
- **Séjour.** `guestName`, `stayFrom` – `stayTo`, `reference`.
- **Lignes.** `lines` dans l'ordre reçu :
  - d'abord les prestations (`STAY`, `SERVICE`, `ADJUSTMENT`) ;
  - puis les paiements (`PAYMENT`, `REFUND`).
- **Totaux.** `totalCharges` ; « Payé » : `totalPaid` ; « Net à payer :
  0 FCFA ».
- **Facture annulée.** Si `status == "CANCELLED"`, marquer « ANNULÉE — avoir
  `creditNote.number` ». En pratique le voyageur ne la verra pas : le GET
  renvoie la facture **en cours**.

Montants : entiers, séparateur de milliers, « FCFA ». Pas de taxes pour
l'instant : ne pas afficher de ligne TVA.

## Ce que le voyageur ne voit pas

Les numéros de transaction, l'employé qui a encaissé, et qui a émis la facture
sont toujours `null` dans ses réponses. C'est voulu.
