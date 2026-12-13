.PHONY: audio test dev-api dev-web up down publish deploy

SSH_KEY ?= $(HOME)/.ssh/github_ed25519
SSH_CMD = ssh -i $(SSH_KEY) -o IdentitiesOnly=yes

audio:
	./scripts/gen-audio.sh

test:
	dotnet test api.tests/gravir-glyph.api.tests.csproj --verbosity minimal
	cd web && npm test && npm run build

dev-api:
	ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5080 dotnet run --project api/gravir-glyph.api.csproj --no-launch-profile

dev-web:
	cd web && npm run dev

up:
	DOMAIN=:80 HTTP_PORT=8088 HTTPS_PORT=8443 docker compose up -d --build

down:
	docker compose down

# Usage: make publish HOST=gravir-glyph.audiet.dev
publish:
	@test -n "$(HOST)" || (echo "Set HOST=<ip-or-domain>" >&2; exit 1)
	rsync -avz -e "$(SSH_CMD)" --delete content/audio/ root@$(HOST):/opt/app/data/content/audio/
	$(SSH_CMD) root@$(HOST) 'cd /opt/app/src && docker compose --env-file /opt/app/.env run --rm -T api import -' < content/puzzles.json

# Usage: make deploy HOST=gravir-glyph.audiet.dev
deploy:
	@test -n "$(HOST)" || (echo "Set HOST=<ip-or-domain>" >&2; exit 1)
	$(SSH_CMD) root@$(HOST) 'cd /opt/app/src && git pull && docker compose --env-file /opt/app/.env up -d --build'
