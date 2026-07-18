using KahootClone.Components;
using KahootClone.Data;
using KahootClone.Hubs;
using KahootClone.Models;
using KahootClone.Services;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddSignalR();
builder.Services.AddSingleton<IGameService, GameService>();
builder.Services.AddSingleton<TimerService>();
builder.Services.AddHostedService<SessionCleanupService>();

var rawConn = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? Environment.GetEnvironmentVariable("DATABASE_URL")
    ?? throw new InvalidOperationException(
        "No database connection: set ConnectionStrings:DefaultConnection or DATABASE_URL");
var connString = NormalizePostgresConnectionString(rawConn);
builder.Services.AddDbContext<AppDbContext>(opts => opts.UseNpgsql(connString));
builder.Services.AddScoped<IQuizRepository, QuizRepository>();

var app = builder.Build();

app.UseForwardedHeaders();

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
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapHub<GameHub>("/gamehub");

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
