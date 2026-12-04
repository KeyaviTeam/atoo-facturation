# Facturation : alignement sur l'architecture commune (étape 1)

Réponse de Dev 3 au document « Services C# de Dev 3 : état et suite »
(4 décembre 2026). Pour l'équipe Java : infra, Hébergement, Paiement,
Notification. Le contrat complet du service est dans
[../contrat-facturation.md](../contrat-facturation.md).

## En bref

L'étape 1 est faite : la facturation tourne sur atoo-infra, vérifie les jetons
Keycloak, lit ses trois files et publie `invoice.generated` par une outbox.
Quatre des six vérifications communes passent déjà en local. Les deux autres
(premier flux réel, paiement depuis l'appli) demandent vos services : on les
fait ensemble, avec **un scénario ajusté pour la vérification 3** (voir
plus bas).

| Port | Préfixe public | Préfixe interne (bloqué par la passerelle) |
| --- | --- | --- |
| 5082 | `/api/v1/billing/**` | `/api/v1/internal/billing/**` |

## Où en est chaque point

| # | Point | État |
| --- | --- | --- |
| C5 | Base `billing` sur le PostgreSQL commun (`billing_flyway` pour les migrations, `billing_app` pour le service) | fait |
| C1 | Jetons Keycloak RS256 des realms `business` et `client` ; ancien secret supprimé | fait |
| C2 | Appelant lu dans le jeton ; hôtel dans `X-Establishment-Id` ; droits copiés depuis `staff.access.updated` | fait |
| R6 / R7 | Corps d'erreur commun ; `X-Trace-Id` repris, renvoyé, recopié dans le `correlationId` des messages publiés | fait |
| F1 | `billing.reservation-events` : compte ouvert à `reservation.confirmed`, suivi par `stay.checked_in`, `stay.checked_out`, `reservation.cancelled` | fait |
| F2 | `billing.payment-events` : `payment.succeeded` (`ONLINE` et `COUNTER`) et `payment.refunded`, une seule fois par `paymentId` / `refundId` | fait |
| F3 | Plus d'encaissement au comptoir ici (l'ancienne route répond 404). Les corrections du **montant facturé** restent ici, à double contrôle | fait |
| F4 | `invoice.generated` sur `atoo.billing`, par outbox, pour chaque facture **et** chaque avoir | fait |
| C3 | Appels entre services par Keycloak `client_credentials` | fait |
| F8 | Routes internes sous `/api/v1/internal/billing/**` | fait |
| F7 | PDF : **la facturation sert le PDF** des factures et des avoirs (`downloadPath`). Pas encore de reçu (`RECEIPT`) | fait pour les factures |
| F5 | Services livrés par message plutôt que par route interne | à écrire ensemble dans atoo-contracts (étape 3) |
| F6 | Montant d'une réservation qui change | à écrire ensemble dans atoo-contracts (étape 3) |

## Les six vérifications

Passées le 4 décembre 2026 sur atoo-infra (branche `dev`), service lancé en
local (alors sur le port 8085 ; 5082 désormais, le port de la passerelle).

| # | Vérification | Résultat |
| --- | --- | --- |
| 1 | Jetons | **Passe.** `reception.test` → personnel, `client.test` → voyageur. Un jeton HS256 d'émetteur `atoo-backend` → 401 `TOKEN_INVALID`. Signé avec une clé au hasard : à refaire avec le vrai ancien secret (le service refuse tout HS256, quelle que soit la clé). |
| 2 | Établissement | **Passe.** Sans en-tête : 403 `ESTABLISHMENT_REQUIRED` ; hôtel sans droits : 403 `ESTABLISHMENT_ACCESS_DENIED` ; bon hôtel : 200 ; permission manquante : 403 `INSUFFICIENT_PERMISSION`. Tous au format R6, avec `traceId`. |
| 3 | Premier flux réel | **À faire ensemble**, avec le scénario ajusté ci-dessous. |
| 4 | Paiement | **Passe en simulation** : le même `payment.succeeded` publié deux fois sur `atoo.payment` donne une seule ligne au compte. À refaire avec le parcours de paiement de l'appli (phase 10). |
| 5 | Contrats | **À faire ensemble** : passer les messages réels de la facturation dans `scripts/validate.py` (pas de Python sur le poste de Dev 3). Les tests du service vérifient déjà chaque champ obligatoire du contrat. |
| 6 | Erreurs | **Passe.** Un corps illisible part dans `billing.reservation-events.dlq` ; la confirmation suivante est traitée normalement. |

### Vérification 3 : le scénario ajusté

**Ce qui change.** La facturation n'émet **pas** de facture à la confirmation,
contrairement au simulateur d'atoo-infra. Une facture est un document
comptable : elle n'est émise que sur un compte **entièrement réglé**, par la
réception, ou par le voyageur après son départ. Facturer une réservation ni
payée ni consommée obligerait à émettre un avoir à chaque changement de dates
ou annulation.

**Le scénario**

1. Arrêter le simulateur : `docker compose stop simulateur-facturation`.
2. Lancer hebergement (`ATOO_DEV_ROUTES=true`), notification et la facturation.
3. Confirmer une réservation de test (`POST /api/v1/dev/reservations/confirmed`,
   avec `"email"`) : la facturation ouvre le compte.
4. Payer le séjour (paiement-service, ou `payment.succeeded` simulé) : le
   reste dû tombe à 0.
5. Émettre la facture. Au choix :
   - la réception : `POST /api/v1/billing/hotel/stays/{référence}/invoice`
     (jeton de `reception.test`, `X-Establishment-Id`) ;
   - le voyageur, après `stay.checked_out` :
     `POST /api/v1/billing/client/stays/{référence}/invoice` (jeton de
     `client.test`).
6. `invoice.generated` part sur `atoo.billing` ; l'e-mail arrive dans Mailpit.
   L'identifiant de trace de l'étape 5 se retrouve dans le `correlationId`.

**Pour aller plus loin, plus tard.** Le contrat prévoit `documentType:
RECEIPT`. Un reçu automatique à chaque paiement donnerait un e-mail dès le
paiement. Ce n'est pas fait ; à décider ensemble s'il le faut.

## Ce qu'on vous demande

**Paiement**

- Ajouter `establishmentId` à `payment.succeeded` et `payment.refunded`.
  Aujourd'hui, la facturation retrouve l'hôtel par la réservation ; avec le
  champ, elle pourrait refuser un paiement annoncé pour le mauvais hôtel.
- Les encaissements au comptoir arrivent ici par `payment.succeeded`
  (`channel: COUNTER`). Le message ne dit pas quel employé a encaissé : si
  l'hôtel en a besoin sur le compte, il faut un champ.

**Notification**

- `invoice.generated` : l'e-mail joint-il le PDF, ou donne-t-il un lien vers
  l'appli ? Pour le joindre, `notification-service` doit pouvoir lire le PDF
  avec son jeton de service : aujourd'hui, seuls le voyageur et l'hôtel le
  peuvent (un jeton de service reçoit 403). À nous dire, on l'ouvre en lecture
  seule.
- `contact.email` et `contact.phone` peuvent valoir `null` : ils étaient
  absents ou mal écrits dans `reservation.confirmed`.

**Hébergement**

- `reservation.confirmed` doit porter `contact.email` et `contact.phone`
  (même à `null`) : c'est ce que la facturation recopie dans
  `invoice.generated` pour que Notification envoie la facture.
- Le reste dû se lit par `GET /api/v1/internal/billing/stays/{référence}/balance`,
  avec le jeton `client_credentials` de `hebergement-service` (droit `read`).
- `staff.access.updated` doit porter, selon le rôle, les permissions
  `billing.collect` (réception : comptes, corrections demandées, factures, PDF)
  et `billing.adjust` (gérant : décisions sur les corrections, avoirs). Le
  propriétaire a tout.

**atoo-contracts**

- `invoice.generated` est marqué « proposé (à valider par Dev 3) » : Dev 3 le
  valide tel quel.
- Corriger l'exemple de `downloadPath` : `/api/v1/billing/documents/{documentId}/pdf`
  (et non `/api/v1/documents/…`). Le schéma accepte déjà les deux.
- Écrire ensemble F5 (services livrés) et F6 (montant qui change).

**Infra et passerelle**

- Passerelle : déjà faite (`/api/v1/billing/**` vers le port 5082, PDF compris). La facturation s'est alignée sur ce port.
- Dans `definitions.json`, une liaison `atoo.reservation` →
  `sejour.reservation-events` porte la clé `notification.commands`. Elle
  semble être une erreur de copie : à vérifier.

## À savoir

- **Doublons.** Un `invoice.generated` peut arriver deux fois (redémarrage
  entre l'envoi et sa confirmation en base) : écartez-les par `messageId`.
- **En-tête AMQP.** Le client RabbitMQ .NET ajoute `x-dotnet-pub-seq-no` aux
  messages publiés : il lui sert à suivre les confirmations. Ignorez-le.
- **Ordre des clés.** Le JSON publié est stocké en `jsonb` : l'ordre des clés
  peut différer de l'exemple du contrat. Le contenu est le même.
