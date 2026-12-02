# DP World DocuFlow

Maîtrise des informations documentées du Terminal à conteneurs de Dakar (HSSE) : rédaction à partir de modèles,
circuit de validation, publication, signature de lecture, évidences terrain, tableaux de bord et rapports d'audit.

ASP.NET Core MVC (.NET 10) · EF Core 10 (SQLite, SQL Server, PostgreSQL) · htmx · Alpine.js · TipTap · Chart.js · QuestPDF · ClosedXML.

## Lancer en local (SQLite, une commande)

```bash
dotnet run --project HSSE --launch-profile http
```

Ouvrir http://localhost:5226. La base `HSSE/docuflow.db` est créée et remplie au premier démarrage.
Comptes de démonstration (mot de passe `Demo@2026!`, affiché sur l'écran de connexion en Development / Demo) :

| Matricule | Personne | Rôle |
|---|---|---|
| DKR0001 | Omar Diop | Super-admin |
| DKR0002 | Ibrahima Sow | Approbateur (Directeur du Terminal) |
| DKR0003 | Awa Ndiaye | Réviseur HSSE |
| DKR0004 | Fatou Sarr | Valideur (cheffe Opérations) |
| DKR0005 | Moussa Fall | Rédacteur (Opérations) |
| DKR0006 | Aminata Ba | Employée (Maintenance) |
| DKR0007 | Cheikh Mbaye | Auditeur |
| DKR0008 | Mame Diarra Niang | Gestionnaire documentaire |

Tests : `dotnet test HSSE.slnx`.

## Bases de données

`Database:Provider` = `Sqlite` (défaut), `SqlServer` ou `Postgres`, avec `ConnectionStrings:{Provider}`.
Si la variable `DATABASE_URL` (format `postgres://utilisateur:motdepasse@hôte:port/base`) existe, PostgreSQL est utilisé.
Les migrations (un dossier par fournisseur, `HSSE/Data/Migrations/*`) sont appliquées au démarrage.

```bash
# nouvelle migration, pour chaque fournisseur
dotnet ef migrations add Nom --project HSSE --context SqliteAppDbContext    --output-dir Data/Migrations/Sqlite
dotnet ef migrations add Nom --project HSSE --context SqlServerAppDbContext --output-dir Data/Migrations/SqlServer
dotnet ef migrations add Nom --project HSSE --context PostgresAppDbContext  --output-dir Data/Migrations/Postgres
```

## Déploiement sur Render

Le dépôt contient un `Dockerfile` et un Blueprint `render.yaml` (service web Docker + PostgreSQL, région Francfort).

1. Pousser le dépôt sur GitHub (branche `main`).
2. Sur https://dashboard.render.com : **New › Blueprint**, connecter GitHub, choisir le dépôt, puis **Apply**.
   Render crée la base `docuflow-db` et le service `docuflow`, et injecte `DATABASE_URL`.
3. Premier build : 5 à 10 minutes. Au démarrage, les migrations et les données de démonstration sont créées.
4. L'adresse publique est affichée sur la page du service (`https://docuflow-xxxx.onrender.com`).

Variables utiles (Render › service › Environment) :

| Variable | Rôle |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Demo` (comptes de démonstration) ou `Production` |
| `Seed__DemoData` | `false` pour ne pas créer les comptes de démonstration |
| `Bootstrap__AdminEmail`, `Bootstrap__AdminPassword` | premier Super-admin d'une base vide (production) |
| `Smtp__Host`, `Smtp__Port`, `Smtp__User`, `Smtp__Password`, `Smtp__From` | envoi réel des e-mails (sinon écrits dans les journaux) |
| `App__BaseUrl` | adresse publique pour les liens des e-mails (par défaut `RENDER_EXTERNAL_URL`) |
| `Storage__Provider` | `Database` (défaut, adapté au disque éphémère de Render) ou `LocalDisk` |

À savoir sur l'offre gratuite de Render :
- le service s'endort après 15 minutes sans visite ; le premier accès suivant prend 30 à 60 secondes. Les rappels et
  alertes manqués pendant le sommeil sont rattrapés au réveil (calculés à partir des dates) ;
- la base PostgreSQL gratuite expire au bout de 30 jours (passer à une offre payante pour la garder) ;
- les fichiers sont stockés en base, les clés de chiffrement des sessions aussi : rien n'est perdu à un redéploiement.

**Sécurité de la démonstration** : en environnement `Demo`, l'écran de connexion affiche les comptes et le mot de passe
de démonstration (dont un Super-admin). Ne partagez l'adresse qu'avec les personnes concernées, et passez en
`Production` avec `Seed__DemoData=false` pour un usage réel.

## Licences

QuestPDF est utilisé sous licence Community (gratuite pour les petites structures) : une licence commerciale sera
nécessaire en production DP World, ou une autre implémentation de `IPdfExportService`.
