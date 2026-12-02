# Note à l'équipe Réservation

**En bref :**

1. Un point d'accès **interne** pour que la facturation lise une réservation.
2. Une clé de service pour le protéger.
3. Côté réservation, **ne stockez pas le reste dû** : lisez-le ici.

## 1. À faire (bloquant) : lire une réservation entre services

```http
GET /api/v1/internal/reservations/{reference}
X-Atoo-Service-Key: <clé de la facturation>
```

**Ce que ce point d'accès doit faire**

- Il ne prend **pas** de jeton de personne : la facturation l'appelle aussi
  pour la réception, pour le service Paiement et pour vous-mêmes. C'est la
  facturation qui vérifie ensuite que le séjour est au voyageur, ou à l'hôtel
  de l'employé.
- Il n'est **jamais** exposé par le reverse proxy public : réseau interne
  seulement.
- Il compare la clé reçue **en temps constant** (`MessageDigest.isEqual` en
  Java). Sans clé, ou avec une mauvaise clé : 401.
- Il répond 404 si la référence n'existe pas.

**La réponse attendue**

```json
{
  "reference": "ATOO-2026-0042",
  "establishmentPublicId": "uuid de l'hôtel",
  "establishmentName": "Hôtel Ivoire Lagune",
  "guestPublicId": "uuid du voyageur",
  "guestName": "Awa Traoré",
  "status": "CHECKED_IN",
  "totalAmount": 150000,
  "currency": "XOF",
  "checkIn": "2026-12-03",
  "checkOut": "2026-12-06"
}
```

| Champ | Usage chez nous |
| --- | --- |
| `reference` | Doit être celle demandée (la casse peut différer). |
| `establishmentPublicId`, `guestPublicId` | Qui a le droit de voir le compte. UUID non vides. |
| `establishmentName` | Imprimé sur la facture. Facultatif. |
| `guestName` | Titulaire du compte, payeur par défaut. Obligatoire. |
| `status` | `CHECKED_OUT` = le voyageur est parti : il peut alors demander sa facture lui-même. |
| `totalAmount` | **Prix total du séjour**, entier en FCFA, de 0 à 1 000 000 000. S'il change (nuit en plus, surclassement), la facturation ajoute une ligne d'écart à la lecture suivante. |
| `currency` | `XOF` seulement. Une autre devise est refusée. |
| `checkIn`, `checkOut` | Dates du séjour (`checkOut` ≥ `checkIn`). Imprimées sur la facture. |

**Si la réponse n'est pas conforme**

Une réponse qui ne respecte pas cela est traitée comme une panne (503 chez
nous). On préfère refuser plutôt que facturer sur des données douteuses.

**Les noms des statuts**

Nous avons supposé `CHECKED_OUT` pour « départ enregistré ». Le nom se règle
chez nous sans toucher au code (`ReservationService__DepartedStatuses`).
**Question :** quel est votre nom exact ?

## 2. La clé de service

- La facturation présente une clé d'au moins 32 caractères aléatoires.
- Vous gardez la même clé dans votre coffre de secrets (ou mieux, son empreinte
  SHA-256).
- On se la transmet par le coffre du déploiement, jamais en clair dans un
  message ou un dépôt.

## 3. Le reste dû : le lire ici, ne pas le copier

Pour afficher « acompte versé » ou « payée » sur une réservation :

```http
GET /api/v1/billing/internal/stays/{reference}/balance
X-Atoo-Service-Key: <clé de Réservation chez la facturation>
```

La réponse :

```json
{ "reference": "…", "status": "OPEN", "totalCharges": 150000, "totalPaid": 45000, "balanceDue": 105000, "upToDate": true }
```

**Pourquoi ne pas stocker `balanceDue` chez vous ?**

Ce montant bouge à chaque paiement, service ou correction. Une copie serait
fausse tôt ou tard. Pour la même raison, la facturation ne stocke pas le prix
du séjour : elle le relit chez vous.

**Ce qu'il nous faut**

Un nom de service (`reservation`) et une clé à vous, dont la facturation garde
l'empreinte, avec le droit `read`.

## Plus tard (non bloquant)

**Annulation avec acompte.** Le remboursement passe par le service Paiement,
qui le rapporte ici. Vous n'avez rien à envoyer à la facturation.
