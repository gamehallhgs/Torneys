-- 14i-2: a classificação passa a usar a ordem fixa da 14d (decisão do Hugo, 2026-12-03). Todos os torneios e rascunhos
-- ficam com essa ordem; o gestor pode personalizá-la (catálogo de 8 critérios). O confronto direto e os golos sofridos deixam de existir.
UPDATE tournaments
SET tiebreakers = ARRAY['points', 'goal_difference', 'goals_for', 'away_goals_for', 'wins', 'away_wins', 'opponents', 'fair_play'];

ALTER TABLE tournaments
  ALTER COLUMN tiebreakers SET DEFAULT ARRAY['points', 'goal_difference', 'goals_for', 'away_goals_for', 'wins', 'away_wins', 'opponents', 'fair_play'];
