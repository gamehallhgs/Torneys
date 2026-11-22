#!/usr/bin/env bash
# Cria o link de configuração (válido 1 hora) do PRIMEIRO admin. Uso:  make admin-create EMAIL=eu@exemplo.pt
# Só funciona se ainda não existir nenhum admin. O token só aparece aqui: na base de dados fica apenas o hash.
set -euo pipefail

EMAIL="${1:-}"
if [[ ! "$EMAIL" =~ ^[^[:space:]@]+@[^[:space:]@]+\.[^[:space:]@]+$ ]]; then
  echo "Uso: make admin-create EMAIL=eu@exemplo.pt" >&2
  exit 1
fi

TOKEN="$(openssl rand -base64 32 | tr '+/' '-_' | tr -d '=\n')"
# Mesmo cálculo que Hashing.Sha256Hex na API: SHA-256 (hexadecimal, minúsculas) do texto do token.
HASH="$(printf '%s' "$TOKEN" | openssl dgst -sha256 -hex | awk '{print $NF}')"

RESULT="$(docker compose exec -T postgres psql -U gamehall -d gamehall -v ON_ERROR_STOP=1 -tA \
  -v email="$EMAIL" -v token_hash="$HASH" < backend/seed/admin_create.sql | grep -x 'criado' || true)"

if [[ "$RESULT" != "criado" ]]; then
  echo "Recusado: já existe um admin, ou este email já está em uso (jogador ou staff)." >&2
  exit 1
fi

BASE="${ADMIN_PANEL_URL:-https://gestao.gamehall.pt}"
echo "Convite do primeiro admin criado (válido 1 hora)."
echo "Link: ${BASE}/convite#${TOKEN}"
echo "(O painel e a aceitação do convite chegam nos passos 10b e 11: até lá o link ainda não abre nada.)"
