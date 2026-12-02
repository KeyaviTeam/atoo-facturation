# Note au service Services du séjour

**En bref :** quand une demande avec un montant est **terminée** (le service
est livré), rapportez-la à la facturation. Elle devient une ligne `SERVICE` du
compte du séjour.

## L'appel

```http
POST /api/v1/billing/internal/stays/{reference}/charges
X-Atoo-Service-Key: <clé de Services du séjour>
Content-Type: application/json

{ "sourceId": "uuid de la demande", "description": "Dîner en chambre", "amount": 12000 }
```

## Les règles

**Les champs**

- `sourceId` : l'identifiant de la demande. L'appel est donc sûr à répéter :
  - même identifiant, même montant : 200, rien n'est ajouté ;
  - autre montant : 409 `IDEMPOTENCY_CONFLICT`.
- `description` : 120 caractères au plus. Elle s'affiche telle quelle sur le
  compte et sur la facture.
- `amount` : entier positif en FCFA. Une demande à 0 FCFA ne s'envoie pas.

**Quand le compte est déjà facturé**

La facturation répond 409 `FOLIO_CLOSED`. Le service a été livré après la
facture :

1. gardez la demande comme « à facturer » ;
2. prévenez la réception ;
3. après l'avoir du gérant, renvoyez-la.

**Quand appeler, et réessayer**

- N'appelez qu'au passage à l'état « terminé ».
- Réessayez sur 503 ou sur délai dépassé, avec le même `sourceId`.

## Côté Services du séjour

C'est la fin du « Lien avec la facturation : à concevoir » de votre README.

- Le montant d'une demande est déjà gardé proprement (entier, FCFA, daté).
- Il reste à ajouter :
  - l'appel ci-dessus ;
  - une clé de service ;
  - une file de renvoi pour les échecs.

## Ce qu'il nous faut

- Un nom de service (`stay-services`).
- Une clé d'au moins 32 caractères aléatoires. La facturation n'en garde que
  l'empreinte, avec le droit `charges` : cette clé ne peut **pas** rapporter un
  paiement.
