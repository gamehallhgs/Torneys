-- 13d-1: torneio cujo prazo de inscrições passou sem o mínimo de equipas confirmadas fica «à espera de decisão do gestor».
-- awaiting_decision_at = quando ficou nesse estado (NULL = não está). Os dois avisos guardam quando foram enviados (dia 3 e dia 6),
-- para não repetir; ao fim de 7 dias o torneio é cancelado e os reembolsos ficam registados.
ALTER TABLE tournaments ADD COLUMN IF NOT EXISTS awaiting_decision_at timestamptz;
ALTER TABLE tournaments ADD COLUMN IF NOT EXISTS decision_warned_day3_at timestamptz;
ALTER TABLE tournaments ADD COLUMN IF NOT EXISTS decision_warned_day6_at timestamptz;
CREATE INDEX IF NOT EXISTS ix_tournaments_awaiting_decision ON tournaments (awaiting_decision_at) WHERE awaiting_decision_at IS NOT NULL;
