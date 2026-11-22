-- Reposição de EMERGÊNCIA do MFA de uma conta de staff (usado por `make staff-reset-mfa`). Variável psql: email.
-- Apaga os métodos de MFA e os códigos de recuperação, termina TODAS as sessões e desbloqueia a conta.
-- No próximo login a pessoa entra com a palavra-passe e tem de registar o MFA de novo.
-- Devolve uma linha com 'reposto' se a conta existe; nada se não existir.
BEGIN;

CREATE TEMP TABLE _alvo ON COMMIT DROP AS
SELECT id FROM staff_users WHERE email = lower(:'email');

DELETE FROM staff_mfa_methods    WHERE staff_id IN (SELECT id FROM _alvo);
DELETE FROM staff_recovery_codes WHERE staff_id IN (SELECT id FROM _alvo);

UPDATE staff_sessions SET ended_at = now(), ended_reason = 'revoked'
WHERE staff_id IN (SELECT id FROM _alvo) AND ended_at IS NULL;

UPDATE staff_users SET failed_login_count = 0, locked_until = NULL, updated_at = now()
WHERE id IN (SELECT id FROM _alvo);

-- Auditoria (append-only): fica registado que o MFA desta conta foi reposto por comando no servidor.
INSERT INTO staff_audit_log (at, actor_id, actor_role, club_id, action, target_type, target_id, after_data)
SELECT now(), NULL, 'system', u.club_id, 'staff.mfa_reset', 'staff_user', u.id::text, '{"via":"cli"}'::jsonb
FROM staff_users u WHERE u.id IN (SELECT id FROM _alvo);

SELECT 'reposto' AS resultado FROM _alvo;

COMMIT;
