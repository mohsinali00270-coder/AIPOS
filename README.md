# AI-Powered POS — Phases 1–4: Foundation, Catalog, Dynamic Fields, Core POS, Inventory, Purchasing and Workflows

ASP.NET Core 10 Web API + SQL Server. Multi-tenant SaaS foundation for the AI POS described in the SRS.

## What Phase 1 contains

| Area | Included |
| --- | --- |
| Multi-tenancy | Tenants with plan limits (stores, registers, users), automatic `TenantId` filter on every tenant table |
| Stores & registers | CRUD, unique codes per tenant, plan-limit checks, store-level access for non-owners |
| Auth | Tenant self sign-up, password login, register PIN login, JWT access token + rotating refresh tokens with reuse detection, lockout after 5 failed attempts, change/reset password, logout |
| RBAC | 114 permissions (18 modules × 6 actions + 6 special POS actions), 5 seeded roles per tenant, custom roles, clone role, value limits per role (max discount %, refund, cash-out), `[HasPermission]` attribute, 5-minute permission cache |
| Audit | Automatic audit of every create/update/delete with old/new values, plus login/logout/lockout/password events; filter + CSV export |
| Data rules | Soft delete everywhere, `RowVersion` optimistic concurrency, `CustomFields` JSON column ready for Phase 2 |
| API | RFC 7807 errors, rate limit on auth endpoints, OpenAPI + Scalar UI, CORS, health check |

## Web app (UI)

A single-page app with no build step lives in `src/AiPos.Api/wwwroot`. The API serves it at `/`, with hash routes such as `/#/pos`.
It uses plain ES modules and hand-drawn SVG charts, with no CDN, so it works offline at the till.

| Path | Contents |
| --- | --- |
| `wwwroot/index.html` | Entry page |
| `wwwroot/app/css/app.css` | Design tokens (colors, radius, shadows) and all components |
| `wwwroot/app/js/main.js` | Shell: collapsible sidebar, topbar, router, Ctrl+K search, AI side panel |
| `wwwroot/app/js/ui.js`, `charts.js` | Icons, tables (sort/filter/paginate/select), modals, drawers, toasts; line/bar/heatmap charts |
| `wwwroot/app/js/data.js` | Sample data (replace with API calls) |
| `wwwroot/app/js/ai-engine.js` | Demo assistant answers; swap for `POST /api/ai/ask` |
| `wwwroot/app/js/pages/*.js` | Dashboard, POS, Products, Inventory, Purchases, Suppliers, Customers, Employees, Reports, AI Insights, Workflows, Stores, Settings |

To preview the UI without the database: `cd src/AiPos.Api/wwwroot && python -m http.server 8080`, then open http://localhost:8080.
Shortcuts: Ctrl+K search, Ctrl+J AI assistant, F2 / F9 on the POS screen, `g` then `d`/`p`/`i`/`r` to jump.

## Solution layout

```
AiPos.slnx
src/
  AiPos.Domain          Entities (Tenant, Store, Register, AppUser, Role, Permission, ...), enums
  AiPos.Application     DTOs, interfaces, permission catalog (Perms), default roles, exceptions
  AiPos.Infrastructure  EF Core DbContext + configs, auth/token/permission services, seeding
  AiPos.Api             Controllers, permission policies, exception handler, Program.cs
```

## Run it

Requirements: .NET 10 SDK, SQL Server (LocalDB, Express or full).

1. Set the connection string in `src/AiPos.Api/appsettings.json` (`ConnectionStrings:Default`).
2. Run:
   ```
   cd src/AiPos.Api
   dotnet run --launch-profile https
   ```
3. Open https://localhost:7180/scalar to try the API.

On first start the database is created and the permission catalog is synced. In Development a demo business is seeded:

| Business code | User | Password | PIN | Role |
| --- | --- | --- | --- | --- |
| demo | admin | Admin@12345 | – | Owner |
| demo | manager1 | Manager@123 | 9999 | Store Manager (Gulberg) |
| demo | cashier1 | Cashier@123 | 1234 | Cashier (Gulberg) |

Sample requests are in `src/AiPos.Api/AiPos.Api.http`.

## Migrations (recommended before Phase 2)

Phase 1 creates the schema with `EnsureCreated` when no migrations exist. To switch to migrations:

```
dotnet tool install --global dotnet-ef
dotnet ef migrations add InitialCreate -p src/AiPos.Infrastructure -s src/AiPos.Api -o Persistence/Migrations
```

Delete the dev database once, then start the API; it will apply migrations from then on.

## Production notes

- Put `Jwt:Key` (32+ chars) in user secrets / environment variables, never in source.
- Set `Seed:DemoTenant` to `false`.
- Add your front-end origins to `Cors:Origins`.

## Endpoint summary

| Method | Route | Permission |
| --- | --- | --- |
| POST | /api/auth/register-tenant, /login, /pin-login, /refresh | anonymous (rate limited) |
| POST | /api/auth/logout, /change-password · GET /api/auth/me | signed in |
| GET/PUT | /api/tenant | Tenant.View / Tenant.Edit |
| GET/POST/PUT/DELETE | /api/stores | Stores.* |
| GET/POST/PUT/DELETE | /api/registers | Registers.* |
| GET/POST/PUT/DELETE | /api/users, PUT /{id}/pin, /{id}/password, POST /{id}/unlock | Users.* |
| GET/POST/PUT/DELETE | /api/roles, GET /api/roles/permissions, POST /{id}/clone | Roles.* |
| GET | /api/audit-logs, /api/audit-logs/export | AuditLogs.View / Export |

## Phase 2 — Catalog and dynamic fields

| Area | Included |
| --- | --- |
| Catalog | Categories (tree, cycle-safe moves), brands, units, tax groups, products with variants, multiple barcodes per variant (carton barcode = quantity), unit conversions, product types (standard, weighted, service, composite) |
| Pricing | Price lists by store, customer group, date range and time window (happy hour), priority; `/api/price-lists/resolve` |
| POS lookup | `GET /api/products/scan/{barcode-or-sku}` returns item, price for store/time, tax rate and POS custom fields |
| Dynamic columns | 19 field types (text, number, decimal, currency, date, datetime, boolean, dropdown, multi-select, lookup, file, barcode, calculated, rating, color, URL, phone, email) on Product, Variant, Category, Brand, Store |
| Rules | Required, default (incl. `today`), min/max, max length, regex, options, visibility rules (`show when categoryId eq ...`), uniqueness, lookup existence |
| Security | Per-role field visibility / edit (`permissions` on the field). Cost price hidden without `Products.ViewCost` |
| Formulas | Calculated fields: `({salePrice} - {costPrice}) / {salePrice} * 100`, safe parser, no code execution |
| Lifecycle | Retire (keep data) / restore / delete (only when no data), reorder, safe type change (blocked with list of failing records), plan limits (20 / 50 / 200 per entity) |
| Indexed fields | Ticking `isIndexed` adds a computed column `cf_<key>` + index `(TenantId, cf_<key>)` so filters stay fast |
| Querying | `POST /api/products/search` with `customFilters` (eq, neq, contains, startsWith, in, gt, gte, lt, lte, between, empty, notEmpty) and `sortBy: "cf:<key>"` |
| Templates | Pharmacy, Grocery, Garments, Electronics, Restaurant field sets (`/api/custom-fields/templates/{industry}/apply`) |
| Forms & grids | `/api/meta/{entity}/fields?placement=pos|receipt|grid|filter|import` and saved personal/shared grid views |
| Excel | Template with dropdown lists, export, import with full validation preview (`commit=false`), all-or-nothing commit, auto-create missing categories/brands |
| Files | `POST /api/files` for images and File-type fields, served from `/uploads/...` |

### Upgrading a Phase 1 database

Phase 1 created the schema with `EnsureCreated`, which does not add new tables later. For a development database, drop it once and restart (demo data is re-seeded). For anything you want to keep, create migrations now:

```
dotnet ef migrations add Phase2_Catalog -p src/AiPos.Infrastructure -s src/AiPos.Api -o Persistence/Migrations
```

### Phase 2 endpoints

| Method | Route | Permission |
| --- | --- | --- |
| CRUD | /api/categories (+ /tree), /api/brands, /api/units | Products.* |
| CRUD | /api/tax-groups | Products.View / Tenant.Edit |
| POST | /api/products/search · GET/POST/PUT/DELETE /api/products | Products.* |
| GET | /api/products/scan/{code} | Sales.Create |
| GET/POST | /api/products/import-template, /import?commit=, /export | Products.Create / Export |
| CRUD | /api/price-lists, /{id}/items, GET /resolve | Products.* |
| CRUD | /api/custom-fields, /{id}/retire, /{id}/restore, /order/{entity}, /templates | CustomFields.* |
| GET | /api/meta/entities, /api/meta/{entity}/fields, grid views | signed in |
| POST | /api/files | signed in |

## Phase 3 — Core POS

| Area | Included |
| --- | --- |
| Sales | Calculate (preview), hold / recall / discard, complete, void (current shift only). Client-generated ids make completion idempotent: resending never charges twice |
| Pricing engine | `SaleCalculator` (pure, unit-testable): line discounts → best promotion per line → bill discount, bill promotion and coupon allocated to lines → tax inclusive or exclusive → cash rounding |
| Promotions & coupons | % off (items/category/all), buy X get Y free, amount off bill over a minimum; days of week, time window, store; coupons with min bill, cap, usage limit (counted atomically) |
| Payments | Cash (change from cash only), card, mobile wallet, bank transfer, gift card (reference only), store credit, loyalty points, on credit (udhaar); split across tenders |
| Approvals | Role limits (max discount %, refund, cash-out). Above the limit, a manager's username + PIN approves; covers discount, price override, credit-limit breach, void, no-receipt return. Wrong PINs lock out after 5; every approval is audited |
| Returns | By receipt (partial, per line, refund = what was actually paid incl. discounts and tax), without receipt (manager), refund to original tender / cash / card / wallet / store credit / account; sellable vs damaged/quarantine; loyalty points taken back |
| Shifts | Open with float, one open shift per register, cash in / out / bank drop, blind close with over/short, review flag above the alert amount, X-report, Z-report, store end-of-day report |
| Customers | CRUD with custom fields, phone quick-add (0300… and +92300… treated as one), udhaar ledger, payments received (cash counted in the shift), adjustments, debtors list, stats, loyalty history |
| Loyalty | Points per spend, point value, minimum and max % of bill, expiry |
| Receipts | JSON, 80/58 mm text for ESC/POS, HTML; custom fields marked "show on receipt"; DUPLICATE on reprint; QR payload placeholder for the FBR plug-in |
| Stock | Atomic on-hand per store + movement log for sales, voids and returns (full inventory in Phase 4); negative stock allowed or blocked per tenant |
| Offline | `POST /api/sync/push` (customers → shifts → cash → sales → returns → closes, each item independent, safe to resend) and `GET /api/sync/pull?since=` (products, prices, promotions, coupons, customers, users with PIN hashes for the register, fields, stock, deletions) |

**Concurrency:** stock, customer balances, store credit, points, coupon usage and receipt numbers are changed with single SQL statements inside one transaction, so two registers selling the same item never overwrite each other. Transient SQL errors retry the whole transaction safely.

**Known limits (planned):** offline sales are recorded under the user who syncs, not each offline cashier; gift card balances, SMS/WhatsApp receipts, FBR, card terminals and the register app UI come in later phases.

### Upgrading the database

Phase 3 adds 16 tables and new columns on `Tenants`. Development database: drop and restart (demo data is re-seeded: loyalty program, 3 customers, 100 units of every item per store, a Pepsi buy-2-get-1 promotion, Rs 200 off over Rs 5,000, coupon `WELCOME10`). Otherwise create a migration:

```
dotnet ef migrations add Phase3_CorePos -p src/AiPos.Infrastructure -s src/AiPos.Api -o Persistence/Migrations
```

### Phase 3 endpoints

| Method | Route | Permission |
| --- | --- | --- |
| POST | /api/sales/calculate, /api/sales, /api/sales/hold · GET /api/sales/held · DELETE /api/sales/held/{id} | Sales.Create |
| GET | /api/sales, /api/sales/{id}, /{id}/receipt, /receipt.txt, /receipt.html | Sales.View |
| POST | /api/sales/{id}/void | Sales.Create (+ Sales.Void or manager PIN) |
| GET/POST | /api/returns, /api/returns/lookup?number= | Returns.* |
| POST/GET | /api/shifts/open, /current, /{id}, /{id}/cash, /{id}/close, /{id}/report | Shifts.* |
| GET | /api/shifts/day-report?storeId=&date= | Reports.View |
| CRUD | /api/customers, /quick-add, /by-phone/{phone}, /{id}/ledger, /{id}/payments, /{id}/adjustments, /{id}/stats, /{id}/loyalty, /{id}/sales, /debtors | Customers.* |
| GET/PUT | /api/loyalty/program | Customers.View / Tenant.Edit |
| CRUD | /api/promotions, /api/coupons (+ GET /api/coupons/check/{code}) | Products.* / Sales.Create |
| GET/PUT | /api/tenant/pos-settings | Tenant.View / Tenant.Edit |
| POST/GET | /api/sync/push, /api/sync/pull | Sales.Create |

## Phase 4 — Inventory, purchasing and workflows

| Area | Included |
| --- | --- |
| Stock view | On hand per store or all stores, in transit, reorder level/quantity, value (with Products.ViewCost), low-only filter |
| Batches & expiry | Batches with expiry from goods receipts and adjustments; sales, transfers, counts and purchase returns consume **earliest expiry first** (FEFO); write-off endpoint |
| Alerts & valuation | Low stock, negative stock, near-expiry, expired; stock value by category |
| Adjustments | Draft → submit → (workflow / Inventory.Approve) → posted; reasons; batch-aware |
| Transfers | Request → dispatch (stock leaves, in transit) → receive (differences noted) → or cancel |
| Stock counts | Full or cycle (by category or item list), **blind** counting, scan-to-count by barcode (carton barcodes count their quantity), variance vs. the snapshot taken at start, approval, posting |
| Suppliers | CRUD + custom fields, payables ledger, payments, terms and lead time |
| Purchase orders | Draft → submit → approval (workflow or Purchasing.Approve) → sent → partially received → received → closed; low-stock drafts |
| Goods receipts | With or without PO, batch/expiry, warnings for cost or quantity differences, **weighted-average cost**, supplier payable with due date |
| Purchase returns | Against a receipt or free, by batch, reduces payable |
| Workflow engine | Trigger (Created, Updated, Submitted, Completed, Completing, BelowReorder, Schedule, Manual) → conditions (all/any) → steps: approval (any/all, timeout → escalate/approve/reject), notify (in-app now; SMS/WhatsApp/email queued for Phase 7), setField (custom fields), webhook (background, https, private IPs blocked, 5 retries with backoff), wait, block, createPurchaseDraft; per-step "when" conditions |
| Versioning & test | Drafts, publish = new version, running instances keep their version, dry-run test mode with rule trace and rendered messages, execution log per instance, cancel |
| Templates | PO approval above Rs 50,000, large refund alert, low stock → draft PO, large sales need a customer (blocks), stock write-off approval, daily sales summary at 21:30 |
| Approval inbox | `/api/approvals/inbox` + decide; real-time push over SignalR (`/hubs/notifications`) |
| Background worker | Every 30 s per tenant: waits, webhook retries, approval timeouts, daily schedules, low-stock scan (once per item per 24 h). Disable with `Workflows:WorkerEnabled=false` |

Sales now check "Completing" rules before saving and raise "Completed" events; returns raise "Created" events (e.g. the refund alert).

**Demo data:** supplier `SUP001 Metro Distributors`, reorder level 20 / reorder 60 on every item, and three published workflows: PO approval, low stock → draft PO, large refund alert.

**Known limits (planned):** batches moved between stores arrive under the transfer number without the original expiry; sale voids and customer returns do not put quantities back into a specific batch; FIFO costing (weighted average only); serial numbers; custom document statuses (WF-10); the AI workflow builder (WF-09) arrives with the AI phases.

### Upgrading the database

Phase 4 adds 21 tables and 3 columns on `StockLevels`. Development: drop and restart. Otherwise:

```
dotnet ef migrations add Phase4_InventoryWorkflows -p src/AiPos.Infrastructure -s src/AiPos.Api -o Persistence/Migrations
```

### Phase 4 endpoints

| Method | Route | Permission |
| --- | --- | --- |
| GET/PUT | /api/inventory/stock, /reorder-levels, /movements, /batches, /batches/{id}/write-off, /alerts, /valuation | Inventory.* |
| CRUD | /api/stock-adjustments (+ /submit, /approve, /reject) | Inventory.* |
| CRUD | /api/transfers (+ /dispatch, /receive, /cancel) | Inventory.* |
| CRUD | /api/stock-counts (+ /entries, /submit, /approve, /reject, /cancel) | Inventory.* |
| CRUD | /api/suppliers (+ /ledger, /payments) | Suppliers.* / Purchasing.Approve |
| CRUD | /api/purchase-orders (+ /submit, /approve, /reject, /send, /cancel, /close) | Purchasing.* |
| GET/POST | /api/goods-receipts · POST /api/purchase-returns | Purchasing.* / Inventory.Create |
| CRUD | /api/workflows (+ /publish, /versions, /test, /run, /templates, /instances) | Workflows.* |
| GET/POST | /api/approvals/inbox, /api/approvals/{id}/decide | approver of the request |
| GET/POST | /api/notifications, /unread-count, /{id}/read, /read-all | signed in |
| WS | /hubs/notifications?access_token= | signed in |

## Phase 5 — Reports and AI reports

**How AI questions stay safe.** The AI never writes SQL. It turns a question ("kal kitni sale hui?", "top 10 items this month vs last month") into a small JSON *report spec*: dataset, measures, groupings, filters, period. The server checks every key against a whitelist (the *semantic layer*, `Reporting/SemanticCatalog.cs`), applies the user's permissions and store access, and builds parameterized, read-only SQL with a 15-second timeout and a 1,000-row limit. A wrong or harmful spec is rejected, never run.

| Area | What you get |
| --- | --- |
| Semantic layer | 7 datasets: sales (items), bills, payments, returns, stock, purchases, shifts. Every filterable custom field becomes a grouping too (`cf.product.season`). Cost, profit and margin need `Products.ViewCost`; customer names need `Customers.View`. |
| Report builder | `POST /api/reports/query` runs any spec; compare with the previous period or last year adds "previous" and "change %" columns. Every result includes a chart suggestion and a plain "how I got this" list. |
| Standard reports | 23 built-in: sales by day/hour/weekday/store/cashier/category, top items, profit, payments, tax, discounts and voids, returns, shift over/short, loyalty, stock, purchases, **credit aging**, **slow and dead stock**, **supplier payables**, **approvals summary**. |
| Export | Excel (with a "How it was made" sheet), CSV (formula-injection safe), PDF (QuestPDF). |
| Saved reports | Private or shared, pin to the dashboard, schedule daily or weekly to roles by in-app/SMS/WhatsApp/email. Recipients who could not run the report themselves are skipped. |
| Dashboard | Today vs the same weekday last week, 30-day trend, busy hours, top items, payment mix, low stock, expiring batches, approvals, open shifts, alerts, receivables, payables and pinned reports. |
| Ask AI | English, Urdu or Roman Urdu; follow-ups in the same conversation; a short written summary (in Urdu when asked in Urdu). One automatic repair attempt when the spec does not validate. History, re-run without tokens, thumbs up/down, save as report. |
| Daily briefing | After the tenant's briefing time (default 08:00 local) owners and store managers get yesterday's summary: sales vs a usual weekday, profit, best seller, low stock, expiring batches, alerts, approvals, receivables. Written by the AI when available, plain text otherwise. |
| Alerts | Unusual void or discount rate per cashier (z-score over 30 days), cash shortages ≥ Rs 500, a store 30%+ below a usual weekday, items sold below cost, prices at or below cost, categories whose margin fell 5+ points, batches expiring within 14 days. Each finding is raised once and can be dismissed. |
| More insights | Items bought together (support, confidence, lift) and a POS "customers also buy" endpoint, RFM customer segments (Champions, Loyal, At risk, Lost…), price suggestions to reach a target margin (never above MRP). |
| Governance | Keys encrypted with ASP.NET Data Protection and never returned; monthly token limit; every call logged (feature, tokens, time, success); personal data masked before the summary call unless the owner allows it; 20 AI calls per user per minute. |

### Setting up AI

Each tenant can bring its own key (`PUT /api/ai/settings`, permission `Ai.Edit`): DeepSeek (default model `deepseek-chat`), OpenAI, Azure OpenAI (model = deployment name), Anthropic (`claude-sonnet-5-5`) or any OpenAI-compatible API (base URL required, https only). Or set a platform key for all tenants in `appsettings.json`:

```json
"Ai": { "Provider": "DeepSeek", "ApiKey": "use user-secrets or an env var", "Model": "", "BaseUrl": "" },
"DataProtection": { "KeysPath": "C:\\AiPos\\keys" }
```

Set `DataProtection:KeysPath` in production and back the folder up: if those keys are lost, tenants must re-enter their AI keys. Model names change often; check your provider's current models and set `Model` if the default is retired. Reports, the dashboard, alerts and the briefing all work without any AI key.

**PDF export** uses QuestPDF under its Community licence (free for organisations under USD 1M annual revenue). Larger businesses need a QuestPDF commercial licence.

**Known limits (planned):** scheduled reports go out as a text summary with a link (no file attachment yet); the semantic layer reads the live database, so very large tenants should point reporting at a read replica; forecasting and reorder predictions are Phase 6.

### Upgrading the database

Phase 5 adds 5 tables (`AiSettings`, `AiUsageLogs`, `AiQueryLogs`, `SavedReports`, `Insights`). Development: drop and restart. Otherwise:

```
dotnet ef migrations add Phase5_ReportsAi -p src/AiPos.Infrastructure -s src/AiPos.Api -o Persistence/Migrations
```

### Phase 5 endpoints

| Method | Route | Permission |
| --- | --- | --- |
| GET | /api/reports/model | Reports.View |
| POST | /api/reports/query · /api/reports/export | Reports.View / Reports.Export |
| GET/POST | /api/reports/standard, /standard/{key}, /standard/{key}/export?format= | Reports.View / Export |
| CRUD | /api/reports/saved (+ /run, /export?format=, /send-now) | Reports.View (shared: Create/Edit) |
| GET | /api/dashboard?storeId=&date= | Reports.View |
| POST | /api/ai/ask | Ai.View |
| GET/POST | /api/ai/history (+ /{id}/rerun, /feedback, /save) | Ai.View |
| GET/PUT/POST | /api/ai/settings, /settings/test · GET /api/ai/usage | Ai.Edit |
| GET/POST | /api/insights (+ /{id}/dismiss, /briefing, /scan, /basket-pairs) | Reports.View / Approve |
| POST | /api/insights/upsell | Sales.Create |
| GET | /api/insights/customer-segments · /price-suggestions | Customers.View / Products.ViewCost |

## Phase 6 — AI predictions

**What it does.** Every night (02:00 shop time by default) the server forecasts daily demand for every stock-tracked item in every store for the next 28 days, then works out when each item will run out, how much to order and when, and raises reorder suggestions. You can turn suggestions into draft purchase orders with one call; they are marked **source = AI** and go through your normal PO approval workflows.

**How the forecast is made** (`Application/Forecasting/ForecastMath.cs`, pure code with no database or AI, so it can be unit tested):
- Daily units sold per store and item, up to 365 days of history, in local dates.
- **Out-of-stock days are not counted as zero demand.** End-of-day balances are rebuilt from stock movements, and days that ended with no stock are filled in from nearby days.
- **Events** (Ramadan, Eid, school season, a local mela) are taken out of the history and added back to the forecast with the uplift you enter, for all items or one category or store. Islamic dates move each year, so enter them yearly (the demo has 2027 samples marked "check dates").
- Four small, explainable models, chosen per item by which one predicted the last 14 days best: 4-week moving average, recent level × day-of-week pattern, damped trend (Holt) × day-of-week pattern, and Croston-SBA for items that sell on few days.
- An 80% range around each day, back-test error (WAPE) and bias are stored with each item. Every run also checks the previous run's forecasts against the sales that actually happened (realized accuracy).
- Items with little or uneven history are flagged as low confidence.

**From forecast to order:**
- Lead time comes from, in order: the item's own supplier terms; the supplier's **learned lead time** (average of the last 10 deliveries, used once there are 3); the supplier setting; the default (7 days).
- Reorder point = demand during the lead time + safety stock. Order-up-to = demand over lead time + review period (7 days) + safety stock. Safety stock uses your service level (95% by default).
- When stock + on order (open POs) is at or below the reorder point, a suggestion is made. The quantity is rounded up to the minimum order and pack size (e.g. a carton of 24) from the item's supplier terms.
- Urgency: **Critical** = runs out before a new order could arrive; **High** = runs out within lead time + review; otherwise Normal. Each suggestion carries a plain reason ("Sells about 11 a day, up 18% vs last month. 40 in stock lasts about 3 days. Metro Distributors takes 2 days (from past deliveries)…").
- `POST /api/reorder-suggestions/create-orders` creates one draft PO per supplier and store, with an AI-written note for the approver when AI is set up. `submit=true` sends them into approval. The new workflow template **ai-po-approval** makes AI orders need a store manager or the owner.
- Optional, off by default: draft (and submit) POs automatically after the nightly run for Critical and High items.
- `POST /api/forecasts/apply-reorder-levels` copies the forecast reorder points into stock levels, so Phase 4 low-stock alerts and the "low stock → draft PO" workflow follow real demand.

**Risk views:**
- **Stock-outs:** items running out soon, whether an order can still arrive in time, and estimated lost sales.
- **Expiry:** batches that won't sell before their expiry date at the forecast rate (first-expiry-first-out), with a suggestion: transfer to a store that sells it faster, mark down, or return to the supplier.
- **Overstock:** stock beyond 90 days of cover, and its value.
- **Transfers between stores:** move stock from a store with plenty to one that will run out (cheaper and faster than a new order).
- **Accuracy:** by run, by method and by ABC class. Items are classed A, B or C by revenue: A = top 80%, B = next 15%, C = the rest.

**AI:**
- Ask AI now has a **forecast** dataset, so questions like "which items will run out before delivery?" or "agle hafte kitni Pepsi bikegi?" work.
- `POST /api/forecasts/{store}/{item}/explain` gives a short explanation in English or Urdu.
- After each run, owners, managers and inventory clerks get an alert when items will run out before an order can arrive.

**Demo:** the demo tenant now has 120 days of sales history (a few fast movers, slow lumpy items, busier Fridays and weekends) on a fresh database. Start a run with `POST /api/forecasts/runs` and the worker picks it up within a minute.

**Known limits (planned):**
- Forecasts are per item and store. Promotions and price changes are not yet modelled; add an event for a big promotion.
- Incoming transfers are not counted as on order.
- The models are statistical, not machine-learning; good for most shops, but very new items need a few weeks of sales.

### Upgrading the database

Phase 6 adds 6 tables (`ForecastSettings`, `ForecastEvents`, `ProductSuppliers`, `ItemForecasts`, `ReorderSuggestions`, `ForecastRuns`). Development: drop and restart (this also seeds the demo history). Otherwise:

```
dotnet ef migrations add Phase6_Forecasting -p src/AiPos.Infrastructure -s src/AiPos.Api -o Persistence/Migrations
```

### Phase 6 endpoints

| Method | Route | Permission |
| --- | --- | --- |
| GET | /api/forecasts/overview · /api/forecasts (filters: store, category, search, abc, risk, sort) | Inventory.View |
| GET/POST | /api/forecasts/{storeId}/{variantId} · /explain | Inventory.View |
| POST/GET | /api/forecasts/runs · /runs/{id} · /accuracy | Inventory.Edit / View |
| GET | /api/forecasts/risks/stockouts, /risks/expiry, /risks/overstock, /transfer-suggestions | Inventory.View |
| GET/PUT | /api/forecasts/settings | Inventory.View / Approve |
| CRUD | /api/forecasts/events | Inventory.Edit |
| POST | /api/forecasts/apply-reorder-levels | Inventory.Edit |
| GET/PUT | /api/reorder-suggestions (+ /dismiss, /create-orders) | Inventory.View / Purchasing.Create |
| GET/PUT/DELETE | /api/product-suppliers (+ /lead-times) | Suppliers.View / Edit |

## Phase 7 — Integrations and launch

| Area | What you get |
| --- | --- |
| **FBR** | Every sale (and return, as a credit note) is reported to FBR's POS integration — cloud API or the local fiscal component. The FBR invoice number and QR code print on the receipt. Retries keep the same USIN, so a bill is never reported twice. PCT codes come from a product custom field (`pct_code`). |
| **WhatsApp / SMS / email** | Staff alerts, approvals, briefings and scheduled reports now actually go out on the channels a workflow or schedule chooses. Digital receipts and udhaar (credit) reminders for customers. WhatsApp uses approved templates (Cloud API); SMS works with any HTTP gateway; email uses any SMTP server. |
| **Mobile wallets** | JazzCash (REST v2.0 mobile wallet) and Easypaisa (mobile account): the cashier enters the number, the customer approves on the phone, and the register adds the payment with the transaction reference. |
| **Online shops** | WooCommerce (REST v3) and Shopify (GraphQL Admin API): stock and optional prices pushed after every stock change, online orders imported as sales on an "Online" register with stock deducted; every order is imported once and unknown SKUs are listed for fixing. |
| **Accounting** | Daily balanced journals (sales by payment method, sales tax, rounding, cost of sales, returns, customer receipts, purchases, supplier payments) for QuickBooks Online, Xero or Excel, with your own account names or codes. |
| **Webhooks** | Signed (HMAC-SHA256) event notifications: sale.completed, return.created, stock.low, goods.received, transfers, submitted documents, approval.requested. Retries with back-off, delivery log, ping, auto-off after 50 failures. |
| **Public API keys** | `X-Api-Key` for third-party apps. Each key acts as a hidden service user with a role and stores, so permissions, store access and the audit log work unchanged. 600 requests per minute per key. |
| **AI workflow builder** | `POST /api/ai/workflow-draft`: describe a rule in plain words and get a validated workflow (only existing roles and fields), saved as an inactive draft for review. |
| **Reliability** | Transactional outbox: events are saved with the sale and delivered by a worker that claims each message (safe with several API instances). |
| **Launch kit** | Health checks (`/health/live`, `/health/ready`), security headers, HSTS, reverse-proxy support, JSON logs, OpenTelemetry traces and metrics (backlog, FBR and AI failures), Dockerfile, docker-compose, GitHub Actions CI with SQL Server, k6 load test, a tests project (unit tests + tenant-isolation tests), `docs/GO-LIVE.md` and `docs/INTEGRATIONS.md`. |

**Before going live, check:**
- The FBR endpoints, invoice fields and the per-invoice POS service charge against FBR's current technical specification. Sales-tax-registered businesses may also need FBR's Digital Invoicing (PRAL) API, and restaurants a provincial authority such as PRA. Those use the same pattern and are not included.
- The JazzCash and Easypaisa response codes in each sandbox with your merchant account.
- That WhatsApp templates are approved and customers have agreed to receive messages.

**Not in this backend:**
- The register app itself (MAUI with SQLite offline mode), which the offline acceptance test needs.
- The owner mobile app.
- Card-terminal SDKs; bank terminals are stand-alone, so record the slip number as the reference.
- Subscription plan limits beyond users (MS-04).

### Upgrading the database

Phase 7 adds 9 tables (`IntegrationConnections`, `IntegrationLogs`, `OutboxMessages`, `WebhookSubscriptions`, `ApiKeys`, `FiscalInvoices`, `WalletPayments`, `ExternalOrders`, `ExternalProductLinks`). It also adds new columns: `Users.IsServiceAccount`, plus delivery tracking columns on `Notifications`. A new `Integrations` permission module is added at start-up. For development, drop the database and restart. Otherwise:

```
dotnet ef migrations add Phase7_Integrations -p src/AiPos.Infrastructure -s src/AiPos.Api -o Persistence/Migrations
```

### Running the tests

```
dotnet test                                   # unit tests
AIPOS_TEST_SQL="Server=...;Database=AiPosTests;..." dotnet test   # + tenant isolation against SQL Server
```

### Phase 7 endpoints

| Method | Route | Permission |
| --- | --- | --- |
| GET/PUT/POST | /api/integrations, /{provider}, /{provider}/test, /logs | Integrations.View / Edit |
| POST/GET | /api/integrations/{provider}/sync · /online-orders (+ /{id}/retry) | Integrations.Edit / Sales.View |
| POST/GET | /api/fiscal/sales/{saleId}/post · /sales/{saleId} · /problems · /retry | Sales.Create / View · Integrations |
| POST/GET | /api/wallet-payments · /{id}?refresh=true | Sales.Create |
| POST | /api/messages/receipts/{saleId} · /credit-reminders | Sales.Create · Customers.Edit |
| GET/POST | /api/accounting/accounts · /export · /preview | Reports.Export |
| CRUD | /api/developer/webhooks (+ /ping, /deliveries) · /api-keys · GET /events | Integrations.* |
| POST | /api/ai/workflow-draft | Workflows.Create |
| GET | /health/live · /health/ready | anonymous |

## All phases complete

The seven phases of the SRS roadmap are built. Good next projects:
- The MAUI register app (offline SQLite + sync).
- The owner mobile app.
- A web back office on these APIs.
