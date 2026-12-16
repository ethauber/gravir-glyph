# gravir-glyph

Daily Franglais listening puzzle live at **https://gravir-glyph.audiet.dev**.
Stack: C# (`.NET 10`) minimal API + Vite/React/TypeScript + Caddy TLS + Postgres 17 on one Hetzner Cloud VPS.

---

## 1. Local dev & tests

```bash
# Run all tests (C# xUnit + TS Vitest + Vite production build)
# Note: Postgres 17 Testcontainers test skips locally if Docker is off; set REQUIRE_DOCKER_TESTS=1 to require it.
make test

# Run full stack locally in Docker Compose (http://localhost:8088)
# Auto-generates a gitignored throwaway .env on first run (see .env.example).
make up

# Reset local Docker Postgres volume if an older pre-M2 dev DB exists
docker compose down -v

# Run API (port 5080, serves local content/audio/ + /openapi/v1.json)
make dev-api

# Or run API in local-only Admin mode (unlocks all future generated days, Peek answer, Reset ascent; Development + loopback only)
make dev-admin-api

# In a second terminal, run Vite frontend (port 5173, proxies /api & /audio)
make dev-web

# Regenerate TypeScript API types after changing C# API contracts (with dev-api running)
cd web && npm run gen:api
```

---

## 2. First-time deploy to Hetzner (exact commands used)

Prerequisites:
- Public GitHub repo pushed (`https://github.com/ethauber/gravir-glyph.git`)
- Hetzner Cloud project (`gravir-glyph`) with a Read/Write API token exported in your shell:
  ```bash
  export HCLOUD_TOKEN="paste-read-write-token"
  ```
- An SSH keypair (e.g. `~/.ssh/github_ed25519` + `.pub`)

### Step A — Configure local `infra/terraform.tfvars` (gitignored)

```bash
# Check your current public IPv4 for SSH firewall lock-down
curl -4 ifconfig.me
```

Create `infra/terraform.tfvars`:
```hcl
domain              = "gravir-glyph.audiet.dev"
repo_url            = "https://github.com/ethauber/gravir-glyph.git"
ssh_public_key_path = "~/.ssh/github_ed25519.pub"
ssh_allowed_ips     = ["<YOUR_IP>/32"]
server_type         = "cx23"   # 2 vCPU, 4 GB RAM, x86 ($6.49/mo + $0.60 IPv4)
location            = "fsn1"
```

### Step B — Provision server with Terraform

```bash
terraform -chdir=infra init
terraform -chdir=infra apply
# Note the printed server_ipv4 (e.g. 167.233.118.113)
```

### Step C — Point subdomain DNS (Namecheap)

In Namecheap → `audiet.dev` → **Advanced DNS**, add one record (do **not** touch `@`, `www`, or email):
- `A Record` · Host: `gravir-glyph` · Value: `<server_ipv4>` · TTL: `1 min`

### Step D — Wait for cloud-init, publish starter puzzles, issue TLS cert

```bash
# 1. Generate local gitignored starter audio + content/puzzles.json
./scripts/gen-audio.sh

# 2. Wait for cloud-init to finish installing Docker & building containers
ssh -i ~/.ssh/github_ed25519 -o IdentitiesOnly=yes root@<server_ipv4> \
  "cloud-init status --wait && cd /opt/app/src && docker compose ps"

# 3. Upload private audio clips + puzzles.json to the server
make publish HOST=<server_ipv4>

# 4. If DNS was added after Caddy booted, restart Caddy to fetch TLS cert immediately
ssh -i ~/.ssh/github_ed25519 -o IdentitiesOnly=yes root@<server_ipv4> \
  "cd /opt/app/src && docker compose restart caddy"

# 5. Verify live HTTPS
curl -sf https://gravir-glyph.audiet.dev/api/health
curl -sf https://gravir-glyph.audiet.dev/api/puzzle/today
```

---

## 3. Day-to-day update cheatsheet

### Deploy code changes (API or frontend)
```bash
make test
git push origin main
make deploy HOST=gravir-glyph.audiet.dev
```

### Update or add puzzles & audio
1. Edit `content/source.json` (see `scripts/source.example.json` for schema).
2. Optional: drop your own recordings in `content/recordings/<number>.wav` (overrides macOS `say` TTS).
3. Regenerate `.m4a` clips + `content/puzzles.json` and import into Postgres on Hetzner:
   ```bash
   make audio
   make publish HOST=gravir-glyph.audiet.dev
   ```
   *(Streams `content/puzzles.json` over stdin into `api import -`; puzzles live in UTC+14 are frozen unless `--fix` is passed for `accepted` alternates. Pass `--skip-audio-check` only for local/offline imports without mounted audio.)*

### Update your SSH firewall IP (if your home IP changes)
1. Run `curl -4 ifconfig.me`, update `ssh_allowed_ips` in `infra/terraform.tfvars`.
2. Apply only the firewall change:
   ```bash
   terraform -chdir=infra apply
   ```

### Inspect logs & container status on Hetzner
```bash
ssh -i ~/.ssh/github_ed25519 -o IdentitiesOnly=yes root@gravir-glyph.audiet.dev \
  "cd /opt/app/src && docker compose ps && docker compose logs --tail=50 api caddy"
```

### Tear down server (stops all Hetzner billing)
```bash
terraform -chdir=infra destroy
```
