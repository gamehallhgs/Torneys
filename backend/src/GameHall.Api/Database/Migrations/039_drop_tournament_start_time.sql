-- 13c-4: a hora de início deixou de fazer sentido (o fecho das inscrições passou a ser sempre até à meia-noite de 2 dias antes).
ALTER TABLE tournaments DROP COLUMN IF EXISTS starts_at_time;
