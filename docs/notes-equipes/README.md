# Notes aux équipes : service Facturation

Chaque note dit ce qu'une équipe doit faire pour que le service marche avec le
reste d'Atoo. Le contrat complet est dans
[../contrat-facturation.md](../contrat-facturation.md).

| Équipe | Note |
| --- | --- |
| Équipe Java : infra, Hébergement, Paiement, Notification | [alignement.md](alignement.md) : état de l'étape 1, les six vérifications communes, ce qu'on vous demande |
| Application client (mobile) | [client-mobile.md](client-mobile.md) : « Mon séjour », facture et PDF |
| Atoo Business (web) | [business-web.md](business-web.md) : compte du séjour, corrections, factures, avoirs, PDF |
| Services du séjour (C#) | [services-sejour.md](services-sejour.md) : rapporter chaque service livré |

**Ce qui vaut pour toutes les équipes**

- **Identité.** Jetons Keycloak (RS256) : realm `client` pour les voyageurs,
  `business` pour le personnel et les comptes de service. L'hôtel d'un employé
  vient de l'en-tête `X-Establishment-Id`, et ses droits de la copie locale
  envoyée par Hébergement (`staff.access.updated`).
- **Entre services.** Jeton Keycloak `client_credentials`, jamais le jeton
  d'une personne. Les faits (réservations, paiements) arrivent par RabbitMQ ;
  les factures partent par `invoice.generated`.
- **Erreurs.** Corps commun à tous les services : réagir selon `code`, afficher
  `message`, citer `traceId` au support.
- **Trace.** Envoyer `X-Trace-Id` si vous en avez un : il revient dans la
  réponse, dans les journaux et dans les messages publiés.
