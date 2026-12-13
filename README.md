
# Borderland Dreams platform

Changes to the main branch will be deployed to the test environment http://bl-dreams.runasp.net/

## What and how it works

***Clouds*** is a place where ***Dreams*** that belong together are happening.  

Each dream has a ***Main Dreamer***, but it can also have multiple ***Co-dreamers*** (only the main dreamer can delete their own dream).  
Dreamers can describe their dream and realize it by adding ***Budget Items***.

To create a dream a user must first ***Join The Cloud*** and create their dream during the ***Dreaming Period***, and they can edit until the ***Dream Edit Deadline***.

A user must also ***Join The Cloud***(and have an active BL membership status STILL A TODO) before they can participate in funding rounds.

A ***Funding Round*** is a period between two dates where users automatically gets ***Funds*** in their ***Wallets***, to give to dreams. A funding round sets all dreams that are in ***ReadyForFunding*** status to ***Active***.

When a funding round is over, all unspent funds get removed from the wallets and the cloud fund stats gets updated.

## Outbound email

Outbound email is sent through Resend. Set the API key as the `Resend__ApiKey` environment variable; do not put it in source control. Configure the verified sender address/name from **Admin Control Panel → Site-wide settings → Email**.

The send email page is available for admins within a cloud and is scoped to that cloud's dreams. It supports immediate or scheduled messages to all dreams, selected dreams, or dreams in a chosen status. At most one message per unique email address, they are of Resend email type "Transactional email" and are sent in batches. Personalized and/or event-driven communication, for example confirmation and password/account messages are also of Resend email type "Transactional email".


Dream creators receive an automatic welcome email after creating a dream. 
Each cloud can customize and enable or disable its dream welcome email in **Admin Control Panel → Edit Cloud**. Use `{DreamName}` in either field to insert the dream's name.

## External login (Medskapa OIDC)

To test external login locally against the Medskapa membership portal staging environment, register the exact localhost callback URI `https://localhost:7137/signin-oidc` (used by the `https` launch profile and `./run-local.sh`) on the Medskapa OIDC client and store the client settings in `dotnet user-secrets` (never commit secrets to source control):

```sh
dotnet user-secrets --project Borderland.Dreams.Web set "Authentication:Medskapa:Authority" "https://<medskapa-staging-host>"
dotnet user-secrets --project Borderland.Dreams.Web set "Authentication:Medskapa:ClientId" "<client-id>"
dotnet user-secrets --project Borderland.Dreams.Web set "Authentication:Medskapa:ClientSecret" "<client-secret>"
```

Equivalent environment variables (`Authentication__Medskapa__Authority`, `Authentication__Medskapa__ClientId`, and `Authentication__Medskapa__ClientSecret`) can also be used. Optionally set `Authentication:Medskapa:DisplayName` to customize the login button label (defaults to `Medskapa`).

When either `Authentication:Medskapa:Authority` or `Authentication:Medskapa:ClientId` is omitted or blank, the `Medskapa` OIDC scheme is not registered and the application and local email/password login continue to run normally.

## Admins
Admin can
1. Create clouds
1. Create, edit, publish and hide any dream at any-ish time
1. Access the Admin Control Panel in a cloud to manage  
    1. Cloud settings
    1. Users and wallets (you can manually update wallets)
    1. Tags
    1. Funding rounds (will automatically start/end on set time)


## Getting The Project Started

### Prerequisites

- Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) version specified in [global.json](global.json). Run `dotnet --version` from the repository root to verify the selected SDK.
- Install Docker Compose for the local PostgreSQL database.

### Build and Run

1. Restore packages and build
    ```sh
    dotnet restore
    dotnet build
    ````

2. Start the local PostgreSQL database
    ```sh
    docker compose up -d db
    ```

   Compose publishes PostgreSQL on `localhost:5433` (container port `5432`).

3. Run the app. In Development it applies pending PostgreSQL migrations on startup, but does not insert sample data.
    ````
    dotnet run --project Borderland.Dreams.Web
    ````

### Managing the local database

Run these commands from the repository root. Docker Compose keeps the database data in the
`postgres-data` volume. The development credentials are defined in [compose.yaml](compose.yaml)
and should only be used locally.

```sh
# Start the database
docker compose up -d db

# Check whether it is running and healthy
docker compose ps

# Follow database logs (Ctrl+C stops following logs, not the database)
docker compose logs -f db

# Open a PostgreSQL shell
docker compose exec db psql -U dreams -d dreams

# Check readiness from inside the container
docker compose exec db pg_isready -U dreams -d dreams

# Stop and remove the container and network; keep the database volume
docker compose down
```

The app connects from the host at `localhost:5433` (PostgreSQL listens on `5432` inside the
container). The Development app applies pending migrations automatically at startup. To apply
migrations without starting the app:

```sh
ASPNETCORE_ENVIRONMENT=Development dotnet ef database update \
  --project Borderland.Dreams.Web \
  --startup-project Borderland.Dreams.Web \
  --context ApplicationDbContext
```

To insert development sample data after migrations have been applied, run this from the repository root:

```sh
docker compose exec -T db psql -U dreams -d dreams < Borderland.Dreams.Web/Data/DevelopmentSeed.sql
```

The script is PostgreSQL-specific and safe to rerun. It creates `admin@dreams.com` and `user@dreams.com` with password `password1`, a test Cloud and Dream. These credentials and records are for local development only.

To recreate the database from scratch, remove the Compose volume:

```sh
docker compose down -v
docker compose up -d db
```

**Warning:** `docker compose down -v` permanently deletes the local database and all its data.

For Fly.io, attach a PostgreSQL database so Fly provides `DATABASE_URL`. The configured release command applies migrations before the new app version starts. Keep database credentials in Fly secrets, never in `fly.toml`.

#### Initial production admin

The normal Fly deployment only applies migrations; it does not create development users or demo data. To create the first production admin, replace the example values below and run this from the repository root to temporarily set the Fly secrets `ProductionBootstrap__AdminEmail` and `ProductionBootstrap__AdminPassword`:

```sh
fly secrets set \
  ProductionBootstrap__AdminEmail="admin@example.com" \
  ProductionBootstrap__AdminPassword="replace-with-a-strong-password"
```

Then run this once from the repository root:

```sh
fly ssh console -C 'dotnet Borderland.Dreams.Web.dll --bootstrap-production'
```

The command is restricted to the Production environment, applies pending migrations, and creates only the admin account. It is safe to repeat for the same admin email: it will not change that user's password. If that email already belongs to a non-admin account, the command stops without promoting it.

Remove the two temporary secrets after a successful bootstrap:

```sh
fly secrets unset ProductionBootstrap__AdminEmail ProductionBootstrap__AdminPassword
```

Do not use the development seeder for production; it creates test users and demo data.

### General info
* PostgreSQL is used by the app in development and production.
* Database-backed tests use SQLite in isolated test databases; they do not require PostgreSQL or Docker.
* Using [Entity Framework (EF) Migrations](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/?tabs=dotnet-core-cli) for database stuff
* Optional local sample users and data can be inserted with [DevelopmentSeed.sql](Borderland.Dreams.Web/Data/DevelopmentSeed.sql).
* More test data can be generated in the admin control panel menu
* Text editor for page info and dream description [Wysi](https://wysi.js.org) is a simple WYSIWYG text editor (What You See Is What You Get)