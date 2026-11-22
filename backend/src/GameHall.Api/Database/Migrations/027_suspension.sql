-- GameHall Torneios - migração 027 (fase 12c-1): suspender e retomar torneios e clubes. Só ADITIVA.
-- Ver docs/PAINEL_DECISOES.md 3 e 3b: o estado do torneio (CHECK de status) NÃO muda; a suspensão é a coluna suspended_at.
-- Nunca há DELETE de clubes nem de torneios.

ALTER TABLE tournaments
  ADD COLUMN suspended_at      timestamptz NULL,
  ADD COLUMN suspended_by      uuid        NULL REFERENCES staff_users (id) ON DELETE RESTRICT,
  ADD COLUMN suspension_reason text        NULL CHECK (suspension_reason IS NULL OR char_length(suspension_reason) BETWEEN 1 AND 1000),
  ADD CONSTRAINT ck_tournaments_suspension CHECK (
    (suspended_at IS NULL AND suspended_by IS NULL AND suspension_reason IS NULL)
    OR (suspended_at IS NOT NULL AND suspended_by IS NOT NULL AND suspension_reason IS NOT NULL
        AND status IN ('registration_open', 'registration_closed', 'ongoing', 'cancelled')));
CREATE INDEX ix_tournaments_suspended ON tournaments (suspended_at) WHERE suspended_at IS NOT NULL;

ALTER TABLE clubs ADD COLUMN suspension_reason text NULL CHECK (suspension_reason IS NULL OR char_length(suspension_reason) BETWEEN 1 AND 1000);

-- Os pedidos de dois admins passam a poder ter como alvo um clube ou um torneio (e não só uma conta de staff).
ALTER TABLE staff_requests
  ADD COLUMN target_club_id       uuid NULL REFERENCES clubs (id) ON DELETE RESTRICT,
  ADD COLUMN target_tournament_id uuid NULL REFERENCES tournaments (id) ON DELETE CASCADE,
  ADD CONSTRAINT ck_staff_requests_one_target CHECK (num_nonnulls(target_staff_id, target_club_id, target_tournament_id) = 1);

DROP INDEX ux_staff_requests_open;
CREATE UNIQUE INDEX ux_staff_requests_open
  ON staff_requests (kind, COALESCE(target_staff_id, target_club_id, target_tournament_id)) WHERE status = 'pending';
CREATE INDEX ix_staff_requests_target_club ON staff_requests (target_club_id) WHERE target_club_id IS NOT NULL;
CREATE INDEX ix_staff_requests_target_tournament ON staff_requests (target_tournament_id) WHERE target_tournament_id IS NOT NULL;
