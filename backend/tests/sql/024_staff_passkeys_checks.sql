-- Verificações da migração 024 (fase 10e) em PostgreSQL, sem .NET. Numa base NOVA com as migrações 001..024:
--   psql -d <base> -f 024_staff_passkeys_checks.sql      (cria dados de teste: não uses numa base com dados reais)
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

INSERT INTO staff_users (id, role, email, display_name, password_hash)
VALUES ('00000000-0000-0000-0000-00000000b001', 'admin', 'a@a.pt', 'A', 'h'),
       ('00000000-0000-0000-0000-00000000b002', 'admin', 'b@a.pt', 'B', 'h');
INSERT INTO staff_sessions (id, staff_id, token_hash, created_at, last_seen_at)
VALUES ('00000000-0000-0000-0000-00000000a001', '00000000-0000-0000-0000-00000000b001', 't1', now(), now());

-- passkey: precisa de tudo preenchido e de estar confirmada
SELECT pg_temp.expect_fail($q$INSERT INTO staff_mfa_methods (id, staff_id, kind, created_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','passkey',now())$q$, '23514', 'ck_staff_mfa_passkey');
SELECT pg_temp.expect_fail($q$INSERT INTO staff_mfa_methods (id, staff_id, kind, credential_id, public_key, sign_count, created_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','passkey','\x01'::bytea,'\x02'::bytea,0,now())$q$, '23514', 'ck_staff_mfa_passkey');
SELECT pg_temp.expect_ok($q$INSERT INTO staff_mfa_methods (id, staff_id, kind, label, credential_id, public_key, sign_count, confirmed_at, created_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','passkey','P1','\x0a0b'::bytea,'\x02'::bytea,0,now(),now())$q$);
-- várias passkeys por conta são permitidas; um credential_id nunca se repete (nem entre contas)
SELECT pg_temp.expect_ok($q$INSERT INTO staff_mfa_methods (id, staff_id, kind, label, credential_id, public_key, sign_count, confirmed_at, created_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','passkey','P2','\x0c'::bytea,'\x02'::bytea,0,now(),now())$q$);
SELECT pg_temp.expect_fail($q$INSERT INTO staff_mfa_methods (id, staff_id, kind, label, credential_id, public_key, sign_count, confirmed_at, created_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b002','passkey','P3','\x0a0b'::bytea,'\x02'::bytea,0,now(),now())$q$, '23505', 'ux_staff_mfa_credential');
-- o TOTP continua a ser um só por conta, ao lado das passkeys
SELECT pg_temp.expect_ok($q$INSERT INTO staff_mfa_methods (id, staff_id, kind, secret_enc, confirmed_at, created_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','totp','v1:x',now(),now())$q$);
SELECT pg_temp.expect_fail($q$INSERT INTO staff_mfa_methods (id, staff_id, kind, secret_enc, created_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','totp','v1:y',now())$q$, '23505', 'ux_staff_mfa_one_totp');
-- «tipos distintos» (a regra dos 2 métodos): 2 passkeys + 1 TOTP = 2 tipos
DO $$ BEGIN
  IF (SELECT count(DISTINCT kind) FROM staff_mfa_methods WHERE staff_id = '00000000-0000-0000-0000-00000000b001' AND confirmed_at IS NOT NULL) <> 2 THEN
    RAISE EXCEPTION 'FALHA: devia haver 2 tipos de método'; END IF;
END $$;

-- desafios: tipo válido; apagar a sessão apaga-os
SELECT pg_temp.expect_fail($q$INSERT INTO staff_webauthn_challenges (id, session_id, purpose, options_json, created_at, expires_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000a001','outro','{}',now(),now())$q$, '23514');
SELECT pg_temp.expect_ok($q$INSERT INTO staff_webauthn_challenges (id, session_id, purpose, options_json, created_at, expires_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000a001','register','{}',now(),now() + interval '5 minutes')$q$);
-- gastar o desafio é atómico: só o primeiro pedido o leva
DO $$ DECLARE n int; BEGIN
  UPDATE staff_webauthn_challenges SET used_at = now() WHERE session_id = '00000000-0000-0000-0000-00000000a001' AND purpose = 'register' AND used_at IS NULL AND expires_at > now(); GET DIAGNOSTICS n = ROW_COUNT;
  IF n <> 1 THEN RAISE EXCEPTION 'FALHA: o desafio devia gastar-se à primeira'; END IF;
  UPDATE staff_webauthn_challenges SET used_at = now() WHERE session_id = '00000000-0000-0000-0000-00000000a001' AND purpose = 'register' AND used_at IS NULL AND expires_at > now(); GET DIAGNOSTICS n = ROW_COUNT;
  IF n <> 0 THEN RAISE EXCEPTION 'FALHA: o desafio gastou-se duas vezes'; END IF;
END $$;
DELETE FROM staff_sessions WHERE id = '00000000-0000-0000-0000-00000000a001';
DO $$ BEGIN IF (SELECT count(*) FROM staff_webauthn_challenges) <> 0 THEN RAISE EXCEPTION 'FALHA: os desafios deviam apagar-se com a sessão'; END IF; END $$;

\echo 'Migração 024: todas as verificações passaram.'
