-- Cria o convite do PRIMEIRO admin (usado por `make admin-create`). Variáveis psql: email, token_hash.
-- Só funciona se ainda não existir nenhum admin e se o email estiver livre (jogador ou staff).
-- Devolve uma linha com 'criado' quando o convite foi criado; nada quando foi recusado.
BEGIN;

-- Só um link de configuração de cada vez: os anteriores, criados no servidor e ainda pendentes, são revogados.
UPDATE staff_invitations
SET status = 'revoked', revoked_at = now()
WHERE role = 'admin' AND status = 'pending' AND invited_by IS NULL
  AND NOT EXISTS (SELECT 1 FROM staff_users WHERE role = 'admin');

INSERT INTO staff_invitations (id, token_hash, email, role, club_id, invited_by, expires_at)
SELECT gen_random_uuid(), :'token_hash', lower(:'email'), 'admin', NULL, NULL, now() + interval '1 hour'
WHERE NOT EXISTS (SELECT 1 FROM staff_users WHERE role = 'admin')
  AND NOT EXISTS (SELECT 1 FROM email_registry WHERE email = lower(:'email'))
RETURNING 'criado' AS resultado;

COMMIT;
