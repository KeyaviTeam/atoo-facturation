# Notes aux équipes : service Facturation

Chaque note dit ce qu'une équipe doit faire pour que le service marche avec le
reste d'Atoo. Le contrat complet est dans
[../contrat-facturation.md](../contrat-facturation.md).

| Équipe | Note | Bloquant ? |
| --- | --- | --- |
| Authentification (Spring) | [auth.md](auth.md) : permissions `billing.collect` et `billing.adjust` | oui, pour l'hôtel |
| Réservation (Spring) | [reservation.md](reservation.md) : un point d'accès interne, une clé de service ; lire le reste dû ici | oui, pour tout |
| Paiement | [paiement.md](paiement.md) : rapporter chaque paiement et chaque remboursement | oui, pour les paiements en ligne |
| Services du séjour (C#) | [services-sejour.md](services-sejour.md) : rapporter chaque service livré | non, la caisse marche sans |
| Application client (mobile) | [client-mobile.md](client-mobile.md) : « Mon compte », facture et PDF | oui, pour l'intégration |
| Atoo Business (web) | [business-web.md](business-web.md) : caisse, corrections, factures, avoirs | oui, pour l'intégration |

**Ordre conseillé**

1. Auth et Réservation : le service ne fait rien sans eux.
2. Paiement.
3. Les deux applications.
4. Services du séjour.

En attendant, tout se teste sans Spring : voir le README, section « Tester en
local sans Spring ».

**Ce qui vaut pour toutes les équipes**

- Ce qui est déjà réglé avec Communication et Services du séjour vaut aussi
  ici :
  - même format de jeton ;
  - `establishmentPublicId` dans le jeton employé ;
  - `sub` au format UUID ;
  - même secret de développement.
- Les appels **entre services** passent par une **clé de service** (en-tête
  `X-Atoo-Service-Key`), jamais par le jeton d'une personne :
  - une clé par service appelant ;
  - au moins 32 caractères aléatoires ;
  - transmise par le coffre de secrets du déploiement, jamais par messagerie ni
    dans un dépôt.
