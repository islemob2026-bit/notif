# NotifyOps MVP lab

A five-container simulation of the architecture in [`../ARCHITECTURE.md`](../ARCHITECTURE.md).

```text
                       localhost:80
                            |
                       +----v----+
                       |   fw    |  perimeter allowlist + inbox port 8099
                       +----+----+
                            | dmz_net
                       +----v----+
                       |   dmz   |  Nginx + static React SPA, no API code
                       +----+----+
                            | app_net
                       +----v----+
                       | backend |  minimal API + outbox dispatcher
                       +--+----+-+
                          |    | sim_wan
                     data_net  +----v--------+
                          |         | sms-gateway |
                     +----v----+    +-------------+
                     |   db    |    internal gateway + signed receipts
                     | SQL 2022|
                     +---------+
```

Only `fw` publishes host ports. East-west traffic is constrained by Docker networks:
`dmz_net`, `app_net`, `data_net` (internal), `sim_wan` (internal).

## Run

```powershell
cd D:\projects\.netbackoffice\lab
Copy-Item .env.example .env   # optional: change secrets / allowlist
docker compose up -d --build
docker compose ps
```

Open:

| URL | What |
| --- | --- |
| `http://localhost/` | Admin dashboard SPA (operator login) |
| `http://localhost:8099/` | Internal SMS inbox (OTP + alert SMS) |
| `http://localhost/n/{token}` | Hotlink resolver → supervisor mobile fallback at `/m/{token}` |
| `http://localhost:8099/sms/inbox` | Inbox JSON |

Wait until `db` reports healthy and `backend` logs `Now listening`. `EnsureCreated()` builds the
schema on first start; seed data is idempotent.

## Seeded accounts

| Phone | Role | Privileges |
| --- | --- | --- |
| `+15551234567` | `Operator` | `alerts:read`, `alerts:create`, `alerts:send`, `entities:read`, `contacts:read` |
| `+15557654321` | `Supervisor` | `alerts:read`, `alerts:mark-read`, `alerts:resolve` |
| `+15559990000` | `Viewer` | `alerts:read` |

Seeded entity: **Checkout API** with credential prefix `svc-checkout`.
Seeded contact: **Lab Supervisor** on `+15557654321`.

Change with `SEED_OPERATOR_PHONE` and `SEED_SUPERVISOR_PHONE` in `.env` before first run.

## Walkthrough

1. Open `http://localhost/`. Sign in as the operator (`+15551234567`).
2. Read the OTP in `http://localhost:8099/` (badge `OtpWebLogin`), enter it in the dashboard.
3. Create an alert: severity, title, message, entity **Checkout API**, recipient **Lab Supervisor**.
4. The `POST /web/v1/alerts` transaction writes `alerts`, `notifications`, the hotlink token and an
   `outbox` row together.
5. The dispatcher claims the outbox row and calls `POST /sms/send` on the internal gateway.
6. Refresh `http://localhost:8099/`; the badge is now `AlertNotification` and the body contains
   `http://localhost/n/{token}`.
7. After the configured delay, the gateway posts a signed receipt to
   `POST /internal/v1/sms/status`; the notification becomes `Delivered`.
8. Open the hotlink. The browser lands on `/m/{token}`. Sign in as the supervisor
   (`+15557654321`) using the `OtpMobileLogin` SMS; the phone view resolves the token through
   `/mobile/v1/notifications/by-token/{token}` and shows the alert.

## Smoke test

The script exercises web OTP, alert creation, outbox dispatch, the signed receipt, mobile OTP, and
hotlink resolution:

```powershell
powershell -ExecutionPolicy Bypass -File .\smoke.ps1
```

Expected tail:

```text
SMOKE TEST PASSED
  web login:     Operator
  alert:         <guid> Delivered
  sms purpose:   AlertNotification
  hotlink token: <token>
  mobile view:   Smoke test checkout failure
```

## API surface (MVP subset)

| Method | Path | Auth | Purpose |
| --- | --- | --- | --- |
| `POST` | `/web/auth/otp/request` | anonymous | Send web OTP (purpose `OtpWebLogin`) |
| `POST` | `/web/auth/otp/verify` | anonymous | Exchange OTP for session cookie |
| `GET` | `/web/auth/session` | cookie | Current user, role, privileges |
| `POST` | `/web/auth/logout` | cookie | Clear session |
| `GET` | `/web/v1/alerts` | cookie | Alert list |
| `GET` | `/web/v1/alerts/{id}` | cookie | Alert detail |
| `POST` | `/web/v1/alerts` | cookie + `alerts:send` | Create alert + outbox atomically |
| `POST` | `/web/v1/alerts/{id}/resolve` | cookie | Resolve alert |
| `GET` | `/web/v1/entities` | cookie | Entities with credential prefixes |
| `GET` | `/web/v1/contacts` | cookie | Supervisor contacts |
| `POST` | `/mobile/auth/otp/request` | anonymous | Send mobile OTP (purpose `OtpMobileLogin`) |
| `POST` | `/mobile/auth/otp/verify` | anonymous | Exchange OTP for bearer token |
| `GET` | `/mobile/v1/alerts` | bearer | Supervisor alert list |
| `GET` | `/mobile/v1/alerts/{id}` | bearer | Supervisor alert detail |
| `GET` | `/mobile/v1/notifications/by-token/{token}` | bearer | Hotlink → alert detail |
| `GET` | `/n/{token}` | anonymous | Redirect to `/m/{token}` |
| `POST` | `/internal/v1/sms/status` | signed HMAC | Delivery receipt callback |
| `GET` | `/healthz`, `/readyz` | anonymous | Health probes |

Gateway contract (simulated internal company gateway):

| Method | Path |
| --- | --- |
| `POST` | `/sms/send` |
| `GET` | `/sms/inbox` |
| `GET` | `/sms/inbox/{id}` |
| `POST` | `/sms/simulate/failure` (`none`, `reject`, `failed`, `dropReceipt`) |
| `POST` | `/sms/receipts/{id}/resend` |
| `GET` | `/healthz` |

## Failure simulation

```powershell
curl -X POST http://localhost:8099/sms/simulate/failure `
  -H "Content-Type: application/json" -d '{"mode":"reject"}'
```

Create another alert while `reject` is active: the dispatcher increments attempts and sets
`NextAttemptAt`. Reset with `{"mode":"none"}`; the outbox retries. `dropReceipt` accepts the SMS but
never posts a delivery receipt, so the alert stays `Sent` until you resend the receipt with
`POST /sms/receipts/{id}/resend`.

## Deliberate MVP simplifications

- The two OTP clients are real, but tokens are compact HMAC strings rather than full JWT refresh
  rotation. The architecture document describes the production shape.
- East-west calls use container DNS on isolated networks rather than a full L4/L7 ruleset in `fw`.
  `fw` enforces the public allowlist and ports only.
- Inbox, outbox and OTP state live in SQL Server; the gateway inbox is in-memory by design.
- No monitors, rules, escalation policies, maintenance windows, push notifications, Redis,
  RabbitMQ, or custom role UI. Those remain out of scope or production-only in `ARCHITECTURE.md`.
- SSH/JIT bastion is not simulated; the developer-laptop rules are represented by `ALLOWED_CIDRS`
  on `fw` and documented in `ARCHITECTURE.md`.
- Designer and mobile developer reach `http://localhost/` only; no container ports are published
  for `backend`, `db` or `sms-gateway`.

## Useful commands

```powershell
docker compose logs -f backend
docker compose logs -f sms-gateway
docker compose exec db /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P 'Lab_Passw0rd!' -C -Q 'SELECT COUNT(*) FROM Alerts'
docker compose down -v        # removes the SQL Server volume too
```
