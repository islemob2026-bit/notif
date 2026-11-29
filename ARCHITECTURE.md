# NotifyOps — Full System Architecture

**Status:** Proposed target architecture (v1.0)
**Seed repository:** `D:\projects\.netbackoffice` (ASP.NET Core OTP/JWT prototype)
**Last updated:** 2026-11-28

> This document describes the architecture to build. The current repository is a small OTP/JWT prototype; Section 23 maps it to this target and Section 22 gives a phased path.
>
> **Working MVP:** an executable five-container lab lives in [`lab/`](lab/README.md). It implements the manual operator → alert → SMS → hotlink → supervisor flow, SQL Server 2022, signed delivery receipts, and role/privilege checks. Section 21 lists the deliberate simplifications.
>
> **Scope change:** automatic monitoring and alert rules are **out of scope for now**. Alerts are created manually by an operator through a web form and sent to a supervisor, who reads them in a Flutter app.

---

## 0. How to read this document

- **Current** = code that exists in this repository today.
- **Target** = the architecture described here.
- Diagrams use Mermaid and render on GitHub, GitLab, and VS Code.
- **Enum values in Section 6.2 are canonical.** Do not invent magic strings in code, config, or the UI.
- Section 21 is a hands-on lab walkthrough so the architecture can be learned by running it.

---

## 1. Executive summary

NotifyOps lets an **operator** fill in an alert form in a React/Vite admin dashboard, choose a **supervisor** recipient, and press **Send**. The API records the alert, creates an SMS notification containing a secure hotlink, and hands it to an SMS gateway. The supervisor taps the hotlink, which opens a **Flutter app** directly on the alert detail. The app also shows a **list of alerts** and their details.

The public HTTP surface lives on a **DMZ container on port 80** (lab) / 443 (production). It serves the compiled React SPA and runs Nginx as a reverse proxy, forwarding `/web/`, `/mobile/`, and `/n/` to the .NET API in a separate application zone. **The API process itself never runs in the DMZ.** The lab is five containers: `fw` (perimeter firewall/WAF), `dmz`, `backend`, `db` (SQL Server 2022), and `sms-gateway`. All traffic between zones passes through `fw`, so the lab mirrors the company's firewalled VM topology.

Authentication is **OTP over SMS**: web users get a server-side session cookie, the Flutter app gets short-lived JWT access tokens plus rotating refresh tokens. The **same internal SMS gateway VM** sends both OTP codes and alert notifications, separated by purpose, template, priority, and rate-limit bucket. Authorization is **roles and privileges**: roles bundle privileges, users receive scoped role assignments, and every endpoint checks the effective privilege. Every entity also has its own managed credentials.

### Key decisions

| Area | Decision | Why |
|---|---|---|
| Backend | ASP.NET Core 10 minimal API, modular monolith | Fastest to learn, clear seams |
| Admin frontend | React 19 + Vite + TypeScript, built to static files | Simple DMZ deployment, no Node runtime on the server |
| Supervisor client | Flutter app consuming `/mobile/` | Cross-platform phone app with deep-link support |
| Database | SQL Server 2022 | Mandated RDBMS; native `rowversion`, filtered indexes, JSON in `nvarchar(max)` |
| Alert creation | Manual form submission only; no monitors, no alert rules | Explicit scope for this phase |
| Lab topology | Five containers: `fw`, `dmz`, `backend`, `sms-gateway`, `db` | Simulates the perimeter firewall, DMZ VM, internal VM, internal SMS gateway zone, and DB VM |
| Real deployment | Perimeter firewall/WAF plus four dedicated VMs: DMZ, backend, SMS, DB | Matches the company's VM estate; firewall + network zones enforce isolation |
| DMZ | Nginx + static SPA only | Smallest attack surface; API stays in app zone |
| Async work | Transactional outbox + polling; RabbitMQ later | Reliable delivery with a small lab footprint |
| Human auth | OTP → web cookie or Flutter JWT | Passwordless, matches requirement |
| Authorization | Roles bundle privileges; scoped role assignments; deny overrides | Explicit "roles and privileges" model, server-enforced |
| Machine auth | Entity-scoped credentials (hashed) | "Credentials for every entity", least privilege |
| SMS | `ISmsProvider` adapter; lab simulator, **internal company SMS gateway in production** | Real SMS delivered without internet egress via private telco link |
| Hotlink | Opaque 128-bit token, stored hashed | No PII in URL, revocable, expiring, click-auditable |
| Enums | C# enums → string wire format → generated TS/Dart types | No magic strings; consistent API/DB/UI |
| Ports | `:80` lab only; `:443` + HSTS in production | Port 80 is a lab constraint, documented as a risk |

---

## 2. Goals, non-goals, assumptions

### 2.1 Goals

1. Learn and implement a **real-world infrastructure shape**: DMZ, reverse proxy, isolated container networks, secrets, migrations, CI/CD, observability.
2. Let an operator create and send an alert from a **web form** with typed enum fields.
3. Deliver an **SMS with a hotlink** that opens the exact alert in a Flutter app.
4. Give the supervisor a **Flutter alert list and alert detail** view.
5. Manage **every entity and its credentials** in the admin dashboard.
6. Use **OTP authentication** and **roles with privileges** for both web and Flutter clients.
7. Keep the whole thing reproducible in a local lab with one command.

### 2.2 Non-goals (for now)

- **No monitors, no monitor checks, no alert rules, no automatic detection.**
- **No escalation policies, maintenance windows, or on-call rotation engine.**
- No dead-man's-switch or threshold evaluation.
- No push notifications as a primary channel (SMS is required; push is a later enhancement).
- No multi-region active-active, no billing, no marketing SMS.
- No detailed Flutter widget design — API contract and navigation behaviour only.

### 2.3 Assumptions

- Single tenant initially; schema is tenant-ready for future multi-tenancy.
- SQL Server 2022 is the mandated RDBMS: Developer edition in the lab, licensed edition in production.
- Phone numbers are E.164; one country/telecom operator at launch.
- The company operates an **internal SMS gateway** on `sms-vm`, connected to the telecom operator over a private link (SMPP/HTTP over leased line or private APN). It sends real SMS **without internet egress** and posts signed delivery receipts to `backend-vm`.
- `sms-vm` is the single outbound SMS path for **both alert notifications and OTP codes**; the two message classes are distinguished by `purpose` and never share a template, rate-limit bucket, or priority queue.
- The supervisor uses a Flutter app supporting custom schemes / app links.
- Lab uses five Docker containers on isolated Docker networks with a firewall container in front of every zone; production uses a perimeter firewall/WAF plus four dedicated VMs (DMZ, backend, SMS, DB) in four network zones — see Section 17.2.
- Port 80 is acceptable **only** on an isolated lab VLAN; production uses 443 behind the perimeter WAF.
- Recipients opt in; STOP/HELP are honoured.
- All timestamps stored UTC ISO-8601; displayed in user timezone.
- A "supervisor" is a contact assigned the built-in `Supervisor` role, not a separate database table.

---

## 3. Actors

| Actor | Description | Primary interface |
|---|---|---|
| Operator | Fills in the alert form and sends alerts | Admin dashboard (`/web/`) |
| Supervisor | Receives the SMS, opens the hotlink, reads the alert list and detail | SMS + Flutter app (`/mobile/`) |
| Tenant Admin | Manages entities, credentials, contacts, users, roles | Admin dashboard |
| Platform Admin | Global settings, roles, tenants | Admin dashboard |
| Viewer | Read-only | Admin dashboard |
| SMS gateway | Internal company gateway (lab: simulator container): sends **alert notifications and OTP codes**, exposes a mock inbox in the lab, posts signed receipts | Private HTTP/SMPP + webhook |

---

## 4. Functional requirements

| ID | Requirement |
|---|---|
| FR-01 | CRUD for entities with typed enum fields (type, status, severity) and metadata |
| FR-02 | Every entity has credentials: create, rotate, revoke, privileges, expiry, last-used, one-time reveal |
| FR-03 | Contacts and contact groups with encrypted phone, opt-in, timezone, locale |
| FR-04 | Operator alert form: severity, title, message, optional entity, supervisor recipient(s) |
| FR-05 | Submitting the form creates an alert, a notification, a hotlink token, and an outbox row in one transaction |
| FR-06 | Outbox dispatcher submits the SMS to the gateway with an idempotency key |
| FR-07 | SMS contains the alert summary and a secure hotlink to the alert |
| FR-08 | Hotlink resolves to the Flutter app (or mobile-web fallback) and opens the alert detail |
| FR-09 | Flutter app: OTP login, alert list, alert detail, notification read state |
| FR-10 | OTP auth for web and Flutter; logout, session revocation, token rotation |
| FR-11 | Roles are bundles of privileges; scoped role assignments; deny overrides |
| FR-12 | Server-side privilege checks and audit log for every sensitive action (including alert send) |
| FR-13 | Admin dashboard screens for entities, credentials, contacts, alerts, roles, users, templates, audit |
| FR-14 | Delivery receipts, retries, circuit breaker for the internal gateway/operator link |
| FR-15 | Health/readiness/metrics endpoints and observability of the platform itself |
| FR-16 | Seed/demo mode with mock SMS inbox for learning |
| FR-17 | Generated OpenAPI contract, generated TypeScript client/types, shared Dart models |
| FR-18 | Idempotent side-effecting endpoints and optimistic concurrency on updates |
| FR-19 | The internal SMS gateway sends both alert notifications and OTP codes, with purpose-based templates, priority, and separate rate-limit buckets |

---

## 5. Non-functional requirements

| Category | Target |
|---|---|
| Availability | API 99.9% monthly (lab: best effort) |
| Send latency | Form submit → SMS submitted to gateway p95 < 5 s |
| API latency | p95 < 300 ms for dashboard/Flutter reads |
| Dashboard performance | LCP < 2.5 s on a warm cache |
| SMS delivery | > 99% submitted-to-delivered, dependent on internal gateway and operator link |
| Scale (target) | 1,000 entities, 500 alerts/day, 50 concurrent dashboard users |
| Retention | Alerts 1 year, notifications 90 days, audit 1 year |
| RPO / RTO | 15 min / 1 hour |
| Security | OWASP ASVS L2; no secrets in repo; TLS 1.2+ in production |
| Operability | One-command local startup; migrations gated; dashboards + runbooks |

---

## 6. Domain model and enums

### 6.1 Aggregate map

```mermaid
flowchart TB
  T[Tenant] --> E[Entity]
  T --> U[User]
  T --> C[Contact]
  T --> R[Role]
  T --> TPL[SmsTemplate]
  R --> RP[RolePrivilege]
  U --> URA[UserRoleAssignment]
  R --> URA
  E --> CRED[EntityCredential]
  C --> CG[ContactGroup]
  U --> A[Alert]
  E --> A
  A --> AE[AlertEvent]
  A --> N[Notification]
  N --> NA[NotificationAttempt]
  N --> HT[HotlinkToken]
  U --> SESS[UserSession]
  U --> RT[RefreshToken]
```

### 6.2 Enum catalog (canonical)

Defined once in `NotifyOps.Contracts/Enums.cs`. Serialized as **camelCase strings** with `JsonStringEnumConverter(JsonNamingPolicy.CamelCase)`. Stored as strings in SQL Server with check constraints. Generated into TypeScript and Dart from the contract (never hand-copied).

```csharp
public enum EntityType        { Service, Server, Database, NetworkDevice, Site, Sensor, Application, Queue, Storage, Other }
public enum EntityStatus      { Active, Paused, Maintenance, Retired }
public enum EntitySeverity    { Low, Medium, High, CriticalAsset }

public enum AlertSeverity     { Info, Warning, Critical }
public enum AlertStatus       { Open, Sent, Delivered, Resolved }
public enum AlertEventType    { Created, Sent, Delivered, Read, Resolved }

public enum NotificationChannel { Sms }
public enum NotificationStatus  { Queued, Sending, Sent, Delivered, Failed, Retrying, Expired, Cancelled }
public enum DeliveryProvider    { Mock, InternalSmpps, InternalHttp }
public enum SmsPurpose          { AlertNotification, OtpWebLogin, OtpMobileLogin, OtpSensitiveAction }
public enum SmsPriority         { RealtimeOtp, Alert, Bulk }

public enum CredentialType    { ApiKey, WebhookSigningSecret, SmsSender }
public enum CredentialStatus  { Active, Rotating, Revoked, Expired }

public enum Privilege        { AlertsRead, AlertsCreate, AlertsSend, AlertsMarkRead,
                                EntitiesRead, EntitiesWrite,
                                CredentialsRead, CredentialsReveal, CredentialsRotate, CredentialsRevoke,
                                ContactsRead, ContactsWrite,
                                RolesRead, RolesWrite, UsersRead, UsersWrite,
                                TemplatesRead, TemplatesWrite,
                                AuditRead, SettingsWrite }
public enum Role             { PlatformAdmin, TenantAdmin, Operator, Supervisor, Viewer }
public enum RoleScope        { Global, Tenant, Entity, ContactGroup }
public enum PrivilegeEffect  { Allow, Deny }

public enum UserStatus        { Invited, Active, Suspended, Locked }
public enum OtpPurpose        { WebLogin, MobileLogin, SensitiveAction }
public enum OtpStatus         { Issued, Verified, Expired, Locked }
public enum HotlinkPurpose    { AlertDetail }
public enum ContactStatus     { Active, OptedOut, Bounced, Disabled }
public enum AuditAction       { OtpRequested, OtpVerified, OtpFailed, Login, Logout,
                                AlertCreated, AlertSent, AlertResolved,
                                EntityCreated, EntityUpdated, EntityDeleted,
                                CredentialCreated, CredentialRotated, CredentialRevoked,
                                RoleAssigned, RoleRevoked, PrivilegeGranted, PrivilegeRevoked,
                                HotlinkClicked, SettingsChanged }
public enum ErrorCode         { ValidationFailed, Unauthorized, Forbidden, NotFound, Conflict,
                                RateLimited, OtpExpired, OtpInvalid, OtpLocked,
                                CredentialRevoked, GatewayUnavailable, InternalError }
```

Generated TypeScript shape:

```ts
export const AlertStatus = {
  Open: 'open',
  Sent: 'sent',
  Delivered: 'delivered',
  Resolved: 'resolved',
} as const;
export type AlertStatus = (typeof AlertStatus)[keyof typeof AlertStatus];
```

Enum rules:

1. Additive changes only; removing/renaming a value is a breaking API change.
2. Wire and DB use strings; never integers.
3. UI/Dart label maps are separate from domain code.
4. Unknown values from external input are rejected, not coerced.
5. Every enum column has a SQL Server check constraint listing allowed values.

### 6.3 Entity relationship diagram

```mermaid
erDiagram
  TENANT ||--o{ ENTITY : owns
  TENANT ||--o{ USER : has
  TENANT ||--o{ CONTACT : has
  TENANT ||--o{ ROLE : defines
  ROLE ||--o{ ROLE_PRIVILEGE : contains
  USER ||--o{ USER_ROLE_ASSIGNMENT : holds
  ROLE ||--o{ USER_ROLE_ASSIGNMENT : granted_as
  ENTITY ||--o{ ENTITY_CREDENTIAL : has
  CONTACT ||--o| CONTACT_GROUP_MEMBER : joins
  USER ||--o{ ALERT : creates
  ENTITY ||--o{ ALERT : about
  ALERT ||--o{ ALERT_EVENT : timeline
  ALERT ||--o{ NOTIFICATION : fans_out
  CONTACT ||--o{ NOTIFICATION : receives
  NOTIFICATION ||--o{ NOTIFICATION_ATTEMPT : logs
  NOTIFICATION ||--o{ HOTLINK_TOKEN : contains
  USER ||--o{ USER_SESSION : has
  USER ||--o{ REFRESH_TOKEN : has
```

---

## 7. System architecture

### 7.1 Context

```mermaid
flowchart LR
  O[Operator browser] -->|"HTTP :80"| FW["fw container<br/>perimeter firewall + WAF"]
  S[Supervisor phone] -->|"/mobile/ /n/"| FW
  FW -->|"allow ingress"| DMZ["dmz container<br/>Nginx + React admin SPA"]
  DMZ -->|"/web /mobile /n via fw"| FW
  FW -->|"app zone"| BE["backend container<br/>API + outbox dispatcher"]
  BE -->|"via fw :1433"| DB[("db container<br/>SQL Server 2022")]
  BE -->|"via fw POST /sms/send"| GW["sms-gateway container"]
  GW -->|"SMS + hotlink"| PH[Supervisor phone]
  PH -->|"tap hotlink"| FW
  GW -->|"via fw signed receipt"| BE
```

`fw` is the only container with published ports; every zone-to-zone flow is denied unless a rule allows it. In the lab the SMS gateway is the `sms-gateway` container; in production it is the **company's internal SMS gateway VM**, reachable only through `fw` and connected to the telecom operator over a private link — no internet provider is involved.

### 7.2 Containers

| Container | Simulates | Responsibility | Tech |
|---|---|---|---|
| `fw` | Perimeter firewall + WAF | Only published ingress; default-deny between zones; DNAT/router, L7 rate limits and WAF rules, connection logging | Alpine Linux + `iptables`/`nftables` + Nginx; `NET_ADMIN`, `ip_forward` |
| `dmz` | DMZ VM | Nginx serving React SPA + mobile-web fallback + coarse rate limits | `nginx:1.27-alpine` + React build |
| `backend` | Internal app VM | REST API, auth, roles/privileges, audit, outbox dispatcher | ASP.NET Core 10; API + dispatcher process |
| `db` | Data VM | System of record, rate-limit counters, outbox | `mcr.microsoft.com/mssql/server:2022-latest` |
| `sms-gateway` | Internal SMS gateway zone (lab simulation) | Sends alert **and OTP** SMS, mock inbox, signed receipts, failure simulation | .NET 10 minimal API |
| Flutter app | Supervisor phone | Alert list, alert detail, OTP login | Flutter / Dart |
| Observability | Mgmt VM | Metrics, logs, traces, dashboards | OTel, Prometheus, Grafana, Loki (optional in lab) |

### 7.3 Lab deployment and network zones

The container topology below simulates the company's real VM topology using VirtualBox VMs with Docker inside each, connected via an Internal Network (`my-internal-net`). Zone isolation is enforced by separate VMs rather than a single firewall container; SSH access is scoped to the two VMs this team owns (`dmz-vm` and `backend-vm`).

**Additional lab VMs**:

| VM | Role | Network | Internet |
|---|---|---|---|
| `dev-vm` | Developer workstation | NAT (host-only outside) | ✅ Yes — the only VM with external internet; simulates the developer laptop |
| `firewall-vm` | Perimeter firewall | NAT + Internal Network `my-internal-net` | ❌ No; inbound only via port forward (`:80`, `:443`, `:8099`) |

```mermaid
flowchart TB
  Host((Host / Internet))
  subgraph EDGENET["edge_net — simulated untrusted segment"]
    FW["fw<br/>perimeter firewall + WAF<br/>published :80 and :8099"]
  end
  subgraph DMZNET["dmz_net — DMZ VLAN"]
    D["dmz<br/>Nginx :80<br/>React SPA + /m/ fallback"]
  end
  subgraph APPNET["app_net — application VLAN"]
    BE["backend<br/>API + dispatcher :8080"]
  end
  subgraph DATANET["data_net — data VLAN"]
    DB[("db<br/>SQL Server 2022 :1433")]
  end
  subgraph WAN["sim_wan — internal SMS gateway VLAN"]
    GW["sms-gateway<br/>:8080<br/>POST /sms/send<br/>GET /inbox<br/>signed receipts"]
  end
  Host -->|"127.0.0.1:80"| FW
  Host -.->|"127.0.0.1:8099 mock inbox"| FW
  FW -->|"dmz_net :80"| D
  D -->|"fw-dmz:8080"| FW
  FW -->|"app_net :8080"| BE
  BE -->|"fw-app:1433"| FW
  FW -->|"data_net :1433"| DB
  BE -->|"fw-app:8080"| FW
  FW -->|"sim_wan :8080"| GW
  GW -->|"fw-sms:8080 receipt"| FW
  FW -.->|"sim_wan :8080 inbox"| GW
  FW -->|"app_net :8080 receipt"| BE
```

Only `fw` publishes ports to the host. Every other container is attached to exactly **one** zone network; `fw` is attached to all of them and forwards only allowed flows.

### 7.4 Traffic rules (enforced by `fw`)

| Source | Destination | Port | Path | Rule |
|---|---|---|---|---|
| Host / Internet | `fw` | 80 | published → `edge_net` | Allow; only application ingress port (443 in production) |
| Host | `fw` | 8099 | published → `edge_net` | Lab SMS inbox proxy only; never published in production |
| `fw` | `dmz` | 80 | `dmz_net` | Allow ingress to Nginx |
| `dmz` | `fw` alias `fw-dmz` | 8080 | `dmz_net` → `fw` → `app_net` | Allow `/web/`, `/mobile/`, `/n/` proxy to API |
| `fw` | `backend` | 8080 | `app_net` | Allow app traffic from DMZ and receipts from SMS zone |
| `backend` | `fw` alias `fw-app` | 1433 | `app_net` → `fw` → `data_net` | Allow SQL Server (EF Core, outbox, rate limits) |
| `backend` | `fw` alias `fw-app` | 8080 | `app_net` → `fw` → `sim_wan` | Allow `POST /sms/send` |
| `sms-gateway` | `fw` alias `fw-sms` | 8080 | `sim_wan` → `fw` → `app_net` | Allow signed `POST /internal/v1/sms/status` |
| `dmz` | `db` / `sms-gateway` | any | — | **Denied by `fw`** (no shared network) |
| `db` / `sms-gateway` | `dmz` or Internet | any | — | **Denied by `fw`** (data zone has no route out) |
| Anything else | Anything else | any | — | **Default deny**; logged by `fw` |

The firewall container is the lab equivalent of the company perimeter firewall: Docker networks provide the separate VLANs, and `fw` is the only router between them. See Section 8.5 for its rule set.

---

## 8. Edge and network

### 8.1 DNS

| Name | Target | Purpose |
|---|---|---|
| `notify.local` | `127.0.0.1` via hosts file | Lab hostname; maps to published `fw:80`, which forwards to `dmz:80` |
| `dmz` | Docker DNS | Nginx + SPA container on `dmz_net` |
| `backend` | Docker DNS | API + dispatcher on `dmz_net`, `data_net`, `sim_wan` |
| `db` | Docker DNS | SQL Server on `data_net` |
| `sms-gateway` | Docker DNS | Internal SMS gateway simulator on `sim_wan` |
| `localhost:8099` | host loopback → published `fw:8099` | Lab SMS inbox proxied through the firewall |

Production uses `notify.example.com`, `go.example.com`, and `app.example.com` pointing at the public edge.

### 8.2 Nginx routing

| Path | Upstream | Auth at edge | Notes |
|---|---|---|---|
| `/` | Static SPA | Public | Login screen + admin app |
| `/assets/` | Static hashed assets | Public | Long cache |
| `/web/` | `backend`:8080 | none (app enforces cookie + CSRF) | Admin API |
| `/mobile/` | `backend`:8080 | none (app enforces Bearer JWT) | Flutter app API |
| `/n/` | `backend`:8080 | Public, rate-limited | Hotlink resolver |
| `/m/` | Static mobile-web fallback | app enforces OTP | No-app fallback |
| `/hooks/` | — | Deny (404) | Receipts arrive via internal network only |
| `/healthz` | local | Internal only | Liveness |

### 8.3 Nginx configuration (lab skeleton)

```nginx
limit_req_zone $binary_remote_addr zone=general:10m rate=30r/m;
limit_req_zone $binary_remote_addr zone=hotlink:10m rate=60r/m;

upstream notifyops_api {
  server backend:8080;   # Docker DNS on dmz_net
  keepalive 32;
}

server {
  listen 80;                      # lab only; production: 443 + redirect from 80
  server_name notify.local;
  root /srv/notifyops/web;
  index index.html;

  server_tokens off;
  client_max_body_size 1m;

  add_header X-Content-Type-Options "nosniff" always;
  add_header X-Frame-Options "DENY" always;
  add_header Referrer-Policy "strict-origin-when-cross-origin" always;
  add_header Permissions-Policy "geolocation=(), microphone=(), camera=()" always;
  add_header Content-Security-Policy "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'" always;

  location / { try_files $uri $uri/ /index.html; }

  location /web/ {
    limit_req zone=general burst=20 nodelay;
    proxy_pass http://notifyops_api;
    proxy_http_version 1.1;
    proxy_set_header Host $host;
    proxy_set_header X-Real-IP $remote_addr;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_read_timeout 60s;
  }

  location /mobile/ {
    limit_req zone=general burst=20 nodelay;
    proxy_pass http://notifyops_api;
    proxy_http_version 1.1;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
  }

  location /n/ {
    limit_req zone=hotlink burst=30 nodelay;
    proxy_pass http://notifyops_api;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
  }

  location /hooks/ { return 404; }
  location = /healthz { access_log off; add_header Content-Type text/plain; return 200 "ok"; }
}
```

Nginx gives coarse IP limits. The API applies precise sliding-window limits per phone and per IP — backed by SQL Server tables in the lab and Redis in production. **Never rely on the proxy alone for security.**

### 8.4 Port 80 caveat

- A `Secure` session cookie cannot be set over plain HTTP. In the lab, `Secure=false` is acceptable **only** on an isolated VLAN.
- Production must terminate TLS at the edge, redirect 80 → 443, set `Secure`, `HttpOnly`, `SameSite=Lax`, and HSTS.
- App links require HTTPS. Lab uses a custom scheme `notifyops://alert/{token}`; production uses `https://app.example.com/a/{token}`.
- In the lab only `fw:80` (and `fw:8099` for the mock inbox) is published to the host; `dmz`, `backend`, `db`, and `sms-gateway` publish nothing and stay inside their zone networks.

### 8.5 Lab firewall container (`fw`)

`fw` simulates the company perimeter firewall and WAF. It is an Alpine-based container with `iptables`/`nftables` for L3/L4 filtering and DNAT, plus Nginx for L7 ingress controls. It needs `cap_add: NET_ADMIN` and `sysctls: net.ipv4.ip_forward=1`. It attaches to all five Docker networks; no other container attaches to more than one.

**Interfaces and aliases**

| Network | `fw` alias used by peers | Purpose |
|---|---|---|
| `edge_net` | `fw` | Outside interface; host published ports land here |
| `dmz_net` | `fw-dmz` | DMZ peers send proxied API traffic here |
| `app_net` | `fw-app` | Backend reaches DB and SMS gateway here |
| `data_net` | `fw-data` | Forwarded SQL connections to `db` |
| `sim_wan` | `fw-sms` | SMS gateway sends receipts back here |

**Rule set (default deny)**

| Priority | Rule | Action |
|---|---|---|
| 1 | Established/related connections | Accept |
| 2 | `DEV_LAPTOP_IP`, `DESIGNER_IP`, `MOBILE_DEV_IP` → `fw:80` (443 in production) | DNAT + accept to `dmz:80` — see Section 8.6 |
| 3 | `DEV_LAPTOP_IP` → `fw:2222/2223/2224/2225` | DNAT + accept SSH to `dmz:22`, `backend:22`, `sms-gateway:22`, `db:22` (lab); production uses bastion |
| 4 | `edge_net:8099` (lab only) → `sms-gateway:8080` | DNAT + accept for the mock inbox |
| 5 | `dmz` → `fw-dmz:8080` → `backend:8080` | DNAT + accept |
| 6 | `backend` → `fw-app:1433` → `db:1433` | DNAT + accept |
| 7 | `backend` → `fw-app:8080` → `sms-gateway:8080` | DNAT + accept |
| 8 | `sms-gateway` → `fw-sms:8080` → `backend:8080` | DNAT + accept (receipt path only) |
| 9 | Anything from `edge_net` to `app_net`, `data_net`, `sim_wan` except rules 2–3 | Drop + log |
| 10 | `dmz` → `data_net` / `sim_wan` | Drop + log |
| 11 | `data_net` → anything except established replies and `fw` telemetry | Drop + log |
| 12 | Designer / mobile-dev source IPs → SSH anywhere | Drop + log |
| 13 | All other traffic | Drop + log |

**L7 controls on the ingress listener:** Nginx `limit_req` zones, request size cap, method allowlist, header sanity checks, blocked paths `/dev/`, `/swagger`, `/hooks/`, and structured access logs with the generated `X-Request-Id`. These are coarse protections only; the API still applies precise OTP/rate-limit and authorization policy.

**Lab caveat:** running `iptables` inside a container requires elevated capability (`NET_ADMIN`). This is acceptable in an isolated lab, but the real deployment uses the company's physical/virtual firewall — see Section 17.2.

### 8.6 External workstation access (developer, designer, mobile developer)

All three roles reach the platform through the **same published DMZ port** (`80` in the lab, `443` in production). The firewall allowlists their source IPs; *what they may do once inside is decided by OTP login and roles/privileges*, not by the port. There is **no direct path from any workstation to `backend`, `db`, or `sms-gateway`**.

| Persona | Source IP variable | Allowed through `fw` | Paths / ports used | SSH |
|---|---|---|---|---|
| Developer | `DEV_LAPTOP_IP` | `80` (lab) / `443` (prod) to `dmz`, **plus SSH** | Web admin `/web/`, API `/web/`, mobile API `/mobile/`, hotlink `/n/`, lab inbox `/sms/inbox` via `8099` | **Yes** — lab: `127.0.0.1:2222` → `dmz-vm:22`, `127.0.0.1:2223` → `backend-vm:22`, `127.0.0.1:2224` → `sms-gateway-vm:22`, `127.0.0.1:2225` → `db-sim-vm:22` via VirtualBox Internal Network; production: VPN → `bastion-vm:22` only, then JIT SSH to `dmz-vm` and `backend-vm` (the two VMs this team owns). No shell on `db-vm` / `sms-vm` — see Section 17.2.9 |
| Designer | `DESIGNER_IP` | `80` (lab) / `443` (prod) to `dmz` **only** | Admin web UI `/web/` and static assets; no separate API host | **No** |
| Mobile developer | `MOBILE_DEV_IP` | `80` (lab) / `443` (prod) to `dmz` **only** | Flutter app calls `/mobile/v1/*` and hotlink resolver `/n/*` through the DMZ proxy; optionally the lab inbox via `8099` | **No** |

**Direct answer to "do they have port 80 access only to DMZ or what?"** — Yes: the designer and the mobile developer get **only** TCP 80 (lab) / 443 (production) to the DMZ container/VM. At layer 3 both look identical; the difference is *which URL paths they use and which privileges their OTP session carries*:

- Designer logs in with a `Viewer` (or `TenantAdmin` if they must maintain content) account and uses `/web/` only. They never touch `/mobile/` and have no reason to.
- Mobile developer uses `/mobile/` and `/n/` with a `Supervisor` test account to exercise the Flutter app. They still authenticate — the DMZ does not exempt them from OTP or roles.
- Neither receives SSH, SQL (1433), or SMS gateway (8080/8443) access. Those are denied by `fw` rules 9–12.
- The **full-stack developer** does hold SSH, but only to `dmz-vm` and `backend-vm` — through `bastion-vm` (key + MFA, JIT, recorded), or an interim allowlisted key-only session until the bastion exists. That access is for bootstrap and break-glass, not for shipping releases; `db-vm` and `sms-vm` shells stay with their owners (Section 17.2.9).
- If the mobile developer needs to inspect the SMS that was sent, they use the lab inbox at `localhost:8099` (proxied by `fw`) — there is no equivalent public endpoint in production.

**Lab SSH mapping (developer only)**

| Host port on `fw` | DNAT target | Simulates |
|---|---|---|
| `127.0.0.1:2222` | `dmz:22` | SSH to DMZ VM |
| `127.0.0.1:2223` | `backend:22` | SSH to backend VM |
| `127.0.0.1:2224` | `sms-gateway:22` | SSH to SMS VM |
| `127.0.0.1:2225` | `db:22` | SSH to DB VM (lab only; in production DBA via bastion) |

Lab target images must include `openssh-server` with key-only auth for this to work. In the real environment, replace these four mappings with a single `bastion-vm` in the management zone: the developer authenticates to the bastion with an SSH key + MFA, and from there receives just-in-time, time-boxed access to `dmz-vm` and `backend-vm` — the two VMs this team owns. `db-vm` and `sms-vm` are consumed services and keep their owners' access paths. **No production VM accepts SSH directly from a workstation IP.** See Section 17.2.9.

---

## 9. Identity, roles and privileges

### 9.1 OTP policy

| Control | Value |
|---|---|
| Length / alphabet | 6 digits |
| Generation | `RandomNumberGenerator`, unbiased digit mapping |
| TTL | 5 minutes |
| Max verify attempts | 5, then locked |
| Resend cooldown | 60 seconds |
| Send limit | 5 per phone/hour, 20 per IP/hour (separate bucket from alert notifications) |
| Delivery | Sent through the same internal gateway as alerts, with `SmsPurpose` = `OtpWebLogin` / `OtpMobileLogin` / `OtpSensitiveAction`, `SmsPriority.RealtimeOtp`, and a dedicated OTP template |
| Lock duration | 15 minutes |
| Storage | `otp_hash` only (HMAC-SHA256 with server pepper / Argon2id), never plaintext |
| Comparison | Fixed-time |
| Reuse | Single-use; previous OTP invalidated on resend and on success |
| Binding | `(phone blind index, purpose)` |
| Response | Generic `202 Accepted` regardless of whether the number is known |
| Audit | Request, verify, fail, lock — with IP and truncated user agent |

**Current code to fix:** today `OtpService` stores `PlainOtp` in SQLite, generates 12 hex characters (not 6 digits), uses a hardcoded HMAC key, and exposes `/dev/otp/{phone}` outside production. All of these must change.

### 9.2 Web OTP flow

```mermaid
sequenceDiagram
  autonumber
  participant B as Browser (React)
  participant N as Nginx (DMZ)
  participant A as API
  participant R as db (rate limits)
  participant P as db
  participant S as Internal SMS gateway
  B->>N: POST /web/auth/otp/request {phone}
  N->>A: proxy
  A->>R: rate-limit check (IP + phone)
  A->>P: find active user by phone blind index
  A->>A: generate OTP, hash, store with TTL
  A->>S: send OTP SMS via sms-vm (purpose = OtpWebLogin)
  S-->>B: SMS
  A-->>B: 202 {requestId, retryAfter}
  B->>N: POST /web/auth/otp/verify {phone, otp}
  N->>A: proxy
  A->>P: load hash, check TTL/attempts/lock
  A->>A: fixed-time compare, consume OTP
  A->>P: create session, resolve roles/privileges, write audit
  A-->>B: 200 Set-Cookie + csrfToken
  B->>N: POST /web/v1/alerts (cookie + X-CSRF-Token)
  N->>A: proxy
  A-->>B: 201 {alertId}
```

### 9.3 Flutter OTP flow

```mermaid
sequenceDiagram
  autonumber
  participant F as Flutter app
  participant A as API via /mobile/
  participant R as db (rate limits)
  participant P as db
  participant S as Internal SMS gateway
  F->>A: POST /mobile/auth/otp/request {phone, deviceId}
  A->>R: rate-limit
  A->>P: resolve contact/user, store OTP hash
  A->>S: send OTP SMS via sms-vm (purpose = OtpMobileLogin)
  A-->>F: 202
  F->>A: POST /mobile/auth/otp/verify {phone, otp, deviceId}
  A->>P: verify + register device
  A-->>F: 200 {accessToken, refreshToken, expiresIn}
  F->>A: GET /mobile/v1/alerts (Authorization: Bearer)
  F->>A: POST /mobile/auth/refresh {refreshToken}
  A->>P: validate hash, detect reuse, rotate family
  A-->>F: new token pair
```

### 9.4 Sessions and tokens

**Web:** opaque 256-bit session ID, only its SHA-256 hash stored in `user_sessions`. Cookie `__Host-notifyops_session` in production (`Secure`, `HttpOnly`, `SameSite=Lax`, `Path=/`); 2 h idle / 8 h absolute; rotated on login; revoked on logout. CSRF double-submit token plus `Origin`/`Referer` validation on every state-changing request.

**Flutter:** access JWT with RS256/ES256, `kid` rotation, 15 min lifetime; claims `sub`, `tenant_id`, `roles` (role IDs), `rv` (role-assignment version), `device_id`, `jti`, `iat`, `exp`. Audience `notifyops-mobile`, issuer `notifyops-api`, clock skew 30 s. Refresh token is opaque, 30 days, stored hashed with a family ID; reuse revokes the whole family. No PII in tokens. Effective privileges are resolved from roles on each sensitive action (or cached by `rv`), so a role change takes effect before token expiry.

### 9.5 Roles and privileges

**Model.** A *privilege* is an indivisible right named `<resource>:<action>` (the `Privilege` enum). A *role* is a named bundle of privileges with allow/deny effects (`Role` enum for built-ins, plus tenant-defined custom roles). A *role assignment* grants a role to a user at a `RoleScope`: `global`, `tenant`, `entity`, or `contactGroup`. Effective privileges are the union of every applicable assignment; an explicit **deny overrides any allow**. Scope narrows the privilege: `alerts:read` at tenant scope means "read alerts in this tenant", at entity scope "read alerts about this entity".

**Built-in roles**

| Role | Allowed privileges | Default scope |
|---|---|---|
| PlatformAdmin | All privileges, including `roles:write`, `users:write`, `settings:write`, `audit:read` | Global |
| TenantAdmin | Entity, credential, contact, alert, user and role management; `audit:read` | Tenant |
| Operator | `entities:read`, `contacts:read`, `alerts:read`, `alerts:create`, `alerts:send` | Tenant |
| Supervisor | `alerts:read`, `alerts:markRead` | Tenant or contact group |
| Viewer | `entities:read`, `alerts:read`, `contacts:read` | Tenant |

Custom roles can grant any subset of `Privilege`; deny entries handle exceptions such as "Viewer may read alerts but never reveal credentials".

| Principal | Role | Scope | Example effect |
|---|---|---|---|
| User `0191…a1` | Operator | Tenant `t1` | Create and send alerts |
| User `0191…b2` | Supervisor | Contact group `on-call` | Read alerts sent to that group |
| User `0191…c3` | Custom `NoCredentialReveal` | Tenant `t1` | Deny `credentials:reveal` |

**Enforcement.** Every endpoint declares its required privilege (for example `.RequireAuthorization("alerts.send")`). A policy handler resolves effective privileges from the user's role assignments and the resource scope; missing privilege returns `403` with `code: "forbidden"`. `/web/auth/session` and `/mobile/v1/me` return `roles[]` and `privileges[]` so the UI can render only allowed controls — the UI is never the authority. Credential reveal, role changes, and settings changes re-check at request time and write an audit entry (`RoleAssigned`, `RoleRevoked`, `PrivilegeGranted`, `PrivilegeRevoked`).

**Administration endpoints**

| Method | Path | Purpose |
|---|---|---|
| GET / POST | `/web/v1/roles` | List / create custom roles |
| PUT | `/web/v1/roles/{id}/privileges` | Replace privilege set with allow/deny entries |
| GET / POST | `/web/v1/users/{id}/role-assignments` | List / grant scoped roles to a user |
| DELETE | `/web/v1/role-assignments/{id}` | Revoke a role assignment |

### 9.6 Credentials for every entity

Create: `POST /web/v1/entities/{id}/credentials` with `{name, type, expiresAt}`. Response contains the secret **once**; only `prefix`, `secret_hash`, `last4`, `status` persisted. Format `nk_live_<prefix>_<secret>`. Credentials are managed for every entity as onboarding/reference data; they are not used by the manual alert flow in this phase.

Rotate: issue new credential, mark old `Rotating` with 24 h overlap, then revoke. Revoke: immediate. Authentication (future machine endpoints): lookup by prefix, fixed-time hash compare, check status/expiry, update `last_used_at` (sampled), apply per-entity rate limit. Mask everywhere as `nk_live_ab12…`.

### 9.7 OTP abuse controls

| Threat | Control |
|---|---|
| OTP bombing | Per-phone/IP/ASN limits, cooldown, CAPTCHA after threshold, gateway fraud rules |
| Enumeration | Generic responses and uniform timing for known/unknown numbers |
| Replay | Single-use, consume on success, short TTL |
| SIM swap | Notify on phone change, require recent OTP for sensitive changes, recovery process |
| Brute force | Attempt counter + lock, store-backed counters (SQL Server lab / Redis prod), alert on spike |
| SMS pumping | Block premium/virtual ranges, country allowlist, spend caps |

---

## 10. API design

### 10.1 Conventions

- Prefixes: `/web/v1`, `/mobile/v1`, `/internal/v1`; auth endpoints nested at `/web/auth/*` and `/mobile/auth/*`.
- JSON only, camelCase, UTC ISO-8601 timestamps, UUIDv7-style GUID IDs.
- Cursor pagination `?limit=50&cursor=…` (max 200); allowlisted filters/sorts.
- `Idempotency-Key` required on side-effecting POSTs (`POST /web/v1/alerts` especially); `ETag`/`If-Match` on PATCH/DELETE.
- `X-Request-Id` correlation header echoed in responses and logs.
- OpenAPI 3.1 generated from endpoints; TypeScript client and Dart models generated from it.
- CORS: same origin preferred; if split, exact allowlist with `credentials: true`.
- Request body limit 1 MB; no secrets in URLs or logs.

### 10.2 Route map

**Auth**

| Method | Path | Auth | Purpose |
|---|---|---|---|
| POST | `/web/auth/otp/request` | Public | Send web OTP |
| POST | `/web/auth/otp/verify` | Public | Verify, set session |
| GET | `/web/auth/session` | Cookie | Current session/user/roles/privileges |
| POST | `/web/auth/logout` | Cookie | Revoke session |
| POST | `/mobile/auth/otp/request` | Public | Send Flutter OTP |
| POST | `/mobile/auth/otp/verify` | Public | Issue token pair |
| POST | `/mobile/auth/refresh` | Refresh token | Rotate tokens |
| POST | `/mobile/auth/logout` | JWT | Revoke refresh family |

**Web (cookie + CSRF)**

| Method | Path | Privilege | Purpose |
|---|---|---|---|
| GET / POST | `/web/v1/entities` | `entities:read` / `entities:write` | List / create entities |
| GET / PATCH / DELETE | `/web/v1/entities/{id}` | `entities:read` / `entities:write` | Detail / update / retire |
| POST | `/web/v1/entities/{id}/credentials` | `credentials:reveal` | Issue credential (one-time secret) |
| GET | `/web/v1/entities/{id}/credentials` | `credentials:read` | List credentials (masked) |
| POST | `/web/v1/credentials/{id}/rotate` | `credentials:rotate` | Rotate |
| POST | `/web/v1/credentials/{id}/revoke` | `credentials:revoke` | Revoke |
| GET / POST | `/web/v1/contacts`, `/web/v1/contact-groups` | `contacts:read` / `contacts:write` | Recipient management |
| POST | `/web/v1/alerts` | `alerts:create` + `alerts:send` | Create and send alert |
| GET | `/web/v1/alerts` | `alerts:read` | Alert list |
| GET | `/web/v1/alerts/{id}` | `alerts:read` | Alert detail with events |
| POST | `/web/v1/alerts/{id}/resolve` | `alerts:send` | Resolve manually |
| GET | `/web/v1/roles` | `roles:read` | List roles |
| PUT | `/web/v1/roles/{id}/privileges` | `roles:write` | Set role privileges |
| GET / POST | `/web/v1/users/{id}/role-assignments` | `roles:write` | Manage assignments |
| GET / POST | `/web/v1/templates` | `templates:read` / `templates:write` | SMS templates |
| GET | `/web/v1/audit` | `audit:read` | Audit search |
| GET | `/web/v1/dashboard/summary` | `alerts:read` | Counts and recent alerts |

**Flutter app (Bearer JWT)**

| Method | Path | Purpose |
|---|---|---|
| GET | `/mobile/v1/me` | Profile + roles and effective privileges |
| GET | `/mobile/v1/alerts` | Alert list (newest first, cursor paging) |
| GET | `/mobile/v1/alerts/{id}` | Alert detail |
| GET | `/mobile/v1/notifications` | Notification history |
| GET | `/mobile/v1/notifications/by-token/{token}` | Resolve hotlink after auth |
| POST | `/mobile/v1/notifications/{id}/read` | Mark notification read |
| POST | `/mobile/v1/devices` | Register device/installation |

**Internal / hotlink**

| Method | Path | Purpose |
|---|---|---|
| POST | `/internal/v1/sms/status` | Signed receipt from the internal SMS gateway |
| GET | `/n/{token}` | Public hotlink resolver → app link or fallback |
| GET | `/healthz`, `/readyz`, `/metrics` | Liveness, readiness, Prometheus |

The separate `sms-gateway` container exposes `POST /sms/send`, `GET /sms/inbox`, `GET /sms/inbox/{id}`, `POST /sms/simulate/failure`, `POST /sms/receipts/{id}/resend`, and `GET /healthz` — see Section 12.4.

### 10.3 Example payloads

`POST /web/v1/alerts`:

```json
{
  "severity": "critical",
  "title": "Checkout unavailable",
  "message": "Customers cannot complete payment. Investigating now.",
  "entityId": "0191d900-0000-7000-8000-000000000001",
  "contactIds": ["0191dc00-0000-7000-8000-000000000002"],
  "idempotencyKey": "alert-20261128-001"
}
```

`201 Created` response:

```json
{
  "id": "0191e4b0-0000-7000-8000-000000000003",
  "status": "open",
  "severity": "critical",
  "createdAt": "2026-11-28T10:12:00Z"
}
```

`GET /mobile/v1/alerts` (abridged):

```json
{
  "items": [
    {
      "id": "0191e4b0-...",
      "title": "Checkout unavailable",
      "severity": "critical",
      "status": "delivered",
      "entityName": "Checkout API",
      "createdAt": "2026-11-28T10:12:00Z",
      "notificationId": "0191db20-..."
    }
  ],
  "nextCursor": null
}
```

`GET /mobile/v1/alerts/{id}` returns title, message, severity, status, entity (if any), timeline events, and the notification delivery state.

### 10.4 Error format (RFC 9457 ProblemDetails)

```json
{
  "type": "https://notify.example.com/errors/forbidden",
  "title": "Forbidden",
  "status": 403,
  "code": "forbidden",
  "detail": "You do not hold the alerts:send privilege.",
  "traceId": "0HM..."
}
```

Error codes are the `ErrorCode` enum above. Never leak stack traces, phone numbers, or gateway credentials.

---

## 11. Manual alert workflow

### 11.1 Flow

```mermaid
sequenceDiagram
  autonumber
  participant O as Operator (React)
  participant FW as fw (firewall/WAF)
  participant DMZ as dmz (Nginx)
  participant BE as backend API
  participant DB as db
  participant W as backend dispatcher
  participant GW as sms-gateway
  participant S as Supervisor (Flutter)
  O->>FW: POST /web/v1/alerts {severity,title,message,entityId?,contactIds}
  FW->>DMZ: allow ingress
  DMZ->>FW: proxy /web/v1/alerts
  FW->>BE: allow app zone
  BE->>DB: check privileges + validate recipients
  BE->>DB: insert alert + notification + hotlink token + outbox (one tx)
  BE-->>O: 201 {alertId, status: open} via fw/dmz
  W->>DB: claim outbox (UPDLOCK, READPAST)
  W->>FW: POST /sms/send {to, body, idempotencyKey}
  FW->>GW: allow SMS zone
  GW-->>W: 202 {messageId} via fw
  W->>DB: notification sent, alert sent
  GW->>FW: signed /internal/v1/sms/status
  FW->>BE: allow receipt path
  BE->>DB: notification delivered, alert delivered
  S->>FW: tap hotlink GET /n/{token}
  FW->>DMZ: allow ingress
  DMZ->>FW: proxy /n/{token}
  FW->>BE: forward
  BE-->>FW: 302 to app / mobile fallback
  FW-->>S: redirect via dmz
  S->>FW: GET /mobile/v1/notifications/by-token/{token} (JWT after OTP)
  FW->>BE: allow app zone
  BE-->>S: alert detail via fw
```

### 11.2 Form and validation

| Field | Type | Rules |
|---|---|---|
| `severity` | enum | `info`, `warning`, `critical` |
| `title` | string | 5–120 chars, required |
| `message` | string | 1–2000 chars, required, escaped on render |
| `entityId` | GUID? | Optional; must exist and be active |
| `contactIds` | GUID[] | At least one; each contact active, opted in, and holding `Supervisor` role or in a supervisor contact group |
| `idempotencyKey` | string | Required; prevents double-send on retry/double-click |

The API re-validates everything. `alerts:create` is checked on entry; `alerts:send` is checked before enqueueing. A send audit entry records actor, alert ID, recipients, and trace ID.

### 11.3 Alert lifecycle

```mermaid
stateDiagram-v2
  [*] --> Open: operator submits
  Open --> Sent: dispatcher submits SMS
  Sent --> Delivered: signed receipt
  Delivered --> Resolved: supervisor/operator resolves
  Open --> Resolved: cancelled before send
  Resolved --> [*]
```

There is **no automatic state transition from monitoring**, because monitors and alert rules do not exist in this phase.

### 11.4 Alert list and detail in Flutter

- `GET /mobile/v1/alerts`: cursor-paginated, newest first, filter by severity/status, optimistic UI refresh after sending.
- `GET /mobile/v1/alerts/{id}`: full message, severity badge, entity (if any), timeline (`created`, `sent`, `delivered`, `read`, `resolved`), and delivery state.
- `POST /mobile/v1/notifications/{id}/read` marks the notification read; the supervisor's list shows an unread badge until then.
- All data is scoped by the supervisor's role assignments; another tenant's or another contact group's alerts are never returned (404/403, not 200 with empty leak).

---

## 12. Notification, SMS gateway and hotlink

### 12.1 Channel abstraction

```csharp
public interface INotificationChannel {
    NotificationChannel Channel { get; }
    Task<SendResult> SendAsync(NotificationMessage message, CancellationToken ct);
}
public interface ISmsProvider {
    Task<SmsSendResult> SendAsync(string e164Phone, string body, SmsPurpose purpose,
                                  SmsPriority priority, string idempotencyKey, CancellationToken ct);
}
public interface ISmsGatewayClient {
    Task<SmsGatewayAccept> SendAsync(string e164Phone, string body, SmsPurpose purpose,
                                     SmsPriority priority, string idempotencyKey, CancellationToken ct);
    Task<IReadOnlyList<GatewayMessage>> GetInboxAsync(CancellationToken ct); // lab / dev only
}
```

Implementations: `SmsGatewayProvider` (lab) calls `http://fw-app:8080/sms/send` — the firewall alias, which DNATs to `sms-gateway:8080` on `sim_wan`. `InternalSmsGatewayProvider` is the production adapter: it calls the company gateway on `sms-vm` through `fw`, and that gateway binds to the operator over SMPP/private HTTP. **Both alert notifications and OTP codes use this same adapter**, with `purpose` and `priority` set by the caller. `DeliveryProvider.Mock` maps to the lab simulator. Cloud providers are intentionally out of scope — SMS never leaves the company network to reach a public API.

### 12.2 Templates

`sms_templates` holds `key`, `locale`, `purpose` (`SmsPurpose`), `body`, `version`, `status`. Placeholders are allowlisted **per purpose**: alert templates may use `{{alert.severity}}`, `{{alert.title}}`, `{{entity.name}}`, `{{hotlink}}`, `{{contact.firstName}}`; OTP templates may use only `{{otp}}` and `{{appName}}`. Render server-side, cap to two SMS segments, escape input, append opt-out text to alerts, and **never store the rendered OTP body** (store a hash only).

```text
# alert-notification / v1
[NotifyOps] {{alert.severity | upper}}: {{alert.title}} — {{entity.name}}. Open {{hotlink}} (expires 7d). Reply STOP to opt out.

# otp-web-login / v1  (purpose = otpWebLogin)
[NotifyOps] Your sign-in code is {{otp}}. It expires in 5 minutes. If you did not request it, ignore this message.
```

Lab hotlink base is `http://localhost/n/`; production uses `https://go.example.com/n/`.

### 12.3 Delivery pipeline and reliability

1. The alert transaction inserts `alert`, `notification` (`queued`), `hotlink_token`, and `outbox_message` atomically in `db`.
2. Dispatcher claims `outbox_messages` with `UPDATE TOP (@batch) ... WITH (UPDLOCK, READPAST, ROWLOCK)` in the lab; production publishes to RabbitMQ. Both keep consumer idempotency on `notification_id`.
3. Dispatcher sets `sending`, calls `http://fw-app:8080/sms/send` (through `fw`) with `purpose = alertNotification`, `priority = alert`, and an idempotency key, records `messageId`, sets `sent`. OTP uses the same endpoint with `purpose = otpWebLogin` / `otpMobileLogin` and `priority = realtimeOtp` — see Section 12.7.
4. Retry transient failures (5xx/timeout/429) 3× at 30 s / 2 m / 10 m with jitter. Permanent failures (invalid number, opted out) go straight to `failed`.
5. Circuit breaker per SMS gateway/operator link; the lab gateway's failure modes can be toggled for chaos testing. A failed private link keeps messages in the outbox for retry — it never falls back to a public internet provider.
6. `sms-gateway` posts a signed receipt to `http://backend:8080/internal/v1/sms/status`; API verifies HMAC, timestamp, and nonce, then updates `delivered`/`failed`.
7. An undelivered SMS is visible in the admin alert detail with its failure code; the operator can resend with a new idempotency key.

### 12.4 SMS gateway simulator contract

The `sms-gateway` container is a small .NET minimal API that simulates the **company's internal SMS gateway**. It is on `sim_wan` only, so neither the DMZ nor the internet can reach it directly — only `fw` forwards the allowed send and receipt flows. The real `sms-vm` implements the same `/sms/send` and receipt contract but binds to the telecom operator over a private link instead of a mock inbox.

| Method | Path | Purpose |
|---|---|---|
| POST | `/sms/send` | Accept `{to, body, purpose, priority, clientId, idempotencyKey}` → `202 {messageId, status:"accepted"}`; dedupe by idempotency key; `purpose` selects the delivery bucket |
| GET | `/sms/inbox` | Lab/dev list of **both alert and OTP** messages with `purpose` column (reached at `localhost:8099` via `fw`) |
| GET | `/sms/inbox/{id}` | Message detail: hotlink for alerts, masked body/hash for OTP |
| POST | `/sms/simulate/failure` | Set failure mode `none`, `reject`, `timeout`, `dropReceipt`, or `alwaysFail` |
| POST | `/sms/receipts/{id}/resend` | Manually replay a delivery receipt for testing |
| GET | `/healthz` | Liveness |

Behaviour:

- On send, store the message as `submitted`, then after `Gateway__DeliveryDelayMs` post `POST /internal/v1/sms/status` to `http://fw-sms:8080/internal/v1/sms/status` (forwarded by `fw` to `backend`) with `X-Gateway-Signature: HMAC-SHA256(secret, body)`, timestamp, and nonce.
- Failure rules configurable by env: a number ending in `9` is rejected; `alwaysFail` returns 5xx; `dropReceipt` skips the callback so retry/idempotency logic can be observed.
- A minimal HTML inbox page at `/` shows both message classes with a `purpose` badge: alert messages include a clickable hotlink; OTP messages show the 6-digit code **only in the lab, bound to localhost**. The real gateway has no inbox endpoint, and production never stores or displays the rendered OTP body.
- `SmsGateway__WebhookSecret` is shared with `backend`; it is a lab secret injected via Compose, never baked into images.

### 12.5 Hotlink design

- Token: 128-bit URL-safe random; store only SHA-256 hash. URL `https://go.example.com/n/{token}` in production, `http://localhost/n/{token}` in the lab — **no PII, no alert ID, no JWT in the URL**.
- Fields: `notification_id`, `contact_id`, `purpose` (`alertDetail`), `expires_at` (7 days default), `use_count`, `first_clicked_at`, `revoked_at`.
- Resolver: rate-limit, hash lookup, expiry/revocation check, record click (truncated IP, hashed UA), then redirect.
- Production: 302 to universal link `https://app.example.com/a/{token}` with `apple-app-site-association` and `assetlinks.json`; the Flutter app opens and calls `/mobile/v1/notifications/by-token/{token}` with its JWT. If no app, fallback `https://notify.example.com/m/{token}` renders a mobile page requiring OTP login.
- The link is a **pointer, not credentials**. Opening it on another device still requires auth.
- Revoked automatically when the notification is cancelled or the contact opts out.
- Lab: custom scheme `notifyops://alert/{token}` plus single-host fallback.

### 12.6 Compliance

Opt-in registry, STOP/HELP handling, quiet hours for non-critical alerts, sender-ID registration, country rules, agreement with the telecom operator / internal gateway owner, no marketing content, consent and opt-out audit, minimum phone data retention. Because delivery stays on a private operator link, no SMS content or phone number is sent to a public cloud provider.

### 12.7 One gateway, two message classes

`sms-vm` is the only outbound SMS sender. It serves both OTP and alert notifications; the API/gateway never exposes a second SMS path.

| Aspect | OTP SMS | Alert notification SMS |
|---|---|---|
| `SmsPurpose` | `otpWebLogin`, `otpMobileLogin`, `otpSensitiveAction` | `alertNotification` |
| `SmsPriority` | `realtimeOtp` — send immediately, short timeout | `alert` — outbox/dispatcher pipeline |
| Template | `otp-*`, only `{{otp}}` and `{{appName}}`; no alert data | `alert-notification`, with title/severity/entity/hotlink |
| Idempotency | `(phoneBlindIndex, purpose, otpId)` | `(notificationId)` |
| Rate-limit bucket | Per phone/IP/ASN per Section 9.1, independent of alerts | Per contact/notification, independent of OTP |
| Retention | OTP hash + delivery metadata only; rendered body never stored | Body template + placeholders stored; hotlink token hashed |
| Receipt | Signed callback updates `otp_deliveries` | Signed callback updates `notifications` |
| Failure | Fail closed: user retries OTP; no alert fallback | Outbox retry, then dead/admin view |
| Audit | `OtpRequested`, `OtpVerified`, `OtpFailed`, `OtpLocked` | `AlertSent`, delivery receipts, `HotlinkClicked` |

**Why share the VM?** One internal gateway, one private operator link, one set of credentials, and one place to enforce "no internet egress". Separation is logical (`purpose`, templates, queues, rate limits), not physical — this keeps the lab and the company deployment simple while preventing an alert outage from blocking logins and vice versa.

---

## 13. Data architecture

### 13.1 Tables

| Table | Key columns / purpose |
|---|---|
| `tenants` | id, name, slug, status |
| `users` | id, tenant_id, phone_ciphertext, phone_blind_index, phone_last4, email_ciphertext, display_name, status, last_login_at, rowversion |
| `user_sessions` | id, user_id, session_hash, csrf_hash, ip, user_agent, expires_at, revoked_at |
| `refresh_tokens` | id, user_id, device_id, token_hash, family_id, expires_at, rotated_at, revoked_at, reuse_detected |
| `otp_codes` | id, phone_blind_index, purpose (`SmsPurpose`), otp_hash, pepper_version, expires_at, attempts, locked_until, consumed_at, created_at — **no plaintext code** |
| `otp_deliveries` | id, otp_code_id, purpose, priority, phone_blind_index, phone_last4, gateway, gateway_message_id, status, attempts, error_code, sent_at, delivered_at, created_at — **rendered OTP body never stored** |
| `roles` | id, tenant_id (null for built-in), name, is_built_in, status |
| `role_privileges` | role_id, privilege nvarchar(40), effect (`allow`/`deny`) |
| `user_role_assignments` | id, user_id, role_id, scope_type, scope_id, granted_by, granted_at, expires_at, revoked_at |
| `entities` | id, tenant_id, type, name, external_ref, status, severity, metadata nvarchar(max) JSON, rowversion |
| `entity_credentials` | id, entity_id, name, type, prefix, secret_hash, last4, status, expires_at, last_used_at, revoked_at |
| `contacts` | id, tenant_id, display_name, phone_ciphertext, phone_blind_index, phone_last4, email_ciphertext, timezone, locale, status |
| `contact_groups` / `contact_group_members` | group membership |
| `alerts` | id, tenant_id, entity_id (nullable), severity, title, message, status, created_by_user_id, created_at, sent_at, delivered_at, resolved_at, rowversion |
| `alert_events` | id, alert_id, type, actor_id, note, created_at |
| `notifications` | id, alert_id, contact_id, channel, template_id, status, gateway, gateway_message_id, attempt_count, error_code, idempotency_key, sent_at, delivered_at, read_at |
| `notification_attempts` | id, notification_id, attempt_no, gateway, status, error_code, latency_ms |
| `hotlink_tokens` | id, notification_id, contact_id, token_hash, purpose, expires_at, use_count, first_clicked_at, revoked_at |
| `sms_templates` | id, tenant_id, key, locale, purpose (`SmsPurpose`), body, version, status |
| `audit_logs` | id, tenant_id, actor_type, actor_id, action, target_type, target_id, ip, metadata nvarchar(max) JSON, created_at |
| `outbox_messages` | id, type, payload nvarchar(max) JSON, occurred_at, processed_at, attempts, next_attempt_at, locked_at, locked_by, last_error |
| `gateway_callbacks` | id, gateway, gateway_message_id, payload nvarchar(max) JSON, signature_valid, received_at |

### 13.2 Indexes and retention

- Unique `(tenant_id, external_ref)` on entities; index `(tenant_id, type, status)`.
- Unique `prefix` on credentials; index `(entity_id, status)`.
- Unique `(tenant_id, phone_blind_index)` on contacts.
- Index `alerts(tenant_id, status, severity, created_at DESC)` for the mobile list.
- Index `notifications(alert_id)`, `(status, next_attempt_at)`; unique idempotency key.
- Index `otp_codes(phone_blind_index, purpose, expires_at)` and unique `otp_deliveries(otp_code_id, purpose)`; index `otp_deliveries(status, created_at)`. OTP rows are purged after 24 h.
- Unique index on `user_role_assignments(user_id, role_id, scope_type, scope_id)`; index on `role_privileges(role_id)`.
- Index `outbox_messages(status, next_attempt_at, locked_at)` for claiming.
- Retention: notifications > 90 days, alerts > 1 year, audit > 1 year (export first); OTP codes/deliveries > 24 h (delete after expiry).

### 13.3 PII protection

Phone and email stored as AES-256-GCM ciphertext with a per-record random nonce and envelope keys (key ID stored with ciphertext). A separate HMAC-SHA256 **blind index** (server pepper from secret store) allows lookup and uniqueness without decryption. Only `last4` is displayed in lists. Replace the current fixed-IV AES-CBC implementation; rotate keys by writing the new key ID on next write.

OTP records store hashes only, with salt/pepper version; OTP delivery rows keep only the template key and a hash of the rendered body, never the 6-digit code. Audit logs store blind indexes, never plaintext phone numbers.

### 13.4 Outbox and idempotency

Anything that must be reliable (send SMS, publish webhook) is written to `outbox_messages` in the same DB transaction as the alert creation. In the lab a worker claims unprocessed rows with `UPDLOCK`/`READPAST` and calls the SMS gateway through `fw`; in production a publisher moves rows to RabbitMQ. Consumers deduplicate by stable key. Retries use exponential backoff; after the maximum attempts rows are marked `dead` and shown in the admin UI (production uses a dead-letter queue).

### 13.5 SQL Server 2022 implementation notes

| Concern | Implementation |
|---|---|
| EF Core provider | `UseSqlServer(...)` with `Microsoft.EntityFrameworkCore.SqlServer`; provider version aligned to the .NET target. Apply migrations at startup only in the lab; gate them in CI for staging/production. |
| Concurrency | Native `rowversion` column with `IsRowVersion()`; `If-Match` maps to the EF concurrency token. |
| Keys | External IDs are `uniqueidentifier`. Generate sequential GUIDs in the application to avoid clustered-key page splits, or use a `bigint IDENTITY` clustered key plus a unique external GUID. |
| JSON columns | `nvarchar(max)` with `CHECK (ISJSON(col) = 1)`; query with `JSON_VALUE` / `OPENJSON`. |
| Enum columns | `nvarchar(40)` with `CHECK (status IN ('open','sent','delivered','resolved'))` etc.; values match camelCase wire format. |
| Blind index | `nvarchar(128)` is sufficient for Base64 HMAC-SHA256 and stays under the 900-byte index key limit. |
| Outbox claiming | `UPDATE TOP (@batch) outbox_messages WITH (UPDLOCK, READPAST, ROWLOCK) SET locked_at=..., locked_by=... OUTPUT INSERTED.* WHERE status='queued' AND locked_at IS NULL`. A sweep resets locks older than 5 minutes. |
| Indexes | Filtered indexes replace partial indexes; clustered columnstore for large history tables. |
| Timestamps | Store `datetime2(7)` in UTC; use `SYSUTCDATETIME()` for server-side defaults. |
| Lab edition | SQL Server 2022 Developer edition (`MSSQL_PID=Developer`) in the `db` container; `sa` is lab-only. Production uses a least-privilege application login and a licensed edition. |
| Connection string lab | `Server=fw-app;Database=notifyops;User Id=sa;Password=...;TrustServerCertificate=True;Encrypt=False` — `fw-app` is the firewall alias on `app_net` that DNATs to `db:1433`. Use TLS + certificate validation in production. |
| Backup | Full + differential + transaction-log backups (`BACKUP DATABASE` / `BACKUP LOG`), tested with `RESTORE DATABASE`. |

---

## 14. Admin frontend (React + Vite)

### 14.1 Stack

React 19, TypeScript, Vite 6, React Router, TanStack Query, Zustand (auth/UI state), React Hook Form + Zod, Tailwind CSS + shadcn-style components, Recharts, i18next, Vitest + Playwright.

### 14.2 Structure

```text
web/
  src/
    app/            # router, providers, error boundary
    features/
      auth/         # OTP login screens, session context
      alerts/       # list, detail, NEW ALERT FORM, send button
      entities/     # list, detail tabs (overview, credentials, contacts)
      contacts/
      roles/        # roles, privileges, assignments
      users/
      templates/
      audit/
    shared/
      api/          # generated client + query keys
      components/   # EnumBadge, DataTable, PrivilegeGate, ConfirmDialog
      enums/        # generated types + label maps
      hooks/
    styles/
  vite.config.ts
  index.html
```

### 14.3 Behaviour

- Routes: `/login`, `/dashboard`, `/alerts`, `/alerts/new`, `/alerts/:id`, `/entities`, `/entities/:id`, `/contacts`, `/roles`, `/users`, `/templates`, `/audit`.
- **Alert form:** severity select, title, message, optional entity picker, supervisor recipient multi-select. Client validation via Zod mirrors server rules. Submit sends `Idempotency-Key` and disables the button while in flight; 409 on duplicate key shows "already sent" with a link to the existing alert.
- Login: phone → OTP → session; no token in browser for web, only an HttpOnly cookie; `csrfToken` kept in memory.
- API calls: generated client with `credentials: 'include'`, `X-CSRF-Token`, `X-Request-Id`. 401 → login; 403 → privilege-denied screen.
- `PrivilegeGate` hides controls by the `privileges[]` returned from `/web/auth/session`; the server remains authoritative.
- Real-time: SSE `/web/v1/stream` for alert/delivery updates; polling fallback every 30 s.
- Enums: `EnumBadge` maps values to colour/label; exhaustive `switch` with `never` check so a new enum value breaks the build until handled.

### 14.4 Build and deployment

`npm ci && npm run build` produces hashed assets in `dist/`, which a multi-stage `web/Dockerfile` copies into the `dmz` container image alongside Nginx. No secrets or API URLs in the bundle. CSP is configured in the Nginx config baked into the image. The `dmz` container has no Node runtime at runtime and no DB credentials.

---

## 15. Flutter supervisor app

### 15.1 Responsibility

The Flutter app is a thin client. It does **not** create alerts in this phase; it reads them.

| Screen | API | Behaviour |
|---|---|---|
| Login | `/mobile/auth/otp/*` | Phone → OTP → token pair; tokens in platform secure storage |
| Alert list | `GET /mobile/v1/alerts` | Newest first, severity/status filters, unread badge, pull-to-refresh, cursor paging |
| Alert detail | `GET /mobile/v1/alerts/{id}` | Title, message, severity, entity, timeline, delivery state |
| Hotlink landing | `/n/{token}` → `/mobile/v1/notifications/by-token/{token}` | Opens the exact alert from the SMS, after auth if needed |

### 15.2 Deep links

- Production: universal links `https://app.example.com/a/{token}` via `apple-app-site-association` (iOS) and `assetlinks.json` (Android).
- Lab: custom scheme `notifyops://alert/{token}` plus the `/m/{token}` web fallback.
- Deep link payload contains only the opaque token — no PII, no JWT. The app exchanges it for the notification through the authenticated API.
- If the app has no valid session, it runs OTP login, then navigates to the resolved alert detail.

### 15.3 Generated contract

OpenAPI → Dart models via `openapi_generator`/`quicktype`. Enums are generated as Dart enums; display labels live in a separate map. API client attaches `Authorization: Bearer <accessToken>` and transparently calls `/mobile/auth/refresh` on 401 with refresh-token reuse detection.

---

## 16. Backend architecture (.NET)

### 16.1 Solution layout

```text
src/
  NotifyOps.Contracts/     # enums, DTOs, OpenAPI annotations
  NotifyOps.Domain/        # entities, value objects, domain services
  NotifyOps.Application/   # use-case handlers, validators, interfaces
  NotifyOps.Infrastructure/# EF Core, outbox, SQL Server rate limits, SMS gateway adapter
  NotifyOps.Api/           # minimal API endpoints, auth, policies, middleware
  tools/SmsGateway/        # lab SMSC simulator (minimal API + inbox)
tests/
  NotifyOps.Domain.Tests/
  NotifyOps.Api.IntegrationTests/
  NotifyOps.Worker.Tests/
```

Dependency direction: `Api` → `Application` → `Domain`; `Infrastructure` implements `Application` interfaces. `Contracts` is shared by frontend generation.

The `backend` container image contains the API and a dispatcher `IHostedService`; `supervisord` (or a small entrypoint) starts both processes so one container simulates the internal VM. Production splits them.

### 16.2 Cross-cutting middleware

Correlation ID, request logging with PII redaction, ProblemDetails exception handler, rate-limit headers, `ETag` generation, authentication/authorization policies, CSRF for cookie routes, OpenTelemetry tracing.

### 16.3 Configuration

`appsettings.json` holds non-secret defaults; environment variables / secret store hold OTP pepper, JWT private key, AES keys, blind-index key, gateway webhook secret, and DB connection string. `IOptions<T>` classes with startup validation — fail fast if a production secret is missing or still the development default. Current hardcoded keys must be removed.

### 16.4 Evolving the current prototype

- Keep: `PhoneNormalizer`, `PhoneBlindIndexer`, `JwtTokenProvider`, `AuthenticationManager`, `MockSmsService` **as interfaces/adapters**, `AppDbContext` concept, audit logging.
- Replace: SQLite with SQL Server 2022 (migrations instead of `EnsureCreated`), plaintext OTP storage, fixed-IV AES-CBC, literal `"authenticated"` session cookie, non-persisted refresh token, `/mob/` prefix → `/mobile/`, dev OTP endpoint restricted to Development.
- Add: entities, credentials, contacts, alerts, notifications, hotlinks, outbox, dispatcher, roles/privileges, rate limits, CSRF, health checks, OpenAPI.
- **Delete from scope:** any monitor/check/alert-rule code if it was started — there is no detection engine in this phase.

---

## 17. Infrastructure and deployment

### 17.1 Lab container plan

| Container | Simulates | Image / build | Published port | Networks |
|---|---|---|---|---|
| `dmz` | DMZ VM + reverse proxy | multi-stage Nginx + React build | `127.0.0.1:80` | `dmz_net` |
| `backend` | Internal app VM | .NET 10 (API + dispatcher) | none | `dmz_net`, `data_net`, `sim_wan` |
| `db` | Data VM | `mcr.microsoft.com/mssql/server:2022-latest` | none | `data_net` |
| `sms-gateway` | Internal company SMS gateway (lab simulator) | .NET 10 minimal API | none (inbox via `fw:8099`) | `sim_wan` |

Each lab container maps to a real VM in the company environment. The lab is for learning; Section 17.2 is the deployment shape to actually operate.

### 17.2 Real production deployment: four VMs, four network zones

In the company, the four roles are **separate virtual machines on separate network segments**, not containers on one host, plus a bastion/management VM in a fifth zone for SSH and telemetry. This gives a real security boundary: a compromised web server cannot reach SQL Server, and the DB VM has no route to the internet.

#### 17.2.1 VM inventory

Addresses below are examples using private RFC 1918 space and the RFC 5737 documentation public address; replace with the company's allocated ranges.

| VM | Zone / subnet | Example IP | OS | Size (baseline) | Installed components | Listens on | Persistent data |
|---|---|---|---|---|---|---|---|
| `dmz-vm` | DMZ / `10.20.1.0/24` | `10.20.1.10` | Ubuntu Server 24.04 LTS (or Windows Server 2022) | 2 vCPU / 4 GB | Nginx, built React SPA, `/m/` fallback, WAF agent, log shipper | `443` public (80 redirect only) | None (stateless; rebuild from artifact) |
| `backend-vm` | Application / `10.20.2.0/24` | `10.20.2.10` | Ubuntu Server 24.04 LTS (or Windows Server 2022) | 4 vCPU / 8 GB | .NET 10 API, outbox dispatcher hosted service, EF migrations runner, OTel agent | **80** (HTTP, internal only) | Application logs only; state lives in DB |
| `sms-vm` | SMS integration / `10.20.4.0/24` | `10.20.4.10` | Linux appliance / Ubuntu Server 24.04 LTS | 2 vCPU / 4 GB | **Internal company SMS gateway** (SMPP bind or **private HTTP to operator SMSC**) sending **alert notifications and OTP codes**, receipt listener, delivery log; no internet route | **80** (HTTP, internal only from `backend-vm`), private **HTTP** port to telco | Local delivery log (short retention, no OTP plaintext) |
| `db-vm` | Data / `10.20.3.0/24` | `10.20.3.10` | Windows Server 2022 (or Linux SQL 2022) | 8 vCPU / 32 GB | SQL Server 2022, Agent jobs for backup, OTel/SQL monitoring agent | `1433` (TLS) | `notifyops` database, backups on separate storage |
| `bastion-vm` / `mgmt-vm` | Management / `10.20.9.0/24` | `10.20.9.10` | Linux | 4 vCPU / 8 GB | sshd with MFA + key auth, Prometheus, Grafana, Loki, Vault agent, Ansible control node | `22`, `9090`, `3000` | Session recordings, dashboards/alert rules (monitoring the **platform**, not business alerts) |

**Ownership.** `dmz-vm` and `backend-vm` are owned and operated by the full-stack team. `db-vm` and `sms-vm` are **consumed services** owned by the DBA and telecom/network teams: the team is granted an endpoint, a least-privilege login and the signed-receipt secret, but no shell and no configuration rights. The lab's `db` and `sms-gateway` containers are stand-ins for those external systems. See Section 17.2.9.

External address: `notify.example.com` → public IP `203.0.113.10` on the perimeter firewall / external load balancer.

Workstation source IPs used by firewall allowlists (replace with the company's real addresses):

| Variable | Workstation | Allowed destination |
|---|---|---|
| `DEV_LAPTOP_IP` | Developer laptop | `443` (80 in lab) to perimeter/DMZ **and** SSH to `bastion-vm` via VPN |
| `DESIGNER_IP` | Designer laptop | `443` (80 in lab) to perimeter/DMZ only |
| `MOBILE_DEV_IP` | Mobile developer laptop | `443` (80 in lab) to perimeter/DMZ only |

See Section 8.6 for the persona matrix and why the designer/mobile developer do **not** receive backend, DB, or SSH access.

#### 17.2.2 Zone topology

```mermaid
flowchart TB
  subgraph INTERNET["Public Internet / office VPN"]
    OP[Operator browser]
    SUP[Supervisor phone]
    DEV[Developer laptop]
    DES[Designer laptop]
    MOB[Mobile dev laptop]
    ADMIN[Admin via VPN]
  end
  subgraph TELCOLINK["Telecom private link — no internet egress"]
    TELCOSMSC["Operator SMSC<br/>private SMPP / HTTP<br/>leased line or private APN"]
  end
  subgraph EDGE["Perimeter — external LB / WAF / firewall"]
    EXT["Public IP 203.0.113.10<br/>TLS termination, DDoS, WAF rules"]
  end
  subgraph DMZZONE["DMZ zone 10.20.1.0/24 — untrusted-facing"]
    DMZVM["dmz-vm :80<br/>Nginx + React SPA + /m/ fallback, HTTP internal only"]
  end
  subgraph APPZONE["Application zone 10.20.2.0/24 — trusted app tier"]
    ILB["Internal LB 10.20.2.20 :80<br/>HTTP, internal only"]
    APPVM["backend-vm :80<br/>API + outbox dispatcher, HTTP internal only"]
  end
  subgraph DATAZONE["Data zone 10.20.3.0/24 — most sensitive"]
    DBVM[("db-vm :1433<br/>SQL Server 2022")]
  end
  subgraph SMSZONE["SMS integration zone 10.20.4.0/24 — internal gateway"]
    SMSVM["sms-vm :80<br/>HTTP internal only from backend-vm"]
  end
  subgraph MGMTZONE["Management zone 10.20.9.0/24"]
    MON["mgmt-vm<br/>Prometheus / Grafana / Loki / Vault"]
    BAS["bastion-vm :22<br/>MFA + SSH keys + JIT"]
  end

  OP --> EXT
  SUP --> EXT
  DEV -->|"443 web + mobile"| EXT
  DES -->|"443 web only"| EXT
  MOB -->|"443 /mobile/ + /n/"| EXT
  DEV -->|"VPN + SSH key"| BAS
  ADMIN --> MON
  BAS -->|"JIT SSH — owned VMs"| DMZVM
  BAS -->|"JIT SSH — owned VMs"| APPVM
  BAS -.->|"owner access"| SMSVM
  BAS -.->|"owner access"| DBVM
  EXT -->|"443 to dmz-vm"| DMZVM
  DMZVM -->|"80/TCP HTTP internal only"| ILB
  ILB --> APPVM
  APPVM -->|"1433 TLS"| DBVM
  APPVM -->|"80/TCP HTTP internal only, send SMS via fw"| SMSVM
  SMSVM -->|"private SMPP / HTTP"| TELCOSMSC
  TELCOSMSC -->|"delivery receipt"| SMSVM
  SMSVM -->|"8443 signed receipt via fw"| APPVM
  APPVM -.->|"metrics/logs"| MON
  DBVM -.->|"metrics/logs"| MON
  SMSVM -.->|"metrics/logs"| MON
```

Request path for the operator form: **browser → perimeter LB/WAF → dmz-vm (Nginx) → backend-vm (API) → db-vm**. The SMS path is **backend-vm → `fw` → sms-vm → private telco link → operator SMSC**, and the delivery receipt comes back **operator → sms-vm → `fw` → backend-vm**. **No SMS or phone data traverses the public internet.** The supervisor's hotlink goes **phone → dmz-vm → backend-vm → Flutter app**.

#### 17.2.3 Zone trust and routing

| Zone | Trust level | May initiate to | Explicitly denied | Routing notes |
|---|---|---|---|---|
| Internet / perimeter | Untrusted | dmz-vm `443` only | backend-vm, db-vm, sms-vm, mgmt-vm | Default route via perimeter firewall; no in-band admin access |
| DMZ (`10.20.1.0`) | Low | backend-vm `8443` via internal LB | db-vm `1433`, sms-vm, mgmt-vm, direct internet egress except updates | Only VM with a public NAT/DNAT target; no DB client installed |
| Application (`10.20.2.0`) | High | db-vm `1433`, sms-vm `8443`, mgmt-vm for telemetry | Internet directly; DMZ inbound except `8443` | Outbound internet only through the company HTTP proxy if required |
| Data (`10.20.3.0`) | Highest | Nothing outbound except mgmt agents and backup target | All inbound except backend-vm `1433`; **no default route to internet** | Static route only to backend subnet; no public IP; no DNS resolution of external names |
| SMS integration (`10.20.4.0`) | Medium | Operator SMSC over private SMPP/HTTP link, backend-vm `8443` for receipts | DMZ, db-vm, **all public internet destinations** | No default route to the internet; static route to the telecom private link only; operator inbound restricted to the receipt endpoint |
| Management (`10.20.9.0`) | High (admin) | All zones for SSH/RDP, metrics, log collection | Internet except patch/repos | Reachable only through VPN and MFA bastion |

**Routing rules**

1. `db-vm` and `sms-vm` have **no default gateway to the internet**. Patches arrive through an internal repo or a controlled jump path; the SMS gateway reaches only the operator over a dedicated private path (leased line / private APN / VLAN).
2. `dmz-vm` and `backend-vm` use the internal DNS resolver (`10.20.0.53`) with split-horizon zones: public `notify.example.com` → `203.0.113.10`; internal `api.internal.example.com` → `10.20.2.20`; `db.internal.example.com` → `10.20.3.10`; `sms.internal.example.com` → `10.20.4.10`.
3. Forward and reverse DNS are configured for every VM; logs must show resolvable names, not bare IPs.
4. Time is synchronised from the company NTP source; SQL, JWT, and OTP expiry depend on it.
5. Internal LB health checks use `/healthz` and `/readyz`; only healthy `backend-vm` instances receive traffic.

#### 17.2.4 Firewall / security-group matrix

Default rule is **deny all**; only the rows below are allowed. Stateful replies are implicitly permitted.

| # | Source | Destination | Port / protocol | Purpose | Notes |
|---|---|---|---|---|---|
| 1 | Internet | Perimeter LB | `443/TCP` | Operator and Flutter traffic | `80/TCP` only redirects to `443` |
| 2 | Perimeter LB / WAF | `dmz-vm` | `443/TCP` | Proxy to Nginx | WAF rules + rate limits; origin IP hidden |
| 3 | `dmz-vm` | `backend-vm` (internal LB) | **8443/TCP** (TLS) or **80/TCP** (HTTP internal only) | `/web/`, `/mobile/`, `/n/` reverse proxy | Nginx holds no DB credentials; TLS recommended for production, HTTP acceptable in lab/internal only |
| 4 | `backend-vm` | `db-vm` | `1433/TCP` | EF Core queries, outbox, rate-limit store | TLS with certificate validation; least-privilege SQL login |
| 5 | `backend-vm` | `sms-vm` | **8443/TCP** (TLS) or **80/TCP** (HTTP internal only) | `POST /sms/send` | HMAC-authenticated; SMS gateway is consumed service; HTTP acceptable internal-only if cert management is blocker |
| 6 | `sms-vm` | `backend-vm` | **8443/TCP** (TLS) or **80/TCP** (HTTP internal only) | `POST /internal/v1/sms/status` signed receipt | Receipt callback; HTTP acceptable internal-only if cert management is blocker |
| 7 | `sms-vm` | Operator SMSC (private link) | e.g. `2775/TCP` SMPP or private HTTP port | Send real SMS and receive delivery receipts | Dedicated leased line / private APN; telco IP allowlist only; **no internet route** |
| 8 | `DEV_LAPTOP_IP` (developer) | Perimeter LB | `443/TCP` (`80` lab) | Web + mobile API access | Allowlisted source; no special server access |
| 9 | `DESIGNER_IP` (designer) | Perimeter LB | `443/TCP` (`80` lab) | Web admin UI only | Port 80/443 to DMZ **only**; no SSH, no DB |
| 10 | `MOBILE_DEV_IP` (mobile developer) | Perimeter LB | `443/TCP` (`80` lab) | `/mobile/` API and `/n/` hotlink resolver | Same DMZ port as designer; different URLs and roles |
| 11 | `DEV_LAPTOP_IP` via VPN | `bastion-vm` | `22/TCP` | Developer SSH entry point | SSH key + MFA; no direct workstation → VM SSH |
| 12 | `bastion-vm` | `dmz-vm`, `backend-vm` | `22/TCP` | Developer bootstrap and break-glass SSH | Just-in-time, time-boxed, session recorded; see Section 17.2.9 |
| 13 | All VMs | `mgmt-vm` | `4317`/`5140` or HTTPS | OTel traces / logs | Telemetry only, no business data |
| 14 | `backend-vm`, `db-vm` | Backup storage | `443/TCP` | Encrypted DB backups | No direct internet |
| — | Designer / mobile-dev IPs | SSH, `1433`, `8443` anywhere | any | **Denied** | They only reach port 80/443 on DMZ |
| — | Workstation IPs directly | `backend-vm`, `db-vm`, `sms-vm` | `22`, `1433`, `8443` | **Denied** | SSH must land on `bastion-vm` first |
| — | `bastion-vm` / this team's accounts | `db-vm`, `sms-vm` | `22/TCP` | **Denied** | Consumed services; their shells belong to the DBA and telecom teams |
| — | DMZ | Data / SMS / Mgmt | any | **Denied** | No shared network path |
| — | Internet (other sources) | App / Data / SMS / Mgmt | any | **Denied** | Only the perimeter VIP is exposed |
| — | Data | Internet or DMZ | any | **Denied** | Data zone is isolated |
| — | `sms-vm` | Public internet | any | **Denied** | SMS delivery uses the private telco link only; no cloud SMS fallback |

Firewall rules should be managed as code (Terraform/Ansible) and reviewed with the change process; port 1433 from anywhere except `backend-vm` is a finding, not a configuration option.

#### 17.2.5 TLS, certificates and secrets placement

| Item | Where it lives | Notes |
|---|---|---|
| Public TLS cert for `notify.example.com` | Perimeter LB/WAF (and optionally `dmz-vm`) | ACME or corporate CA; auto-renew; 80 → 443 redirect; HSTS |
| Internal TLS cert for `api.internal.example.com` | `backend-vm` | Private CA; `8443`; server-auth; mTLS optional for stronger isolation |
| Internal TLS cert for `sms.internal.example.com` | `sms-vm` | Private CA; used for send and receipt callbacks |
| SQL Server TLS cert | `db-vm` | `Encrypt=True` and certificate validation on `backend-vm`; no `TrustServerCertificate=True` in production |
| OTP pepper, AES master key, blind-index key | Secret store / Vault, injected into `backend-vm` at startup | Never on `dmz-vm`, never in the SPA bundle or repo |
| JWT private key | Secret store / Vault → `backend-vm` | `kid` rotation; public key available internally for validation |
| SMPP bind credentials / private gateway API key | Vault → `sms-vm` only | Never exposed to DMZ or `backend-vm`; rotated with the operator |
| **HTTP internal‑only note** | — | **Where TLS certificate management is a blocker, the following services have HTTP internal‑only alternatives: backend API (port 80), SMS gateway endpoints (port 80), DMZ→backend reverse proxy (port 80). All other TLS‑terminated endpoints remain required (SQL Server, public‑facing traffic, app links). When TLS is re‑introduced, remove the `insecure-registries` Docker daemon setting and these notes.** |
| Signed-receipt HMAC secret | Vault → `sms-vm` **and** secret store → `backend-vm` | Shared secret for signed delivery receipts |
| SQL application login password | Vault → `backend-vm` only | No `sa` in production; least-privilege role |
| Static SPA build artifacts | CI registry → `dmz-vm` | Immutable, hashed files; no secrets baked in |
| Developer/designer/mobile-dev workstation IPs | Firewall rule set as code (`DEV_LAPTOP_IP`, `DESIGNER_IP`, `MOBILE_DEV_IP`) | Allowlist at the perimeter; reviewed on staff changes, not stored in app config |
| SSH keys + MFA enrollment | Developer laptop key → `bastion-vm` `authorized_keys`/SSO; host keys on all VMs | Key-only auth, passphrase-protected keys, JIT approval, session recording |

#### 17.2.6 Deployment procedure (VM)

| Step | Action | Owner / tooling | Verification |
|---|---|---|---|
| 0 | Build and publish the `dmz` and `backend` images to the internal registry; record digests in a deploy manifest | CI (connected host or proxy) | Digests signed and recorded; VMs can pull them |
| 1 | Provision the four application VMs plus `bastion-vm`/`mgmt-vm` in their subnets; attach NICs and data disk for DB | Terraform / vSphere | Inventory + IP audit matches table above |
| 2 | Apply firewall/security-group matrix as code; default deny | Terraform / Ansible | Port scan from each zone; only allowed ports reachable |
| 3 | Configure internal DNS, split-horizon records, NTP | Infrastructure team | `nslookup` from each VM; time delta < 5 s |
| 4 | Deploy secrets to Vault and inject into `backend-vm` / `sms-vm` | Vault admin | No secret found on disk or in process env of `dmz-vm` |
| 5 | Install SQL Server 2022 on `db-vm`; create login, database, restore/seed, run migrations | DBA | `SELECT` from core tables; backup job configured |
| 6 | Pull the API and dispatcher images from the internal registry onto `backend-vm` and start them with `docker compose`; internal LB optional | CI + bootstrap session | `/readyz` green from `dmz-vm`; migration version correct |
| 7 | Deploy internal SMS gateway + receipt listener to `sms-vm`; bind to the operator SMSC over the private link | Telecom/Network team + CI | Test send from `backend-vm` reaches `sms-vm`, which delivers a real SMS to a test phone; no internet egress observed |
| 8 | Publish built React assets to Nginx root on `dmz-vm`; reload config | CI artifact | `https://notify.example.com/login` loads; CSP headers present |
| 9 | Smoke test: operator OTP → send alert → SMS → hotlink → Flutter detail | QA / on-call | End-to-end trace ID visible in logs |
| 10 | Enable telemetry, dashboards, backup monitoring, and runbook links | Ops | Alerts fire in staging test; backup restore drill passed |
| 11 | Add `DEV_LAPTOP_IP`, `DESIGNER_IP`, `MOBILE_DEV_IP` to the perimeter allowlist; enrol developer SSH key + MFA on `bastion-vm`; grant JIT to `dmz-vm` and `backend-vm` | Network team / IT | Developer reaches web and JIT SSH to the two owned VMs; designer and mobile dev reach only 443 to DMZ; direct SSH from any workstation denied; `db-vm` / `sms-vm` shells stay with their owners |

Rollback: redeploy the previous artifact on the affected VM; database changes must be expand/contract so the old API version still works.

**Who runs what.** Steps 1-5 and 7 belong to infra, the DBA and the telecom/network team — the full-stack team consumes `db-vm` and `sms-vm` and never configures them. Steps 0, 6 and 8 plus the first bootstrap session are owned by the full-stack team. The developer opens a bastion JIT session to `dmz-vm` and `backend-vm` for that bootstrap and for break-glass only; later releases are pulled by the VMs from the internal registry and need no shell (Section 17.2.9).

#### 17.2.7 Per-VM hardening checklist

- **All VMs:** CIS baseline, automatic security patching window, EDR/AV, NTP, log shipping, no shared local accounts, SSH keys/MFA, disk encryption at rest.
- **dmz-vm:** no compiler/runtime for the API, no DB client, no shell access from the internet, read-only filesystem for SPA assets where practical, Nginx `server_tokens off`, security headers, Docker Engine from the golden image (never installed from the internet).
- **backend-vm:** only application user, no interactive DB login, secrets from Vault (never files in the repo), API and dispatcher containers under a restricted service account, the `deploy` user is the only SSH principal.
- **mgmt-vm:** VPN + MFA only, separate credentials from production services, no write access to business data.

`db-vm` and `sms-vm` are **not** on this checklist: they are consumed services, hardened by the DBA and telecom/network teams that own them.

#### 17.2.8 Lab-to-real mapping

| Lab (Docker) | Company (VM / appliance) | What changes |
|---|---|---|
| `fw` container | Company perimeter firewall/WAF appliance | Real device instead of `NET_ADMIN` container; same default-deny rules and DNAT flows |
| `dmz` container | `dmz-vm` | `80` → `443` with TLS/WAF; SPA served from Nginx; no published API |
| `backend` container | `backend-vm` | The same container image(s) run on the VM; internal LB optional; `8443` HTTPS |
| `sms-gateway` container | `sms-vm` | Company gateway binds to the operator over a private link; receipts verified; telco allowlist; no cloud provider |
| `db` container | `db-vm` | SQL Server 2022 licensed edition, TDE, Always On AG, backups, no internet route |
| Five Docker networks (`edge_net`, `dmz_net`, `app_net`, `data_net`, `sim_wan`) | Five VLANs/subnets with firewall rules | Isolation enforced by network ACLs instead of Docker networks; `fw` aliases map to internal DNS names |
| `fw:8099` mock inbox proxy | `sms-vm` delivery log / operator portal | No public mock inbox in production |
| `fw:2222…2225` SSH DNAT to lab containers | `DEV_LAPTOP_IP` → VPN → `bastion-vm` → JIT SSH to `dmz-vm` and `backend-vm` | Single audited jump host instead of exposed ports; `db-vm` / `sms-vm` stay with their owners |
| `Access__DeveloperIp`, `Access__DesignerIp`, `Access__MobileDevIp` | Firewall allowlist objects maintained by the network team | Designer/mobile dev still reach only 443 to DMZ; no SSH |
| Hardcoded lab secrets in Compose env | Vault-injected secrets | No secrets in Compose/env files or images |

#### 17.2.9 Ownership and bootstrap access

This team owns and operates two VMs: **`dmz-vm`** and **`backend-vm`**. **`db-vm`** and **`sms-vm`** are consumed services owned by the DBA and telecom/network teams — this team holds an endpoint, a least-privilege login and the receipt secret for them, never a shell.

The **full-stack developer** therefore has SSH to the two VMs they deploy, and no shell on the two they consume.

| Concern | Rule |
|---|---|
| Who may hold a shell | The full-stack developer only, from `DEV_LAPTOP_IP` |
| Where | `dmz-vm:22` and `backend-vm:22`; never `db-vm` or `sms-vm` |
| How | VPN → `bastion-vm:22` (key + MFA) → JIT SSH, time-boxed and session-recorded. Until the bastion exists, an interim direct key-only session from `DEV_LAPTOP_IP` is acceptable and logged |
| Why | Bootstrap and break-glass only — **not** the deploy path |
| Duration | Revoked when the task ends and re-requested per incident; no standing keys |
| Audit | Session recording plus `auth.log` shipped to `mgmt-vm`, retained 90 days |

**Day 1 — bootstrap (once per VM).** Infra provisions the VM from a golden image containing Docker Engine and the compose plugin, the corporate CA in the trust store, a `deploy` user with a narrow `docker compose` sudoers rule, the Vault agent, NTP, and key-only sshd. The developer's session then covers:

1. Verify the container runtime, CA trust, DNS, NTP, and the route to the internal registry.
2. `docker login` to the internal registry with the pull-only robot account (password from Vault).
3. Render the compose file and `.env` from Vault; `docker compose pull && up -d`.
4. Smoke test: `/readyz` green from `dmz-vm`, then one alert end to end.
5. Close the session.

**Day 2 — every release.** CI builds upstream and pushes to the internal registry; each VM pulls the pinned digest and restarts. **No SSH session is opened to ship a version.** The VMs have no internet route and never build — images are built once by CI, never on the host.

If infra cannot supply a golden image, the five steps above become a versioned cloud-init/Ansible playbook that infra runs, so the manual shell is exercised once and then retired.

Two caveats to state plainly: membership of the `docker` group is root-equivalent on that host, so the `deploy` user must not be a general-purpose login; and root on `dmz-vm` is the highest-risk shell in the estate, so it goes behind the bastion before `backend-vm` does.

### 17.3 Docker Compose (lab skeleton)

```yaml
services:
  fw:
    build: ./tools/Firewall       # Alpine + iptables/nftables + nginx; entrypoint applies Section 8.5 rules
    ports:
      - "127.0.0.1:80:80"         # only web ingress (443 + TLS in production)
      - "127.0.0.1:8099:8099"     # lab inbox proxy -> sms-gateway:8080
      - "127.0.0.1:2222:2222"     # developer SSH -> dmz:22
      - "127.0.0.1:2223:2223"     # developer SSH -> backend:22
      - "127.0.0.1:2224:2224"     # developer SSH -> sms-gateway:22
      - "127.0.0.1:2225:2225"     # developer SSH -> db:22 (lab only)
    environment:
      Access__DeveloperIp: "${DEV_LAPTOP_IP}"
      Access__DesignerIp: "${DESIGNER_IP}"
      Access__MobileDevIp: "${MOBILE_DEV_IP}"
    cap_add: [NET_ADMIN]
    sysctls:
      net.ipv4.ip_forward: "1"
    networks:
      edge_net: {}                 # outside interface; host ports land here
      dmz_net:
        aliases: [fw-dmz]          # dmz proxies API traffic here
      app_net:
        aliases: [fw-app]          # backend reaches DB + SMS here
      data_net:
        aliases: [fw-data]
      sim_wan:
        aliases: [fw-sms]          # gateway posts receipts here
    depends_on: [dmz, backend, db, sms-gateway]

  dmz:
    build: ./web                   # multi-stage: node build -> nginx + dist
    # nginx upstream must be http://fw-dmz:8080, never backend directly
    networks: [dmz_net]

  backend:
    build: ./src/NotifyOps.Api     # image also contains dispatcher + supervisord
    environment:
      ConnectionStrings__SqlServer: "Server=fw-app;Database=notifyops;User Id=sa;Password=${DB_PASSWORD};TrustServerCertificate=True;Encrypt=False"
      SmsGateway__BaseUrl: "http://fw-app:8080"
      SmsGateway__WebhookSecret: "${SMS_WEBHOOK_SECRET}"
      Secrets__OtpPepper: "${OTP_PEPPER}"
      Secrets__JwtPrivateKeyB64: "${JWT_PRIVATE_KEY_B64}"
      Secrets__AesMasterKeyB64: "${AES_KEY_B64}"
      Secrets__BlindIndexKeyB64: "${BLIND_KEY_B64}"
      Auth__WebCookieSecure: "false"   # lab HTTP only
      Hotlink__BaseUrl: "http://localhost/n/"
    networks: [app_net]

  db:
    image: mcr.microsoft.com/mssql/server:2022-latest
    environment:
      ACCEPT_EULA: "Y"
      MSSQL_PID: "Developer"        # free, full-featured lab edition
      MSSQL_SA_PASSWORD: ${DB_PASSWORD}
    volumes: ["mssqldata:/var/opt/mssql"]
    networks: [data_net]

  sms-gateway:
    build: ./tools/SmsGateway
    environment:
      Gateway__WebhookUrl: "http://fw-sms:8080/internal/v1/sms/status"
      Gateway__WebhookSecret: "${SMS_WEBHOOK_SECRET}"
      Gateway__DeliveryDelayMs: "500"
    networks: [sim_wan]

networks:
  edge_net: {}                     # simulated untrusted segment (host ports land here)
  dmz_net: {}
  app_net: {}
  data_net:
    internal: true
  sim_wan:
    internal: true                 # no internet egress; lab gateway simulates the internal company gateway

volumes:
  mssqldata:
```

`fw` must be the only service with published ports. If `docker compose` starts `backend` before `fw` finishes applying rules, healthchecks should gate traffic; `depends_on` only controls start order, not firewall readiness. The SSH mappings require `openssh-server` in the four target lab images with key-only auth; they exist purely to simulate "SSH the full stack" — production replaces them with `bastion-vm` and JIT access. The three `Access__*Ip` variables are read by the firewall entrypoint when it applies rules 2–3 in Section 8.5.

### 17.4 Environments and CI/CD

| Environment | DB | SMS | Purpose |
|---|---|---|---|
| Lab (Docker) | `db` container | `sms-gateway` container | Five containers (firewall + four zones), SQL-backed rate limits and outbox polling |
| Staging | SQL Server 2022 + Redis + RabbitMQ | Company gateway test mode / operator test link | Integration, E2E |
| Production | SQL Server 2022 Always On availability group + Redis Sentinel + RabbitMQ quorum | Internal company SMS gateway → private telco link | Real alerts, no internet SMS provider |

Pipeline: `lint → unit tests → build → integration tests (Testcontainers) → container scan → push image → run migrations (gated) → rolling deploy → smoke test → dashboards check`. Rollback is redeploy of the previous image plus backward-compatible migrations. Secrets come from the CI secret store / Vault.

### 17.5 Backup

Daily full `BACKUP DATABASE notifyops` plus differential and transaction-log backups to encrypted storage, with a tested `RESTORE DATABASE` drill each month. Secrets are backed up separately with restricted access.

---

## 18. Observability and operations

- **Logs:** Serilog structured JSON to stdout → Loki. Fields: `traceId`, `tenantId`, `alertId`, `notificationId`, `privilege`; phone numbers redacted.
- **Metrics:** alerts created/sent/delivered per minute, send latency, notification attempts/failures, SMS delivery rate **split by `purpose` (OTP vs alert)** on the shared gateway, OTP request/verify/fail/lock, hotlink clicks, outbox depth and oldest row age, SQL pool, API p95.
- **Traces:** OpenTelemetry from the `fw` ingress through DMZ Nginx → API → outbox → dispatcher → `fw` → `sms-gateway`.
- **Firewall telemetry:** `fw` logs allowed flows and dropped packets with source/destination zone, port, and rule ID; a dashboard panel shows denials per minute so a misconfiguration is visible immediately.
- **Lab visibility:** the gateway inbox at `localhost:8099` (via `fw`) shows exactly what the supervisor received.
- **Dashboards:** Platform health, alert send pipeline, SMS delivery, auth/OTP, roles/privilege denials.
- **Alerts:** outbox oldest row > 1 min, SMS failure rate > 5%, OTP failures > 20%, API 5xx > 1%, certificate expiry < 14 days.
- **Runbooks:** internal SMS gateway / private telco link down, outbox backlog, DB unavailable, OTP spike, hotlink 5xx, accidental credential leak (rotate immediately).

---

## 19. Security architecture

### 19.1 Threat model (STRIDE summary)

| Threat | Mitigation |
|---|---|
| Spoofing OTP requester | Rate limits, phone blind index, generic responses, device binding |
| OTP interception / SIM swap | Short TTL, single use, notify on phone change, recovery process |
| Session theft | HttpOnly + Secure cookie, CSRF, idle timeout, session revocation |
| JWT theft | Short access TTL, rotating refresh, reuse detection, secure storage |
| Entity credential leak | One-time display, hashed storage, rotation, revocation |
| Forged delivery receipt | HMAC signature, timestamp, nonce, IP allowlist |
| Repudiation | Immutable audit log for alert send, credential and role changes |
| Information disclosure | PII encryption, masked UI, no secrets in logs/bundle |
| SMS pumping fraud | Number filtering, per-phone limits, spend caps |
| DoS / OTP bombing | Nginx + store-backed rate limits, CAPTCHA threshold |
| Elevation of privilege | Server-side role/privilege policies on every endpoint; deny overrides |
| Alert injection / XSS | Input validation, escaped rendering in React and Flutter |

### 19.2 Controls checklist

- Secrets from environment/Vault; no defaults accepted in production.
- Least-privilege SQL login; API account cannot DDL outside migrations.
- TLS 1.2+, HSTS, security headers, CSP.
- Dependency scanning, container scanning, signed images.
- Regular rotation of OTP pepper, JWT keys, credential secrets.
- Audit log export and retention; clock sync via NTP.

---

## 20. Reliability and DR

- At-least-once outbox delivery with idempotent consumers and a dead-letter/admin view.
- Circuit breaker per internal SMS gateway / operator link; retry with jittered backoff. No fallback to a public cloud SMS provider.
- Graceful degradation: SMS gateway down → queued in outbox, retry; rate-limit store down → fail closed or cached counters; DB down → outage (alerts can be drafted in the UI but not sent).
- Production HA: two API instances, SQL Server 2022 Always On availability group, Redis Sentinel, RabbitMQ quorum queues.
- RPO 15 min, RTO 1 h; annual restore drill.
- Backward-compatible migrations: expand → migrate → contract across releases.

---

## 21. MVP lab (implemented)

A working five-container lab lives in [`lab/`](lab/README.md). It implements the operator → alert → SMS → hotlink → supervisor flow against SQL Server 2022, with the same `sms-gateway` sending both alert and OTP SMS and posting signed delivery receipts.

### 21.1 Deliberate simplifications

| Area | MVP lab | Target |
|---|---|---|
| Firewall | `fw` publishes 80/8099 and enforces the public allowlist; east-west isolation comes from Docker networks | Full default-deny L4/L7 ruleset, WAF, bastion/JIT SSH |
| Schema | EF Core `EnsureCreated()` | Versioned migrations |
| Mobile | Responsive `/m/{token}` supervisor fallback in the SPA | Flutter app using the same `/mobile/` API |
| Tokens | Compact HMAC strings | JWT access + rotating refresh tokens |
| Async | SQL Server outbox + polling | Outbox now; RabbitMQ/Redis later |
| Admin extras | No monitor/rule/escalation screens | Same non-goals as this document |

### 21.2 Run

```powershell
cd D:\projects\.netbackoffice\lab
Copy-Item .env.example .env
docker compose up -d --build
docker compose ps
```

Open `http://localhost/` for the dashboard, `http://localhost:8099/` for the internal SMS inbox, and `http://localhost/n/{token}` for the hotlink resolver. Only `fw` publishes ports.

### 21.3 Walkthrough

1. Sign in at `http://localhost/` as the operator `+15551234567`.
2. Read the `OtpWebLogin` message in `http://localhost:8099/`; enter the 6-digit code. This is the **same gateway** that later sends alerts.
3. Open **New alert**, choose severity, fill title/message, select entity `Checkout API` and the seeded supervisor, then press **Send**.
4. `POST /web/v1/alerts` writes the alert, notification, hotlink token, and outbox row in one transaction. The dispatcher sends the SMS; the receipt callback moves the alert to `Delivered`.
5. Refresh the inbox: an `AlertNotification` row appears with `http://localhost/n/{token}`.
6. Open the hotlink, sign in as the supervisor `+15557654321` with the `OtpMobileLogin` SMS, and the `/m/{token}` view resolves the exact alert through `/mobile/v1/notifications/by-token/{token}`.
7. Run the repeatable check:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\smoke.ps1
   ```

8. Simulate gateway failure with `POST http://localhost:8099/sms/simulate/failure` and `{"mode":"reject"}`; submit another alert, watch the outbox retry, then reset with `{"mode":"none"}`. Modes: `none`, `reject`, `failed`, `dropReceipt`.
9. Log in as the viewer `+15559990000`; `POST /web/v1/alerts` returns `403` because the role lacks `alerts:send`.
10. Inspect isolation: `docker compose exec dmz wget -qO- http://backend:8080/healthz` works, while `db:1433` and `sms-gateway:8080` are not on the DMZ network. `fw` is the only published entry point.

The production firewall matrix, bastion/JIT SSH, TLS, backups, and observability remain target work; the lab is the smallest running slice that proves the contract.

- **Local topology simulation:** Complete SSH and VirtualBox setup instructions live in `VM-SETUP.md` — this document records how to build the four‑VM topology (dmz-vm, backend-vm, sms-gateway-vm, db-sim-vm) on a developer laptop using linked clones, VirtualBox Internal Network `my-internal-net`, Docker inside each VM, static IPs 10.10.0.11‑14, passwordless SSH, and per‑VM compose files with static‑IP routing.

---

## 22. Implementation roadmap

| Phase | Deliverables | Exit criteria |
|---|---|---|
| 0. Harden prototype | Hash OTP, remove hardcoded keys, fix 6-digit OTP, `/mobile/` rename, dev-only endpoints, AES-GCM | No plaintext OTP or default secrets; OTP works end to end |
| 1. Foundation | Contracts/enums, SQL Server schema + migrations, tenants/users/entities/credentials, roles/privileges | CRUD + privilege enforcement + audit + generated types |
| 2. Admin dashboard | React/Vite app, OTP login, entity/credential/contact screens, **alert form** | Playwright E2E: operator sends alert |
| 3. Notification | Outbox, dispatcher, SMS gateway adapter + inbox, templates, retries, receipts | Alert → SMS delivered status recorded |
| 4. Hotlink + Flutter | Token service, deep links, fallback page, mobile API, Flutter list/detail | Tap link → correct alert after OTP |
| 5. Infrastructure | Five containers (firewall + four zones) + isolated networks; production VM mapping, TLS, CI/CD, backups | `docker compose up` yields working OTP → alert → SMS → hotlink, with firewall rules verified |
| 6. Ops + security | OTel stack, dashboards, runbooks, ZAP, load test, DR drill | SLOs measured; runbooks exercised |

---

## 23. Current repository → target gap analysis

| Current file/behaviour | Target change |
|---|---|
| `Program.cs` single file with all routes | Split into `Api`, `Application`, `Domain`, `Infrastructure` + dispatcher |
| `appsettings.json` has no secrets config | Add validated options + secret store |
| `JwtTokenProvider` hardcoded symmetric key | RS256/ES256 with `kid`, secret from store, refresh persisted/rotated |
| `OtpService` stores `PlainOtp` | Hash only, 6 digits, pepper, attempt/lock policy |
| `OtpService.ComputeOtpHash` hardcoded key | Server pepper from secret store, versioned |
| `/dev/otp/{phone}`, `/swagger` public outside prod | Development only; auth required in staging |
| `AuthenticationManager` cookie value `"authenticated"` | Opaque session ID, hashed server-side, CSRF, revocation |
| `MockSmsService` only logs nothing | `SmsGatewayProvider` calling `fw-app:8080`, which `fw` forwards to `sms-gateway`; the same gateway sends alert notifications **and** OTP |
| `AesEncryptionService` AES-CBC, fixed IV | AES-256-GCM, random nonce, envelope key IDs |
| `PhoneBlindIndexer` default hardcoded key | Key from secret store, versioned |
| SQLite + `EnsureCreated()` | SQL Server 2022 + EF migrations |
| `/mob/` routes | `/mobile/` routes |
| No entities/credentials/contacts/alerts | Full domain + roles/privileges + manual alert flow |
| No roles/privileges | `roles`, `role_privileges`, `user_role_assignments`, policy handlers |
| No rate limits / CSRF | Store-backed limits (SQL Server lab / Redis prod), CSRF |
| `AuditLog` stores plaintext phone | Blind index + masked last4 |
| No network boundary or firewall in prototype | `fw` container with default-deny rules + five zone networks; company perimeter firewall in production |

---

## 24. Architecture decision records (summary)

- **ADR-001** Modular monolith over microservices — simpler learning and debugging.
- **ADR-002** SQL Server 2022 as system of record (mandated); SQLite only in the initial prototype.
- **ADR-003** Transactional outbox + at-least-once delivery with idempotent consumers.
- **ADR-004** Opaque hotlink tokens, hashed, expiring, no PII in URL.
- **ADR-005** Web session cookie vs Flutter JWT — different clients, different threat models.
- **ADR-006** Entity-scoped credentials with one-time reveal and rotation.
- **ADR-007** Enums serialized as strings and generated into TypeScript/Dart.
- **ADR-008** DMZ contains only Nginx + static SPA; API stays in app zone.
- **ADR-009** Port 80 is lab-only; production uses 443 + HSTS.
- **ADR-010** Mock SMS gateway behind `ISmsProvider` for deterministic testing; production uses the internal company SMS gateway over a private telco link, never a public internet SMS provider.
- **ADR-015** One internal SMS gateway sends both alert notifications and OTP codes, separated by `SmsPurpose`, `SmsPriority`, template, and rate-limit bucket — one private operator link, no second SMS path.
- **ADR-011** Five-container lab topology with Docker network isolation — `fw` (perimeter firewall/WAF), `dmz`, `backend`, `db` (SQL Server 2022), `sms-gateway`; only `fw` publishes ports and all inter-zone flows pass through it; no Redis/RabbitMQ in the lab.
- **ADR-012** Roles bundle privileges; scoped assignments with deny-overrides; server-side policy handlers.
- **ADR-013** **No monitors or alert rules in this phase** — alerts are created by an operator form and sent to a supervisor manually.
- **ADR-014** **Four dedicated VMs in four network zones** for the real deployment (DMZ, backend, SMS, DB) — mirrors the company's VM estate; isolation is enforced by VLANs/firewalls rather than Docker networks, and the data zone has no internet route.
- **ADR-016** **Containers on the two VMs the team owns** (`dmz-vm`, `backend-vm`), built once by CI and pulled from an internal registry. VMs have no internet route and never build; Docker on a VM is packaging, not a security boundary — VLANs and firewall rules remain the boundary.
- **ADR-017** **`db-vm` and `sms-vm` are consumed, not operated.** The team owns schema, queries, templates, retry/outbox and the client adapters; the DBA owns the instance (endpoint, TLS, backups, migration application) and the telecom team owns the gateway (private telco link, bind credentials, receipt signing). Shell access to those two VMs is not granted to the full-stack developer.
- **ADR-018** **Bootstrap SSH is bastion-mediated and separate from deployment.** The full-stack developer has JIT, recorded SSH to `dmz-vm` and `backend-vm` for bootstrap and break-glass; releases ship by image pull, never by shell. See Section 17.2.9.

---

## 25. Open questions

1. Single tenant forever, or tenant onboarding soon?
2. Which internal SMS gateway / operator SMSC endpoint, SMPP vs private HTTP, and which number ranges are supported?
3. Should supervisors be selected individually, by contact group, or by both?
4. Should the Flutter app allow acknowledge/resolve, or read-only for now?
5. Is HTTPS/443 allowed in production, or literally port 80 only?
6. Is push (FCM/APNs) needed as a secondary channel later?
7. Expected alerts per day and retention/legal requirements for SMS and audit data?
8. Custom roles beyond the five built-ins?
9. Production: containers on VMs, or Kubernetes?
10. SQL Server edition for production (Standard vs Enterprise) and licensing model?

---

## Appendix A — Key environment variables

```text
ConnectionStrings__SqlServer=Server=fw-app;Database=notifyops;User Id=sa;Password=...;TrustServerCertificate=True;Encrypt=False   # lab: fw DNATs to db; least-privilege login in production
Secrets__OtpPepper=<random 32+ bytes>
Secrets__JwtPrivateKeyB64=<PEM base64>
Secrets__AesMasterKeyB64=<32 bytes>
Secrets__BlindIndexKeyB64=<32 bytes>
SmsGateway__BaseUrl=http://fw-app:8080   # fw DNATs to sms-gateway on sim_wan
SmsGateway__WebhookSecret=<shared HMAC secret with gateway container>
Sms__Provider=Mock|InternalSmpps|InternalHttp   # Mock calls the sms-gateway container; production calls the company gateway on sms-vm
Auth__WebCookieSecure=false   # lab HTTP; true in production
Hotlink__BaseUrl=http://localhost/n/   # https://go.example.com/n/ in production
Access__DeveloperIp=<dev laptop public IP>     # port 80/443 to DMZ + SSH to bastion
Access__DesignerIp=<designer laptop IP>        # port 80/443 to DMZ only
Access__MobileDevIp=<mobile dev laptop IP>     # port 80/443 to DMZ only
```

## Appendix B — SMS templates

```text
[NotifyOps] {{alert.severity | upper}}: {{alert.title}} — {{entity.name}}. Open {{hotlink}} (expires 7d). Reply STOP to opt out.
```

## Appendix C — Glossary

| Term | Meaning |
|---|---|
| Alert | An incident created manually by an operator from the web form |
| Notification | One SMS delivery attempt to one supervisor contact |
| Hotlink | Short, expiring, revocable URL in the SMS that opens the alert in Flutter |
| Privilege | Indivisible right named `<resource>:<action>`, e.g. `alerts:send` |
| Role | Named bundle of privileges with allow/deny effects |
| Role assignment | Grant of a role to a user at global, tenant, entity, or contact-group scope |
| Entity | A thing the organisation tracks (service, server, site, device, sensor) |
| Blind index | Keyed hash allowing lookup of a phone without storing it in plaintext |
| Outbox | DB table guaranteeing an SMS job is published after its transaction commits |
| DMZ | Isolated network holding only public-facing proxy/static assets |

---

**End of document.**
