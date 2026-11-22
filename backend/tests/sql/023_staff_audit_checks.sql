-- Verificações da migração 023 (fase 10d) em PostgreSQL, sem .NET. Numa base NOVA com as migrações 001..023:
--   psql -d <base> -f 023_staff_audit_checks.sql      (cria dados de teste: não uses numa base com dados reais)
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
INSERT INTO staff_users (id, role, email, display_name, password_hash)
VALUES ('00000000-0000-0000-0000-00000000b001', 'admin', 'a@a.pt', 'A', 'h');

-- escrever é permitido (com autor, e como «sistema» sem autor)
SELECT pg_temp.expect_ok($q$INSERT INTO staff_audit_log (at, actor_id, actor_role, club_id, action, target_type, target_id, before_data, after_data)
  VALUES (now(),'00000000-0000-0000-0000-00000000b001','admin','00000000-0000-0000-0000-0000000000c1','clube.suspender','club','x','{"status":"active"}','{"status":"suspended"}')$q$);
SELECT pg_temp.expect_ok($q$INSERT INTO staff_audit_log (at, actor_id, actor_role, action, target_type) VALUES (now(),NULL,'system','staff.mfa_reset','staff_user')$q$);
-- «system» sem autor, e autor sem «system»: coerência
SELECT pg_temp.expect_fail($q$INSERT INTO staff_audit_log (at, actor_id, actor_role, action, target_type) VALUES (now(),'00000000-0000-0000-0000-00000000b001','system','a','b')$q$, '23514', 'ck_staff_audit_actor');
SELECT pg_temp.expect_fail($q$INSERT INTO staff_audit_log (at, actor_id, actor_role, action, target_type) VALUES (now(),NULL,'admin','a','b')$q$, '23514', 'ck_staff_audit_actor');
SELECT pg_temp.expect_fail($q$INSERT INTO staff_audit_log (at, actor_id, actor_role, action, target_type) VALUES (now(),NULL,'system','','b')$q$, '23514');
-- append-only: UPDATE, DELETE e TRUNCATE recusados (restrict_violation = 23001)
SELECT pg_temp.expect_fail($q$UPDATE staff_audit_log SET reason = 'x'$q$, '23001');
SELECT pg_temp.expect_fail($q$DELETE FROM staff_audit_log$q$, '23001');
SELECT pg_temp.expect_fail($q$TRUNCATE staff_audit_log$q$, '23001');
-- o autor e o clube não se podem apagar enquanto houver auditoria deles
SELECT pg_temp.expect_fail($q$DELETE FROM staff_users WHERE id = '00000000-0000-0000-0000-00000000b001'$q$, '23503');
DO $$ BEGIN IF (SELECT count(*) FROM staff_audit_log) <> 2 THEN RAISE EXCEPTION 'FALHA: a auditoria devia ter 2 linhas'; END IF; END $$;

\echo 'Migração 023: todas as verificações passaram.'
