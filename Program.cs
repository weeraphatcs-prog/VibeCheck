using System.IO.Compression;
using System.Threading.RateLimiting;
using KahootClone.Auth;
using KahootClone.Components;
using KahootClone.Data;
using KahootClone.Hubs;
using KahootClone.Models;
using KahootClone.Services;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(o =>
    {
        o.DisconnectedCircuitMaxRetained = 100;
        o.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(3);
        o.JSInteropDefaultCallTimeout = TimeSpan.FromMinutes(1);
        o.DetailedErrors = builder.Environment.IsDevelopment();
    });

builder.Services.AddSignalR(o =>
{
    o.MaximumReceiveMessageSize = 16 * 1024;
    o.KeepAliveInterval = TimeSpan.FromSeconds(15);
    o.ClientTimeoutInterval = TimeSpan.FromSeconds(30);
    o.HandshakeTimeout = TimeSpan.FromSeconds(15);
    o.EnableDetailedErrors = builder.Environment.IsDevelopment();
});

builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<BrotliCompressionProvider>();
    o.Providers.Add<GzipCompressionProvider>();
    o.MimeTypes = ResponseCompressionDefaults.MimeTypes
        .Concat(new[] { "application/json", "text/javascript" });
});
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

builder.Services.AddSingleton<IGameService, GameService>();
builder.Services.AddSingleton<TimerService>();
builder.Services.AddHostedService<SessionCleanupService>();

var rateLimitDisabled = string.Equals(
    Environment.GetEnvironmentVariable("RATE_LIMIT_DISABLED"), "true",
    StringComparison.OrdinalIgnoreCase);

if (!rateLimitDisabled)
{
    builder.Services.AddRateLimiter(o =>
    {
        o.RejectionStatusCode = 429;

        o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ctx.Connection.RemoteIpAddress?.ToString() ?? "anon",
            _ => new FixedWindowRateLimiterOptions
            {
                Window = TimeSpan.FromMinutes(1),
                PermitLimit = 5,
                QueueLimit = 0,
            }));
    });
}

var rawConn = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? Environment.GetEnvironmentVariable("DATABASE_URL")
    ?? throw new InvalidOperationException(
        "No database connection: set ConnectionStrings:DefaultConnection or DATABASE_URL");
var connString = NormalizePostgresConnectionString(rawConn);
builder.Services.AddDbContext<AppDbContext>(opts => opts.UseNpgsql(connString));
builder.Services.AddScoped<IQuizRepository, QuizRepository>();

builder.Services.AddCascadingAuthenticationState();

builder.Services.AddIdentity<AppUser, IdentityRole<Guid>>(opts =>
    {
        opts.Password.RequiredLength = 8;
        opts.Password.RequireDigit = true;
        opts.Password.RequireNonAlphanumeric = false;
        opts.Password.RequireUppercase = false;
        opts.Password.RequireLowercase = false;
        opts.User.RequireUniqueEmail = true;
        opts.SignIn.RequireConfirmedEmail = false;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(opts =>
{
    opts.Cookie.HttpOnly = true;
    opts.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    opts.Cookie.SameSite = SameSiteMode.Lax;
    opts.ExpireTimeSpan = TimeSpan.FromDays(30);
    opts.SlidingExpiration = true;
    opts.LoginPath = "/login";
    opts.LogoutPath = "/logout";
    opts.AccessDeniedPath = "/login";
});

var googleClientId = builder.Configuration["Google:ClientId"]
    ?? Environment.GetEnvironmentVariable("GOOGLE_CLIENT_ID");
var googleClientSecret = builder.Configuration["Google:ClientSecret"]
    ?? Environment.GetEnvironmentVariable("GOOGLE_CLIENT_SECRET");

if (!string.IsNullOrEmpty(googleClientId) && !string.IsNullOrEmpty(googleClientSecret))
{
    builder.Services.AddAuthentication()
        .AddGoogle(opts =>
        {
            opts.ClientId = googleClientId;
            opts.ClientSecret = googleClientSecret;
            opts.SaveTokens = false;
        });
}

var app = builder.Build();

app.UseForwardedHeaders();
app.UseResponseCompression();

// Apply migrations + seed demo quiz
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
    await Seeder.SeedAsync(db);
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
    app.UseHttpsRedirection();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

app.UseAuthentication();
app.UseAuthorization();

if (!rateLimitDisabled)
    app.UseRateLimiter();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapHub<GameHub>("/gamehub");
app.MapAuthEndpoints();

app.Run();

// Npgsql does not accept the postgres:// URI form that Fly/Heroku emit.
// Convert to key/value; leave already-normalized strings unchanged.
static string NormalizePostgresConnectionString(string raw)
{
    if (!raw.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
        && !raw.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        return raw;

    var uri = new Uri(raw);
    var userInfo = uri.UserInfo.Split(':', 2);
    var user = Uri.UnescapeDataString(userInfo[0]);
    var pass = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : "";
    var database = uri.AbsolutePath.TrimStart('/');
    var port = uri.Port > 0 ? uri.Port : 5432;

    var kv = new Dictionary<string, string>
    {
        ["Host"] = uri.Host,
        ["Port"] = port.ToString(),
        ["Username"] = user,
        ["Password"] = pass,
        ["Database"] = database,
    };

    if (!string.IsNullOrEmpty(uri.Query))
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq < 0) continue;
            var key = Uri.UnescapeDataString(pair[..eq]);
            var val = Uri.UnescapeDataString(pair[(eq + 1)..]);
            if (key.Equals("sslmode", StringComparison.OrdinalIgnoreCase))
                kv["SSL Mode"] = val;
            else
                kv[key] = val;
        }
    }

    return string.Join(';', kv.Select(kv => $"{kv.Key}={kv.Value}"));
}
