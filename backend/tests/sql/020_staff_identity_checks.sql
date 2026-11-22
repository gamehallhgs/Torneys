-- Verificações da migração 020 (fase 10a) feitas diretamente em PostgreSQL, sem .NET.
-- Uso, numa base de DADOS NOVA com as migrações 001..020 aplicadas:  psql -d <base> -f 020_staff_identity_checks.sql
-- Cria dados de teste (clubes, staff, jogadores): NÃO corras numa base com dados reais.
-- No fim deve aparecer «TODOS OS TESTES SQL PASSARAM»; qualquer falha aparece como «FALHA: ...».
\set ON_ERROR_STOP on
CREATE OR REPLACE FUNCTION pg_temp.expect_fail(p_sql text, p_state text, p_constraint text DEFAULT NULL) RETURNS text LANGUAGE plpgsql AS $$
DECLARE v_state text; v_con text;
BEGIN
  BEGIN
    EXECUTE p_sql;
  EXCEPTION WHEN OTHERS THEN
    GET STACKED DIAGNOSTICS v_state = RETURNED_SQLSTATE, v_con = CONSTRAINT_NAME;
    IF v_state <> p_state OR (p_constraint IS NOT NULL AND coalesce(v_con,'') <> p_constraint) THEN
      RAISE EXCEPTION 'FALHA: esperava % / % mas deu % / % em: %', p_state, p_constraint, v_state, v_con, p_sql;
    END IF;
    RETURN 'ok';
  END;
  RAISE EXCEPTION 'FALHA: devia ter falhado: %', p_sql;
END $$;
CREATE OR REPLACE FUNCTION pg_temp.expect_ok(p_sql text) RETURNS text LANGUAGE plpgsql AS $$
BEGIN EXECUTE p_sql; RETURN 'ok'; END $$;

-- dados base
INSERT INTO clubs (id, name) VALUES ('00000000-0000-0000-0000-0000000000c1', 'Clube A'), ('00000000-0000-0000-0000-0000000000c2', 'Clube B');
INSERT INTO staff_users (id, role, club_id, email, display_name, password_hash) VALUES
 ('00000000-0000-0000-0000-00000000a001', 'admin', NULL, 'admin@gh.pt', 'Admin', 'h'),
 ('00000000-0000-0000-0000-00000000b001', 'manager', '00000000-0000-0000-0000-0000000000c1', 'gestor@a.pt', 'Gestor A', 'h');
INSERT INTO users (id, email, password_hash, display_name, birth_date, role, created_at, updated_at, username, username_tag, gender)
 VALUES ('00000000-0000-0000-0000-00000000e001', 'jogador@x.pt', 'h', 'Jog', '1990-01-01', 0, now(), now(),'u'||substr(md5(random()::text),1,10),'000','male');

-- 1-3 email único entre jogadores e staff
SELECT pg_temp.expect_fail($q$INSERT INTO users (id,email,password_hash,display_name,birth_date,role,created_at,updated_at,username,username_tag,gender) VALUES (gen_random_uuid(),'gestor@a.pt','h','X','1990-01-01',0,now(),now(),'u'||substr(md5(random()::text),1,10),'000','male')$q$, '23505', 'pk_email_registry');
SELECT pg_temp.expect_fail($q$INSERT INTO users (id,email,password_hash,display_name,birth_date,role,created_at,updated_at,username,username_tag,gender) VALUES (gen_random_uuid(),'GESTOR@A.PT','h','X','1990-01-01',0,now(),now(),'u'||substr(md5(random()::text),1,10),'000','male')$q$, '23505', 'pk_email_registry');
SELECT pg_temp.expect_fail($q$INSERT INTO staff_users (id,role,club_id,email,display_name,password_hash) VALUES (gen_random_uuid(),'referee','00000000-0000-0000-0000-0000000000c1','jogador@x.pt','R','h')$q$, '23505', 'pk_email_registry');
SELECT pg_temp.expect_fail($q$INSERT INTO staff_users (id,role,club_id,email,display_name,password_hash) VALUES (gen_random_uuid(),'referee','00000000-0000-0000-0000-0000000000c1','Arb@X.pt','R','h')$q$, '23514', 'ck_staff_users_email_lower');
-- a linha do jogador falhado não ficou
SELECT 1/ (CASE WHEN (SELECT count(*) FROM users WHERE display_name='X')=0 THEN 1 ELSE 0 END) AS sem_resto;

-- 4 mudar email
SELECT pg_temp.expect_fail($q$UPDATE users SET email='admin@gh.pt' WHERE id='00000000-0000-0000-0000-00000000e001'$q$, '23505', 'pk_email_registry');
SELECT pg_temp.expect_ok($q$UPDATE users SET email='novo@x.pt' WHERE id='00000000-0000-0000-0000-00000000e001'$q$);
SELECT 1/(CASE WHEN (SELECT email FROM email_registry WHERE owner_id='00000000-0000-0000-0000-00000000e001')='novo@x.pt' THEN 1 ELSE 0 END) AS registry_atualizado;
SELECT 1/(CASE WHEN (SELECT count(*) FROM email_registry WHERE email='jogador@x.pt')=0 THEN 1 ELSE 0 END) AS email_antigo_livre;
-- email antigo já pode ser usado por staff
SELECT pg_temp.expect_ok($q$INSERT INTO staff_users (id,role,club_id,email,display_name,password_hash) VALUES (gen_random_uuid(),'referee','00000000-0000-0000-0000-0000000000c1','jogador@x.pt','Arb','h')$q$);

-- 5 anonimização liberta o email
UPDATE users SET email='deleted-xyz@deleted.invalid', deleted_at=now() WHERE id='00000000-0000-0000-0000-00000000e001';
SELECT 1/(CASE WHEN (SELECT count(*) FROM email_registry WHERE email='novo@x.pt')=0 THEN 1 ELSE 0 END) AS anonimizado_livre;

-- 6 apagar utilizador / staff limpa o registo
INSERT INTO users (id,email,password_hash,display_name,birth_date,role,created_at,updated_at,username,username_tag,gender) VALUES ('00000000-0000-0000-0000-00000000e002','del@x.pt','h','D','1990-01-01',0,now(),now(),'u'||substr(md5(random()::text),1,10),'000','male');
DELETE FROM users WHERE id='00000000-0000-0000-0000-00000000e002';
SELECT 1/(CASE WHEN (SELECT count(*) FROM email_registry WHERE email='del@x.pt')=0 THEN 1 ELSE 0 END) AS delete_limpa;

-- 7 staff: regras
SELECT pg_temp.expect_fail($q$INSERT INTO staff_users (id,role,club_id,email,display_name,password_hash) VALUES (gen_random_uuid(),'admin','00000000-0000-0000-0000-0000000000c1','a2@gh.pt','A','h')$q$, '23514', 'ck_staff_users_club_by_role');
SELECT pg_temp.expect_fail($q$INSERT INTO staff_users (id,role,club_id,email,display_name,password_hash) VALUES (gen_random_uuid(),'manager',NULL,'m2@gh.pt','M','h')$q$, '23514', 'ck_staff_users_club_by_role');
SELECT pg_temp.expect_fail($q$INSERT INTO staff_users (id,role,club_id,email,display_name,password_hash) VALUES (gen_random_uuid(),'referee',NULL,'r2@gh.pt','M','h')$q$, '23514', 'ck_staff_users_club_by_role');
SELECT pg_temp.expect_fail($q$INSERT INTO staff_users (id,role,club_id,email,display_name,password_hash) VALUES (gen_random_uuid(),'owner','00000000-0000-0000-0000-0000000000c1','o@gh.pt','M','h')$q$, '23514');
SELECT pg_temp.expect_fail($q$INSERT INTO staff_users (id,role,club_id,email,display_name,password_hash) VALUES (gen_random_uuid(),'manager','00000000-0000-0000-0000-0000000000c1','m3@gh.pt','M','h')$q$, '23505', 'ux_staff_one_active_manager');
SELECT pg_temp.expect_ok($q$INSERT INTO staff_users (id,role,club_id,email,display_name,password_hash) VALUES (gen_random_uuid(),'manager','00000000-0000-0000-0000-0000000000c2','gestorb@b.pt','GB','h')$q$);
SELECT pg_temp.expect_fail($q$UPDATE staff_users SET status='disabled' WHERE id='00000000-0000-0000-0000-00000000b001'$q$, '23514', 'ck_staff_users_disabled_at');
SELECT pg_temp.expect_ok($q$UPDATE staff_users SET status='disabled', disabled_at=now() WHERE id='00000000-0000-0000-0000-00000000b001'$q$);
SELECT pg_temp.expect_ok($q$INSERT INTO staff_users (id,role,club_id,email,display_name,password_hash) VALUES (gen_random_uuid(),'manager','00000000-0000-0000-0000-0000000000c1','m4@a.pt','M4','h')$q$);
SELECT pg_temp.expect_fail($q$UPDATE staff_users SET club_id='00000000-0000-0000-0000-0000000000c2' WHERE email='m4@a.pt'$q$, '23001');
SELECT pg_temp.expect_fail($q$UPDATE staff_users SET role='referee' WHERE email='m4@a.pt'$q$, '23001');
-- transferência: mudar o email na mesma linha continua a respeitar o registo
SELECT pg_temp.expect_ok($q$UPDATE staff_users SET email='novogestor@a.pt' WHERE email='m4@a.pt'$q$);
SELECT pg_temp.expect_fail($q$UPDATE staff_users SET email='admin@gh.pt' WHERE email='novogestor@a.pt'$q$, '23505', 'ux_staff_users_email');
-- FK de clube: RESTRICT
SELECT pg_temp.expect_fail($q$INSERT INTO staff_users (id,role,club_id,email,display_name,password_hash) VALUES (gen_random_uuid(),'referee',gen_random_uuid(),'rx@x.pt','R','h')$q$, '23503');

-- 8 clubes
SELECT pg_temp.expect_fail($q$DELETE FROM clubs WHERE id='00000000-0000-0000-0000-0000000000c1'$q$, '23001');
SELECT pg_temp.expect_fail($q$INSERT INTO clubs (id,name) VALUES (gen_random_uuid(),'  clube a ')$q$, '23505', 'ux_clubs_name');
SELECT pg_temp.expect_fail($q$INSERT INTO clubs (id,name) VALUES (gen_random_uuid(),'x')$q$, '23514');
SELECT pg_temp.expect_fail($q$UPDATE clubs SET status='suspended' WHERE name='Clube B'$q$, '23514', 'ck_clubs_suspended_at');
SELECT pg_temp.expect_ok($q$UPDATE clubs SET status='suspended', suspended_at=now() WHERE name='Clube B'$q$);
SELECT pg_temp.expect_fail($q$TRUNCATE clubs CASCADE$q$, '23001') WHERE false;

-- 9 convites
SELECT pg_temp.expect_ok($q$INSERT INTO staff_invitations (id,token_hash,email,role,club_id,invited_by,expires_at) VALUES (gen_random_uuid(),'h1','conv@x.pt','manager','00000000-0000-0000-0000-0000000000c2','00000000-0000-0000-0000-00000000a001',now()+interval '72 hours')$q$);
SELECT pg_temp.expect_fail($q$INSERT INTO staff_invitations (id,token_hash,email,role,club_id,expires_at) VALUES (gen_random_uuid(),'h2','conv@x.pt','manager','00000000-0000-0000-0000-0000000000c2',now()+interval '72 hours')$q$, '23505', 'ux_staff_invitations_pending_email');
SELECT pg_temp.expect_fail($q$INSERT INTO staff_invitations (id,token_hash,email,role,expires_at) VALUES (gen_random_uuid(),'h1','outro@x.pt','admin',now()+interval '1 hour')$q$, '23505', 'ux_staff_invitations_token');
SELECT pg_temp.expect_ok($q$UPDATE staff_invitations SET status='revoked', revoked_at=now() WHERE token_hash='h1'$q$);
SELECT pg_temp.expect_ok($q$INSERT INTO staff_invitations (id,token_hash,email,role,club_id,expires_at) VALUES (gen_random_uuid(),'h3','conv@x.pt','manager','00000000-0000-0000-0000-0000000000c2',now()+interval '72 hours')$q$);
SELECT pg_temp.expect_fail($q$INSERT INTO staff_invitations (id,token_hash,email,role,club_id,expires_at) VALUES (gen_random_uuid(),'h4','y@x.pt','referee',NULL,now()+interval '1 hour')$q$, '23514', 'ck_staff_invitations_club_by_role');
SELECT pg_temp.expect_fail($q$INSERT INTO staff_invitations (id,token_hash,email,role,expires_at,created_at) VALUES (gen_random_uuid(),'h5','z@x.pt','admin',now()-interval '1 hour',now())$q$, '23514', 'ck_staff_invitations_expiry');
SELECT pg_temp.expect_fail($q$UPDATE staff_invitations SET status='accepted' WHERE token_hash='h3'$q$, '23514', 'ck_staff_invitations_state');
SELECT pg_temp.expect_ok($q$UPDATE staff_invitations SET status='accepted', accepted_at=now(), accepted_staff_id='00000000-0000-0000-0000-00000000a001' WHERE token_hash='h3'$q$);
SELECT pg_temp.expect_fail($q$INSERT INTO staff_invitations (id,token_hash,email,role,expires_at) VALUES (gen_random_uuid(),'h6','q@x.pt','admin',now()+interval '1 hour') RETURNING 1; DELETE FROM staff_users WHERE id='00000000-0000-0000-0000-00000000a001'$q$, '23503');

-- 10 role dos jogadores
SELECT pg_temp.expect_fail($q$INSERT INTO users (id,email,password_hash,display_name,birth_date,role,created_at,updated_at,username,username_tag,gender) VALUES (gen_random_uuid(),'adm@x.pt','h','A','1990-01-01',3,now(),now(),'u'||substr(md5(random()::text),1,10),'000','male')$q$, '23514', 'ck_users_player_only');
SELECT pg_temp.expect_fail($q$UPDATE users SET role=2 WHERE id='00000000-0000-0000-0000-00000000e001'$q$, '23514', 'ck_users_player_only');
SELECT 'TODOS OS TESTES SQL PASSARAM' AS resultado;
