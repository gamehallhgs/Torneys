-- 13d-2: depois do 1.º pagamento, o gestor pede ao admin para mudar o início/fim do torneio. Aprovado, cada equipa que já
-- pagou tem de confirmar (o líder) que continua: uma linha por equipa. «declined» (não quer) e «expired» (sem resposta até
-- ao prazo) = reembolso total e a equipa sai do torneio.
CREATE TABLE tournament_date_confirmations (
  id             uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  tournament_id  uuid        NOT NULL REFERENCES tournaments (id) ON DELETE CASCADE,
  team_id        uuid        NULL REFERENCES teams (id) ON DELETE SET NULL,   -- a equipa sai (é apagada) se não continuar
  team_name      text        NOT NULL,
  leader_user_id uuid        NOT NULL REFERENCES users (id) ON DELETE CASCADE,
  request_id     uuid        NULL REFERENCES staff_requests (id) ON DELETE SET NULL,
  old_starts_on  date        NOT NULL,
  old_ends_on    date        NOT NULL,
  new_starts_on  date        NOT NULL,
  new_ends_on    date        NOT NULL,
  deadline_at    timestamptz NOT NULL,
  status         text        NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'confirmed', 'declined', 'expired')),
  decided_at     timestamptz NULL,
  created_at     timestamptz NOT NULL DEFAULT now(),
  CONSTRAINT ck_date_confirmations_decided CHECK ((status = 'pending') = (decided_at IS NULL))
);
CREATE INDEX ix_date_confirmations_pending ON tournament_date_confirmations (deadline_at) WHERE status = 'pending';
CREATE INDEX ix_date_confirmations_leader ON tournament_date_confirmations (leader_user_id);
CREATE INDEX ix_date_confirmations_tournament ON tournament_date_confirmations (tournament_id);
