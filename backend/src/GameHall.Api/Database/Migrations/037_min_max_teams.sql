-- 13c-2b: mínimo de equipas (obrigatório, >= 2) e máximo opcional (NULL = sem limite).
ALTER TABLE tournaments ADD COLUMN IF NOT EXISTS min_teams integer NOT NULL DEFAULT 2 CHECK (min_teams >= 2);
ALTER TABLE tournaments ALTER COLUMN max_teams DROP NOT NULL;
ALTER TABLE tournaments DROP CONSTRAINT IF EXISTS tournaments_max_teams_check;
ALTER TABLE tournaments ADD CONSTRAINT ck_tournaments_teams_range CHECK (max_teams IS NULL OR max_teams >= min_teams);
