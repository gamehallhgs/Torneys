-- GameHall Torneios - migração 032 (fase 13a-4): local arquivado pelo admin só volta por pedido do gestor. Só ADITIVA.
-- Guarda quem arquivou e porquê (o gestor vê «arquivado pelo administrador» e o motivo) e liga os pedidos a um local.

ALTER TABLE venues
  ADD COLUMN archived_by_role text NULL CHECK (archived_by_role IN ('admin', 'manager')),
  ADD COLUMN archived_by      uuid NULL REFERENCES staff_users (id) ON DELETE SET NULL,
  ADD COLUMN archive_reason   text NULL CHECK (archive_reason IS NULL OR char_length(archive_reason) <= 1000);

-- Pedidos de recuperação de um local: o alvo é o local.
ALTER TABLE staff_requests ADD COLUMN target_venue_id uuid NULL REFERENCES venues (id) ON DELETE RESTRICT;
CREATE INDEX ix_staff_requests_target_venue ON staff_requests (target_venue_id) WHERE target_venue_id IS NOT NULL;

ALTER TABLE staff_requests DROP CONSTRAINT ck_staff_requests_one_target;
ALTER TABLE staff_requests ADD CONSTRAINT ck_staff_requests_one_target CHECK (
  (kind = 'settings_change' AND num_nonnulls(target_staff_id, target_club_id, target_tournament_id, target_venue_id) = 0)
  OR (kind <> 'settings_change' AND num_nonnulls(target_staff_id, target_club_id, target_tournament_id, target_venue_id) = 1));

DROP INDEX ux_staff_requests_open;
CREATE UNIQUE INDEX ux_staff_requests_open
  ON staff_requests (kind, COALESCE(target_staff_id, target_club_id, target_tournament_id, target_venue_id, '00000000-0000-0000-0000-000000000000'::uuid))
  WHERE status = 'pending';
