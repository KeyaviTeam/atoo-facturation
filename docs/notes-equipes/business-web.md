# Note à Atoo Business (web)

**En bref :** l'hôtel a trois écrans de facturation : le compte d'un séjour,
les corrections à approuver, les factures et avoirs (avec leur PDF). **La
caisse n'est plus ici** : les encaissements passent par le service Paiement,
et arrivent au compte tout seuls.

Adresse : `/api/v1/billing`, avec le jeton Keycloak de l'employé (realm
`business`, appli `atoo-business`) et l'hôtel choisi dans l'en-tête
`X-Establishment-Id`. En local : `http://localhost:8085`. L'origine web doit
figurer dans `Atoo__Cors__AllowedOrigins`.

## Qui voit quoi

Les droits viennent de la copie locale envoyée par Hébergement
(`staff.access.updated`), pour l'hôtel de l'en-tête.

| Permission | Écrans |
| --- | --- |
| `billing.collect` (réception) | compte du séjour, demander une correction, facturer, liste des factures, PDF |
| `billing.adjust` (gérant) | en plus : corrections à approuver, émettre un avoir |
| propriétaire | tout |

Cachez ce qu'une personne ne peut pas faire. Le service refuse de toute façon :

| `code` (403) | Cause |
| --- | --- |
| `ESTABLISHMENT_REQUIRED` | En-tête `X-Establishment-Id` absent ou illisible |
| `ESTABLISHMENT_ACCESS_DENIED` | Aucun droit (ou droits retirés) dans cet hôtel |
| `INSUFFICIENT_PERMISSION` | Droits dans cet hôtel, mais pas cette action |

## Le compte d'un séjour (fiche réservation)

```http
GET /api/v1/billing/hotel/stays/{reference}/folio
```

C'est la même forme que pour le voyageur, avec deux champs en plus sur les
lignes :

- `externalReference` : numéro de reçu ou de transaction ;
- `recordedBy` : sur une correction, le gérant qui l'a approuvée.

Un encaissement au comptoir apparaît comme une ligne `PAYMENT` de canal
`COUNTER`, quelques secondes après sa saisie dans Paiement.

## Les corrections

Elles corrigent le **montant facturé** (remise, oubli), pas l'argent encaissé.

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
- `BALANCE_NOT_SETTLED` : il reste quelque chose à payer (ou un trop-perçu à
  rendre).
- La facture est envoyée au voyageur par e-mail (service Notification).

**Lister et ouvrir**

```http
GET /api/v1/billing/hotel/invoices          → les 500 dernières, résumé
GET /api/v1/billing/hotel/invoices/{id}     → facture complète, avec pdfPath
```

**Le PDF**

```http
GET /api/v1/billing/documents/{documentId}/pdf   → 200 application/pdf
```

- Le chemin est donné par `pdfPath` (facture) et `creditNote.pdfPath` (avoir).
- Le nom du fichier est dans `Content-Disposition` (`F-000001.pdf`), lisible
  depuis le navigateur.

**Annuler (gérant)**

```http
POST /api/v1/billing/hotel/invoices/{id}/credit-note
{ "reason": "Facture à établir au nom d'Awa" }
```

- La facture passe à `CANCELLED` avec son avoir (`AV-000001`), et le compte
  se rouvre.
- On peut alors corriger, puis refacturer : la nouvelle facture prend un
  **nouveau** numéro.
- Afficher clairement « Annulée par l'avoir AV-… » dans la liste.

## Les erreurs à traiter

Toutes ont un `code` stable et un `message` en français (voir le contrat). Les
plus courantes à l'écran :

| `code` | Message suggéré |
| --- | --- |
| `FOLIO_CLOSED` | « Ce séjour est facturé. Émettez un avoir pour le modifier. » |
| `CONCURRENT_UPDATE` | « Le compte vient de changer, réessayez. » |
| `STAY_NOT_FOUND` | « Réservation introuvable pour cet hôtel. » |

Citez le `traceId` de l'erreur dans tout signalement au support. Les textes
(motifs, libellés) sont à afficher comme du texte, jamais comme du HTML.
