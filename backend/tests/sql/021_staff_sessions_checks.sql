-- Verificações da migração 021 (fase 10b) em PostgreSQL, sem .NET. Numa base NOVA com as migrações 001..021:
--   psql -d <base> -f 021_staff_sessions_checks.sql      (cria dados de teste: não uses numa base com dados reais)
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

-- sessão válida
SELECT pg_temp.expect_ok($q$INSERT INTO staff_sessions (id, staff_id, token_hash, created_at, last_seen_at) VALUES ('00000000-0000-0000-0000-00000000a001','00000000-0000-0000-0000-00000000b001','t1',now(),now())$q$);
-- token único
SELECT pg_temp.expect_fail($q$INSERT INTO staff_sessions (id, staff_id, token_hash, created_at, last_seen_at) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','t1',now(),now())$q$, '23505', 'ux_staff_sessions_token');
-- estado «active» exige MFA feito, e vice-versa
SELECT pg_temp.expect_fail($q$UPDATE staff_sessions SET state='active' WHERE token_hash='t1'$q$, '23514', 'ck_staff_sessions_state_mfa');
SELECT pg_temp.expect_fail($q$UPDATE staff_sessions SET mfa_verified_at=now() WHERE token_hash='t1'$q$, '23514', 'ck_staff_sessions_state_mfa');
SELECT pg_temp.expect_ok($q$UPDATE staff_sessions SET state='active', mfa_verified_at=now() WHERE token_hash='t1'$q$);
-- terminar exige data e motivo juntos, com motivo válido
SELECT pg_temp.expect_fail($q$UPDATE staff_sessions SET ended_at=now() WHERE token_hash='t1'$q$, '23514', 'ck_staff_sessions_ended');
SELECT pg_temp.expect_fail($q$UPDATE staff_sessions SET ended_at=now(), ended_reason='porque_sim' WHERE token_hash='t1'$q$, '23514');
SELECT pg_temp.expect_ok($q$UPDATE staff_sessions SET ended_at=now(), ended_reason='replaced' WHERE token_hash='t1'$q$);
-- conta com sessões não se apaga (FK RESTRICT)
SELECT pg_temp.expect_fail($q$DELETE FROM staff_users WHERE id='00000000-0000-0000-0000-00000000b001'$q$, '23503');
-- user_agent limitado
SELECT pg_temp.expect_fail($q$INSERT INTO staff_sessions (id, staff_id, token_hash, created_at, last_seen_at, user_agent) VALUES (gen_random_uuid(),'00000000-0000-0000-0000-00000000b001','t2',now(),now(),repeat('x',201))$q$, '23514');
-- definições por defeito
SELECT 1/(CASE WHEN (SELECT count(*) FROM platform_settings WHERE key LIKE 'staff\_%') = 5 THEN 1 ELSE 0 END) AS cinco_definicoes;
SELECT 1/(CASE WHEN (SELECT value FROM platform_settings WHERE key='staff_max_sessions_manager') = '2' THEN 1 ELSE 0 END) AS gestor_2;
SELECT 'TODOS OS TESTES SQL (021) PASSARAM' AS resultado;
