# Kridi Server — le carnet de crédit sur WhatsApp

Serveur ASP.NET Core (.NET 10) qui permet au commerçant de tenir son carnet en
envoyant **des messages ou des vocaux WhatsApp en darija** :

> 🎙️ « zid 50 درهم l si Mohamed, khda zit o sukkar »
>
> ➕ تسجل 50 درهم كريدي على Mohamed — 🛒 zit o sukkar — 💰 باقي عليه: 320 درهم  [↩️ إلغاء]

L'application mobile Kridi se synchronise avec ce serveur : ce qui est dit sur
WhatsApp apparaît dans l'app, et inversement.

## Commandes comprises

| Le commerçant écrit ou dit | Action |
|---|---|
| `zid 50 l mohamed khda zit` · `زيد 50 درهم لمحمد خدا زيت وسكر` | Crédit (le client est créé s'il n'existe pas) |
| `mohamed khlles 100` · `محمد خلص 100` | Paiement |
| `ch7al 3la mohamed` · `شحال على محمد` | Solde d'un client |
| `chkoun li 3lih` · `شكون اللي عليه` | Liste des clients qui doivent |
| `fakker mohamed` · `فكر محمد` | Rappel WhatsApp au client |
| `lghi` · `الغي` (ou le bouton « ↩️ إلغاء ») | Annuler la dernière opération (24 h) |
| `3awni` · `عاوني` | Aide |

Montants en dirhams ; « 1000 ryal » est converti (20 ryals = 1 DH). Les noms
sont retrouvés quelle que soit l'écriture : « mohamed » trouve « محمد العلوي ».

## Fonctionnement

```
WhatsApp ──webhook──▶ /webhooks/whatsapp ──file──▶ MessageWorker
                       (signature vérifiée)            │
                vocal ─▶ Azure Speech (ar-MA) ─▶ texte │
                                                       ▼
                  DarijaRuleParser (règles, gratuit) ──▶ commande
                  └─ si incomplet ou client inconnu ─▶ Claude (JSON structuré)
                                                       ▼
                                LedgerBot ─▶ SQLite ─▶ réponse WhatsApp
Application Kridi ◀──── /api/sync ────────────────────┘
```

- **Règles darija d'abord** : la plupart des messages sont compris sans appel
  externe. Claude (`claude-opus-5-5`, effort `low`, sortie JSON contrainte) ne sert
  que pour les phrases libres ou un nom de client inconnu. Sans clé API, seules les
  règles sont utilisées.
- Les refus de sécurité éventuels sont repris automatiquement par un modèle de
  repli (`fallbacks: "default"`, bêta `server-side-fallback-2026-07-01`).
- Le webhook répond tout de suite à Meta ; le traitement se fait en arrière-plan.
  Un message livré deux fois n'est traité qu'une fois.

## Démarrage local

```bash
cd server
dotnet test
dotnet run --project src/Kridi.Server
```

La configuration se fait par `appsettings.json` ou par variables d'environnement
(`WhatsApp__AccessToken`, `Speech__Key`, etc.). **Ne commitez jamais de secrets.**

| Réglage | Rôle |
|---|---|
| `Admin__Key` | Clé pour inscrire des commerces (`POST /api/shops`) |
| `WhatsApp__VerifyToken` | Jeton choisi par vous, saisi aussi chez Meta |
| `WhatsApp__AppSecret` | Secret de l'app Meta (vérifie la signature des webhooks) |
| `WhatsApp__AccessToken` | Jeton permanent (utilisateur système) de l'API WhatsApp Cloud |
| `WhatsApp__PhoneNumberId` | Identifiant du numéro WhatsApp Business |
| `WhatsApp__GraphVersion` | Version de l'API Graph (vérifiez la version courante chez Meta) |
| `Speech__Region`, `Speech__Key` | Ressource Azure AI Speech (vocaux) |
| `ANTHROPIC_API_KEY` | Clé Claude (facultative) ; `Anthropic__Enabled=false` pour la désactiver |
| `ConnectionStrings__Kridi` | Base SQLite (par défaut `kridi.db`) |

## Mise en place

### 1. WhatsApp Cloud API (Meta)
1. Créer une app sur developers.facebook.com, ajouter le produit **WhatsApp**.
2. Ajouter un numéro de téléphone professionnel ; noter son **Phone number ID**.
3. Créer un **utilisateur système** et un jeton permanent avec `whatsapp_business_messaging`.
4. Webhook : URL `https://votre-domaine/webhooks/whatsapp`, jeton de vérification =
   `WhatsApp__VerifyToken`, abonnement au champ **messages**.
5. Créer et faire approuver le modèle de rappel `kridi_reminder` (catégorie *Utility*,
   langue arabe) avec trois variables :
   `السلام {{1}}، تذكير من {{2}}: باقي عليك {{3}}. الله يخليك.`

Coûts : les réponses au commerçant dans les 24 h suivant son message sont des
conversations « service » ; les rappels aux clients sont des messages modèles
facturés par Meta. Consultez la grille tarifaire de Meta pour le Maroc.

### 2. Azure AI Speech (vocaux)
Créer une ressource **Speech** et renseigner `Speech__Region` et `Speech__Key`.
La langue `ar-MA` (arabe marocain) est utilisée ; les vocaux de plus de 60 s ne
sont pas pris en charge par l'API REST courte.

### 3. Inscrire un commerce
```bash
curl -X POST https://votre-domaine/api/shops \
  -H "X-Admin-Key: $ADMIN_KEY" -H "Content-Type: application/json" \
  -d '{"name":"Hanout Atlas","ownerPhone":"0612345678"}'
```
La réponse contient l'`apiToken` à saisir dans l'app Kridi (bouton 🎙️ ›
« ربط »), avec l'adresse du serveur. Seul le numéro `ownerPhone` peut écrire au bot.

## API de l'application

Toutes les routes `/api/*` (sauf l'inscription) exigent `Authorization: Bearer <apiToken>`.

| Méthode | Route | Rôle |
|---|---|---|
| GET | `/api/sync?since=<serverTime>` | Clients et opérations modifiés depuis la dernière synchro |
| GET / POST | `/api/customers` | Liste (avec soldes) / création |
| PUT / DELETE | `/api/customers/{id}` | Modification / suppression logique |
| GET / POST | `/api/customers/{id}/entries` | Opérations d'un client / ajout (montant > 0 crédit, < 0 paiement) |
| DELETE | `/api/entries/{id}` | Annulation |
| GET | `/health` | Supervision |

## Tests

- `dotnet test` : analyse darija (écritures arabe et latine), correspondance des
  noms, carnet (crédit, paiement, annulation, rappels), webhook signé, vocal,
  déduplication, API et isolation entre commerces.
- Test de bout en bout avec l'app Flutter : lancer le serveur, inscrire un
  commerce, envoyer « zid 50 l mohamed » au webhook, puis à la racine du dépôt :
  `KRIDI_SERVER_URL=http://127.0.0.1:5099 KRIDI_TOKEN=<apiToken> flutter test test/sync_e2e_test.dart`

## Limites

- Non testé ici contre les vrais services : envoi WhatsApp, Azure Speech et appel
  Claude (les tests utilisent des doubles). À valider avec vos comptes.
- SQLite et `EnsureCreated` conviennent à un pilote ; pour la production, passer à
  PostgreSQL avec des migrations EF Core et ajouter des sauvegardes.
- La reconnaissance de la darija n'est jamais parfaite : le bot répète ce qu'il a
  compris (« 🎙️ سمعت ») et propose toujours l'annulation.
