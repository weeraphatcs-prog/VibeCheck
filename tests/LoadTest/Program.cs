using Microsoft.AspNetCore.SignalR.Client;
using NBomber.Contracts.Stats;
using NBomber.CSharp;

namespace KahootClone.LoadTest;

// Load test scenario: N virtual players connect to /gamehub, JoinGame, receive
// TimerTick + QuestionStarted, submit a random answer. Requires a running
// server + a lobby-phase session PIN (host must have created the session).
//
// Env vars (all optional):
//   HUB_URL       full websocket URL to /gamehub  (default http://localhost:5274/gamehub)
//   PIN           6-digit session PIN             (REQUIRED — no default)
//   USERS         concurrent virtual users        (default 100 — bump after raising GameConstants.MaxPlayersPerSession)
//   RAMP_SECONDS  ramp-up duration                (default 60)
//   HOLD_SECONDS  steady-state hold               (default 180)
public static class Program
{
    public static int Main()
    {
        var hubUrl = Environment.GetEnvironmentVariable("HUB_URL") ?? "http://localhost:5274/gamehub";
        var pin = Environment.GetEnvironmentVariable("PIN")
            ?? throw new InvalidOperationException("PIN env var required (6-digit session PIN)");
        var users = int.Parse(Environment.GetEnvironmentVariable("USERS") ?? "100");
        var rampSec = int.Parse(Environment.GetEnvironmentVariable("RAMP_SECONDS") ?? "60");
        var holdSec = int.Parse(Environment.GetEnvironmentVariable("HOLD_SECONDS") ?? "180");

        Console.WriteLine($"Load test: {hubUrl} PIN={pin} USERS={users} RAMP={rampSec}s HOLD={holdSec}s");

        var scenario = Scenario.Create("player", async ctx =>
            {
                var hub = new HubConnectionBuilder()
                    .WithUrl(hubUrl)
                    .Build();

                var joinTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var qStartTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                hub.On<string, string>("JoinedGame", (_, _) => joinTcs.TrySetResult(true));
                hub.On<string>("Error", err =>
                {
                    joinTcs.TrySetException(new Exception("hub error: " + err));
                    qStartTcs.TrySetException(new Exception("hub error: " + err));
                });
                hub.On<object>("QuestionStarted", _ => qStartTcs.TrySetResult(true));

                try
                {
                    await hub.StartAsync();

                    // Nickname must match GameService rules: letters/digits/space, 1-20 chars.
                    var nick = $"bot{ctx.ScenarioInfo.InstanceNumber}x{Random.Shared.Next(999)}";
                    if (nick.Length > 20) nick = nick[..20];
                    await hub.InvokeAsync("JoinGame", pin, nick);
                    await joinTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));

                    // Wait for question then answer once. Non-fatal if host hasn't started.
                    var qOk = await Task.WhenAny(qStartTcs.Task, Task.Delay(TimeSpan.FromSeconds(20)))
                                        == qStartTcs.Task;
                    if (qOk)
                    {
                        await Task.Delay(Random.Shared.Next(200, 2000));
                        await hub.InvokeAsync("SubmitAnswer", pin, Random.Shared.Next(0, 4));
                    }

                    // Hold connection to receive timer ticks.
                    await Task.Delay(TimeSpan.FromSeconds(5));

                    return Response.Ok(sizeBytes: 128);
                }
                catch (Exception ex)
                {
                    return Response.Fail(message: ex.Message, statusCode: "hub_err");
                }
                finally
                {
                    await hub.DisposeAsync();
                }
            })
            .WithoutWarmUp()
            .WithLoadSimulations(
                Simulation.RampingConstant(copies: users, during: TimeSpan.FromSeconds(rampSec)),
                Simulation.KeepConstant(copies: users, during: TimeSpan.FromSeconds(holdSec)));

        NBomberRunner
            .RegisterScenarios(scenario)
            .WithReportFolder("reports")
            .WithReportFormats(ReportFormat.Html, ReportFormat.Md, ReportFormat.Txt)
            .Run();

        return 0;
    }
}
