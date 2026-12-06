-- 15b: equipa excluída pelo gestor por violar as regras. Aditiva (só acrescenta colunas e alarga o tipo de saída).
-- Reaproveita as colunas withdrawn_* da 14i: withdrawn_kind passa a aceitar 'excluded'.
DO $$
DECLARE c text;
BEGIN
  FOR c IN
    SELECT conname FROM pg_constraint
    WHERE conrelid = 'teams'::regclass AND contype = 'c'
      AND pg_get_constraintdef(oid) LIKE '%withdrawn_kind%' AND pg_get_constraintdef(oid) LIKE '%voluntary%'
  LOOP
    EXECUTE format('ALTER TABLE teams DROP CONSTRAINT %I', c);
  END LOOP;
END $$;

ALTER TABLE teams
  ADD CONSTRAINT ck_teams_withdrawn_kind CHECK (withdrawn_kind IS NULL OR withdrawn_kind IN ('voluntary', 'manager', 'excluded')),
  ADD COLUMN excluded_rule         text        NULL,   -- regra violada (opcional), só em 'excluded'
  ADD COLUMN exclusion_undo        jsonb       NULL,   -- estado dos jogos antes/depois, para o gestor desfazer
  ADD COLUMN exclusion_notified_at timestamptz NULL;   -- quando os membros foram avisados (passada a janela de desfazer)

CREATE INDEX ix_teams_exclusion_pending ON teams (withdrawn_at)
  WHERE withdrawn_kind = 'excluded' AND exclusion_notified_at IS NULL;
