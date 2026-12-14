# Go-live checklist

## 1. Infrastructure
- [ ] SQL Server 2019+ (Azure SQL, managed instance or VM). **Full recovery model**; full backup daily, differential
      every 4 h, log backup every **15 minutes** (RPO 15 min). Test a point-in-time restore before launch (RTO 4 h).
- [ ] Separate read replica for reports if a tenant has millions of sale lines (point reporting at it later).
- [ ] API behind TLS (nginx / Caddy / Azure Front Door / Cloudflare). Set `ReverseProxy:KnownProxies`.
- [ ] Two or more API instances for 99.9%: the workers are safe to run on several instances (outbox rows are claimed),
      but you may set `*:WorkerEnabled=false` on all but one to keep background load in one place.
- [ ] Persistent volume for `DataProtection:KeysPath` (**back it up**: it decrypts AI keys and integration secrets)
      and for `wwwroot/uploads` (or move uploads to blob storage).

## 2. Configuration and secrets
- [ ] `Jwt:Key` (32+ random characters) from a secret store / environment variable, never in git.
- [ ] `ConnectionStrings:Default` from the secret store.
- [ ] `Seed:DemoTenant=false` in production.
- [ ] `Cors:Origins` lists only your web app's domains.
- [ ] Optional platform AI key (`Ai:*`) and `OpenTelemetry:OtlpEndpoint` for traces and metrics.

## 3. Database
- [ ] Create migrations once (`dotnet ef migrations add Initial -p src/AiPos.Infrastructure -s src/AiPos.Api -o Persistence/Migrations`)
      and from then on one migration per release. The API applies pending migrations at start-up.

## 4. Security
- [ ] Run the tenant-isolation tests (`AIPOS_TEST_SQL=... dotnet test`) — required by acceptance criterion 12.3.
- [ ] OWASP ZAP baseline scan against staging. Security headers, HSTS, rate limits, SSRF guards and formula-injection
      guards are built in.
- [ ] Review roles: Store Managers cannot change AI or integration settings by default.
- [ ] No card data is stored (PCI scope stays with the bank terminal / wallet provider).

## 5. Monitoring and alerts
- [ ] Probe `/health/live` and `/health/ready`.
- [ ] Alert on: 5xx rate > 1 %, `aipos.outbox.backlog` growing for 15 min, `aipos.fbr.failed` > 0 for 30 min,
      `aipos.ai.failures` spikes, SQL CPU/DTU > 80 %.
- [ ] Logs are JSON on stdout: ship them to your log store (Azure Monitor, Grafana Loki, Seq, ELK).

## 6. Performance (load test)
- [ ] `k6 run loadtests/pos.js` against staging with production-sized data:
      scan p95 < 200 ms, calculate p95 < 500 ms, dashboard p95 < 3 s, errors < 1 %.

## 7. Integrations (per business)
- [ ] FBR in sandbox → one test bill → production (see docs/INTEGRATIONS.md).
- [ ] WhatsApp templates approved; test message sent.
- [ ] Wallet sandbox payment and inquiry tested.
- [ ] Online shop: SKUs match; first sync reviewed; failed orders list empty.

## 8. Acceptance (SRS 12.3)
- [ ] 5-item cash sale with receipt < 30 s · offline 24 h then sync with no lost/duplicate sales
- [ ] New dropdown field visible on form, grid, filter, import and API within 1 minute
- [ ] Discount over the cashier's limit blocked until manager approval; approval in the audit log
- [ ] Published workflow change does not affect running instances
- [ ] "Top 10 items by profit last month in <store>" < 10 s and matches the standard profit report
- [ ] Cashier asking the AI for cost data gets a permission message
- [ ] Reorder suggestions with reasons for every A-class item; one-click POs
- [ ] Tenant A cannot read tenant B's data (automated tests green)
