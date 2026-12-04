-- SÓ PARA TESTES das fases de fecho/reserva. Variáveis: action, team, tournament.
--   ready   : marca todos os jogadores da equipa como preparados (equipa ainda em formação)
--   expire  : faz expirar já a reserva de vaga (a API trata disso em ~15 s: penaliza quem não pagou)
--   release : liberta a vaga reservada de uma equipa (também de demonstração) e volta à formação;
--             se houver equipas em fila, a API dá a vaga à primeira em ~15 s
--   full    : põe o torneio "cheio" (máx. de equipas = vagas já ocupadas, mínimo 2), para testar a fila
--   status  : mostra o estado das equipas do torneio
--   fill     : (TEAM) junta jogadores FALSOS à equipa até ao mínimo de jogadores do torneio (TO=max: até ao máximo)
--              e marca todos como preparados; depois o líder só tem de fechar a equipa na app
--   fill-all : (TORNEIO) cria as equipas que faltam até ao máximo do torneio, cada uma completa e com líder falso;
--              ESTADO=formacao|fila|a_pagar|confirmada (por omissão formacao)
--   Os jogadores falsos têm o email sim.xxxxxxxx@gamehall.sim; "make seed-remove" apaga-os (e as equipas de fill-all).
-- Uso:  make team-sim ACTION=ready TEAM="Nome"           make team-sim ACTION=full TORNEIO="Outono"
--       make team-sim ACTION=fill TEAM="Nome"            make team-sim ACTION=fill-all TORNEIO="Outono" ESTADO=confirmada
SELECT :'action' = 'ready' AS a_ready, :'action' = 'expire' AS a_expire,
       :'action' = 'release' AS a_release, :'action' = 'full' AS a_full,
       :'action' = 'fill' AS a_fill, :'action' = 'fill-all' AS a_fill_all \gset

SELECT set_config('sim.team', :'team', false) AS c1, set_config('sim.tournament', :'tournament', false) AS c2,
       set_config('sim.estado', :'estado', false) AS c3, set_config('sim.to', :'to', false) AS c4 \gset

\if :a_ready
UPDATE team_members m SET ready = true
FROM teams t
WHERE m.team_id = t.id AND lower(t.name) = lower(:'team') AND t.closed_at IS NULL;
\endif

\if :a_expire
UPDATE teams SET reservation_expires_at = now() - interval '1 minute'
WHERE NOT is_demo AND lower(name) = lower(:'team') AND reserved_at IS NOT NULL AND confirmed_at IS NULL;
\endif

\if :a_release
UPDATE team_members m SET paid_at = NULL
FROM teams t
WHERE m.team_id = t.id AND lower(t.name) = lower(:'team') AND t.reserved_at IS NOT NULL AND t.confirmed_at IS NULL;
UPDATE teams
SET closed_at = NULL, payment_mode = NULL, share_cents = NULL, reserved_at = NULL, reservation_expires_at = NULL
WHERE lower(name) = lower(:'team') AND reserved_at IS NOT NULL AND confirmed_at IS NULL;
\endif

\if :a_full
UPDATE tournaments tr
SET max_teams = GREATEST(tr.min_teams, (SELECT count(*)::int FROM teams t WHERE t.tournament_id = tr.id AND t.reserved_at IS NOT NULL))
WHERE tr.status = 'registration_open' AND tr.name ILIKE '%' || :'tournament' || '%';
\endif

\if :a_fill
\set need_funcs 1
\endif
\if :a_fill_all
\set need_funcs 1
\endif

\if :{?need_funcs}
-- Cria um jogador falso adequado ao torneio (género e idade compatíveis) e junta-o à equipa. Devolve o id do jogador.
CREATE FUNCTION pg_temp.sim_add_player(p_team uuid, p_tournament uuid) RETURNS uuid LANGUAGE plpgsql AS $f$
DECLARE
  tr tournaments%ROWTYPE;
  uid uuid := gen_random_uuid();
  n int;
  g text;
  age int;
BEGIN
  SELECT * INTO tr FROM tournaments WHERE id = p_tournament;
  g := CASE WHEN tr.gender IN ('male', 'female', 'non_binary', 'other') THEN tr.gender ELSE 'male' END;
  age := LEAST(COALESCE(tr.max_age, 99), GREATEST(tr.min_age, 22));
  SELECT count(*) INTO n FROM team_members WHERE team_id = p_team;
  INSERT INTO users (id, email, password_hash, display_name, username, username_tag, birth_date, gender, role,
                     email_verified_at, created_at, updated_at, is_demo)
  VALUES (uid, 'sim.' || substr(replace(uid::text, '-', ''), 1, 8) || '@gamehall.sim', '!demo-sem-login',
          'Jogador Sim ' || substr(replace(uid::text, '-', ''), 1, 4),
          'sim.' || substr(replace(uid::text, '-', ''), 1, 8),
          lpad(floor(random() * 1000)::int::text, 3, '0'),
          (current_date - make_interval(years => age, days => 30))::date, g, 0, now(), now(), now(), true);
  INSERT INTO team_members (team_id, tournament_id, user_id, position, ready)
  VALUES (p_team, p_tournament, uid,
          (ARRAY['GK','CB','CB','RB','LB','CDM','CM','CAM','RW','LW','ST','CF','RM','LM','RWB'])[1 + n % 15], true);
  RETURN uid;
END $f$;

-- Junta jogadores falsos até p_target e marca todos os membros como preparados. Só em equipas ainda abertas.
CREATE FUNCTION pg_temp.sim_fill_team(p_team uuid, p_target int) RETURNS int LANGUAGE plpgsql AS $f$
DECLARE
  t teams%ROWTYPE;
  cur int;
  added int := 0;
  uid uuid;
BEGIN
  SELECT * INTO t FROM teams WHERE id = p_team;
  IF t.closed_at IS NOT NULL THEN
    RAISE NOTICE 'Equipa "%" já está fechada: não se juntam jogadores.', t.name;
    RETURN 0;
  END IF;
  SELECT count(*) INTO cur FROM team_members WHERE team_id = p_team;
  WHILE cur + added < p_target LOOP
    uid := pg_temp.sim_add_player(p_team, t.tournament_id);
    IF t.host_user_id IS NULL THEN
      UPDATE teams SET host_user_id = uid WHERE id = p_team;
      t.host_user_id := uid;
    END IF;
    added := added + 1;
  END LOOP;
  UPDATE team_members SET ready = true WHERE team_id = p_team;
  RETURN added;
END $f$;

-- Leva a equipa ao estado pedido, com a mesma regra da API (fila / vaga reservada a pagar / confirmada).
CREATE FUNCTION pg_temp.sim_state(p_team uuid, p_state text) RETURNS void LANGUAGE plpgsql AS $f$
DECLARE
  tr tournaments%ROWTYPE;
  n int;
  reserved int;
  st text := p_state;
BEGIN
  IF st = 'formacao' THEN RETURN; END IF;
  SELECT tr2.* INTO tr FROM tournaments tr2 JOIN teams t ON t.tournament_id = tr2.id WHERE t.id = p_team;
  SELECT count(*) INTO n FROM team_members WHERE team_id = p_team;
  SELECT count(*) INTO reserved FROM teams WHERE tournament_id = tr.id AND reserved_at IS NOT NULL;
  IF st IN ('a_pagar', 'confirmada') AND reserved >= tr.max_teams THEN
    st := 'fila';  -- sem vaga livre: fica em fila, como na API
  END IF;
  UPDATE teams SET closed_at = now(), payment_mode = 'split', share_cents = (tr.entry_fee_cents + n - 1) / n
  WHERE id = p_team;
  IF st IN ('a_pagar', 'confirmada') THEN
    UPDATE teams SET reserved_at = now(), reservation_expires_at = now() + interval '30 minutes' WHERE id = p_team;
  END IF;
  IF st = 'confirmada' THEN
    UPDATE team_members SET paid_at = now() WHERE team_id = p_team AND paid_at IS NULL;
    UPDATE teams SET confirmed_at = now() WHERE id = p_team;
  END IF;
END $f$;
\endif

\if :a_fill
DO $f$
DECLARE
  t record;
  mx boolean := lower(current_setting('sim.to', true)) = 'max';
  added int;
BEGIN
  FOR t IN
    SELECT tm.id, tm.name, tr.name AS tname, tr.min_players_per_team AS mn, tr.max_players_per_team AS mxp
    FROM teams tm JOIN tournaments tr ON tr.id = tm.tournament_id
    WHERE NOT tm.is_demo AND lower(tm.name) = lower(current_setting('sim.team', true))
  LOOP
    added := pg_temp.sim_fill_team(t.id, CASE WHEN mx THEN t.mxp ELSE t.mn END);
    RAISE NOTICE 'Equipa "%" (%): +% jogadores falsos.', t.name, t.tname, added;
  END LOOP;
END $f$;
\endif

\if :a_fill_all
DO $f$
DECLARE
  tr tournaments%ROWTYPE;
  cnt int;
  st text := COALESCE(NULLIF(lower(current_setting('sim.estado', true)), ''), 'formacao');
  made int := 0;
  i int := 0;
  tid uuid;
  col text;
  nm text;
  palette text[] := ARRAY['#E53935','#1E88E5','#43A047','#FB8C00','#8E24AA','#00ACC1','#FDD835','#6D4C41',
                          '#D81B60','#3949AB','#7CB342','#546E7A','#F4511E','#00897B','#5E35B1','#C0CA33'];
BEGIN
  IF st NOT IN ('formacao', 'fila', 'a_pagar', 'confirmada') THEN
    RAISE EXCEPTION 'ESTADO inválido "%": usa formacao, fila, a_pagar ou confirmada.', st;
  END IF;
  SELECT count(*) INTO cnt FROM tournaments
  WHERE status = 'registration_open' AND name ILIKE '%' || current_setting('sim.tournament', true) || '%';
  IF cnt <> 1 THEN
    RAISE EXCEPTION 'TORNEIO "%" corresponde a % torneios com inscrições abertas (tem de ser exatamente 1).',
      current_setting('sim.tournament', true), cnt;
  END IF;
  SELECT * INTO tr FROM tournaments
  WHERE status = 'registration_open' AND name ILIKE '%' || current_setting('sim.tournament', true) || '%';
  SELECT count(*) INTO cnt FROM teams WHERE tournament_id = tr.id;
  WHILE cnt + made < COALESCE(tr.max_teams, tr.min_teams) LOOP  -- sem máximo: enche até ao mínimo
    i := i + 1;
    nm := 'Sim Equipa ' || lpad(i::text, 2, '0');
    CONTINUE WHEN EXISTS (SELECT 1 FROM teams WHERE tournament_id = tr.id AND lower(name) = lower(nm));
    SELECT c INTO col FROM unnest(palette) c
    WHERE NOT EXISTS (SELECT 1 FROM teams WHERE tournament_id = tr.id AND color_hex = c) LIMIT 1;
    IF col IS NULL THEN  -- paleta esgotada (torneios com mais de 16 equipas): cor gerada, única no torneio
      LOOP
        col := '#' || upper(substr(md5(tr.id::text || i::text || random()::text), 1, 6));
        EXIT WHEN NOT EXISTS (SELECT 1 FROM teams WHERE tournament_id = tr.id AND color_hex = col);
      END LOOP;
    END IF;
    tid := gen_random_uuid();
    INSERT INTO teams (id, tournament_id, name, color_hex) VALUES (tid, tr.id, nm, col);
    PERFORM pg_temp.sim_fill_team(tid, tr.min_players_per_team);
    PERFORM pg_temp.sim_state(tid, st);
    made := made + 1;
  END LOOP;
  RAISE NOTICE 'Torneio "%": criadas % equipas (estado: %).', tr.name, made, st;
END $f$;
\endif

SELECT tr.name AS torneio, tr.max_teams AS vagas, t.name AS equipa,
       CASE WHEN t.confirmed_at IS NOT NULL THEN 'confirmada'
            WHEN t.reserved_at IS NOT NULL THEN 'vaga reservada (a pagar)'
            WHEN t.closed_at IS NOT NULL THEN 'fechada, em fila'
            ELSE 'em formação' END AS estado,
       (SELECT count(*) FROM team_members m WHERE m.team_id = t.id) AS jogadores,
       (SELECT count(*) FROM team_members m WHERE m.team_id = t.id AND m.ready) AS preparados,
       (SELECT count(*) FROM team_members m WHERE m.team_id = t.id AND m.paid_at IS NOT NULL) AS pagos,
       t.reservation_expires_at AS prazo
FROM teams t JOIN tournaments tr ON tr.id = t.tournament_id
WHERE NOT t.is_demo AND tr.status = 'registration_open'
  AND (lower(t.name) = lower(:'team') OR tr.name ILIKE '%' || :'tournament' || '%')
ORDER BY tr.name, t.closed_at NULLS LAST, t.name;
