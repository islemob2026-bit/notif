# NotifyOps — Local Production Topology Simulation

**Status:** 🛠️ Hands‑on lab setup (November 2026)  
**Purpose:** Simulate the production VM topology on a single developer laptop using VirtualBox linked clones and Docker inside each VM. No company Wi‑Fi impact (Internal Network, not bridged), no internet required inside the VMs after the initial build, and SSH/JIT access scoped to the two VMs this team owns (`dmz-vm` and `backend-vm`).

> **Warning:** This is a *simulation*. The real `db-vm` and `sms-vm` are company‑owned consumed services (DBA and telecom teams). This doc sets up local stand‑ins (`db-sim-vm`) only; it does **not** replace the production VMs.

---

## 1. Prerequisites (Windows host)

| Item | Action |
|---|---|
| **Oracle VirtualBox** | Installed from `https://www.oracle.com/virtualbox/` |
| **PowerShell 7+** (or Windows PowerShell 5.1) | Used for all `VBoxManage` calls (`"C:\Program Files\Oracle\VirtualBox\VBoxManage.exe"`) |
| **OpenSSH client** | `ssh`, `ssh-keygen`, `ssh-keygen -R` (built‑in or from Git‑for‑Windows) |
| **scp** | Included with Git‑for‑Windows or PowerShell `Copy-Item` |
| **Disk space** | ~12 GB free on the volume that will hold the VM disks (base disk ~11.2 GB, 50 % used; each linked clone adds ~2 MB) |
| **RAM** | 2 GB per VM minimum; 4 GB+ total recommended for SQL Server simulation |
| **Optional:** Git‑for‑Windows `git bash` | Nice for `scp` and `ssh-keygen` if you prefer bash syntax |

---

## 2. Create the base VM (`lab2`)

> **If you already have `lab2` powered‑off with Docker installed, skip to §4.**

### 2.1 Create the VM

```powershell
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" createvm --name "lab2" --register --ostype "Ubuntu_64"
```

### 2.2 Attach the disk (dynamically allocated, ~12 GB)

```powershell
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" createhd \
    --filename "D:\projects\labVm\lab2\lab2.vdi" \
    --size 12288  # 12 GB; grows as needed
```

### 2.3 Configure hardware

```powershell
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" modifyvm "lab2" `
    --memory 4096 --cpus 1 `
    --nic1 nat `
    --nic2 none `
    --nic3 none --nic4 none --nic5 none --nic6 none --nic7 none --nic8 none `
    --nicpromisc1 deny `
    --description "NotifyOps base VM — Docker host for the lab topology"
```

### 2.4 Attach the disk to SATA controller

```powershell
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" storagectl "lab2" --name "SATA" --add sata --controller "SATA"
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" storageattach "lab2" `
    --storagectl "SATA" --port 0 --device 0 --medium "D:\projects\labVm\lab2\lab2.vdi"
```

### 2.5 Install Ubuntu 26.04.1 LTS (minimal)

* Boot the VM from the Ubuntu ISO (or use `debootstrap` for a head‑free install).
* During install:
  * Select **OpenSSH server** when prompted.
  * Create user `admin1` with a password (you will replace it with key‑based auth shortly).
  * Use default partitioning; let the installer write `/etc/netplan/00-installer-config.yaml`.
* Finish reboot, leave the VM in **powered‑off** state.

You should now have `lab2` powered‑off, 2 GB RAM, 1 CPU, NAT (`nic1`), 10 GB disk at `D:\projects\labVm\lab2\lab2.vdi`.

---

## 3. Install Docker inside `lab2`

> **Do this while `lab2` is powered‑off, then start it.**

### 3.1 Start the VM headless

```powershell
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" startvm "lab2" --type headless
```

### 3.2 SSH in (default password: whatever you set during install; we’ll replace it with key auth)

```powershell
ssh -p 2222 admin1@127.0.0.1
```

### 3.3 Inside the VM (Ubuntu 26.04.1)

```bash
sudo apt update
sudo apt install -y docker.io
sudo usermod -aG docker admin1
newgrp docker          # activate group without re‑login

docker run --rm hello-world   # verify
```

### 3.4 Install Docker Compose v2 (the `docker compose` plugin)

```bash
sudo apt install -y docker-compose-v2 docker-buildx
docker compose version   # should print something like "Docker Compose version 2.40.3+ds1-0ubuntu1"
```

### 3.5 Copy the lab source into the VM (from the host, not inside the VM)

```bash
scp -P 2222 -r "D:\projects\.netbackoffice\lab" admin1@127.0.0.1:~/
```

### 3.6 Build the four services that have Dockerfiles (`fw`, `dmz`, `backend`, `sms-gateway`)

> The `db` service uses a pulled image (`mcr.microsoft.com/mssql/server`), so it’s skipped here.

```bash
cd ~/lab
docker compose build          # builds fw, dmz, backend, sms-gateway in parallel
```

### 3.7 Tag the images with a stable namespace

```bash
docker tag notifyops-mvp-fw          notifyops/fw:1.0
docker tag notifyops-mvp-dmz         notifyops/dmz:1.0
docker tag notifyops-mvp-backend     notifyops/backend:1.0
docker tag notifyops-mvp-sms-gateway notifyops/sms-gateway:1.0
```

### 3.8 Optional: prune build cache to free disk space

```bash
docker builder prune -af
sudo apt clean
df -h /
```

### 3.9 Shut down cleanly

```bash
ssh -p 2222 admin1@127.0.0.1 "sudo poweroff"
# OR from the host:
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" controlvm "lab2" poweroff
```

> **At this point `lab2` has four tagged images** and can run `docker compose build` / `up`. **Do NOT run `docker compose up` yet** — the full stack includes SQL Server and would exceed the 2 GB RAM limit on the VM. We’ll start services on the clones instead.

---

## 4. Create linked clones from `lab2`

> **All three clones share the same read‑only base disk**; each differencing disk is ~2 MB.  
> **Linked clones can only be created from a snapshot.**

### 4.1 Take the "golden" snapshot

```powershell
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" snapshot "lab2" take "golden" --description "Ubuntu + Docker + notifyops images built"
```

### 4.2 Clone from the snapshot — each clone inherits the same disk, NIC 1 (NAT), and SSH config

```powershell
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" clonevm "lab2" --snapshot "golden" --name "dmz-vm" --basefolder "D:\projects\labVm" --options link --register
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" clonevm "lab2" --snapshot "golden" --name "backend-vm" --basefolder "D:\projects\labVm" --options link --register
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" clonevm "lab2" --snapshot "golden" --name "sms-gateway-vm" --basefolder "D:\projects\labVm" --options link --register
```

### 4.3 Verify the clone sizes

```powershell
Get-ChildItem "D:\projects\labVm" -Directory | ForEach-Object {
    $s = (Get-ChildItem $_.FullName -Recurse -File | Measure-Object -Property Length -Sum).Sum
    "{0,-16} {1,8:N0} MB" -f $_.Name, ($s/1MB)
}
# Expected: lab2 ≈ 7,776 MB; each clone ≈ 2 MB
```

After step 4.3 you have four VMs: `lab2` (powered‑off) + `dmz-vm`, `backend-vm`, `sms-gateway-vm` (all powered‑off, linked clones).

---

## 5. Configure networking on each clone

> **All four VMs (`lab2`, `dmz-vm`, `backend-vm`, `sms-gateway-vm`) must have Adapter 2 set to the same Internal Network name: `my-internal-net`.** This gives them Layer‑2 reachability without using the company’s Wi‑Fi (no bridged adapter).

> **Each VM also gets a static IP on `enp0s8` (the second NIC):**

| VM | Static IP (enp0s8) | SSH port (host → VM) |
|---|---|---|
| `dmz-vm` | `10.10.0.11` | `2223` |
| `backend-vm` | `10.10.0.12` | `2224` |
| `sms-gateway-vm` | `10.10.0.13` | `2225` |
| `db-sim-vm` | `10.10.0.14` | `2226` |

### 5.1 Reset identity (linked clones share the parent’s machine‑id and SSH host keys — this breaks DHCP and journald)

Run **on each clone** (as `admin1`, no sudo needed after §5.2):

```bash
sudo rm -f /etc/machine-id
sudo systemd-machine-id-setup
sudo rm -f /etc/ssh/ssh_host_*
sudo ssh-keygen -A
sudo systemctl restart ssh
```

### 5.2 Grant passwordless sudo (so the bootstrap script can run non‑interactive `netplan apply`)

```bash
echo 'admin1 ALL=(ALL) NOPASSWD:ALL' | sudo tee /etc/sudoers.d/90-lab-nopasswd >/dev/null
sudo chmod 440 /etc/sudoers.d/90-lab-nopasswd
```

### 5.3 Set hostname + static address on `enp0s8`

#### Option A — Use the bootstrap script (recommended)

The repo includes `lab/vm/bootstrap-vm.sh` which writes the netplan configs and applies them. Run once per VM:

```bash
# dmz-vm:
bash <(curl -sSL https://raw.githubusercontent.com/your-repo/main/lab/vm/bootstrap-vm.sh) dmz-vm 10.10.0.11

# backend-vm:
bash <(curl -sSL https://raw.githubusercontent.com/your-repo/main/lab/vm/bootstrap-vm.sh) backend-vm 10.10.0.12

# sms-gateway-vm:
bash <(curl -sSL https://raw.githubusercontent.com/your-repo/main/lab/vm/bootstrap-vm.sh) sms-gateway-vm 10.10.0.13

# db-sim-vm:
bash <(curl -sSL https://raw.githubusercontent.com/your-repo/main/lab/vm/bootstrap-vm.sh) db-sim-vm 10.10.0.14
```

**What the script does:**

1. Writes `/etc/netplan/00-installer-config.yaml` matching `enp0s3` by **name** (not the original MAC, which clones have changed). It also enables DHCP on `enp0s3` so the host‑only NAT network still works for the console/SSH fallback.
2. Writes `/etc/netplan/60-internal.yaml` with a static address on `enp0s8`, `dhcp4: false`, and no IPv6 autoconfig.
3. Runs `netplan generate && netplan apply`.

#### Option B — Manual commands (avoids the curl dependency)

```bash
sudo bash -c '
  cat > /etc/netplan/00-installer-config.yaml <<EOF
network:
  version: 2
  ethernets:
    enp0s3:
      dhcp4: true
      dhcp6: true
EOF

  cat > /etc/netplan/60-internal.yaml <<EOF
network:
  version: 2
  ethernets:
    enp0s8:
      dhcp4: false
      dhcp6: false
      accept-ra: false
      addresses: [ADDRESS/24]
EOF

  chmod 600 /etc/netplan/00-installer-config.yaml /etc/netplan/60-internal.yaml
  netplan generate
  netplan apply
'
```

Verify the address took effect:

```bash
ip -br addr show enp0s8
# Should output something like: enp0s8           UP             10.10.0.11/24 fe80::a00:27ff:fe94:96c0/64
```

### 5.4 Confirm cross‑VM connectivity (ping the internal IPs)

```bash
# From dmz-vm (port 2223):
ssh -o BatchMode=yes -p 2223 admin1@127.0.0.1 "ping -c2 -W2 10.10.0.12; ping -c2 -W2 10.10.0.13"

# From backend-vm (port 2224):
ssh -o BatchMode=yes -p 2224 admin1@127.0.0.1 "ping -c2 -W2 10.10.0.11; ping -c2 -W2 10.10.0.13"

# From sms-gateway-vm (port 2225):
ssh -o BatchMode=yes -p 2225 admin1@127.0.0.1 "ping -c2 -W2 10.10.0.11; ping -c2 -W2 10.10.0.12"
```

All 12 directions should report `0% packet loss` — that's the Internal Network working.

### 5.5 (Optional) Add the `db-sim-vm` clone

If you want a local stand‑in for the company‑owned `db-vm`:

```powershell
# 5.5.1  Snapshot `backend-vm` and clone it
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" snapshot "backend-vm" take "dbclone"
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" clonevm "backend-vm" --snapshot "dbclone" --name "db-sim-vm" --basefolder "D:\projects\labVm" --options link --register

# 5.5.2  Give it a port‑forward (host 2226 → guest 22)
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" modifyvm "db-sim-vm" --natpf1 delete "ssh" 2>$null
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" modifyvm "db-sim-vm" --natpf1 "ssh,tcp,,2226,,22"

# 5.5.3  Start it and apply the same identity/ networking steps as the other clones
& "C:\Program Files\Oracle\VirtualBox\VBoxManage.exe" startvm "db-sim-vm" --type headless

# Then on the VM (as admin1):
ssh-keygen -R "[127.0.0.1]:2226" 2>/dev/null
# Run the identity reset + bootstrap exactly as for the other three clones
```

---

## 6. Set up SSH access from the Windows host

### 6.1 Generate a dedicated ED25519 key (once, on the host)

```powershell
$dir = "$env:USERPROFILE\.ssh"
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$key = Join-Path $dir "id_notifyops"
if (-not (Test-Path $key)) {
  ssh-keygen -t ed25519 -N "" -C "opencode@notifyops-lab" -f $key -q
  "generated $key"
} else {
  "already exists $key"
}
"$(Get-Content "$key.pub")"
```

### 6.2 Add the key to each VM's `authorized_keys`

Run **once on each VM** (as `admin1`, no sudo needed after §5.2):

```bash
install -d -m 700 ~/.ssh
echo 'ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIA7rgsYlXoM14oZKlvSfR7jmg4YPKTMavaE9NQB84ibE opencode@notifyops-lab' >> ~/.ssh/authorized_keys
chmod 600 ~/.ssh/authorized_keys
sort -u -o ~/.ssh/authorized_keys ~/.ssh/authorized_keys
```

### 6.3 Create an SSH config so you can type `ssh dmz-vm` instead of `ssh -p 2223 admin1@127.0.0.1`

```powershell
$cfg = "$env:USERPROFILE\.ssh\config"
$existing = if (Test-Path $cfg) { Get-Content $cfg -Raw } else { "" }
if ($existing -notmatch "(?m)^Host\s+dmz-vm\b") {
  $block = @"

Host lab2
    HostName 127.0.0.1
    Port 2222
    User admin1
    IdentityFile C:/Users/pc1/.ssh/id_notifyops
    IdentitiesOnly yes
    StrictHostKeyChecking accept-new

Host dmz-vm
    HostName 127.0.0.1
    Port 2223
    User admin1
    IdentityFile C:/Users/pc1/.ssh/id_notifyops
    IdentitiesOnly yes
    StrictHostKeyChecking accept-new

Host backend-vm
    HostName 127.0.0.1
    Port 2224
    User admin1
    IdentityFile C:/Users/pc1/.ssh/id_notifyops
    IdentitiesOnly yes
    StrictHostKeyChecking accept-new

Host sms-gateway-vm
    HostName 127.0.0.1
    Port 2225
    User admin1
    IdentityFile C:/Users/pc1/.ssh/id_notifyops
    IdentitiesOnly yes
    StrictHostKeyChecking accept-new

Host db-sim-vm
    HostName 127.0.0.1
    Port 2226
    User admin1
    IdentityFile C:/Users/pc1/.ssh/id_notifyops
    IdentitiesOnly yes
    StrictHostKeyChecking accept-new
"@
  Add-Content -Path $cfg -Value $block
  "appended host aliases to $cfg"
}
```

Now you can SSH into any VM from the host with a single word:

```powershell
ssh dmz-vm         # → lab2's NAT port 2222 → guest port 22, VM hostname dmz-vm
ssh backend-vm     # → port 2224
ssh sms-gateway-vm # → port 2225
ssh db-sim-vm      # → port 2226
```

`StrictHostKeyChecking` is set to `accept-new` so the first connection just stores the new fingerprint (you'll see the "Welcome to Ubuntu" banner the first time, then it's cached).

### 6.4 Verify passwordless access

```powershell
ssh dmz-vm "hostname"
ssh backend-vm "hostname"
ssh sms-gateway-vm "hostname"
ssh db-sim-vm "hostname"
```

All should print the VM's hostname without asking for a password.

---

## 7. Per‑VM Docker Compose files

Each clone runs its own `docker compose up -d`. The compose files reference the stable‑tag images built in **§3.8** and use the static IPs from **§5.3** for inter‑service routing (since Docker's embedded DNS does not cross host boundaries).

### 7.1 `dmz-vm\docker-compose.yml` (runs the SPA + API front‑end)

```yaml
version: "3.8"
services:
  dmz:
    image: notifyops/dmz:1.0
    ports:
      - "80:80"
    networks:
      - dmz_net
  backend:
    image: notifyops/backend:1.0
    ports:
      - "8080:8080"
    environment:
      ConnectionStrings__SqlServer: "Server=10.10.0.14;Database=notifyopslab;User Id=sa;Password=${DB_PASSWORD:-Lab_Passw0rd!};TrustServerCertificate=True;Encrypt=False"
      SmsGateway__BaseUrl: "http://10.10.0.13:8080"
      SmsGateway__WebhookSecret: "${SMS_WEBHOOK_SECRET:-lab-webhook-secret}"
      Secrets__OtpPepper: "${OTP_Pepper:-lab-otp-pepper-change-me}"
      Secrets__TokenKey: "${TOKEN_KEY:-lab-token-signing-key-change-me}"
      Hotlink__BaseUrl: "http://localhost/n/"
      SEED_OPERATOR_PHONE: "${SEED_OPERATOR_PHONE:-+15551234567}"
      SEED_SUPERVISOR_PHONE: "${SEED_SUPERVISOR_PHONE:-+15557654321}"
    depends_on: [dmz]
    networks:
      - dmz_net
      - app_net
networks:
  dmz_net: { driver: bridge }
  app_net: { driver: bridge }
```

- **Port mapping**: `80→80` (public‑facing SPA via the perimeter firewall), `8080→8080` (backend API, not published to the host — only reachable inside the Internal Network).
- `backend` points its SQL Server connection at `10.10.0.14` (`db-sim-vm`). No local SQL Server runs on `dmz-vm`.
- `SmsGateway__BaseUrl` points at `10.10.0.13` (sms‑gateway‑vm) — the backend will call the gateway over the internal network.

### 7.2 `backend-vm\docker-compose.yml` (runs the API + SMS gateway)

```yaml
version: "3.8"
services:
  backend:
    image: notifyops/backend:1.0
    ports:
      - "8080:8080"
    environment:
      ConnectionStrings__SqlServer: "Server=10.10.0.14;Database=notifyopslab;User Id=sa;Password=${DB_PASSWORD:-Lab_Passw0rd!};TrustServerCertificate=True;Encrypt=False"
      SmsGateway__BaseUrl: "http://10.10.0.13:8080"
      SmsGateway__WebhookSecret: "${SMS_WEBHOOK_SECRET:-lab-webhook-secret}"
      Secrets__OtpPepper: "${OTP_Pepper:-lab-otp-pepper-change-me}"
      Secrets__TokenKey: "${TOKEN_KEY:-lab-token-signing-key-change-me}"
      Hotlink__BaseUrl: "http://localhost/n/"
      SEED_OPERATOR_PHONE: "${SEED_OPERATOR_PHONE:-+15551234567}"
      SEED_SUPERVISOR_PHONE: "${SEED_SUPERVISOR_PHONE:-+15557654321}"
    networks:
      - app_net
      - data_net
  sms-gateway:
    image: notifyops/sms-gateway:1.0
    ports:
      - "8099:8099"
    environment:
      Gateway__WebhookUrl: "http://10.10.0.12:8080/internal/v1/sms/status"
      Gateway__WebhookSecret: "${SMS_WEBHOOK_SECRET:-lab-webhook-secret}"
      Gateway__DeliveryDelayMs: "600"
    networks:
      - sim_wan
networks:
  app_net: { driver: bridge }
  data_net:
    internal: true
  sim_wan:
    internal: true
```

- `backend` has two networks: `app_net` (shared with DMZ, for the SPA→API flow) and `data_net` (internal only, carries the SQL Server traffic).
- `sms-gateway` is on `sim_wan` (internal‑only) and exposes port `8099` for the inbox UI. Its `WebhookUrl` points at `10.10.0.12` (the backend's internal IP).
- Neither container publishes to the host beyond what's listed; the only host‑exposed port is `8099` on `sms-gateway-vm` (and `80` on `dmz-vm`, if you uncomment the port mapping).

### 7.3 `sms-gateway-vm\docker-compose.yml` (runs only the SMS gateway)

```yaml
version: "3.8"
services:
  sms-gateway:
    image: notifyops/sms-gateway:1.0
    ports:
      - "8099:8099"
    environment:
      Gateway__WebhookUrl: "http://10.10.0.12:8080/internal/v1/sms/status"
      Gateway__WebhookSecret: "${SMS_WEBHOOK_SECRET:-lab-webhook-secret}"
      Gateway__DeliveryDelayMs: "600"
    networks:
      - sim_wan
networks:
  sim_wan:
    internal: true
```

- This VM runs **only** the SMS gateway. It does not expose the backend or DMZ.
- Its `WebhookUrl` is configured to reach the backend at `10.10.0.12`.

### 7.4 Starting the services

From the **host** PowerShell, into each VM's directory:

```powershell
# On dmz-vm:
cd D:\projects\.netbackoffice\dmz-vm
docker compose up -d          # starts dmz + backend (no SQL locally; backend talks 10.10.0.14)

# On backend-vm:
cd D:\projects\.netbackoffice\backend-vm
docker compose up -d          # starts backend + sms‑gateway

# On sms-gateway-vm:
cd D:\projects\.netbackoffice\sms-gateway-vm
docker compose up -d          # starts only sms‑gateway (listening on 8099)
```

**Important**: Each VM's `docker compose up` uses the Docker daemon inside that VM — there is no cross‑VM Docker orchestration. Service discovery works via the static IPs configured in the environment blocks, not via container names.

### 7.5 Verifying the stack

```powershell
# From the host, check each VM's containers:
ssh dmz-vm "docker compose ps"          # should show dmz + backend
ssh backend-vm "docker compose ps"      # should show backend + sms-gateway
ssh sms-gateway-vm "docker compose ps"  # should show sms-gateway only

# Test the web UI:
#   Open http://127.0.0.1/  → DMZ SPA (port 80 forwarded from dmz-vm via NAT: 127.0.0.1:80 → guest 80)
#   Open http://127.0.0.1:8099/  → SMS inbox (port 8099 forwarded from sms-gateway-vm)
```

The NAT port forwards (already configured on each clone in **§5**) map:
- `127.0.0.1:80` → `dmz-vm` guest port `80`
- `127.0.0.1:8080` → `backend-vm` guest port `8080` (useful for API testing from the host)
- `127.0.0.1:8099` → `sms-gateway-vm` guest port `8099`
- `127.0.0.1:2223` → `dmz-vm` SSH, etc.

### 7.6 Stopping the stack

```powershell
docker compose down -v    # in each VM's directory
```

`-v` removes the anonymous volumes (especially important for `db-sim-vm` where the MSSQL data lives).

---

## 8. Full topology diagram (post‑setup)

```
+----------------------+         +----------------------+         +----------------------+
|   dmz-vm (10.10.0.11) |   NAT   |   backend-vm (10.10.0.12) |   Internal Net(my-internal-net)   |
|  dmz_net (bridge)    |         |  app_net + data_net   |         +----------+-----------+
|  +----------------+  |         |  +--------+          |                 |
|  |   dmz (nginx)  |  |         |  |  backend |  HTTP 80   |                 |
|  +----------------+  |         |  +--------+          |                 |
|  \      ↑ API      /  |         |  \      ↑ SQL      /  |                 |
|   \               /   |         |    \             /   |                 |
|    \             /    |         |     \           /    |                 |
|     \           /     |         |      \         /     |                 |
|      \         /      |         |       \       /      |                 |
|       \       /       |         |        \     /       |                 |
|        \     /        |         |         \   /        |                 |
|         \   /         |         |          \ /         |                 |
|          \ /          |         |   sim_wan   X         |                 |
|   +--------+----------+         |   +---------+  +---------+       |
|   | sms-gateway-vm    |         |   | sms-gw  |  | backend |       |
|   |   sim_wan (int.)  |         |   | 8099    |  | 8080    |       |
|   +-------------------+         |   +---------+  +---------+       |
+----------------------+         +----------------------+
        ^                              ^
        | 10.10.0.13                 | 10.10.0.14
        |                          |
     sms-gateway-vm           db-sim-vm
   (10.10.0.13)               (10.10.0.14)
```

- **`dmz-vm`** runs nginx + static React SPA; it proxies `/web/*` and `/mobile/*` to the backend at `10.10.0.12`.
- **`backend-vm`** runs the .NET API + the SMS‑gateway simulator; it talks SQL at `10.10.0.14` and the gateway at `10.10.0.13`.
- **`sms-gateway-vm`** runs only the gateway; it receives inbound SMS‑simulation POSTs on `:8099` and posts signed receipts to `POST /internal/v1/sms/status` (internal‑only path, not exposed to the host).
- **`db-sim-vm`** is the local SQL Server stand‑in; it is reachable **only** from `backend-vm` (the `data_net` is `internal: true` in the compose file, and the backend’s `ConnectionStrings__SqlServer` points at `10.10.0.14`). No other VM can reach it.

---

## 9. Common gotchas & troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| `docker compose up -d` fails with `unable to get image` | The VM's Docker daemon can't see the host's Docker Desktop (npipe) | Build the images inside the VM first (`docker compose build`), then `up -d`. Never rely on the host's daemon from inside a VM. |
| `ssh dmz-vm` hangs at “System is booting up. Unprivileged users are not permitted to log in yet.” | The VM is still waiting for `netplan` to bring `enp0s8` online (dhcp stall) | Run the bootstrap script (`lab/vm/bootstrap-vm.sh`) which writes a static config on `enp0s8` and disables DHCP. |
| `netplan apply` fails with “Cannot find device enp0s8” | The interface name differs inside the clone (might be `enx0...` or `eth1`) | Run `ip -br addr` on the clone; if `enp0s8` isn't listed, substitute the actual name in `/etc/netplan/60-internal.yaml`. |
| Cross‑VM ping works but Docker containers can't resolve each other by name | Each VM has its own Docker bridge; container names (`dmz`, `backend`) are not shared across hosts | Reference services by their static internal IP (`10.10.0.14`, `10.10.0.13`, `10.10.0.12`) in the environment blocks — which the compose files already do. |
| `docker compose up -d` leaves the backend in a crash‑loop | `EnsureCreated()` expects a reachable SQL Server; with the compose files pointing at `10.10.0.14` the backend should start, but if you run `up` on a VM that doesn't have `db-sim-vm` reachable, it will loop | Verify `db-sim-vm` is running and `10.10.0.14` is reachable: `ssh db-sim-vm "ip -br addr show enp0s8"`. |
| `df -h /` shows < 1 GB free after a while | Docker images and container layers accumulate; linked clones share the base disk but each VM's write layer grows | Periodically run `docker builder prune -af` and `sudo apt clean` inside each VM. |
| Host key changes every reboot | Linked clones inherit the parent's host keys; `rm -f /etc/machine-id` + `systemd-machine-id-setup` + `ssh-keygen -A` (run in §5.1) fixes this. | Run the identity‑reset script (`lab/vm/reset-identity.sh`) on each clone after cloning. |

---

## 10. Quick‑start checklist (run once, after §2‑§5)

| ✅ | Item |
|---|---|
| ☐ | Base VM `lab2` powered‑off with Docker installed ( §2‑§3 ) |
| ☐ | Snapshot `golden` taken ( §4.1 ) |
| ☐ | Three linked clones created (`dmz-vm`, `backend-vm`, `sms-gateway-vm`) ( §4.2 ) |
| ☐ | `db-sim-vm` cloned from `backend-vm` snapshot (optional, §5.5) |
| ☐ | Adapter 2 → Internal Network `my-internal-net` on all four VMs ( §5 ) |
| ☐ | Identity reset + passwordless sudo on each clone ( §5.1‑§5.2 ) |
| ☐ | Static IPs configured (`10.10.0.11`‑`.14`) and verified via `ip -br addr` ( §5.3 ) |
| ☐ | Cross‑VM ping works in all 12 directions ( §5.4 ) |
| ☐ | Host SSH key `id_notifyops` generated and added to `authorized_keys` on all VMs ( §6 ) |
| ☐ | SSH config added (`~/.ssh/config`) so `ssh dmz-vm` works ( §6.3 ) |
| ☐ | Per‑VM compose files placed (`dmz-vm/`, `backend-vm/`, `sms-gateway-vm/`) ( §7 ) |
| ☐ | `docker compose up -d` run on each VM (start with `dmz-vm` only, then `backend-vm`, then `sms-gateway-vm`) ( §7.4 ) |
| ☐ | Verify: `ssh dmz-vm "curl -s http://localhost/"` returns the SPA HTML; `curl -s http://127.0.0.1:8099/` returns the SMS inbox JSON. |

Once the checklist is complete you have a fully functional **local production‑topology simulation** that mirrors the constraints documented in `ARCHITECTURE.md`: SSH limited to `dmz-vm`+`backend-vm` via bastion/JIT, HTTP internal‑only, TLS retained for SQL, linked clones under 16 GB total, and no internet inside the VMs.

---

## 11. References inside `ARCHITECTURE.md`

| Section | What it references |
|---|---|
| **§7.3** | Lab deployment and network zones – the Mermaid diagram and VM role table |
| **§8.6** | External workstation access – the SSH mapping table (host ports 2222‑2225 → VM ports 22) |
| **§17.2.9** | Ownership + bootstrap access – `db-vm`/`sms-vm` are consumed services; this doc sets up `db-sim-vm` only |
| **§12.4** | SMS gateway simulator contract – the lab gateway contract and webhook URLs |
| **Appendix** | The `lab/` directory contains the Dockerfiles, compose files, and `README.md` used by the lab walkthrough |

--- 

*End of VM‑SETUP.md*