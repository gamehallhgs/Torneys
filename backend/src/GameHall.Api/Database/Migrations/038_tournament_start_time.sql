-- 13c-3: hora de início do torneio (o fim das inscrições pode ir no máximo até 2 horas antes). Existentes ficam às 09:00.
ALTER TABLE tournaments ADD COLUMN IF NOT EXISTS starts_at_time time NOT NULL DEFAULT '09:00';
