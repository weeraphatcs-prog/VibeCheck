# Phase 0 Baseline Metrics

**Captured:** 2026-07-18
**Environment:** Fly.io `vibecheck-red-seastar-2036`, region `sin`, shared-cpu-1x / 1GB RAM, 1 machine
**Client:** Thailand ISP → Fly SIN
**App state:** Baseline hackathon build (in-memory, no auth, no rate limit)

---

## Network

### ICMP ping (`ping -n 5`)

| Metric | Value |
|--------|-------|
| Min | 53ms |
| Max | 71ms |
| Avg | 58ms |
| Loss | 0% |

### HTTPS GET `/` (5 samples, cold + warm)

| Sample | HTTP | Total time |
|--------|------|-----------|
| 1 | 200 | 0.537s (cold) |
| 2 | 200 | 0.213s |
| 3 | 200 | 0.229s |
| 4 | 200 | 0.254s |
| 5 | 200 | 0.267s |

**Warm avg:** ~0.24s (~180ms after subtracting 58ms RTT)

---

## Server (from Fly dashboard, 1h window with light manual test traffic)

### Memory (Firecracker VM)

| Metric | Value |
|--------|-------|
| mem_total | 962.1 MB |
| mem_used | 241.3 MB avg |
| swap_used | 0 B |
| headroom for 500 players | ~720 MB free |

### CPU (Firecracker load average)

| Window | Load |
|--------|------|
| 1m | 0.0 |
| 5m | 0.0 |
| 15m | 0.0 |

**Verdict:** essentially idle. Manual test 3-player game left no measurable CPU impression.

### HTTP response times (server-side, excludes client RTT)

| Percentile | Latency |
|-----------|---------|
| p50 | 14 ms |
| p95 | 44 ms |
| p99 | 49 ms |

### HTTP status codes (per-minute avg, 1h window)

| Code | Rate |
|------|------|
| 200 | 7.3 |
| 101 (WS upgrade) | 1.3 |
| 206 | 1 |
| 302 | 1 |
| 304 | 2 |
| 400 | 1 |
| 404 | 2.5 |

### VM service concurrency

- avg 2.3 concurrent requests (manual test window)

### Data transfer

- data_in: 169 B/s
- data_out: 3.6 KB/s

---

## Manual smoke test

- [x] `/` loads
- [x] `/host` renders
- [x] Click Demo Quiz → PIN generated
- [ ] 3 concurrent players play full game (record RAM/CPU peak)

---

## Targets for Phase D (comparison after optimize)

| Metric | Baseline | Phase D target |
|--------|----------|----------------|
| p95 SubmitAnswer | TBD | < 200ms |
| p95 TimerTick delivery | TBD | < 500ms |
| Error rate | TBD | < 0.1% |
| CPU under 500 players | N/A | < 80% |
| RAM under 500 players | N/A | < 1GB |

Run NBomber load test in Phase D against this same environment; record deltas.
