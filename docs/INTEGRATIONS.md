# Integrations guide (Phase 7)

All integrations are set up per business in **Integrations** (`GET/PUT /api/integrations/{provider}`), tested with
`POST /api/integrations/{provider}/test`, and logged in `GET /api/integrations/logs`. Secrets (tokens, passwords, salts)
are encrypted with ASP.NET Data Protection and never returned by the API.

Deliveries are reliable: business events are written to the `OutboxMessages` table in the same database as the sale,
and a background worker delivers them with retries (1, 2, 4 … minutes, up to 6 hours apart).

## FBR POS integration (Tier-1 retailers)

1. Register each outlet's POS with FBR (IRIS) and note the **POS ID** per outlet.
2. In AiPos → Integrations → FBR: enter `PosIds` as `STORECODE=POSID;STORECODE2=POSID2`, the bearer token (cloud mode),
   and turn on **sandbox** first. Use **local** mode if you run FBR's fiscal component on the shop network.
3. Add a product custom field with key `pct_code` (Text) and fill in each product's PCT code. Items without one use
   `DefaultPctCode`.
4. After each sale the register calls `POST /api/fiscal/sales/{saleId}/post`; the FBR invoice number and QR code then
   appear on the receipt (`GET /api/sales/{id}/receipt`). If FBR is unreachable the sale still completes and the
   outbox keeps retrying with the **same USIN**, so a bill is never reported twice.
5. Returns are sent as credit notes (invoice type 3) with the original USIN as `RefUSIN`.
6. Watch `GET /api/fiscal/problems`; owners are alerted when a bill still fails after 30 tries.

> **Check before go-live:** the FBR URLs in the settings are the commonly published defaults. Confirm them, the
> invoice fields and the per-invoice POS service charge against FBR's current technical specification and your tax
> adviser. Sales-tax-registered businesses that must also use FBR's **Digital Invoicing** (PRAL) API, and restaurants
> reporting to a provincial authority (e.g. PRA), need those connectors in addition — same pattern, different payload.

## WhatsApp Business (Cloud API)

Create these **utility** templates in WhatsApp Manager (names can be changed in the settings):

| Template | Body (example) | Variables |
| --- | --- | --- |
| `aipos_alert` | `{{1}}: {{2}}` | title, message — staff alerts, approvals, briefing, scheduled reports |
| `aipos_receipt` | `Thank you for shopping at {{1}}. Your bill {{2}} total is {{3}}.` | shop, bill number, total |
| `aipos_credit_reminder` | `Dear {{1}}, your balance at {{2}} is {{3}}. Please clear it at your convenience.` | customer, shop, amount |

Messages go only to customers who agreed to receive them (SRS 10: consent for marketing). Staff get WhatsApp when a
workflow "notify" step or report schedule includes the WhatsApp channel and their user has a phone number.

## SMS

Any HTTP gateway: set the URL (GET) or URL + body (POST) with `{to}`, `{message}`, `{sender}`, `{apiKey}` placeholders.
Numbers are sent in international format (92300…). Use `SuccessContains` when the gateway returns 200 even on errors.

## Email

Any SMTP server (port 587 + TLS, or 465). Used for scheduled reports and notifications on the Email channel.

## JazzCash / Easypaisa (mobile wallets)

`POST /api/wallet-payments` with the customer's number (and the last 6 CNIC digits for JazzCash). The customer approves
on their phone; the register polls `GET /api/wallet-payments/{id}?refresh=true` and, when `Succeeded`, completes the
sale with a `MobileWallet` payment whose `Reference` is the `TxnRef`. Test fully in each provider's **sandbox**: response
codes are taken from the merchant guides and must be confirmed with your merchant account. Card terminals in Pakistan
are usually stand-alone bank devices: record the slip number as the card payment reference.

## WooCommerce / Shopify

- Choose the **fulfilment store** and create a register called "Online" for that store.
- Stock (and optionally prices) are pushed after every sale, return, delivery and transfer, plus a check every 10
  minutes. Items are matched by **SKU** automatically.
- Paid/processing orders are imported every 10 minutes as sales on the Online register (payment method BankTransfer,
  reference = shop + order number) and stock is deducted. Orders with unknown SKUs are listed under
  `GET /api/integrations/online-orders?failedOnly=true`; fix the SKU and press retry.
- Shopify uses the GraphQL Admin API (default version `2026-10`); the token needs `read_orders`, `read_products`,
  `write_products` (prices) and `write_inventory`.

## Accounting export

`POST /api/accounting/export` with `format` = `quickbooks` (QuickBooks Online journal CSV), `xero` (manual journal CSV —
set `Accounts` to your Xero account codes) or `xlsx`. One balanced journal per day and store: sales by payment method,
sales tax, rounding, cost of goods sold, returns, customer receipts, goods received and supplier payments. Preview with
`POST /api/accounting/preview`.

## Webhooks and API keys (developers)

- `POST /api/developer/webhooks` → returns the signing secret **once**. Events: `GET /api/developer/events`.
- Each delivery is a POST with JSON `{ event, recordId, recordNumber, occurredAt, data }` and headers
  `X-AiPos-Event`, `X-AiPos-Delivery` (unique id — use it to ignore duplicates) and
  `X-AiPos-Signature: t=<unix seconds>,v1=<hex HMAC-SHA256(secret, "<t>.<body>")>`. Reject old timestamps (> 5 min).
- Verify in C#:

```csharp
var parts = header.Split(',').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
var expected = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{parts["t"]}.{body}"))).ToLowerInvariant();
var ok = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(parts["v1"]));
```

- Endpoints that fail 50 times in a row are switched off; switch them back on with PUT.
- `POST /api/developer/api-keys` (role + stores) → returns the key **once**. Send it as `X-Api-Key`. The key acts as a
  hidden service user with that role, so every permission, store limit and audit entry works as for a person.
  600 requests per minute per key by default.
