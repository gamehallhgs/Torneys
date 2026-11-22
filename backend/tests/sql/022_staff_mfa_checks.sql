-- Verificações da migração 022 (fase 10c) em PostgreSQL, sem .NET. Numa base NOVA com as migrações 001..022:
--   psql -d <base> -f 022_staff_mfa_checks.sql      (cria dados de teste: não uses numa base com dados reais)
\set ON_ERROR_STOP on
CREATE OR REPLACE FUNCTION pg_temp.expect_fail(p_sql text, p_state text, p_constraint text DEFAULT NULL) RETURNS text LANGUAGE plpgsql AS $$
DECLARE v_state text; v_con text;
BEGIN
  BEGIN EXECUTE p_sql;
  EXCEPTION WHEN OTHERS THEN
    GET STACKED DIAGNOSTICS v_state = RETURNED_SQLSTATE, v_con = CONSTRAINT_NAME;
    IF v_state <> p_state OR (p_constraint IS NOT NULL AND coalesce(v_con,'') <> p_constraint) THEN
      RAISE EXCEPTION 'FALHA: esperava % / % mas deu % / % em: %', p_state, p_constraint, v_state, v_con, p_sql; END IF;
    RETURN 'ok';
  END;
  RAISE EXCEPTION 'FALHA: devia ter falhado: %', p_sql;
END $$;
CREATE OR REPLACE FUNCTION pg_temp.expect_ok(p_sql text) RETURNS text LANGUAGE plpgsql AS $$ BEGIN EXECUTE p_sql; RETURN 'ok'; END $$;

INSERT INTO clubs (id, name) VALUES ('00000000-0000-0000-0000-0000000000c1', 'Clube A');
INSERT INTO staff_users (id, role, club_id, email, display_name, password_hash)
VALUES ('00000000-0000-0000-0000-00000000b001', 'manager', '00000000-0000-0000-0000-0000000000c1', 'g@a.pt', 'G', 'h');
INSERT INTO staff_sessions (id, staff_id, token_hash, created_at, last_seen_at)
VALUES ('00000000-0000-0000-0000-00000000a001', '00000000-0000-0000-0000-00000000b001', 't1', now(), now());

-- TOTP: precisa de segredo cifrado; só um por conta; tipo desconhecido recusado
SELECT pg_temp.expect_fail($q$INSERT INTO staff_mfa_methods (id, staff_id, kind, created_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','totp',now())$q$, '23514', 'ck_staff_mfa_totp_secret');
SELECT pg_temp.expect_fail($q$INSERT INTO staff_mfa_methods (id, staff_id, kind, secret_enc, created_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','sms','x',now())$q$, '23514');
SELECT pg_temp.expect_ok($q$INSERT INTO staff_mfa_methods (id, staff_id, kind, secret_enc, created_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','totp','v1:abc',now())$q$);
SELECT pg_temp.expect_fail($q$INSERT INTO staff_mfa_methods (id, staff_id, kind, secret_enc, created_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','totp','v1:def',now())$q$, '23505', 'ux_staff_mfa_one_totp');

-- código de intervalo: só aceita um passo MAIOR (atómico), como a API faz
UPDATE staff_mfa_methods SET confirmed_at = now(), last_used_step = 100;
DO $$ DECLARE n int; BEGIN
  UPDATE staff_mfa_methods SET last_used_step = 100 WHERE confirmed_at IS NOT NULL AND (last_used_step IS NULL OR last_used_step < 100); GET DIAGNOSTICS n = ROW_COUNT;
  IF n <> 0 THEN RAISE EXCEPTION 'FALHA: o mesmo passo foi aceite duas vezes'; END IF;
  UPDATE staff_mfa_methods SET last_used_step = 101 WHERE confirmed_at IS NOT NULL AND (last_used_step IS NULL OR last_used_step < 101); GET DIAGNOSTICS n = ROW_COUNT;
  IF n <> 1 THEN RAISE EXCEPTION 'FALHA: um passo maior devia ser aceite'; END IF;
END $$;

-- códigos de recuperação: hash único por conta; uso único
SELECT pg_temp.expect_ok($q$INSERT INTO staff_recovery_codes (id, staff_id, code_hash, created_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','h1',now())$q$);
SELECT pg_temp.expect_fail($q$INSERT INTO staff_recovery_codes (id, staff_id, code_hash, created_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','h1',now())$q$, '23505', 'ux_staff_recovery_hash');
DO $$ DECLARE n int; BEGIN
  UPDATE staff_recovery_codes SET used_at = now() WHERE code_hash = 'h1' AND used_at IS NULL; GET DIAGNOSTICS n = ROW_COUNT;
  IF n <> 1 THEN RAISE EXCEPTION 'FALHA: o código devia gastar-se à primeira'; END IF;
  UPDATE staff_recovery_codes SET used_at = now() WHERE code_hash = 'h1' AND used_at IS NULL; GET DIAGNOSTICS n = ROW_COUNT;
  IF n <> 0 THEN RAISE EXCEPTION 'FALHA: o código gastou-se duas vezes'; END IF;
END $$;

-- códigos por email: finalidade válida; apagar a sessão apaga os códigos
SELECT pg_temp.expect_fail($q$INSERT INTO staff_email_codes (id, staff_id, session_id, purpose, code_hash, created_at, expires_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','00000000-0000-0000-0000-00000000a001','outro','h',now(),now())$q$, '23514');
SELECT pg_temp.expect_ok($q$INSERT INTO staff_email_codes (id, staff_id, session_id, purpose, code_hash, created_at, expires_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','00000000-0000-0000-0000-00000000a001','login','h',now(),now() + interval '15 minutes')$q$);
SELECT pg_temp.expect_fail($q$DELETE FROM staff_users WHERE id = '00000000-0000-0000-0000-00000000b001'$q$, '23503');

-- reauth_at existe e as definições novas estão lá
SELECT pg_temp.expect_ok($q$UPDATE staff_sessions SET reauth_at = now()$q$);
DO $$ BEGIN
  IF (SELECT value FROM platform_settings WHERE key = 'staff_reauth_minutes') <> '5' THEN RAISE EXCEPTION 'FALHA: staff_reauth_minutes'; END IF;
  IF (SELECT value FROM platform_settings WHERE key = 'staff_admin_min_methods') <> '1' THEN RAISE EXCEPTION 'FALHA: staff_admin_min_methods'; END IF;
END $$;

\echo 'Migração 022: todas as verificações passaram.'
