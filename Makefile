# Atalhos para Linux/macOS. No Windows usa:  .\scripts\dev.ps1 <comando>
.PHONY: help setup up down logs reset test test-integration api-logs seed seed-remove pay-sim invite-sim team-sim voting-sim fix-genders admin-create staff-reset-mfa admin-min-methods web-lint web-test web-build web-install web-types

help:
	@echo "make setup  - cria o ficheiro .env a partir de .env.example (se não existir)"
	@echo "make up     - arranca API, PostgreSQL e MailHog (docker compose)"
	@echo "make down   - pára tudo (mantém os dados)"
	@echo "make reset  - pára tudo E APAGA a base de dados"
	@echo "make logs   - mostra os logs da API"
	@echo "make admin-create EMAIL=eu@exemplo.pt - cria o link (1 h) do PRIMEIRO admin; só funciona se ainda não existir nenhum"
	@echo "make staff-reset-mfa EMAIL=pessoa@exemplo.pt - EMERGÊNCIA: repõe o MFA de uma conta de staff (termina as sessões)"
	@echo "make admin-min-methods N=2 - métodos de MFA que cada admin precisa para entrar (1 = só TOTP; 2 = passkey + TOTP)"
	@echo "make web-lint | web-test | web-build - verificações do painel (React) numa imagem Node; não precisas de Node instalado"
	@echo "make web-install - reinstala as dependências do painel (depois de alterar o package.json) e reinicia-o"
	@echo "make web-types   - gera web-admin/src/api/schema.d.ts a partir do OpenAPI da API (a API tem de estar a correr)"
	@echo "make seed        - cria torneios de DEMONSTRAÇÃO (marcados is_demo)"
	@echo "make voting-sim  - testa a votação com a tua conta (ver backend/seed/dev_voting.sql)"
	@echo "make seed-remove - apaga SÓ os dados de demonstração"
	@echo "make pay-sim TEAM=\"Nome\" - (testes) paga por todos os jogadores de uma equipa com vaga reservada (confirma-a)"
	@echo "make team-sim ACTION=ready|expire|release|full|status TEAM=\"Nome\" TORNEIO=\"parte do nome\" - (testes) preparar, expirar reserva, libertar vaga, encher torneio"
	@echo "make team-sim ACTION=fill TEAM=\"Nome\" [TO=max] - (testes) junta jogadores falsos à equipa até ao mínimo (ou máximo) e prepara-os"
	@echo "make team-sim ACTION=fill-all TORNEIO=\"parte do nome\" [ESTADO=formacao|fila|a_pagar|confirmada] - (testes) cria as equipas que faltam, completas"
	@echo "make invite-sim TEAM=\"Nome\" TORNEIO=\"parte do nome\" EMAIL=a@b.pt - (testes) a equipa convida essa conta"
	@echo "make test   - corre os testes do backend (usa a imagem .NET, não precisas do SDK). Os de integração aparecem como skipped."
	@echo "make test-integration - corre também os testes de integração com um PostgreSQL de verdade (precisa do Docker a correr)"

setup:
	@test -f .env || (cp .env.example .env && echo ".env criado")

up: setup
	docker compose up --build -d
	@echo "API:     http://localhost:8080/health"
	@echo "MailHog: http://localhost:8025"

down:
	docker compose down

reset:
	docker compose down -v

logs:
	docker compose logs -f api

test:
	docker run --rm -v "$(CURDIR)/backend":/src -w /src mcr.microsoft.com/dotnet/sdk:10.0 dotnet test

test-integration:
	-docker network create gh-test >/dev/null 2>&1
	-docker rm -f gh-test-pg >/dev/null 2>&1
	docker run -d --rm --name gh-test-pg --network gh-test -e POSTGRES_PASSWORD=test postgres:16 >/dev/null
	@until docker exec gh-test-pg pg_isready -U postgres >/dev/null 2>&1; do sleep 1; done
	docker run --rm --network gh-test -e GAMEHALL_TEST_PG="Host=gh-test-pg;Username=postgres;Password=test;Database=postgres" \
	  -v "$(CURDIR)/backend":/src -w /src mcr.microsoft.com/dotnet/sdk:10.0 dotnet test tests/GameHall.Api.IntegrationTests; \
	  status=$$?; docker rm -f gh-test-pg >/dev/null 2>&1; exit $$status

seed:
	docker compose exec -T postgres psql -U gamehall -d gamehall -v ON_ERROR_STOP=1 < backend/seed/demo_tournaments.sql
	docker compose exec -T postgres psql -U gamehall -d gamehall -v ON_ERROR_STOP=1 < backend/seed/demo_voting.sql

seed-remove:
	docker compose exec -T postgres psql -U gamehall -d gamehall -v ON_ERROR_STOP=1 < backend/seed/remove_demo.sql

pay-sim:
	@test -n "$(TEAM)" || (echo 'Uso: make pay-sim TEAM="Nome da equipa"' && exit 1)
	docker compose exec -T postgres psql -U gamehall -d gamehall -v ON_ERROR_STOP=1 -v team="$(TEAM)" < backend/seed/dev_mark_paid.sql

team-sim:
	@test -n "$(ACTION)" || (echo 'Uso: make team-sim ACTION=ready|expire|release|full|status TEAM="Nome" TORNEIO="parte do nome"' && exit 1)
	docker compose exec -T postgres psql -U gamehall -d gamehall -v ON_ERROR_STOP=1 -v action="$(ACTION)" -v team="$(TEAM)" -v tournament="$(TORNEIO)" -v estado="$(ESTADO)" -v to="$(TO)" < backend/seed/dev_team_sim.sql

fix-genders:
	docker compose exec -T postgres psql -U gamehall -d gamehall -v ON_ERROR_STOP=1 < backend/seed/fix_genders_until_2026_10_29.sql

voting-sim:
	@test -n "$(EMAIL)" || (echo 'Uso: make voting-sim ACTION=verified|recent|participant|reset EMAIL=eu@exemplo.pt' && exit 1)
	docker compose exec -T postgres psql -U gamehall -d gamehall -v ON_ERROR_STOP=1 -v action="$(or $(ACTION),verified)" -v email="$(EMAIL)" < backend/seed/dev_voting.sql

invite-sim:
	@test -n "$(TEAM)" -a -n "$(EMAIL)" || (echo 'Uso: make invite-sim TEAM="Nome da equipa" TORNEIO="parte do nome do torneio" EMAIL=eu@exemplo.pt' && exit 1)
	docker compose exec -T postgres psql -U gamehall -d gamehall -v ON_ERROR_STOP=1 -v team="$(TEAM)" -v email="$(EMAIL)" -v tournament="$(TORNEIO)" < backend/seed/dev_invite.sql

admin-create:
	@test -n "$(EMAIL)" || (echo 'Uso: make admin-create EMAIL=eu@exemplo.pt' && exit 1)
	./scripts/admin-create.sh "$(EMAIL)"

staff-reset-mfa:
	@test -n "$(EMAIL)" || (echo 'Uso: make staff-reset-mfa EMAIL=pessoa@exemplo.pt' && exit 1)
	./scripts/staff-reset-mfa.sh "$(EMAIL)"

admin-min-methods:
	@case "$(N)" in 1|2) ;; *) echo 'Uso: make admin-min-methods N=1   ou   N=2'; exit 1;; esac
	docker compose exec -T postgres psql -U gamehall -d gamehall -v ON_ERROR_STOP=1 \
	  -c "UPDATE platform_settings SET value = '$(N)' WHERE key = 'staff_admin_min_methods'"
	@echo "Feito. Vale em até 30 s (a API guarda as definições em cache)."

# --- Painel web (web-admin/). As verificações correm numa imagem Node descartável, com as dependências num volume à parte.
WEB_RUN = docker run --rm -v "$(CURDIR)/web-admin":/app -v gh-web-check-node-modules:/app/node_modules -w /app node:22-alpine

web-lint:
	$(WEB_RUN) sh -c "npm ci --no-audit --no-fund && npm run lint"

web-test:
	$(WEB_RUN) sh -c "npm ci --no-audit --no-fund && npm test"

web-build:
	$(WEB_RUN) sh -c "npm ci --no-audit --no-fund && npx tsc -b && npx vite build --outDir /tmp/dist --emptyOutDir"

web-install:
	docker compose exec -T web npm ci
	docker compose restart web

web-types:
	docker compose exec -T --user "$$(id -u):$$(id -g)" -e OPENAPI_URL=http://api:8080/openapi/v1.json web npm run types
	@echo "Gerado: web-admin/src/api/schema.d.ts"
