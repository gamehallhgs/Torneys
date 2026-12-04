-- 14f-2: jogos gerados a partir da proposta de formato escolhida pelo gestor.
-- Aditiva: só acrescenta colunas. Os jogos gerados ficam invisíveis aos jogadores até o gestor os publicar (games_published_at).
ALTER TABLE tournaments
  ADD COLUMN neutral_field       boolean     NOT NULL DEFAULT true,   -- campo neutro: sem critérios de golos/vitórias fora (por torneio)
  ADD COLUMN format_config       jsonb       NULL,                    -- a configuração escolhida (formato, opções e semente do sorteio)
  ADD COLUMN games_generated_at  timestamptz NULL,
  ADD COLUMN games_published_at  timestamptz NULL;

ALTER TABLE games
  ADD COLUMN leg          smallint NOT NULL DEFAULT 0 CHECK (leg IN (0, 1, 2)),   -- 0 = jogo único, 1 = ida, 2 = volta
  ADD COLUMN tie_number   integer  NULL,                                          -- confronto (eliminatória)
  ADD COLUMN home_source  text     NULL,                                          -- «1.º Grupo A», «Vencedor do jogo 5»… enquanto não há equipa
  ADD COLUMN away_source  text     NULL,
  ADD COLUMN generated    boolean  NOT NULL DEFAULT false;

CREATE INDEX ix_games_generated ON games (tournament_id) WHERE generated;
