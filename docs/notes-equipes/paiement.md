# Note à l'équipe Paiement

**En bref :** chaque fois que de l'argent est **effectivement** encaissé ou
rendu en ligne, prévenez la facturation. Elle l'inscrit au compte du séjour.
Vous gardez tout ce qui concerne le prestataire (Wave, Orange Money, carte…) :
la facturation ne parle à aucun prestataire.

## Rapporter un paiement reçu

```http
POST /api/v1/billing/internal/stays/{reference}/payments
X-Atoo-Service-Key: <clé de Paiement>
Content-Type: application/json

{ "paymentId": "uuid de votre paiement", "provider": "WAVE", "amount": 45000 }
```

## Rapporter un remboursement effectué

```http
POST /api/v1/billing/internal/stays/{reference}/refunds
X-Atoo-Service-Key: <clé de Paiement>
Content-Type: application/json

{ "refundId": "uuid de votre remboursement", "provider": "WAVE", "amount": 10000 }
```

## Les règles

**Quand appeler**

N'appelez qu'**après confirmation** du prestataire (webhook vérifié). Jamais
au moment où le voyageur appuie sur « Payer ».

**Les champs**

- `amount` : entier en FCFA, toujours positif. La route donne le sens.
- `provider` : majuscules, chiffres et `_`, de 2 à 30 caractères (`WAVE`,
  `ORANGE_MONEY`, `MTN_MOMO`, `CARD`). Il est affiché sur le compte.

**Réessayer sans risque**

`paymentId` et `refundId` rendent l'appel sûr à répéter.

- Si vous ne savez pas si l'appel est passé (délai dépassé, 5xx), renvoyez
  **le même** identifiant : 200, rien n'est compté deux fois.
- Le même identifiant avec un autre montant renvoie 409
  `IDEMPOTENCY_CONFLICT`. C'est un bogue à remonter, pas à réessayer.
- Conseil : une file de messages sortants (« outbox ») chez vous, rejouée
  jusqu'au 201 ou au 200.

**Toujours accepté**

Un paiement est accepté même si le compte est déjà facturé, ou s'il dépasse le
reste dû : l'argent est encaissé, le compte doit le dire. Un trop-perçu
apparaît comme un reste dû négatif. C'est à l'hôtel de décider de le
rembourser par vous.

**Les réponses**

| Code | Sens | Que faire |
| --- | --- | --- |
| 201 | Inscrit | Le corps donne le compte à jour : `balanceDue`, `status`. |
| 200 | Déjà inscrit (renvoi) | Considérer comme réussi. |
| 404 `STAY_NOT_FOUND` | Référence inconnue de Réservation | Ne pas réessayer en boucle : alerter. |
| 503 `RESERVATION_SERVICE_UNAVAILABLE` | Réservation ne répond pas | Réessayer plus tard, avec le même identifiant. |
| 409 `CONCURRENT_UPDATE` | Écritures simultanées | Réessayer, avec le même identifiant. |

## Ce qu'il nous faut

- Un nom de service (`payment`).
- Une clé d'au moins 32 caractères aléatoires, dans votre coffre de secrets.
- La facturation n'en garde que l'empreinte SHA-256, avec le droit
  `payments`.
- On se la transmet par le coffre du déploiement, jamais en clair.

## Ce qui reste chez vous

- Les intentions de paiement, les liens Wave, les webhooks et leur signature.
- Les états « en attente » et « échoué ».

La facturation ne voit que l'argent réellement reçu ou rendu.
