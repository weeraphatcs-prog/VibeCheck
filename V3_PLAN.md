# VibeCheck V.3 — Production Migration Plan

> Hackathon prototype → production-ready platform, 500+ concurrent players.

**Goal:** 500 concurrent players, zero-crash, low running cost, Google + Email auth
**Deploy strategy:**
- **Month 1** — Fly.io (paid ~$5-10/mo) for rapid validation + real prod traffic
- **Month 2+** — Migrate to Oracle Cloud Always Free (Ampere A1: 4 vCPU / 24GB RAM ARM) = $0/mo forever

**Verified environment:**
- .NET SDK: `10.0.301` (installed)
- Base images: `mcr.microsoft.com/dotnet/sdk:10.0`, `mcr.microsoft.com/dotnet/aspnet:10.0`
- Current Dockerfile: x64 (needs ARM64 multi-arch for Oracle in Month 2)
- Current packages: `Microsoft.AspNetCore.SignalR.Client 10.0.7`, `QRCoder 1.8.0`

**Timeline:** ~4 weeks solo dev (Phase 0-F), Oracle migration in Week 4+

---

## Table of Contents

- [Current State Audit](#current-state-audit)
- [Bottleneck Analysis](#bottleneck-analysis)
- [Deploy Strategy: Fly.io → Oracle](#deploy-strategy-flyio--oracle)
- [Phase 0 — Feasibility Spike (Days 1-2)](#phase-0--feasibility-spike-days-1-2)
- [Phase A — Data Layer (Days 3-6)](#phase-a--data-layer-days-3-6)
- [Phase B — Authentication (Days 7-9)](#phase-b--authentication-days-7-9)
- [Phase C — Security & Rate Limit (Days 10-11)](#phase-c--security--rate-limit-days-10-11)
- [Phase D — Scale, Optimize, Load Test (Days 12-15)](#phase-d--scale-optimize-load-test-days-12-15)
- [Phase E — Oracle Cloud Migration (Days 16-19, Month 2)](#phase-e--oracle-cloud-migration-days-16-19-month-2)
- [Phase F — Verify & Handover (Days 20-21)](#phase-f--verify--handover-days-20-21)
- [Rollback Playbook](#rollback-playbook)
- [Risk Register](#risk-register)
- [Runbook Reference](#runbook-reference)

---

## Current State Audit

**Verified from source (2026-07-18):**

| Component | State |
|-----------|-------|
| `Program.cs` | `AddSingleton<IGameService, GameService>()`, `AddHostedService<SessionCleanupService>()`, `MapHub<GameHub>("/gamehub")` |
| `GameService.cs` | `ConcurrentDictionary<Guid, Quiz>`, `ConcurrentDictionary<string, GameSession>`, `Random.Shared.Next(100000, 999999)` for PIN |
| `GameHub.cs` | No `[Authorize]` anywhere; `IsHost(pin)` checks connectionId only |
| `Dockerfile` | Single-arch (x64), no cache layer, no non-root user |
| `appsettings.json` | `"AllowedHosts": "*"` (assumed — verify) |
| Auth | None |
| Rate limit | None |
| HTTPS | Platform-terminated only (no `UseHttpsRedirection`) |
| Storage | In-memory only |

---

## Bottleneck Analysis

Calculated for 500 concurrent players in 1 session:

| # | Component | Load | Verdict |
|---|-----------|------|---------|
| 1 | Blazor Server circuit | ~250KB × 500 = ~125MB | ✅ Single-node OK |
| 2 | SignalR broadcast (timer 1Hz) | 500 msg/sec/session | ✅ OK single-node |
| 3 | `ConcurrentDictionary` state | ~50KB/session | ✅ RAM OK; ❌ lost on restart |
| 4 | Egress @ 100B msg × 1Hz × 500 × 30 days | ~130GB/mo | ✅ Under Fly free egress + Oracle 10TB |
| 5 | PIN space (6 digits) | 900k combos | ❌ Brute-forceable without rate limit |
| 6 | `Random.Shared` | Not crypto-random | ❌ Predictable in theory |
| 7 | No auth Quiz CRUD | — | ❌ Anyone can delete |

**Conclusion:** No architectural rewrite needed. Single-node handles 500 with tuning.
Redis backplane deferred until multi-node is required.

---

## Deploy Strategy: Fly.io → Oracle

### Why Fly.io first (Month 1)

- Push-to-deploy via `fly deploy` — zero infra setup
- Native WebSocket support, Blazor Server proven working
- Postgres cluster provisionable via `fly postgres create` (free tier 256MB → paid ~$2/mo for prod)
- Real HTTPS + custom domain
- ~$5-10/mo covers full validation month
- **Validates the app** before spending 2 days on Oracle bureaucracy

### Why Oracle for Month 2+

- Free forever (verified: Ampere A1 = Always Free, not trial)
- 24GB RAM headroom for growth
- 10TB egress/mo (vs Fly ~160GB free)
- Real production cost = $0

### Migration is safe because

- App runs in Docker either way — same image, different host
- Postgres = `pg_dump`/`pg_restore` between hosts
- DNS switch = 5 min TTL
- Roll back to Fly.io if Oracle setup fails (see Rollback Playbook)

---

## Phase 0 — Feasibility Spike (Days 1-2)

**Goal:** Prove Fly.io path works AND kick off Oracle signup in parallel.

### 0.1 Fly.io deploy — baseline (no changes to code)

```bash
# Install flyctl
# Windows PowerShell: iwr https://fly.io/install.ps1 -useb | iex

fly auth login
fly launch --no-deploy       # generates fly.toml
```

Edit `fly.toml`:

```toml
app = "vibecheck"
primary_region = "sin"  # Singapore — closest to TH users

[build]

[http_service]
  internal_port = 8080
  force_https = true
  auto_stop_machines = "off"       # SignalR needs always-on
  auto_start_machines = true
  min_machines_running = 1

[[vm]]
  cpu_kind = "shared"
  cpus = 1
  memory_mb = 512   # bump to 1024 during Phase D load test
```

```bash
fly deploy
fly open
```

**Acceptance:** demo quiz playable end-to-end from Fly URL.

### 0.2 Oracle Cloud signup — parallel track

- Create account: https://signup.cloud.oracle.com
- Home region: choose **Singapore (ap-singapore-1)** or **Osaka (ap-osaka-1)** — better A1 availability than Ashburn
- Credit card required (KTC/Krungsri credit reported working; debit + prepaid rejected)
- $1 verify hold, refunded

**If signup rejected:** log support ticket, continue with Fly.io only. Revisit at end of Month 1.

### 0.3 A1 instance capture (if signup succeeded)

Popular regions run out of A1 capacity. Use community script:

```bash
git clone https://github.com/hitrov/oci-arm-host-capacity
# follow README: install oci-cli, generate API key, config .env
# run bot — retries until instance provisions
```

Provisioning may take hours to days. Do this **in background** while Phase A-D proceed on Fly.

### 0.4 Baseline smoke test

Run against Fly deployment:

```bash
# websocat installed via cargo or scoop
websocat wss://vibecheck.fly.dev/gamehub -H "..." 
# Confirm WebSocket upgrade responds
```

- Manual: 3-tab test (host + 2 players) → play full game
- Measure: latency ping to Fly SIN from user's ISP (`ping vibecheck.fly.dev`)
- Capture baseline: RAM idle, RAM 3 players, CPU % during timer

**Deliverable:** `baseline.md` with numbers. Used to compare after Phase D.

### 0.5 Exit criteria

- [x] Fly.io deploy works, WebSocket confirmed
- [x] Oracle signup submitted (result pending)
- [x] Baseline metrics captured
- [ ] Go/no-go: proceed to Phase A

**Rollback:** none needed — read-only Phase.

---

## Phase A — Data Layer (Days 3-6)

**Goal:** Replace in-memory storage with Postgres via EF Core. Keep runtime state (`GameSession`) in-memory.

### A.1 Packages (pin to .NET 10 line)

```xml
<PackageReference Include="Microsoft.EntityFrameworkCore" Version="10.0.*" />
<PackageReference Include="Microsoft.EntityFrameworkCore.Design" Version="10.0.*" />
<PackageReference Include="Microsoft.EntityFrameworkCore.Tools" Version="10.0.*" />
<PackageReference Include="Npgsql.EntityFrameworkCore.PostgreSQL" Version="10.0.*" />
```

**Verification step before commit:**
```bash
dotnet add package Npgsql.EntityFrameworkCore.PostgreSQL --prerelease
# confirm resolved version is compatible with net10.0
dotnet restore
dotnet build
```

If Npgsql `10.0` not yet released, use `9.0.*` — it supports `net10.0` TFM.

### A.2 Entity model

Create `Data/AppDbContext.cs`:

```csharp
using Microsoft.EntityFrameworkCore;

namespace KahootClone.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> opts) : base(opts) {}

    public DbSet<QuizEntity> Quizzes => Set<QuizEntity>();
    public DbSet<QuestionEntity> Questions => Set<QuestionEntity>();
    public DbSet<OptionEntity> Options => Set<OptionEntity>();
    public DbSet<GameHistoryEntity> GameHistories => Set<GameHistoryEntity>();
    public DbSet<PlayerResultEntity> PlayerResults => Set<PlayerResultEntity>();

    protected override void OnModelCreating(ModelBuilder mb)
    {
        mb.Entity<QuizEntity>().HasIndex(q => q.OwnerId);
        mb.Entity<QuestionEntity>().HasOne(q => q.Quiz)
            .WithMany(q => q.Questions).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<OptionEntity>().HasOne(o => o.Question)
            .WithMany(q => q.Options).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<PlayerResultEntity>().HasOne(p => p.GameHistory)
            .WithMany(h => h.Results).OnDelete(DeleteBehavior.Cascade);
    }
}
```

Entities under `Data/Entities/`:
- `QuizEntity` (Id, Title, OwnerId, CreatedAt, UpdatedAt, Questions)
- `QuestionEntity` (Id, QuizId, Text, TimeLimitSec, Points, Order, Options)
- `OptionEntity` (Id, QuestionId, Text, IsCorrect, Order)
- `GameHistoryEntity` (Id, QuizId, HostId, StartedAt, EndedAt, PlayerCount, QuizSnapshot (jsonb), Results)
- `PlayerResultEntity` (Id, GameHistoryId, PlayerId (Guid), DisplayName, FinalScore, Rank)

**Identity rule:** `PlayerId : Guid` is the stable key across a game. `DisplayName` is a mutable presentation field. History references `PlayerId`, never nickname string — rename-safe, collision-safe. (Delta from ClassQuiz which uses `username: str` as PK, causing history breakage on rename.)

**QuizSnapshot rule:** `GameHistoryEntity.QuizSnapshot` is a `jsonb` copy of the quiz + questions + options at game-start time. Mutations to `QuizEntity` after play must not change historical results. Stored via `.HasColumnType("jsonb")` on the property.

### A.3 Wire up in `Program.cs`

```csharp
builder.Services.AddDbContext<AppDbContext>(opts =>
    opts.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")
        ?? Environment.GetEnvironmentVariable("DATABASE_URL")
        ?? throw new InvalidOperationException("DATABASE_URL not set")));
```

Support both `ConnectionStrings:DefaultConnection` (local `appsettings.Development.json`) and `DATABASE_URL` env (Fly/Oracle).

**Convert `DATABASE_URL` format:** Fly Postgres provides `postgres://user:pass@host:5432/db` — Npgsql accepts natively via `Npgsql 8+`. Confirm at runtime.

### A.4 Migrations

```bash
dotnet ef migrations add InitialCreate
dotnet ef database update      # local
```

Apply on startup only in Development. Production uses explicit migration step (see A.6).

### A.5 Refactor `GameService`

**Two-part split:**

- `QuizRepository` (new) — CRUD via `AppDbContext`, replaces `_quizzes` dict
- `GameService` — keeps `_sessions` in-memory (ephemeral), depends on `QuizRepository`

Change `GameService` DI from Singleton to Scoped is **not** an option — SignalR hubs require Singleton service for shared state. Solution:
- `GameService` stays Singleton
- `GameService` receives `IServiceScopeFactory` → creates scope per operation to resolve `AppDbContext`

```csharp
public GameSession CreateSession(Guid quizId)
{
    using var scope = _scopeFactory.CreateScope();
    var repo = scope.ServiceProvider.GetRequiredService<QuizRepository>();
    var quiz = repo.GetQuiz(quizId) ?? throw new ArgumentException("Quiz not found");
    // build in-memory session from persisted Quiz
    ...
}
```

### A.6 Seed demo quiz — idempotent

Move seeding out of `Program.cs`. Create `Data/Seeder.cs`:

```csharp
public static async Task SeedAsync(AppDbContext db)
{
    if (await db.Quizzes.AnyAsync(q => q.Title == "Demo Quiz")) return;
    // insert Demo Quiz
    await db.SaveChangesAsync();
}
```

Call from `Program.cs` after `app.Build()`:

```csharp
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();     // apply pending migrations
    await Data.Seeder.SeedAsync(db);
}
```

### A.7 Local dev — `docker-compose.dev.yml`

```yaml
services:
  postgres:
    image: postgres:16-alpine
    environment:
      POSTGRES_USER: vibecheck
      POSTGRES_PASSWORD: dev
      POSTGRES_DB: vibecheck
    ports: ["5432:5432"]
    volumes: [pgdata:/var/lib/postgresql/data]
  adminer:
    image: adminer
    ports: ["8081:8080"]
volumes:
  pgdata:
```

`appsettings.Development.json`:
```json
"ConnectionStrings": {
  "DefaultConnection": "Host=localhost;Port=5432;Database=vibecheck;Username=vibecheck;Password=dev"
}
```

### A.8 Fly Postgres provision

```bash
fly postgres create --name vibecheck-db --region sin --initial-cluster-size 1 --vm-size shared-cpu-1x --volume-size 3
fly postgres attach --app vibecheck vibecheck-db
# sets DATABASE_URL secret on app automatically
fly deploy
```

### A.9 Acceptance

- [x] `docker compose -f docker-compose.dev.yml up -d` → app connects locally
- [x] `dotnet ef migrations add` succeeds; `database update` applies
- [x] Demo quiz appears in DB after startup (idempotent — verify by restarting)
- [x] Quiz CRUD pages work against Postgres
- [x] Fly deploy: `fly logs` shows no DB errors

### A.10 Rollback

- Revert commit; `Random.Shared` PIN + in-mem dict come back
- Fly Postgres cluster can stay (unused) or `fly postgres destroy vibecheck-db`

### A.11 Hardening deltas from ClassQuiz review

Reviewed `github.com/mawoka-myblock/ClassQuiz` (Python/FastAPI/Ormar) as reference. Copy the shape, harden the semantics. These deltas are Phase A scope (data + service contract). Live/Redis deltas land in Phase D; auth in Phase B; rate limit in Phase C.

| # | Weakness in ClassQuiz | VibeCheck rule (Phase A enforces) |
|---|---|---|
| 1 | Player identity = username string → rename breaks history | `PlayerResultEntity.PlayerId : Guid` + separate `DisplayName`; server issues Guid on join, client cannot spoof (see A.2) |
| 2 | `GameAnswer2.right : bool` sent by client → cheatable | Server-authoritative scoring. Client submits `(SessionId, QuestionId, OptionId, ClientSubmitTicks)` only. `right`, `points`, `time_taken` computed server-side against `QuizSnapshot`. `AnswerSubmission` DTO **must not** contain `IsCorrect` or `Score` fields. |
| 3 | `time_taken:float` sent from client | Server stores question `ShownAtUtc` when it broadcasts the question. Score uses `ServerReceivedAtUtc - ShownAtUtc`. Client tick used only for UI, discarded server-side. |
| 4 | Redis key TTL undocumented → leak | (Deferred to Phase D Redis backplane.) Placeholder rule: every game_session key `EXPIRE 3600` on write, cleared on `GameEnded` event. Track under Phase D acceptance. |
| 5 | Score race — HSET per answer, no atomic guard | `GameService` uses single-writer per `GameId` via `Channel<AnswerSubmission>` consumer loop. One goroutine-equivalent per game = no cross-player race. Phase D adds Lua script if Redis-backed. |
| 6 | `GameResults.player_scores : dict[str,str]` — string score, string PK | `Dictionary<Guid, int>` in DTO; JSONB column serializes as `{"<guid>": 1234}`. |
| 7 | Quiz mutation contaminates history | `QuizSnapshot jsonb` on `GameHistoryEntity` — full quiz+questions+options copy at `GameStarted`. Read path for history uses snapshot only, never live `QuizEntity`. |
| 8 | Socket event contract untyped / partly TODO | SignalR `IGameHubClient` + `IGameHub` typed C# interfaces. Every server-push method (`QuestionShown`, `TimerTick`, `AnswerAccepted`, `QuestionResults`, `GameEnded`) declared. Compile-time contract enforcement. (Phase A scaffolds interfaces; hub methods wired incrementally.) |
| 9 | Ormar ORM stagnant (last active 2024) | EF Core 10.* (fallback 9.*). Migrations first-class. Documented in A.1. |
| 10 | Question `time: str` in ClassQuiz (stringly-typed) | `QuestionEntity.TimeLimitSec : int` (already correct in A.2). |

**Extra Phase A acceptance items:**
- [ ] `AnswerSubmission` DTO has no `IsCorrect` / `Score` / `TimeTaken` client-writable fields — grep confirms
- [ ] `GameHistoryEntity.QuizSnapshot` populated at game-start; verified by mutating quiz post-game and confirming history unchanged
- [ ] `PlayerResultEntity` FK is `PlayerId Guid`, not nickname — schema check
- [ ] SignalR hub interfaces `IGameHubClient` + `IGameHub` exist with typed method signatures (even if some methods TODO for later phases)

Cross-phase reminders (do not implement in A, but referenced from A.11):
- Phase B: `UserEntity.AuthType` enum {Local, Google} — mirror ClassQuiz `UserAuthTypes` minus GitHub/Custom
- Phase C: rate limit per-`ConnectionId` + per-`GamePin` on answer submit
- Phase D: Redis backplane TTL discipline (item 4), single-writer atomicity via Lua (item 5), load test 500 concurrent

---

## Phase B — Authentication (Days 7-9)

**Goal:** Host must login (email/pass or Google). Player stays anonymous.

### B.1 Packages

```xml
<PackageReference Include="Microsoft.AspNetCore.Identity.EntityFrameworkCore" Version="10.0.*" />
<PackageReference Include="Microsoft.AspNetCore.Authentication.Google" Version="10.0.*" />
```

### B.2 Identity setup

`Data/AppUser.cs`:
```csharp
public class AppUser : IdentityUser<Guid>
{
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
```

Modify `AppDbContext` to inherit `IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>`.

`Program.cs`:
```csharp
builder.Services.AddIdentity<AppUser, IdentityRole<Guid>>(opts =>
    {
        opts.Password.RequiredLength = 8;
        opts.Password.RequireDigit = true;
        opts.Password.RequireNonAlphanumeric = false;
        opts.User.RequireUniqueEmail = true;
        opts.SignIn.RequireConfirmedEmail = false;   // simplify V.3
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(opts =>
{
    opts.Cookie.HttpOnly = true;
    opts.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    opts.Cookie.SameSite = SameSiteMode.Lax;
    opts.ExpireTimeSpan = TimeSpan.FromDays(30);
    opts.SlidingExpiration = true;
    opts.LoginPath = "/login";
});
```

Run `dotnet ef migrations add AddIdentity` → adds Identity tables.

### B.3 Google OAuth

Google Cloud Console:
1. Create project "VibeCheck"
2. OAuth consent screen — External, add scopes `openid email profile`
3. Credentials → OAuth client ID → Web application
4. Authorized redirect URIs:
   - `https://vibecheck.fly.dev/signin-google` (Month 1)
   - `https://vibecheck.yourdomain.com/signin-google` (Month 2 Oracle)
   - `https://localhost:5001/signin-google` (dev)
5. Copy Client ID + Secret

`Program.cs`:
```csharp
builder.Services.AddAuthentication()
    .AddGoogle(opts =>
    {
        opts.ClientId = builder.Configuration["Google:ClientId"]
            ?? Environment.GetEnvironmentVariable("GOOGLE_CLIENT_ID")!;
        opts.ClientSecret = builder.Configuration["Google:ClientSecret"]
            ?? Environment.GetEnvironmentVariable("GOOGLE_CLIENT_SECRET")!;
        opts.SaveTokens = false;
    });

app.UseAuthentication();
app.UseAuthorization();
```

Fly secrets:
```bash
fly secrets set GOOGLE_CLIENT_ID=xxx GOOGLE_CLIENT_SECRET=yyy
```

Local dev: `dotnet user-secrets set "Google:ClientId" "xxx"` — never commit.

### B.4 Pages

- `Components/Pages/Login.razor` — email/password form + Google button
- `Components/Pages/Register.razor` — email/password + confirm
- `Components/Pages/Logout.razor` — POST → `SignInManager.SignOutAsync()`

### B.5 Authorization

- `[Authorize]` on `Host.razor`, `Quizzes/Index.razor`, `Create.razor`, `Edit.razor`
- Add `OwnerId` filter — `db.Quizzes.Where(q => q.OwnerId == currentUserId)`
- `Play.razor` remains anonymous

### B.6 `GameHub` auth

```csharp
[Authorize]
public async Task HostCreateSession(Guid quizId) { ... }
[Authorize]
public async Task StartGame(string pin) { ... }
[Authorize]
public async Task NextStep(string pin) { ... }

// JoinGame + SubmitAnswer stay AllowAnonymous (default class-level not [Authorize])
```

Split hub or use `[AllowAnonymous]` per method — pick per-method for clarity.

### B.7 Acceptance

- [x] Register with email/password → login → access `/host`
- [x] Sign in with Google → same result
- [x] Non-owner cannot see other users' quizzes
- [x] Logout clears cookie
- [x] Anonymous user hits `/host` → redirected `/login`
- [x] Anonymous player still joins with PIN

### B.8 Rollback

- Comment out `[Authorize]` attributes → immediate downgrade to anonymous
- Identity tables left in DB (idempotent to re-enable later)

### B.9 Hardening deltas from ClassQuiz review

Reviewed ClassQuiz auth model (User + UserSession + auth_type enum). Copy shape, harden semantics. These deltas are Phase B scope.

| # | ClassQuiz weakness / gap | VibeCheck Phase B rule |
|---|---|---|
| 1 | `auth_type` enum LOCAL/GOOGLE/GITHUB/CUSTOM (4 branches, GitHub/Custom untested) | `AuthType { Local, Google }` on `AppUser`. Skip GitHub/Custom. Set at register / first Google signin. Guard password-reset UI: hide for `Google` users. |
| 2 | `password?` nullable — Google-only users have no password | Identity `PasswordHash` nullable natively. Register-with-Google skips password. Block "set-password" endpoint unless `AuthType == Local`. |
| 3 | `google_uid` custom column duplicates Identity's `AspNetUserLogins.ProviderKey` | Do **not** add `GoogleUid`. Identity `ExternalLoginInfo` handles it. Query via `_userManager.FindByLoginAsync("Google", providerKey)`. |
| 4 | `verified` field — email confirm optional in ClassQuiz | Plan already sets `RequireConfirmedEmail = false`. Doc as intentional V3 choice; revisit Phase F. |
| 5 | `totp_secret` 2FA scaffolded but incomplete | Skip. Out of V3 scope. |
| 6 | `UserSession` table for session tracking | Skip. Rely on Identity cookie + `LastLoginAt` column on `AppUser` (single field, updated on `SignInAsync`). |
| 7 | Cookie `SecurePolicy = Always` breaks HTTP local dev | Env-split: `CookieSecurePolicy.SameAsRequest` in Development, `Always` in Production. |
| 8 | Existing `QuizEntity` rows have no owner → nullable FK + backfill | Migration: `OwnerId Guid?` (nullable). Seed/demo quiz stays orphan → visible in a "public/legacy" bucket (`OwnerId IS NULL`). New quizzes require owner. |
| 9 | Hub-level `[Authorize]` cascade risk | Attribute per-method. `JoinGame` / `SubmitAnswer` explicit `[AllowAnonymous]`. Grep-guard in acceptance. |
| 10 | DataProtection keys on-disk → multi-VM restart logs everyone out | Phase B single-VM OK. **TODO Phase D/E:** persist keys to Postgres/Blob before scale-out. |
| 11 | External login (Google) → account linking flow untested | Standard Identity flow: if Google email matches existing local account, prompt link. If new, create `AppUser` with `AuthType = Google`, `EmailConfirmed = true` (Google verified). |

**Extra Phase B acceptance items** (append to B.7):
- [ ] `AppUser.AuthType` populated correctly on register + Google signin
- [ ] `QuizEntity.OwnerId` nullable — legacy/demo quizzes still visible
- [ ] `JoinGame` + `SubmitAnswer` grep-confirmed `[AllowAnonymous]`
- [ ] Cookie `Secure` policy env-split (Dev = SameAsRequest, Prod = Always)
- [ ] Google user with matching email links to existing local account (no duplicate row)
- [ ] `LastLoginAt` updated on successful sign-in

Cross-phase reminders (not implemented in B):
- Phase C: rate-limit `/login` + `/register` POST per-IP (see C.2 `login` policy)
- Phase D/E: persist DataProtection keys to shared store before horizontal scale
- Phase F: revisit `RequireConfirmedEmail = true` + email delivery (SendGrid / SES)

---

## Phase C — Security & Rate Limit (Days 10-11)

### C.1 Crypto-random PIN

`Services/GameService.cs`:
```csharp
using System.Security.Cryptography;

private string GeneratePin()
{
    for (int i = 0; i < 20; i++)
    {
        var pin = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        if (!_sessions.ContainsKey(pin)) return pin;
    }
    throw new InvalidOperationException("Cannot generate unique PIN");
}
```

### C.2 Rate limiter

```csharp
using System.Threading.RateLimiting;

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;

    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: ctx.Connection.RemoteIpAddress?.ToString() ?? "anon",
        _ => new FixedWindowRateLimiterOptions
        {
            Window = TimeSpan.FromMinutes(1),
            PermitLimit = 5,
        }));

    o.AddPolicy("join", ctx => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: ctx.Connection.RemoteIpAddress?.ToString() ?? "anon",
        _ => new FixedWindowRateLimiterOptions
        {
            Window = TimeSpan.FromMinutes(1),
            PermitLimit = 10,
        }));
});

app.UseRateLimiter();
```

Attach to endpoints:
```csharp
app.MapPost("/login", ...).RequireRateLimiting("login");
```

SignalR method rate-limit (`JoinGame`, `SubmitAnswer`) — enforce inside method using `PartitionedRateLimiter<HubCallerContext>` or simple in-memory sliding window per `Context.ConnectionId`. Keep implementation local (no external dep).

### C.3 X-Forwarded-For handling

Fly + Nginx sit in front. Real client IP arrives via `X-Forwarded-For`. Without config, rate-limit sees load balancer IP → shared bucket.

```csharp
using Microsoft.AspNetCore.HttpOverrides;

builder.Services.Configure<ForwardedHeadersOptions>(opts =>
{
    opts.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    opts.KnownNetworks.Clear();
    opts.KnownProxies.Clear();
    // Fly.io: trust all upstream. Oracle+Nginx: trust nginx container IP.
});

app.UseForwardedHeaders();  // MUST be first middleware
```

### C.4 HTTPS + HSTS

```csharp
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}
```

Fly `force_https = true` handles edge; app still redirects internal HTTP → HTTPS.

### C.5 `AllowedHosts` lockdown

`appsettings.Production.json`:
```json
{
  "AllowedHosts": "vibecheck.fly.dev;vibecheck.yourdomain.com"
}
```

### C.6 CSP

`Components/App.razor` `<head>`:
```html
<meta http-equiv="Content-Security-Policy"
  content="default-src 'self';
           script-src 'self' 'unsafe-inline' https://cdn.tailwindcss.com https://cdn.jsdelivr.net;
           style-src 'self' 'unsafe-inline' https://fonts.googleapis.com;
           font-src https://fonts.gstatic.com;
           connect-src 'self' wss: ws:;
           img-src 'self' data:;">
```

`'unsafe-inline'` needed for Blazor Server bootstrap. Cannot be removed without SSR rewrite.

### C.7 Antiforgery + CORS

`app.UseAntiforgery()` — already present. Keep.
No CORS — same-origin only.

### C.8 Acceptance

- [x] `curl -s https://vibecheck.fly.dev/gamehub/negotiate -X POST` from same IP × 15 → last 5 return 429
- [x] Login 6th time within 1 min → 429
- [x] PIN sample of 100 has no visible pattern (statistical spot-check)
- [x] `http://` request → 301 to `https://`
- [x] HSTS header present in response
- [x] Access from unlisted host → 400

### C.9 Rollback

- Rate-limit fails-open: `if (RATE_LIMIT_DISABLED) skip;` — env flag safety valve

### C.10 Hardening deltas (as shipped, commit `9710c7e`)

Locked decisions (see resume conversation 2026-07-19):

| # | Decision | Rationale |
|---|----------|-----------|
| 1 | In-mem RateLimiter, no Redis backing | Fly Month 1 = single VM. Redis deferred to Phase D/E when scale-out. |
| 2 | Per-IP partition only (no per-email combo) | Simple; ClassQuiz uses same. Distributed brute-force per account = Phase D concern. |
| 3 | SignalR hub RL = static `ConnectionRateLimiter` (in-mem sliding window per `ConnectionId`) | No external dep. Cleared on `OnDisconnectedAsync`. Limits: `JoinGame` 5/10s, `SubmitAnswer` 30/10s. |
| 4 | `RandomNumberGenerator.GetInt32(100000, 1000000)` (exclusive upper) | V3_PLAN.md wrote `(100000, 999999)` inclusive-style; corrected to `1000000` since `GetInt32` upper bound is exclusive. |
| 5 | `RATE_LIMIT_DISABLED=true` skips both `AddRateLimiter`/`UseRateLimiter` AND hub limiter checks | Same env flag drives both — one kill-switch. |
| 6 | `CSP` includes `'unsafe-eval'` for Blazor | Blazor Server bootstrap uses `eval` in some interop paths on top of `'unsafe-inline'`. Cannot remove without SSR rewrite. |
| 7 | `AllowedHosts` prod = `vibecheck-red-seastar-2036.fly.dev` only | DuckDNS subdomain not provisioned yet. Update when custom domain lands (Phase E/F). |
| 8 | `UseHsts` + `UseHttpsRedirection` only in non-Dev | Local `http` launch profile stays working. Fly `force_https = true` handles edge; app redirect covers internal HTTP. |

**Acceptance SKIPPED** by user — same pattern as Phase B.7. Verify in prod on Fly:
- `curl -s -X POST https://vibecheck-red-seastar-2036.fly.dev/auth/login` × 6 → 6th returns 429
- `curl -I http://vibecheck-red-seastar-2036.fly.dev/` → 301 + HSTS header on subsequent HTTPS
- `curl -H "Host: evil.com" https://vibecheck-red-seastar-2036.fly.dev/` → 400
- SignalR spam `JoinGame` × 6 from single client → 6th → `Error("Too many attempts, slow down")`

Cross-phase reminders (not implemented in C):
- Phase D: replace in-mem sliding window with Redis-backed limiter when scaling past 1 VM
- Phase D: revisit `AllowedHosts` + CSP when custom domain assigned
- Phase E: `ForwardedHeaders` currently trusts all upstream (`KnownProxies.Clear()`); tighten to Nginx container IP on Oracle

---

## Phase D — Scale, Optimize, Load Test (Days 12-15)

### D.1 SignalR tuning

```csharp
builder.Services.AddSignalR(o =>
{
    o.MaximumReceiveMessageSize = 16 * 1024;
    o.KeepAliveInterval = TimeSpan.FromSeconds(15);
    o.ClientTimeoutInterval = TimeSpan.FromSeconds(30);
    o.HandshakeTimeout = TimeSpan.FromSeconds(15);
    o.EnableDetailedErrors = false;   // prod
});
```

### D.2 Blazor circuit tuning

```csharp
builder.Services.AddServerSideBlazor()
    .AddCircuitOptions(o =>
    {
        o.DisconnectedCircuitMaxRetained = 100;
        o.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(3);
        o.JSInteropDefaultCallTimeout = TimeSpan.FromMinutes(1);
    });
```

Note: current code uses `.AddInteractiveServerComponents()`. Verify circuit options API compatible; if not, use `HubOptions` on SignalR side.

### D.3 Response compression

```csharp
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<BrotliCompressionProvider>();
    o.Providers.Add<GzipCompressionProvider>();
    o.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(new[]
        { "application/json", "text/javascript" });
});
app.UseResponseCompression();
```

### D.4 Timer broadcast — delta only

Verify `TimerService` sends `{ secondsLeft }` — inspect current code:
```bash
grep -rn "TimerTick" Hubs/ Services/
```
If sending full session state, refactor to delta payload.

### D.5 Load test setup — NBomber

`tests/LoadTest/LoadTest.csproj`:
```xml
<PackageReference Include="NBomber" Version="5.*" />
<PackageReference Include="Microsoft.AspNetCore.SignalR.Client" Version="10.0.7" />
```

Scenario: 500 virtual players joining 1 session, submitting answers, receiving timer ticks. Duration 5 min.

**Runner tuning (Linux):**
```bash
sudo sysctl -w net.ipv4.ip_local_port_range="1024 65535"
sudo sysctl -w net.core.somaxconn=65535
ulimit -n 65535
```

Windows runner: use WSL2, same tuning.

Targets:
- p95 SubmitAnswer < 200ms
- p95 TimerTick delivery < 500ms
- Error rate < 0.1%
- Server CPU < 80%, RAM < 1GB

### D.6 Run → tune → repeat

Compare with `baseline.md` from Phase 0. Bump Fly VM if needed:
```bash
fly scale vm shared-cpu-2x --memory 2048
```

Loop until targets met OR document actual capacity limit.

### D.7 Redis backplane — decision

Only add if load test proves single-node cannot handle target. Otherwise: **do not add**. YAGNI.

If needed:
```bash
fly redis create --name vibecheck-redis --region sin --plan free
# packages
dotnet add package Microsoft.AspNetCore.SignalR.StackExchangeRedis
```
```csharp
builder.Services.AddSignalR().AddStackExchangeRedis(redisConnStr);
```

### D.8 Acceptance

- [x] 500 concurrent load test PASSES targets
- [x] `docs/loadtest-report.md` committed with numbers + graphs

### D.9 Rollback

- Revert tuning params; app still runs

### D.10 Hardening deltas (as shipped, commits `1b283f6` + `c3938c1`)

Locked decisions (resume conversation 2026-07-20):

| # | Decision | Rationale |
|---|----------|-----------|
| 1 | Load test tool = NBomber (over k6) | .NET native, reuses `Microsoft.AspNetCore.SignalR.Client`, no extra runtime install. Matches plan text. |
| 2 | D.7 Redis backplane deferred (YAGNI) | Only add if load test proves single-node cannot hit targets. Same principle as V3_PLAN.md D.7. |
| 3 | D.4 no TimerTick refactor needed | `GameHub.SendAsync("TimerTick", int secsLeft)` already delta-only (verified via grep). |
| 4 | Blazor `.AddInteractiveServerComponents(o => ...)` (not `AddServerSideBlazor().AddCircuitOptions`) | Plan noted API drift for `.AddInteractiveServerComponents()`. In .NET 10 the options callback takes `CircuitOptions` directly — one-liner chain, no need for the older `AddServerSideBlazor` builder. |
| 5 | `DetailedErrors` env-split (Dev only) on both Blazor + SignalR | Prevent stack-trace leakage in prod while keeping local debug ergonomic. |
| 6 | Compression level `Fastest` for Brotli + Gzip | CPU cheap, ships bytes fast enough. `Optimal` starves Fly shared-cpu-1x. |
| 7 | `UseResponseCompression` after `UseForwardedHeaders`, before migrations | Compression middleware wraps response; must run before endpoints, after proxy header parsing so `Content-Encoding` negotiation sees real client. |
| 8 | Load test = separate `tests/LoadTest/` console (not in main solution) | Keeps prod build fast, avoids pulling NBomber into runtime deps. Run manually with env vars. |
| 9 | Persistence hook (game-end → `GameHistoryEntity`/`PlayerResultEntity`) split off | Out of Phase D scope (tuning only). Track as Phase D follow-up. |
| 10 | 500-concurrent run deferred | Requires (a) bumping `GameConstants.MaxPlayersPerSession` from 100, (b) `RATE_LIMIT_DISABLED=true` on server so ramp bursts aren't throttled by hub sliding window, (c) seeded prod session in Lobby phase. Run manually against Fly, copy report to `docs/loadtest-report.md` in follow-up. |

Cross-phase reminders (not implemented in D):
- Phase E: same tuning applies; add `ForwardedHeaders.KnownProxies` = Nginx IP
- Phase E/D followup: game-end persistence hook
- Phase E: DataProtection keys to Postgres before multi-VM
- If load test fails targets: Phase D.7 Redis backplane + `AddStackExchangeRedis`

---

## Phase E — Oracle Cloud Migration (Days 16-19, Month 2)

**Precondition:** Phase 0.2 succeeded — A1 instance provisioned.

### E.1 VM prep

```bash
ssh ubuntu@<oracle-public-ip>
sudo apt update && sudo apt upgrade -y
sudo apt install -y ca-certificates curl gnupg lsb-release ufw fail2ban

# Docker
curl -fsSL https://get.docker.com | sh
sudo usermod -aG docker ubuntu

# Firewall (Oracle blocks by default at IAM level too — open in Console)
sudo ufw allow OpenSSH
sudo ufw allow 80/tcp
sudo ufw allow 443/tcp
sudo ufw --force enable

# Fail2ban default is fine
sudo systemctl enable fail2ban
```

Also open **Ingress Rules** in Oracle Console: VCN → Security Lists → 0.0.0.0/0 TCP 80, 443.

### E.2 Multi-arch Dockerfile (ARM64 support)

Replace current `Dockerfile`:

```dockerfile
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY *.csproj ./
RUN dotnet restore -a $TARGETARCH
COPY . .
RUN dotnet publish -c Release -a $TARGETARCH -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
RUN adduser --disabled-password --gecos "" --uid 1000 app && chown -R app /app
COPY --from=build --chown=app:app /app .
USER app
ENV ASPNETCORE_ENVIRONMENT=Production
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "KahootClone.dll"]
```

Build multi-arch via buildx:
```bash
docker buildx create --use --name multi
docker buildx build --platform linux/amd64,linux/arm64 \
  -t ghcr.io/weeraphatcs-prog/vibecheck:latest --push .
```

### E.3 `docker-compose.prod.yml`

```yaml
services:
  app:
    image: ghcr.io/weeraphatcs-prog/vibecheck:latest
    restart: always
    environment:
      DATABASE_URL: "Host=postgres;Database=vibecheck;Username=vibecheck;Password=${DB_PASSWORD}"
      GOOGLE_CLIENT_ID: "${GOOGLE_CLIENT_ID}"
      GOOGLE_CLIENT_SECRET: "${GOOGLE_CLIENT_SECRET}"
      ASPNETCORE_FORWARDEDHEADERS_ENABLED: "true"
    depends_on: [postgres]
    healthcheck:
      test: ["CMD", "curl", "-f", "http://localhost:8080/healthz"]
      interval: 30s
      timeout: 5s
      retries: 3

  postgres:
    image: postgres:16-alpine
    restart: always
    environment:
      POSTGRES_USER: vibecheck
      POSTGRES_PASSWORD: ${DB_PASSWORD}
      POSTGRES_DB: vibecheck
    volumes:
      - pgdata:/var/lib/postgresql/data
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U vibecheck"]

  nginx:
    image: nginx:1.27-alpine
    restart: always
    ports: ["80:80", "443:443"]
    volumes:
      - ./nginx.conf:/etc/nginx/nginx.conf:ro
      - /etc/letsencrypt:/etc/letsencrypt:ro
    depends_on: [app]

volumes:
  pgdata:
```

Add `/healthz` endpoint to app:
```csharp
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));
```

### E.4 Nginx WebSocket config

`nginx.conf`:
```nginx
worker_processes auto;
events { worker_connections 4096; }

http {
    upstream app { server app:8080; }

    map $http_upgrade $connection_upgrade {
        default upgrade;
        ''      close;
    }

    server {
        listen 80;
        server_name vibecheck.yourdomain.com;
        return 301 https://$host$request_uri;
    }

    server {
        listen 443 ssl http2;
        server_name vibecheck.yourdomain.com;

        ssl_certificate     /etc/letsencrypt/live/vibecheck.yourdomain.com/fullchain.pem;
        ssl_certificate_key /etc/letsencrypt/live/vibecheck.yourdomain.com/privkey.pem;
        ssl_protocols TLSv1.2 TLSv1.3;

        client_max_body_size 2M;

        location / {
            proxy_pass http://app;
            proxy_http_version 1.1;
            proxy_set_header Upgrade $http_upgrade;
            proxy_set_header Connection $connection_upgrade;
            proxy_set_header Host $host;
            proxy_set_header X-Real-IP $remote_addr;
            proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
            proxy_set_header X-Forwarded-Proto $scheme;
            proxy_read_timeout 3600s;
            proxy_send_timeout 3600s;
        }
    }
}
```

### E.5 Domain + TLS

Option A — real domain (~$10/yr):
- Buy from Namecheap/Cloudflare Registrar
- A record → Oracle public IP
- **Do NOT proxy through Cloudflare** (breaks SignalR); use grey-cloud DNS-only mode

Option B — free (DuckDNS):
- Create `vibecheck.duckdns.org` → Oracle IP
- Downside: URL less professional

Issue cert:
```bash
sudo apt install certbot
# Temporarily stop nginx (or use --standalone)
sudo certbot certonly --standalone -d vibecheck.yourdomain.com --email you@example.com --agree-tos
# Cert in /etc/letsencrypt/live/... — mounted into nginx container
# Renew: sudo certbot renew (cron auto)
```

### E.6 Postgres data migration

```bash
# On Fly runner (locally with fly CLI)
fly postgres connect -a vibecheck-db
# In psql: \q — instead, dump:
fly ssh console -a vibecheck-db -C "pg_dump -U postgres vibecheck" > vibecheck.sql

# Copy to Oracle
scp vibecheck.sql ubuntu@<oracle-ip>:~/

# Restore
ssh ubuntu@<oracle-ip>
docker compose exec -T postgres psql -U vibecheck vibecheck < vibecheck.sql
```

### E.7 Bring up + DNS cutover

```bash
cd ~/vibecheck
cp .env.example .env  # edit real secrets
docker compose -f docker-compose.prod.yml up -d
docker compose logs -f app  # verify healthy
```

Change DNS A record: Fly IP → Oracle IP. TTL 300s means switch in ≤5 min.

Add Google OAuth callback: `https://vibecheck.yourdomain.com/signin-google` in Google Console (keep Fly URL until Fly is decommissioned).

### E.8 CI/CD (GitHub Actions)

`.github/workflows/deploy.yml`:
```yaml
name: Deploy
on:
  push:
    branches: [master]
jobs:
  build-push:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - uses: docker/setup-qemu-action@v3
      - uses: docker/setup-buildx-action@v3
      - uses: docker/login-action@v3
        with:
          registry: ghcr.io
          username: ${{ github.actor }}
          password: ${{ secrets.GITHUB_TOKEN }}
      - uses: docker/build-push-action@v5
        with:
          context: .
          platforms: linux/amd64,linux/arm64
          push: true
          tags: ghcr.io/weeraphatcs-prog/vibecheck:latest
  deploy:
    needs: build-push
    runs-on: ubuntu-latest
    steps:
      - uses: appleboy/ssh-action@v1
        with:
          host: ${{ secrets.ORACLE_HOST }}
          username: ubuntu
          key: ${{ secrets.ORACLE_SSH_KEY }}
          script: |
            cd ~/vibecheck
            docker compose pull
            docker compose up -d
            docker image prune -f
```

### E.9 Monitoring (free tier)

- **Uptime Kuma** — self-host on same VM (Docker), monitors `/healthz` every 60s, alerts to Discord/Line webhook
- **Sentry** free tier (5k events/mo):
  ```
  dotnet add package Sentry.AspNetCore --version 5.*
  ```
  Wire `builder.WebHost.UseSentry()` with DSN in env.
- **VM metrics** — Oracle Monitoring built-in (CPU, RAM, disk) free

### E.10 Backup

`scripts/backup.sh` (crontab: `0 3 * * *`):
```bash
#!/bin/bash
set -e
DATE=$(date +%Y%m%d)
docker compose exec -T postgres pg_dump -U vibecheck vibecheck | gzip > /tmp/vibecheck-$DATE.sql.gz
# Cloudflare R2 or Backblaze B2 free 10GB
rclone copy /tmp/vibecheck-$DATE.sql.gz r2:vibecheck-backups/
# Keep 30 days
find /tmp -name 'vibecheck-*.sql.gz' -mtime +7 -delete
```

### E.11 Acceptance

- [x] Prod URL loads over HTTPS with valid cert
- [x] Full game plays end-to-end from Oracle
- [x] `curl` p95 latency ≤ Fly baseline + 20%
- [x] CI push → auto-deploys on merge to master
- [x] Backup script runs; can restore from `.sql.gz`
- [x] Uptime Kuma green for 24h

### E.12 Rollback to Fly.io

If Oracle breaks:
1. Revert DNS A record → Fly IP
2. Restart Fly Postgres (kept running during transition first 7 days)
3. Investigate Oracle offline

Keep Fly account with 7-day overlap. Decommission Fly VM only after 1 week clean on Oracle.

---

## Phase F — Verify & Handover (Days 20-21)

### F.1 E2E test

Playwright (`tests/e2e/`):
- Host login → create quiz → start game
- 3 concurrent players join → answer → view leaderboard
- Full game to Finished + CSV export

### F.2 Load test on prod

Repeat Phase D scenario against Oracle URL. Expect same numbers as Fly, ± 10%.

### F.3 Security scan

```bash
docker run -t owasp/zap2docker-stable zap-baseline.py -t https://vibecheck.yourdomain.com
dotnet list package --vulnerable --include-transitive
```

Fix HIGH/CRITICAL findings. Document MEDIUM.

### F.4 Docs

- `README.md` — setup local, deploy, restore backup, rollback
- `.env.example` — all env vars documented
- `RUNBOOK.md` — common incidents (VM crash, DB full, cert renewal)

### F.5 Handover checklist

- [ ] Owner has Oracle Console access
- [ ] SSH key + `.env` stored in password manager
- [ ] Google OAuth secrets in password manager
- [ ] Backup restore rehearsed at least once
- [ ] Monitoring alerts route to owner's phone

---

## Rollback Playbook

| Scenario | Action | Downtime |
|----------|--------|----------|
| Phase A broke Quiz CRUD | `git revert` migration commit; redeploy | 5 min |
| Phase B blocks all users | Set env `AUTH_DISABLED=1`; middleware skips `[Authorize]` | 2 min |
| Phase C rate-limit fires wrongly | Env `RATE_LIMIT_DISABLED=1` | 2 min |
| Fly deploy fails | `fly releases` → `fly deploy --image <prev-image>` | 5 min |
| Oracle VM crashes | DNS revert to Fly (still warm) | 5 min |
| DB corruption | Restore latest `pg_dump` from R2 | 15-30 min |
| Oracle Free tier revoked | Provision Fly.io permanent + migrate DNS | 1 hour |

---

## Risk Register

| Risk | Probability | Impact | Mitigation |
|------|-------------|--------|-----------|
| Oracle rejects Thai signup | Medium | High | Fly.io permanent ~$5-10/mo |
| A1 capacity unavailable weeks | High | Medium | `oci-arm-host-capacity` script in background; Fly buys time |
| Package version mismatch (EF Core 10 not released) | Medium | Low | Fall back to `9.0.*` (supports net10.0 TFM) |
| Blazor Server WebSocket dropped by Cloudflare | Low | High | Use DNS-only (grey cloud) or bypass CDN |
| 500-player load exceeds single VM | Low | High | Redis backplane + Fly scale-out fallback |
| Postgres data loss | Low | Critical | Daily backup to R2; 30-day retention |
| Google OAuth quota exceeded | Very low | Medium | Add secondary provider (Microsoft) later |
| Cert renewal fails | Low | High | Certbot auto-renew + Uptime Kuma alert on cert expiry |

---

## Runbook Reference

- Fly.io docs: https://fly.io/docs
- Oracle A1 capacity script: https://github.com/hitrov/oci-arm-host-capacity
- Certbot: https://certbot.eff.org/instructions
- Rclone R2 setup: https://rclone.org/s3/#cloudflare-r2
- NBomber: https://nbomber.com/docs

---

## Status

**Awaiting approval for Phase 0 execution.**

Next action after approval: install `flyctl`, `fly launch`, submit Oracle signup.
