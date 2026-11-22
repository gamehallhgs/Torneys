-- GameHall Torneios - migração 028 (fase 12c-3): cancelar torneios e registo de «reembolsos por fazer». Só ADITIVA.
-- Ainda NÃO mexe em dinheiro: só regista o que há a devolver, para a fase dos pagamentos processar.

CREATE TABLE refunds_due (
  id            uuid        PRIMARY KEY,
  tournament_id uuid        NOT NULL REFERENCES tournaments (id) ON DELETE CASCADE,
  team_id       uuid        NULL REFERENCES teams (id) ON DELETE SET NULL,        -- a equipa pode ser apagada mais tarde
  team_name     text        NOT NULL,                                              -- cópia do nome na altura
  amount_cents  integer     NOT NULL CHECK (amount_cents > 0),
  reason        text        NOT NULL CHECK (char_length(reason) BETWEEN 1 AND 1000),
  status        text        NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'done')),
  request_id    uuid        NULL REFERENCES staff_requests (id) ON DELETE SET NULL,
  created_at    timestamptz NOT NULL DEFAULT now(),
  done_at       timestamptz NULL,
  CONSTRAINT ck_refunds_due_done CHECK ((status = 'done') = (done_at IS NOT NULL))
);
CREATE INDEX ix_refunds_due_status ON refunds_due (status, created_at DESC);
CREATE INDEX ix_refunds_due_tournament ON refunds_due (tournament_id);
-- Um reembolso por equipa e torneio (a mesma equipa não é registada duas vezes).
CREATE UNIQUE INDEX ux_refunds_due_team ON refunds_due (tournament_id, team_id) WHERE team_id IS NOT NULL;
