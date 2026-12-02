# Note à l'équipe Authentification

**En bref :** il faut deux permissions de plus, `billing.collect` et
`billing.adjust`. Le reste est déjà demandé pour Communication et Services du
séjour.

## À faire (bloquant pour l'hôtel)

Ajouter ces deux permissions dans le claim `permissions` du jeton employé.

| Permission | Ce qu'elle ouvre | À donner à |
| --- | --- | --- |
| `billing.collect` | voir le compte d'un séjour, encaisser au comptoir, demander une correction, émettre une facture, lister les factures | réception, gérants |
| `billing.adjust` | approuver ou refuser une correction, émettre un avoir (annuler une facture) | gérants seulement |

**Pourquoi deux permissions**

C'est le contrôle « à quatre yeux » : la personne qui encaisse ne peut pas
seule effacer une dette ni annuler une facture.

- Ne donnez donc **pas** `billing.adjust` à la réception.
- Un gérant qui a les deux peut demander une correction, mais pas approuver la
  sienne : il faut un second gérant (ou le propriétaire).

**Le propriétaire**

Le propriétaire (`isOwner: true`) a les deux permissions d'office, comme chez
vous.

**Ce qui est déjà demandé pour Communication**

- `establishmentPublicId` (UUID de l'hôtel) dans le jeton employé ;
- `sub` = UUID public du compte ;
- même `JWT_SECRET` de développement partagé.

## Comment vérifier

```http
GET http://localhost:5082/api/v1/billing/session
Authorization: Bearer <jeton>
```

La réponse dit pour qui le service vous prend (`principalType`, `subject`,
`establishmentId`). Ensuite :

- `GET /api/v1/billing/hotel/invoices` répond 200 avec `billing.collect`, 403
  sans.
- `GET /api/v1/billing/hotel/adjustments` répond 200 avec `billing.adjust`, 403
  sans.

## Ce que le back-office n'a pas

ATOO n'a aucun accès à l'argent des hôtels. Un agent reçoit 403, quelles que
soient ses permissions. Si le support doit un jour consulter un compte, ce sera
une décision à part, avec sa propre permission et une trace.
