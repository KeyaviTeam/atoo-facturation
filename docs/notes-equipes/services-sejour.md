# Note au service Services du séjour

**En bref :** quand une demande avec un montant est **terminée** (le service
est livré), rapportez-la à la facturation. Elle devient une ligne `SERVICE` du
compte du séjour.

> Ce rapport passera par un **message** (point F5), à écrire d'abord dans
> atoo-contracts avec l'équipe. D'ici là, il se fait par la route interne
> ci-dessous.

## L'appel

```http
POST /api/v1/internal/billing/stays/{reference}/charges
Authorization: Bearer <jeton client_credentials de sejour-service>
Content-Type: application/json

{ "sourceId": "uuid de la demande", "description": "Dîner en chambre", "amount": 12000 }
```

- Jeton : Keycloak, realm `business`, client `sejour-service`
  (`client_credentials`). Son seul droit ici est `charges` : il ne peut ni
  lire un compte ni rapporter un paiement.
- La passerelle bloque `/api/v1/internal/**` : l'appel se fait sur le réseau
  interne, directement vers le port 5082.

## Les règles

**Les champs**

- `sourceId` : l'identifiant de la demande. L'appel est donc sûr à répéter :
  - même identifiant, même montant : 200, rien n'est ajouté ;
  - autre montant : 409 `IDEMPOTENCY_CONFLICT`.
- `description` : 120 caractères au plus. Elle s'affiche telle quelle sur le
  compte et sur la facture.
- `amount` : entier positif en FCFA. Une demande à 0 FCFA ne s'envoie pas.

**Les refus**

| `code` | Que faire |
| --- | --- |
| `STAY_NOT_FOUND` (404) | Réservation pas encore confirmée chez la facturation : réessayer plus tard |
| `FOLIO_CLOSED` (409) | Le séjour est déjà facturé : garder la demande « à facturer », prévenir la réception ; après l'avoir du gérant, la renvoyer |
| `STAY_CANCELLED` (409) | Séjour annulé : ne plus la renvoyer |

**Quand appeler, et réessayer**

- N'appelez qu'au passage à l'état « terminé ».
- Réessayez sur erreur 5xx ou délai dépassé, avec le même `sourceId`.
