# Deployment Guide: Docker Compose, Router DHCP, NetBird & Reverse Proxy

This runbook deploys the **Phase 1 Docker Compose stack** (`postgres`, `netmon-server`, `caddy`, `netbird`) on a Linux server or container host. All IP addresses and domains below use RFC 5737 / RFC 2606 documentation placeholders—replace them with your own environment values in `.env` (never commit `.env` or private infrastructure docs to Git).

## 1. Host Prerequisites

Recommended specs:
- **OS:** Ubuntu 24.04 LTS or Debian 12 (bare metal, VM, or unprivileged LXC container)
- **CPU / RAM / Disk:** 2 vCPU, 1–2 GB RAM, 16 GB SSD
- **Network:** Static IP on your LAN (example: `192.0.2.10/24`, Gateway `192.0.2.1`)
- **Container / TUN support:** If deploying inside an LXC container, enable `nesting=1`, `keyctl=1`, and pass through `/dev/net/tun` for the NetBird container.

## 2. Free Port 53 on the Host

`systemd-resolved` often binds `127.0.0.53:53`. Disable the stub listener so `netmon-server` can bind `:53`:

```bash
sudo sed -i 's/^#*DNSStubListener=.*/DNSStubListener=no/' /etc/systemd/resolved.conf
sudo systemctl restart systemd-resolved
sudo ln -sf /run/systemd/resolve/resolv.conf /etc/resolv.conf
```

Verify nothing is bound to port 53:

```bash
sudo ss -tulpn | grep ':53 ' || echo "Port 53 is free"
```

## 3. Install Docker & Deploy NetworkMonitor

```bash
curl -fsSL https://get.docker.com | sh
git clone https://github.com/msolimanacc/NetworkMonitor.git
cd NetworkMonitor
cp .env.example .env
nano .env   # Set strong passwords, JWT secret (32+ chars), LAN/domain values, and NetBird setup key
docker compose pull && docker compose up -d
```

`docker-compose.yml` pulls the pre-built multi-arch (`linux/amd64`, `linux/arm64`) image from `ghcr.io/msolimanacc/networkmonitor-server:latest` (automatically published on every push or merge to `master`). To pin a specific version, set `NETMON_SERVER_IMAGE=ghcr.io/msolimanacc/networkmonitor-server:<tag>` in `.env`. If the GHCR package visibility is set to **Private**, authenticate once with `echo "$GHCR_TOKEN" | docker login ghcr.io -u <github-user> --password-stdin`.

Verify health:

```bash
docker compose ps
# Export Caddy's local root CA on first run:
curl -s --cacert /var/lib/docker/volumes/networkmonitor_caddy_data/_data/caddy/pki/authorities/local/root.crt https://<SERVER_LAN_IP>/api/v1/health
```

> **Security Note (`network_mode: host` & Firewall):** `netmon-server`, `caddy`, and `netbird` intentionally use `network_mode: host` so DNS receives real client IPs (LAN and `100.x.y.z` NetBird). Always restrict inbound UDP/TCP `:53` and `:80`/`:443` with a host firewall (`nftables`/`ufw`) to your trusted LAN (`<LAN_CIDR>`) and NetBird (`100.64.0.0/10`) subnets only—never expose `:53` to the public Internet.

## 4. Configure Your Router DHCP

1. Open your router's admin interface (`http://<ROUTER_GATEWAY_IP>`).
2. Navigate to **LAN / DHCP Server Settings**.
3. Set **Primary DNS** to your NetworkMonitor server static IP (example: `192.0.2.10`).
4. Leave **Secondary DNS** **blank** (if left as `8.8.8.8` or `1.1.1.1`, devices will bypass default-deny).
5. Save, then reconnect Wi-Fi/DHCP on LAN devices (or wait for DHCP lease renewal).

## 5. Configure Self-Hosted NetBird (Optional Remote Access)

1. Open your NetBird Admin UI.
2. Find the newly enrolled server peer (example hostname: `netmon-server`, IP `100.x.y.z`).
3. Go to **DNS → Nameservers → Add Nameserver Group**:
   - Name: `NetworkMonitor Default-Deny`
   - Nameserver IP: `<SERVER_NETBIRD_IP>` (`100.x.y.z`), Port `53`
   - Distribution Groups: Select your client/server groups
   - Match Domains: **All domains** (primary resolver)
4. *(Optional)* Create a **NetBird Personal Access Token (PAT)** and enter `NetBird API URL` + `Token` in NetworkMonitor **Settings** so peer names, IPs, and online status auto-sync every 60 seconds.
5. **Anti-Lockout:** Add your NetBird management hostname to **Protected Domains** in NetworkMonitor **Settings** (also set `NETMON_PROTECTED_DOMAINS` in `.env`) so your mesh tunnel never loses DNS resolution.

## 6. Caddy HTTPS & Security Headers

- By default, `deploy/caddy/Caddyfile` serves **HTTPS with `tls internal`**, redirects `:80` → HTTPS, and sets `X-Content-Type-Options`, `X-Frame-Options: DENY`, `Referrer-Policy`, `Permissions-Policy`, and `HSTS`. Export Caddy's local root CA (`/data/caddy/pki/authorities/local/root.crt`) and trust it on client devices.
- If you own a domain pointing to your server or NetBird IP, uncomment the Let's Encrypt block in `deploy/caddy/Caddyfile` for publicly trusted TLS certificates (required for iOS/iPadOS ATS over NetBird `100.64.0.0/10`).
- Plain HTTP on `:80` is **not** recommended on LAN Wi-Fi because passwords, session cookies, and tokens would travel in cleartext outside the NetBird WireGuard tunnel.

## 6a. Using an External Reverse Proxy (TLS Termination)

If an external reverse proxy (such as Nginx Proxy Manager, Traefik, or HAProxy) terminates TLS for `https://netmon.example.com/` and forwards to the NetworkMonitor host (`192.0.2.10:8080`), configure both sides as follows:

1. **Reverse Proxy settings:**
   - **Domain Name:** `netmon.example.com`
   - **Upstream Scheme:** `http`
   - **Upstream Host / IP:** `<SERVER_LAN_IP>`
   - **Upstream Port:** `8080`
   - **WebSockets Support:** **ON** *(required for `/ws/events` live feed and CLI remote commands)*
   - **Asset Caching:** **OFF**
   - **SSL:** Enable Force SSL / HTTPS

2. **Required `.env` settings:**
   ```env
   ALLOWED_HOSTS=localhost;127.0.0.1;192.0.2.10;netmon.example.com
   ASPNETCORE_URLS=http://0.0.0.0:8080
   # Tighten to your exact reverse proxy LAN IP and clear REVERSE_PROXY_KNOWN_NETWORKS:
   REVERSE_PROXY_KNOWN_PROXIES=<REVERSE_PROXY_IP>
   REVERSE_PROXY_KNOWN_NETWORKS=
   REVERSE_PROXY_FORWARD_LIMIT=1
   NETMON_SITE_ADDRESS=192.0.2.10
   NETMON_DEFAULT_SNI=192.0.2.10
   AUTH_REQUIRE_HTTPS_COOKIE=true
   SERVER_PUBLIC_URL=https://netmon.example.com
   DNS_PUBLIC_ADDRESS=192.0.2.10
   NETMON_PROTECTED_DOMAINS=netmon.example.com
   ```
   Then pull/recreate the stack: `docker compose up -d`.

   *(Note: `PolicyCacheService` automatically protects the hostname from `SERVER_PUBLIC_URL`, preventing default-deny DNS lockout even on an existing database where `ProtectedDomains` is still empty.)*

3. **Firewall port `:8080` on the NetworkMonitor host:**
   Because `netmon-server` listens on `0.0.0.0:8080` in `network_mode: host`, restrict inbound TCP `:8080` strictly to your reverse proxy IP:
   ```bash
   sudo ufw allow from <REVERSE_PROXY_IP> to any port 8080 proto tcp
   ```

## 7. Smoke Test Checklist

1. Open `https://<SERVER_LAN_IP>` (trusting Caddy's exported root CA) or `https://<YOUR_DOMAIN>` and sign in as Admin.
2. From a LAN device, run `nslookup example.com` → should return `0.0.0.0` (blocked by default).
3. In the NetworkMonitor Dashboard live feed, click **Allow** on `example.com`.
4. Run `nslookup example.com` again → should resolve to a real IP within 5 seconds.
5. Visit `/SetupKeys`, create a key for a Linux server, and copy the generated `netmon-cli up` command.
