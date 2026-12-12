.PHONY: audio test dev-api dev-web up down publish deploy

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
	rsync -avz --delete content/audio/ root@$(HOST):/opt/app/data/content/audio/
	rsync -avz content/puzzles.json root@$(HOST):/opt/app/data/content/puzzles.json

# Usage: make deploy HOST=gravir-glyph.audiet.dev
deploy:
	@test -n "$(HOST)" || (echo "Set HOST=<ip-or-domain>" >&2; exit 1)
	ssh root@$(HOST) 'cd /opt/app/src && git pull && docker compose --env-file /opt/app/.env up -d --build'
