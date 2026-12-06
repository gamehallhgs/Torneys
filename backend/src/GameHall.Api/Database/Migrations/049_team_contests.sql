-- 15c-1: contestação da exclusão de uma equipa. Aditiva.
-- Uma contestação por equipa (e portanto por torneio). Decide-se por dois admins diferentes:
-- um propõe (pending -> proposed), outro confirma (accepted/rejected) ou contraria (volta a pending).
CREATE TABLE team_contests (
  id                uuid        PRIMARY KEY,
  tournament_id     uuid        NOT NULL REFERENCES tournaments (id) ON DELETE CASCADE,
  team_id           uuid        NOT NULL REFERENCES teams (id) ON DELETE CASCADE,
  opened_by         uuid        NULL REFERENCES users (id) ON DELETE SET NULL,   -- o líder que contestou
  message           text        NOT NULL CHECK (char_length(message) BETWEEN 20 AND 1000),
  status            text        NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'proposed', 'accepted', 'rejected')),
  proposal_decision text        NULL CHECK (proposal_decision IN ('accept', 'reject')),
  proposal_by       uuid        NULL REFERENCES staff_users (id) ON DELETE SET NULL,
  proposal_note     text        NULL CHECK (proposal_note IS NULL OR char_length(proposal_note) BETWEEN 1 AND 1000),
  proposed_at       timestamptz NULL,
  decided_by        uuid        NULL REFERENCES staff_users (id) ON DELETE SET NULL,
  decision_note     text        NULL,
  decided_at        timestamptz NULL,
  refund_cents      integer     NOT NULL DEFAULT 0 CHECK (refund_cents >= 0),
  created_at        timestamptz NOT NULL DEFAULT now(),
  CONSTRAINT ux_team_contests_team UNIQUE (team_id),
  CONSTRAINT ck_team_contests_state CHECK (
    (status = 'pending'  AND proposal_decision IS NULL AND decided_at IS NULL)
    OR (status = 'proposed' AND proposal_decision IS NOT NULL AND decided_at IS NULL)
    OR (status IN ('accepted', 'rejected') AND decided_at IS NOT NULL))
);
CREATE INDEX ix_team_contests_status ON team_contests (status, created_at DESC);

-- O líder diz que não vai contestar: o aviso fixo da app deixa de aparecer.
ALTER TABLE teams ADD COLUMN contest_declined_at timestamptz NULL;
