#!/usr/bin/env bash
# Reposição de EMERGÊNCIA do MFA de uma conta de staff (perdeu a app e os códigos de recuperação). Uso:
#   make staff-reset-mfa EMAIL=pessoa@exemplo.pt
# Corre no servidor, com acesso à base de dados: é a única forma de saltar o MFA (por isso é um comando de operador,
# não uma rota da API). Termina todas as sessões da conta; ao entrar de novo a pessoa regista o MFA outra vez.
# Antes de o usares, confirma a identidade da pessoa por outro canal (chamada, presencialmente).
# Fica registado na auditoria (staff_audit_log, ação staff.mfa_reset, autor «system»).
set -euo pipefail

EMAIL="${1:-}"
if [[ ! "$EMAIL" =~ ^[^[:space:]@]+@[^[:space:]@]+\.[^[:space:]@]+$ ]]; then
  echo "Uso: make staff-reset-mfa EMAIL=pessoa@exemplo.pt" >&2
  exit 1
fi

RESULT="$(docker compose exec -T postgres psql -U gamehall -d gamehall -v ON_ERROR_STOP=1 -tA \
  -v email="$EMAIL" < backend/seed/staff_reset_mfa.sql | grep -x 'reposto' || true)"

if [[ "$RESULT" != "reposto" ]]; then
  echo "Não existe nenhuma conta de staff com este email." >&2
  exit 1
fi

echo "MFA reposto para ${EMAIL}: sessões terminadas, métodos e códigos de recuperação apagados."
echo "No próximo login a pessoa tem de registar o MFA de novo."
