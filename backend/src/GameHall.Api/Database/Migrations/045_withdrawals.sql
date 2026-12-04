-- 14i: equipa que se retira e jogos anulados / decididos administrativamente.
-- Aditiva: só acrescenta colunas. Um jogo anulado usa o estado que já existe ('cancelled') com annulled_at preenchido.
ALTER TABLE teams
  ADD COLUMN withdrawn_at     timestamptz NULL,
  ADD COLUMN withdrawn_kind   text        NULL CHECK (withdrawn_kind IN ('voluntary', 'manager')),   -- voluntary = a equipa pediu; manager = o gestor retirou
  ADD COLUMN withdrawn_reason text        NULL;

ALTER TABLE teams
  ADD CONSTRAINT ck_teams_withdrawn CHECK (
    (withdrawn_at IS NULL AND withdrawn_kind IS NULL AND withdrawn_reason IS NULL)
    OR (withdrawn_at IS NOT NULL AND withdrawn_kind IS NOT NULL AND withdrawn_reason IS NOT NULL));

ALTER TABLE games
  ADD COLUMN annulled_at              timestamptz NULL,       -- jogo anulado (status = 'cancelled')
  ADD COLUMN status_before_annul      text        NULL,       -- para repor
  ADD COLUMN decided_administratively boolean     NOT NULL DEFAULT false,
  ADD COLUMN admin_winner_team_id     uuid        NULL REFERENCES teams (id) ON DELETE SET NULL,
  ADD COLUMN admin_reason             text        NULL;

CREATE INDEX ix_teams_withdrawn ON teams (tournament_id) WHERE withdrawn_at IS NOT NULL;
