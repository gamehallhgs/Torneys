-- 14i-3: desempate manual do gestor (empate total na tabela de um grupo/liga ou entre os melhores N-ésimos).
-- Cada linha é a ordem decidida (melhor primeiro) para um conjunto exato de equipas empatadas.
-- A decisão só vale enquanto o empate for exatamente entre essas equipas; se os resultados mudarem, deixa de ter efeito.
CREATE TABLE tie_decisions (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tournament_id uuid NOT NULL REFERENCES tournaments (id) ON DELETE CASCADE,
    scope         text NOT NULL,
    team_set      text NOT NULL,
    team_ids      uuid[] NOT NULL,
    reason        text NOT NULL,
    decided_by    uuid,
    decided_at    timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_tie_decisions UNIQUE (tournament_id, scope, team_set),
    CONSTRAINT ck_tie_decisions_size CHECK (cardinality(team_ids) >= 2)
);

CREATE INDEX ix_tie_decisions_tournament ON tie_decisions (tournament_id);
