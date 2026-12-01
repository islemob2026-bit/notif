# TODO: Architecture and Backoffice Tips

## Infrastructure
- [ ] Confirm `dmz_vm` (public Nginx) and `vmapi` (API, Docker) IPs
- [ ] Public server on `dmz_vm`: SPA at `/`, `/api/*` proxied to `vmapi:5080`
- [ ] Bind API to `<VMAPI_IP>:5080`, not `0.0.0.0`
- [ ] Trust forwarded headers only from `<DMZ_IP>` (KnownProxies)
- [ ] Ask firewall team to limit `vmapi:5080` to `dmz_vm` only
- [ ] Close or confirm nothing serves on `vmapi:80`
- [ ] Add HTTPS on public site (and internal CA for internal apps)
- [ ] Set cookies `Secure` once HTTPS is on
- [ ] Rate limits on `/api/*`, `/api/auth/otp/*`, `/api/branch/*`

## SuperAdmin App (on vmapi)
- [ ] Serve SuperAdmin on `127.0.0.1:8080` on vmapi
- [ ] Access via SSH tunnel for admins (or `<VMAPI_IP>:8080` with IP check)
- [ ] Calls API on `127.0.0.1:5080`
- [ ] Enforce global role + internal IP check on `/api/super/*`

## Identity and Auth
- [ ] Decide cookie vs JWT
- [ ] Separate token audience/scope for customers vs staff
- [ ] OTP: CSPRNG code, HMAC-SHA256 hash, TTL, attempt cap, log login IP
- [ ] Step-up OTP for sensitive actions (valid ~5 minutes)
- [ ] Decide: MFA for branch admins at login?

## Authorization Model
- [ ] Entities: User (RoleId), Role (StructureId, DepthLimit, Permissions), Structure (ParentId, Path, Depth)
- [ ] Scope check: target.Path starts with anchor.Path AND depth within DepthLimit
- [ ] Resource-based authorization handler used on all branch/super endpoints
- [ ] Load target structure from DB, never trust request alone
- [ ] Recalculate path/depth on structure move; warn about affected roles
- [ ] Permission catalog fixed in code/table (no free text)

## SuperAdmin UI: Roles and Scope
- [ ] Roles list (name, scope path, user count)
- [ ] Role editor: name
- [ ] Scope tree with radio for anchor (show full tree, grey out outside)
- [ ] Reach radio: this node / +1 / +2 / all layers
- [ ] Live preview line of what the role covers
- [ ] Permissions checkboxes grouped by area
- [ ] Save requires SuperAdmin step-up OTP
- [ ] Audit scope and permission changes (before/after)

## Branch Admin (in SPA)
- [ ] Menu item "Branch" shown only when `/api/me` has branch permission
- [ ] Route guard on `/branch/*`
- [ ] Users list (masked name and phone)
- [ ] Create/edit user (OTP required)
- [ ] Settings view/edit
- [ ] Read-only "My scope" display from `/api/me`
- [ ] Cannot assign roles, move users outside scope, or edit own role
- [ ] Handle 403 gracefully in UI

## PII Protection (Names and Phone Numbers)
- [ ] Add `branch.pii.view` permission
- [ ] Mask name and phone by default in all list and detail responses
- [ ] Reveal flow: request OTP, verify code, get single-use reveal token (~60s)
- [ ] Reveal token bound to admin, target user, fields, and expiry
- [ ] OTP attempt cap; lock challenge after failures
- [ ] No bulk reveal; one record per OTP
- [ ] No export of unmasked data for branch admins
- [ ] `Cache-Control: no-store` on PII responses
- [ ] Do not store PII in browser storage or logs
- [ ] Auto-hide revealed values in UI
- [ ] Decide OTP channel (SMS to admin phone vs authenticator app)

## Audit and Monitoring
- [ ] Audit: actor, role, structure, target, action, before/after, IP, timestamp
- [ ] Audit reveals (including failed OTP and expired attempts)
- [ ] Audit login and OTP events
- [ ] Write audit in same transaction as the change
- [ ] Alert on unusual reveal volume

## Logs and SMS Logs
- [ ] Application log: timestamp, level, component, correlation ID, user, client IP, method, path, status, message
- [ ] Client IP taken from `X-Real-IP` only when request comes from `<DMZ_IP>` (otherwise use socket address)
- [ ] Nginx on `dmz_vm`: set `X-Real-IP` and `X-Forwarded-For` from `$remote_addr`
- [ ] Confirm no load balancer, Cloudflare, or company firewall NATs client IPs before `dmz_vm` (if so, configure `real_ip_header` / `set_real_ip_from`)
- [ ] Decide whether `proxy_protocol` is needed to carry the original IP
- [ ] Verify real client IP appears in application log from a known device
- [ ] Confirm Docker networking on `vmapi` (host mode or published ports) does not hide the forwarded headers
- [ ] Log IP on login, OTP request, OTP verify, reveal, and every `/api/branch/*` and `/api/super/*` request
- [ ] SMS log table: timestamp, direction, sender, recipient, content, status, gateway reference
- [ ] Record both sides of each SMS: sender (`<VMAPI_IP>` / system) and recipient (phone)
- [ ] Log SMS status updates from the gateway (sent, delivered, failed) with timestamps
- [ ] Log OTP SMS content redacted (no plain OTP code stored; store only reason and result)
- [ ] Mask recipient phone in application logs (keep full number only in SMS log, restricted access)
- [ ] Restrict who can read SMS logs (SuperAdmin only)
- [ ] Retention policy for logs and SMS logs
- [ ] Use UTC timestamps and store the time zone offset for display
- [ ] Log SMS failures and retries with error reason

## Testing
- [ ] Unit tests: scope check (in scope, sibling, parent, root, depth limit)
- [ ] Integration test: branch admin cannot access another branch by changing ID
- [ ] Customer token gets 403 on all `/api/branch/*` and `/api/super/*`
- [ ] Reveal token cannot be reused or used for another user
- [ ] Masked data never appears in API responses without valid reveal

## Open Decisions
- [ ] Cookie or JWT
- [ ] SuperAdmin framework (same as SPA or different)
- [ ] Where the database runs
- [ ] HTTPS certificates: who issues them
- [ ] Mobile app token storage and refresh policy
- [ ] Can branch admins deactivate users, or only SuperAdmin?
- [ ] Can branch admins change a user's structure within their scope?
- [ ] Which preferences are branch-level vs user-level?
- [ ] OTP channel for reveal and step-up
