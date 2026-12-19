# Genesys Login Monitor

Application web qui affiche, pour chaque agent surveillé, **le dernier emplacement (approximatif) depuis lequel il s'est connecté à Genesys Cloud**. Elle reçoit les notifications d'authentification en temps réel, trouve la localisation de l'adresse IP, enregistre l'historique et met à jour un tableau de bord sans rechargement de page.

## Architecture

```mermaid
flowchart LR
  G[Genesys Cloud] -- "OAuth 2.0 (jeton)" --> T[GenesysTokenService]
  G -- "REST : utilisateurs, canal, abonnements" --> A[GenesysApi]
  G == "WebSocket (1 seule connexion)" ==> L[NotificationListener]
  S[Simulateur] --> L
  L --> P[AuthEventProcessor]
  P --> GEO[GeoLocationService]
  GEO -- HTTPS --> IP[(Service de géolocalisation IP)]
  P --> DB[(SQLite)]
  P -- SignalR --> UI[Tableau de bord]
  UI -- "API REST protégée (cookie)" --> API[Endpoints]
  API --> DB
```

## Choix techniques

- **Backend** : C# / ASP.NET Core (minimal API), Entity Framework Core + SQLite.
- **Frontend** : HTML, CSS et JavaScript servis par ASP.NET Core (dossier `wwwroot`) plutôt que React, pour éviter un second projet et Node.js. Le sujet autorise une alternative justifiée.
- **Temps réel navigateur** : SignalR. **Temps réel Genesys** : `ClientWebSocket` dans un `BackgroundService`.
- **Authentification de l'administrateur** : cookie sécurisé (HttpOnly, SameSite=Strict).

## Installation

Prérequis : .NET SDK 10 (LTS) et Git.

```bash
git clone <URL-du-dépôt>
cd GenesysLoginMonitor
dotnet restore
```

### Configuration (aucun secret dans le code)

Les secrets se règlent avec `user-secrets` (ou des variables d'environnement). Voir `appsettings.example.json`.

```bash
dotnet user-secrets init
dotnet user-secrets set "Admin:Username" "admin"
dotnet user-secrets set "Admin:Password" "UnMotDePasseSolide"
# Facultatif tant que vous testez avec le simulateur :
dotnet user-secrets set "Genesys:ClientId" "..."
dotnet user-secrets set "Genesys:ClientSecret" "..."
dotnet user-secrets set "Genesys:Region" "euw2.pure.cloud"
```

- La région est configurable (`Genesys:Region`). Exemple Londres : `euw2.pure.cloud`.
- Le service de géolocalisation se change avec `Geo:UrlTemplate` (par défaut `https://ipwho.is/{ip}`). Choisissez un service **approuvé** et en **HTTPS**.
- Sans identifiants Genesys, l'application démarre en **mode simulation** avec 5 agents fictifs.

### Base de données

```bash
dotnet tool install --global dotnet-ef
dotnet ef migrations add InitialCreate
dotnet ef database update
```

La base est aussi mise à jour automatiquement au démarrage.

### Lancer

```bash
dotnet run
```

Ouvrez l'adresse affichée (par exemple `http://localhost:5132`) et connectez-vous avec l'administrateur défini plus haut.

## Utilisation

1. **Agents** : cherchez, cochez les agents à surveiller, puis « Enregistrer ». Les abonnements Genesys se mettent à jour sans redémarrage.
2. **Tableau de bord** : total d'agents, agents localisés, état du service de notifications, dernière IP, pays, ville et date. Mise à jour automatique.
3. **Historique** : filtres par agent, nom, pays et dates, du plus récent au plus ancien.
4. **Simulateur** : envoie de fausses notifications pour tester sans connexion Genesys.

## Sécurité

- Le secret client reste côté serveur ; le navigateur ne le voit jamais.
- Aucun identifiant dans le code ; les journaux n'affichent ni secret ni jeton.
- Toutes les routes de l'API, le hub SignalR et les pages (sauf la connexion) exigent une session administrateur.
- En production, HTTPS est forcé (`UseHttpsRedirection` et `UseHsts`). Les appels à Genesys et au service de géolocalisation utilisent HTTPS / WSS.
- La géolocalisation IP est **approximative** et peut correspondre à un VPN, un proxy ou un fournisseur d'accès.

## Gestion des erreurs

Jeton expiré (renouvellement automatique, un nouvel essai sur 401), déconnexion WebSocket et canal expiré (reconnexion avec attente progressive, nouveau canal, réabonnement), échec d'abonnement, JSON invalide ou propriétés manquantes (ignorés et journalisés), géolocalisation indisponible ou limitée (localisation « inconnue »), erreur de base de données (journalisée, l'application continue).

## Scénarios de test (avec le simulateur)

| Scénario | Comment tester | Résultat attendu | Résultat obtenu |
|---|---|---|---|
| Connexion réussie | « Connexion réussie », IP 192.0.2.10 | Antananarivo s'affiche | |
| Autre IP | Même agent, IP 198.51.100.7 | La dernière localisation devient Paris | |
| Plusieurs agents | Deux agents, IP différentes | Chaque événement va au bon agent | |
| Même événement deux fois | Générer un ID, envoyer deux fois | « duplicate », une seule ligne | |
| IP manquante | « Adresse IP manquante » | Localisation « inconnue » | |
| Géolocalisation en panne | IP publique réelle sans internet | L'application continue | |
| Déconnexion WebSocket | Couper puis rétablir internet (avec Genesys) | Reconnexion automatique | |
| Jeton expiré | Attendre l'expiration (avec Genesys) | Nouveau jeton obtenu | |
| Événement sans rapport | « Événement sans rapport » | « ignored » | |
| Redémarrage | Arrêter puis relancer | L'historique est conservé | |
