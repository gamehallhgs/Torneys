-- GameHall Torneios - migração 029 (fase 12d-2): definições críticas da plataforma, alteradas por pedido de dois admins. Só ADITIVA.
-- Ver docs/PAINEL_DECISOES.md 2 e 11: campos bloqueados, janela de correção e comissão por defeito são «configuração crítica».

INSERT INTO platform_settings (key, value) VALUES
  ('locked_fields', 'sport,age_group,gender,price,format,players_per_team,location,rules,commission,min_teams'),
  ('correction_window_manager_hours', '48'),   -- o gestor pode corrigir resultados até X horas depois de o jogo acabar
  ('default_commission_percent', '15')         -- comissão por defeito (o admin pode escolher de 0 a 100 %; na prática 10-20 %)
ON CONFLICT (key) DO NOTHING;

-- Um pedido de definições não tem conta, clube nem torneio como alvo: tem zero alvos.
ALTER TABLE staff_requests DROP CONSTRAINT ck_staff_requests_one_target;
ALTER TABLE staff_requests ADD CONSTRAINT ck_staff_requests_one_target CHECK (
  (kind = 'settings_change' AND num_nonnulls(target_staff_id, target_club_id, target_tournament_id) = 0)
  OR (kind <> 'settings_change' AND num_nonnulls(target_staff_id, target_club_id, target_tournament_id) = 1));

-- Só um pedido aberto do mesmo tipo por alvo; sem alvo (definições) conta como um alvo único.
DROP INDEX ux_staff_requests_open;
CREATE UNIQUE INDEX ux_staff_requests_open
  ON staff_requests (kind, COALESCE(target_staff_id, target_club_id, target_tournament_id, '00000000-0000-0000-0000-000000000000'::uuid))
  WHERE status = 'pending';
