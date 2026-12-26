# Aiursoft Kahla

[![MIT licensed](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/aiursoftweb/kahla/blob/master/LICENSE)
[![Pipeline stat](https://badge-proxy.aiursoft.com/aiursoft/kahla/badges/master/pipeline.svg)](https://gitlab.aiursoft.com/aiursoft/kahla/-/pipelines)
[![Test Coverage](https://badge-proxy.aiursoft.com/aiursoft/kahla/badges/master/coverage.svg)](https://gitlab.aiursoft.com/aiursoft/kahla/-/pipelines)
[![S360 compliance](https://s360.aiursoft.com/badge.svg?project=aiursoft%2Fkahla)](https://s360.aiursoft.com/SupplyChain?tab=projects&project=aiursoft%2Fkahla&scope=baseline&ecosystem=all)
[![Man hours](https://manhours.aiursoft.com/r/github.com/aiursoftweb/kahla.svg)](https://manhours.aiursoft.com/r/github.com/aiursoftweb/kahla.html)
[![Website](https://img.shields.io/website?url=https%3A%2F%2Fkahla.aiursoft.com)](https://kahla.aiursoft.com)
[![Docker](https://img.shields.io/docker/pulls/aiursoft/kahla.svg)](https://hub.docker.com/r/aiursoft/kahla)

Kahla is a self-hosted, offline-first business messaging platform built on Aiursoft Template, ArrayDb, AiurObserver, AiurProtocol, and Angular 22.

![screenshot](./screenshot.png)

Default user name is `admin@default.com` and default password is `Admin@123456!`. Change the password before exposing the application.

## Overview

### What is Kahla?

Aiursoft Kahla delivers both a fast consumer chat experience and an administrative ERP server console from a single container and domain:

- **Dual single-domain experience**: Consumers sign in at `/` and use the zoneless Angular 22 SPA under `/app` (`/app#/conversations`, `/app#/contacts`, `/app#/settings`, `/app#/about`). Administrators receive an `Admin Dashboard` button on `/app#/about` leading to the Template/UiStack ERP portal at `/Dashboard/Index`.
- **O(1) partitioned storage & offline-first sync**: Server-side messages are stored in per-thread `Aiursoft.ArrayDb.Partitions` buckets (`MessagesDbFiles`) with bounded LRU handles and graceful shutdown flushing. The browser mirrors `[threadId, offset]` in native IndexedDB alongside a persistent `outbox` queue so thread switching, history browsing, and composing work instantaneously even across offline tunnels.
- **Single multiplexed WebSocket**: Each browser tab keeps one user-level `/api/ws` connection powered by `Aiursoft.AiurObserver.WebSocket.Server`, catching up missed offsets in one round trip and reconciling optimistic outbox commits upon reconnect.
- **Rich messaging protocol (`message-protocol-v2`)**: Supports `text` (with auto-links), `image` (batched 60-minute signed Vault thumbnails and lightbox), `voice`, `video`, `file`, `contact-card`, and `thread-invitation` segments, plus `replyTo` quote jumping.
- **Consent-based group Soft Invites & private Vault media**: Group invitations use stateless time-limited DataProtection tokens (`soft-invite` / `inspect` / `complete`) while 1-on-1 direct messages stay deduplicated. Avatars and group icons live in public Workspace storage; chat attachments stay isolated inside private Vault storage under `chat/{threadId}/` with inline audio/video HTTP 206 seeking and scheduled orphan cleanup (`OrphanChatStorageCleanupJob`).
- **Zero-config Web Push & flexible auth**: Automatically generates P-256 VAPID keys into `GlobalSettings` on first startup and inherits Template's switchable `Local` or `OIDC` authentication and `Sqlite` / `MySql` databases.

## Install with Docker

Run the installer with the desired port (omit it to choose an available port):

```bash
curl -fsSL https://raw.githubusercontent.com/aiursoftweb/kahla/master/install.sh | sudo bash -s -- 8080
```

Installation starts after three seconds; press Ctrl+C to cancel. Then open `http://localhost:8080`.

### apt package filesystem layout

When installed via `apt install aiursoft-kahla`, the following paths are created:

| Role | Path | `apt remove` | `apt purge` |
|------|------|:---:|:---:|
| Working directory & binaries | `/usr/share/aiursoft-kahla/` | ✓ | ✓ |
| Config file | `/etc/aiursoft-kahla/appsettings.json` | | ✓ |
| Runtime data (DB, storage, keys) | `/var/lib/aiursoft-kahla/` | | |
| systemd unit | `/lib/systemd/system/aiursoft-kahla.service` | ✓ | ✓ |

The config file is a dpkg conffile — kept on `remove`, deleted only on `purge`.
Runtime data under `/var/lib/aiursoft-kahla/` is user data and intentionally never removed by dpkg.

## Run manually

Requirements about how to run

1. Install [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [Node.js](https://nodejs.org/).
2. The .NET build automatically runs `npm ci` and `npm run build` in `src/Aiursoft.Kahla/wwwroot` (UiStack ERP assets) and `npm ci --include=dev` and `npm run build` in `src/Aiursoft.Kahla.Frontend` (Angular 22 consumer SPA outputting to `wwwroot/app`). Node.js and npm must be available when building from source.
3. Execute `dotnet run --project src/Aiursoft.Kahla/Aiursoft.Kahla.csproj -- --urls http://localhost:5000` to run the app.
4. Use your browser to view [http://localhost:5000](http://localhost:5000).

## Run in Microsoft Visual Studio

1. Install the requirements described above; the build prepares both frontend asset bundles automatically.
2. Open `Aiursoft.Kahla.sln`, select `Aiursoft.Kahla` as the startup project, and press `F5`.

## Run in Docker

First, install Docker [here](https://docs.docker.com/get-docker/).

Then run the following commands in a Linux shell:

```bash
image=aiursoft/kahla
appName=kahla
sudo docker pull $image
sudo docker run -d --name $appName --restart unless-stopped -p 5000:5000 --mount type=volume,source=$appName-data,target=/data $image
```

That will start a web server at `http://localhost:5000` and you can test the app.

The docker image has the following context:

| Properties  | Value                           |
|-------------|---------------------------------|
| Image       | aiursoft/kahla                  |
| Ports       | 5000                            |
| Binary path | /app                            |
| Data path   | /data                           |
| Config path | /data/appsettings.json          |

## Usage

Sign in at `/` using local accounts (or the configured OIDC provider) to enter the Kahla consumer chat application at `/app`. Create groups, search users and public groups in **Contacts**, paste or send stateless Soft Invite tokens, upload private Vault media attachments, and enable browser Web Push notifications in **Settings**.

### Administration & permissions

Users granted any administrative or governance permission claim see an **Admin Dashboard** button in `/app#/about` linking directly to `/Dashboard/Index`. The ERP portal separates moderation and system administration from private conversations:

- **`CanModerateReports` (`/Reports`)**: Review user-submitted abuse reports by status (`Pending`, `Resolved`, `Dismissed`), follow links to the reported thread metadata, and resolve, dismiss, or reopen cases.
- **`CanManageThreads` (`/Threads`)**: Metadata-only governance across group and direct message threads (member counts, message counts, and timestamps — private message bodies and previews are never displayed). Administrators can update group policy flags or permanently dissolve a thread (removing its relational row, ArrayDb partition, and Vault attachment directory).
- **`GlobalSettings` chat controls (`/GlobalSettings`)**:
  - `AllowUserCreateGroup` (default `True`): When `False`, only users with `CanManageThreads` can create new group threads.
  - `MaxChatAttachmentSizeMb` (default `100`, clamped to `1`–`500`): Caps upload grant sizes for private chat attachments.
  - `VapidPublicKey` / `VapidPrivateKey`: Auto-generated P-256 keys on first startup for zero-config Web Push (private key encrypted at rest via ASP.NET Core DataProtection).
- **Orphan media cleanup**: `OrphanChatStorageCleanupJob` runs periodically to remove unreferenced chat attachment directories left outside active thread records.

## Configuration

<a name="configuration-guide"></a>

The defaults run as a standalone application with SQLite, local accounts, local file storage, and no ClickHouse server. Change a setting only after preparing the dependency named in its comment.

The Docker image copies this file to `/data/appsettings.json` on its first start and keeps that copy on later starts. Mount `/data` as a persistent volume. To override a value without editing the file, use an environment variable with double underscores, such as `Storage__Path` or `AppSettings__OIDC__ClientSecret`.

```jsonc
{
  "ConnectionStrings": {
    // True: cache EF Core query results in this process. False: read from the database on every query.
    "AllowCache": "True",

    // Sqlite: use a local database file and no database server. MySql: use an external MySQL server.
    // When changing this value, also replace DefaultConnection with a connection string for that provider.
    "DbType": "Sqlite",
    // With Sqlite, this creates app.db in the process working directory and applies migrations at startup.
    "DefaultConnection": "DataSource=app.db"

    // MySql requires a reachable server, database, user, and password. The application applies migrations at startup.
    // sudo docker run -d --name db -e MYSQL_RANDOM_ROOT_PASSWORD=true -e MYSQL_DATABASE=kahla -e MYSQL_USER=kahla -e MYSQL_PASSWORD=kahla_password -p 3306:3306 hub.aiursoft.com/mysql
    //"DbType": "MySql",
    //"DefaultConnection": "Server=localhost;Database=kahla;Uid=kahla;Pwd=kahla_password;"
  },
  "Storage": {
    // Writable local directory for public Workspace files and token-protected private Vault files.
    // This is not an S3 or MinIO bucket.
    // The Docker image changes /tmp/data to /data; mount /data as a persistent volume in production.
    "Path": "/tmp/data",

    // Optional second hostname for this application's own /download endpoints; this is not an S3 or MinIO URL.
    // Example: set https://files.example.com, point that DNS name to this server, and add this Caddy route:
    // files.example.com {
    //     reverse_proxy 127.0.0.1:5000
    // }
    // Replace 127.0.0.1:5000 with the same upstream used by the web UI. Leave empty to use the UI hostname.
    "PublicOrigin": "",

    // False: verified images and configured media can open on the normal web hostname.
    // True: inline viewing works only through PublicOrigin; the same request on the UI hostname downloads the file.
    // True requires PublicOrigin plus DNS, TLS, and a reverse-proxy route to this same application instance.
    "RequireDedicatedInlineOrigin": false,

    // False: only verified images and SafeInlineMediaExtensions open in the browser; every other file downloads.
    // True: every file type may open through PublicOrigin, and HTML or SVG scripts may run there.
    // True requires RequireDedicatedInlineOrigin=true and a PublicOrigin that receives no application cookies.
    "AllowArbitraryInlineOnDedicatedOrigin": false,

    // File extensions allowed to open after content-signature validation. Empty means no extra audio, video, or SVG.
    // Supported values are mp3, mp4, ogg, svg, wav, and webm. This does not grant upload permission.
    "SafeInlineMediaExtensions": ["svg", "mp3", "mp4", "ogg", "wav", "webm"],

    // SVG opens only when svg is enabled above and its Workspace path starts with an entry in this list.
    // Example: [ "markdown-images" ]. Empty means every SVG downloads.
    "SafeInlineSvgSubfolders": ["project-logo"],

    // These values are copied into newly issued signed upload tokens; existing tokens keep their old policy.
    "UploadPolicy": {
      // False: a valid signed upload token is enough. True: the uploader must also be signed in to this application.
      "RequireAuthenticatedUser": false,

      // False: preserve spaces in uploaded file names. True: save each space as a hyphen.
      "ReplaceSpacesWithHyphens": false
    }
  },
  "AppSettings": {
    // Local: use built-in accounts and passwords. OIDC: redirect sign-in to an external identity provider.
    // OIDC also requires the OIDC section below and a provider callback URL of https://<web-host>/signin-oidc.
    "AuthProvider": "Local",

    // Empty: assign no automatic role. Otherwise, assign this role to every new local or OIDC user.
    // With Local, create the role first. With OIDC, the application creates it during account synchronization.
    "DefaultRole": "",

    // False: sign-in ends when the browser session closes. True: issue a persistent sign-in cookie.
    "PersistsSignIn": false,

    // This section is used only when AuthProvider is OIDC.
    "OIDC": {
      // Provider discovery base URL. It must be reachable by the application and should use HTTPS in production.
      "Authority": "https://auth.aiursoft.com/application/o/kahla",
      // Client identifier created for this application in the OIDC provider.
      "ClientId": "",
      // Client secret created by the provider. Set AppSettings__OIDC__ClientSecret instead of committing a real secret.
      "ClientSecret": "",

      // Claim containing role names. On every login, local roles are replaced by these roles plus DefaultRole.
      "RolePropertyName": "groups",
      // Required claim used as the local username when an OIDC account is first created.
      "UsernamePropertyName": "preferred_username",
      // Required claim copied to the local display name on every login.
      "UserDisplayNamePropertyName": "name",
      // Required unique email claim. The provider must keep it verified, unique, and stable.
      "EmailPropertyName": "email",
      // Required immutable account identifier. Keep this mapped to the standard OIDC sub claim.
      "UserIdentityPropertyName": "sub"
    },

    // This section is used only when AuthProvider is Local.
    "Local": {
      // True: show self-registration and allow new local accounts. False: existing users can sign in, but cannot register.
      "AllowRegister": true,
      // True: require only six characters. False: require eight characters with upper, lower, digit, and symbol.
      "AllowWeakPassword": true
    }
  },
  "GlobalSettings": {
    // Leave an entry commented to use the database value or built-in default.
    // Uncommenting an entry forces that value and overrides changes made in the administration UI.

    // True: users may change their display nickname. False: only administrators control it.
    // "Allow_User_Adjust_Nickname": "True",
    // Text shown as the brand name in the footer.
    // "BrandName": "Aiursoft",
    // URL opened when a user clicks the footer brand name.
    // "BrandHomeUrl": "https://www.aiursoft.com/",
    // Mainland China ICP license number. Empty hides it.
    // "Icp": "",
    // Application name shown in the web interface.
    // "ProjectName": "Aiursoft Kahla",
    // True: allow regular users to create new group threads. False: only thread managers can create groups.
    // "AllowUserCreateGroup": "True",
    // Maximum size in MB for private chat attachments (clamped between 1 and 500 MB).
    // "MaxChatAttachmentSizeMb": "100"
  },
  "Logging": {
    "LogLevel": {
      // Minimum level for application logs. Typical values: Debug, Information, Warning, Error, or None.
      "Default": "Information",
      // Separate minimum level for ASP.NET Core framework logs; Warning reduces routine request noise.
      "Microsoft.AspNetCore": "Warning",
      // Suppress routine EF Core SQL command logs to avoid log I/O bloat under load.
      "Microsoft.EntityFrameworkCore.Database.Command": "Warning"
    },
    "Clickhouse": {
      // False: do not send logs to ClickHouse. True: create TableName at startup and send logs in batches.
      // Before enabling, provide a reachable ClickHouse server and valid credentials in ConnectionString.
      "Enabled": false,
      // ClickHouse host, protocol, port, credentials, and database. Used only when Enabled is true.
      "ConnectionString": "Host=localhost;Protocol=http;Port=8123;User=default;Password=;Database=AspNetCoreLogs",
      // ClickHouse table created and used for application logs when Enabled is true.
      "TableName": "KahlaLogs"
    }
  },
  // ASP.NET Core Host-header allowlist; this is not a CORS setting.
  // * accepts every hostname. In production, use semicolon-separated names such as example.com;www.example.com.
  "AllowedHosts": "*"
}
```

### Shared settings

- `ConnectionStrings:AllowCache` caches EF Core query results in-process. Choose `Sqlite` for a local file or `MySql` for a prepared external database; change `DefaultConnection` with the provider. Migrations are applied at startup.
- `Storage:Path` is writable local file storage for Workspace and Vault. Kahla also persists ArrayDb message partitions under `<Storage:Path>/MessagesDbFiles` — mount `/data` persistently to keep both relational attachments and chat history across restarts. `PublicOrigin` is an optional second hostname routed to this same application's downloads, not an object-storage endpoint. Dedicated inline viewing requires its own DNS, TLS and reverse-proxy route; arbitrary inline content must use a cookie-free dedicated origin. Media/SVG allowlists constrain inline rendering (`mp3`, `mp4`, `ogg`, `svg`, `wav`, `webm`), not upload permission. Upload token policy changes apply to newly issued tokens.
- `AppSettings:AuthProvider` selects `Local` accounts or `OIDC`. OIDC requires a reachable authority, client settings and the HTTPS `/signin-oidc` callback. Configure role, username, display-name, email and immutable `sub` claims; synchronized OIDC roles and `DefaultRole` govern local membership. `PersistsSignIn` controls persistent cookies. Local registration and password requirements follow `AppSettings:Local`.
- Uncommented `GlobalSettings` values override the database-backed administration UI; commented entries leave its values or built-in defaults in use. Web Push VAPID keys are generated automatically on first startup when empty and can also be overridden via `GlobalSettings__VapidPublicKey` and `GlobalSettings__VapidPrivateKey`.
- `Logging:LogLevel` controls application/framework verbosity. `Logging:Clickhouse` is optional application-log export and requires a prepared reachable database when enabled.
- `AllowedHosts` is the ASP.NET Core Host-header allowlist, not CORS. Use the intended public hostnames for a deployment.

## Documentation

- [Design & architecture](docs/design.md)
- [Message protocol v2](docs/message-protocol-v2.md)
- [Message synchronization algorithm](docs/message-synchronization-algorithm.md)
- [Application configuration](src/Aiursoft.Kahla/appsettings.json)
- [Shared SDK contracts (source-only)](src/Aiursoft.Kahla.SDK/Aiursoft.Kahla.SDK.csproj)
- [Shared file manifest](ninja.yaml)

## How to contribute

### Browser tests

Run the Playwright tests with `dotnet test tests/Aiursoft.Kahla.Tests.csproj --filter 'TestCategory=Browser'`. The default browser is installed Google Chrome. Set `Kahla_TEST_BROWSER_EXECUTABLE` to use a specific compatible Chromium executable.

The common browser fixture captures console warnings, console errors, unhandled JavaScript exceptions, HTTP errors and failed requests across all pages in each test context. Warnings are logged without failing the test; unexpected errors and critical same-origin request failures fail an otherwise passing test after trace and screenshot capture. An existing test failure remains the primary failure. These checks cover only the pages and actions exercised by the tests.

Application-owned static resources are copied to the test output and the default avatar is initialized in the browser fixture. The application's existing frontend build supplies both npm asset bundles. No production or shared CI configuration changes are required.

There are many ways to contribute to the project: logging bugs, submitting pull requests, reporting issues, and creating suggestions.

Even if you have push rights on the repository, you should create a personal fork and create feature branches there when you need them. This keeps the main repository clean and your workflow cruft out of sight.

We're also interested in your feedback on the future of this project. You can submit a suggestion or feature request through the issue tracker. To make this process more effective, we're asking that these include more information to help define them more clearly.

## License

Licensed under the [MIT License](LICENSE).
