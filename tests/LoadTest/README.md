# VibeCheck Load Test (NBomber + SignalR)

Standalone console app. Simulates concurrent players joining a game session, submitting answers, receiving timer ticks. Reports p50/p95/p99 latency + error rate to `tests/LoadTest/reports/`.

## Prereqs

1. Server running (local `dotnet run` or Fly prod URL)
2. Host has created a session and it is in `Lobby` phase — need the 6-digit PIN
3. `Models/GameConstants.cs` `MaxPlayersPerSession` >= `USERS` count (currently 100). Bump temporarily for 500-target runs, or run 5 sessions in parallel.
4. `RATE_LIMIT_DISABLED=true` on the server (otherwise the hub sliding-window limiter throttles the ramp-up bursts and skews numbers)

## Run

```bash
cd tests/LoadTest

# Local smoke (100 users, 60s ramp, 3min hold)
PIN=123456 dotnet run -c Release

# Fly prod, 500 users (bump MaxPlayersPerSession first)
HUB_URL=https://vibecheck-red-seastar-2036.fly.dev/gamehub \
PIN=123456 USERS=500 RAMP_SECONDS=60 HOLD_SECONDS=300 \
  dotnet run -c Release
```

## Env vars

| Var | Default | Meaning |
|-----|---------|---------|
| `HUB_URL` | `http://localhost:5274/gamehub` | Full URL to `/gamehub` endpoint |
| `PIN` | (required) | 6-digit session PIN in Lobby phase |
| `USERS` | `100` | Concurrent virtual players |
| `RAMP_SECONDS` | `60` | Ramp-up duration |
| `HOLD_SECONDS` | `180` | Steady-state hold after ramp |

## Targets (V3_PLAN D.5)

- p95 SubmitAnswer < 200ms
- p95 TimerTick delivery < 500ms
- Error rate < 0.1%
- Server CPU < 80%, RAM < 1GB

Copy `reports/*.html` into `docs/loadtest-report.md` when done.

## Runner tuning (Linux/WSL2)

```bash
sudo sysctl -w net.ipv4.ip_local_port_range="1024 65535"
sudo sysctl -w net.core.somaxconn=65535
ulimit -n 65535
```

Windows without WSL2 will hit ephemeral port exhaustion above ~4000 concurrent connections.
