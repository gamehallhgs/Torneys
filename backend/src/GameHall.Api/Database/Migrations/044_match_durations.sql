-- 14h: durações do jogo, intervalo e prolongamento. Só ADITIVA.
-- As predefinições por modalidade ficam em platform_settings; o torneio guarda os valores efetivos (copiados ao ser criado)
-- e o gestor pode alterá-los até o primeiro jogo começar (a API recusa depois).
INSERT INTO platform_settings (key, value) VALUES
  ('part_minutes_football7', '25'),  ('part_minutes_football9', '30'),  ('part_minutes_football11', '45'),  ('part_minutes_futsal', '20'),
  ('break_minutes_football7', '15'), ('break_minutes_football9', '15'), ('break_minutes_football11', '15'), ('break_minutes_futsal', '15'),
  ('extra_part_minutes_football7', '5'), ('extra_part_minutes_football9', '5'), ('extra_part_minutes_football11', '15'), ('extra_part_minutes_futsal', '5'),
  ('extra_pause_minutes_football7', '5'), ('extra_pause_minutes_football9', '5'), ('extra_pause_minutes_football11', '5'), ('extra_pause_minutes_futsal', '5'),
  ('schedule_margin_minutes', '20')
ON CONFLICT (key) DO NOTHING;

CREATE FUNCTION platform_int(p_key text, p_fallback int) RETURNS int LANGUAGE sql STABLE AS
$$ SELECT COALESCE((SELECT value::int FROM platform_settings WHERE key = p_key AND value ~ '^[0-9]+$'), p_fallback) $$;

ALTER TABLE tournaments
  ADD COLUMN part_minutes        smallint NULL,
  ADD COLUMN break_minutes       smallint NULL,
  ADD COLUMN extra_time_enabled  boolean  NULL,
  ADD COLUMN extra_part_minutes  smallint NULL,
  ADD COLUMN extra_pause_minutes smallint NULL;

-- Torneios que já existem: ficam com as predefinições da modalidade; prolongamento ligado onde há eliminatória.
UPDATE tournaments SET
  part_minutes        = platform_int('part_minutes_' || sport, CASE sport WHEN 'football7' THEN 25 WHEN 'football9' THEN 30 WHEN 'football11' THEN 45 ELSE 20 END),
  break_minutes       = platform_int('break_minutes_' || sport, 15),
  extra_time_enabled  = (format <> 'league'),
  extra_part_minutes  = platform_int('extra_part_minutes_' || sport, CASE sport WHEN 'football11' THEN 15 ELSE 5 END),
  extra_pause_minutes = platform_int('extra_pause_minutes_' || sport, 5);

ALTER TABLE tournaments
  ALTER COLUMN part_minutes SET NOT NULL, ALTER COLUMN break_minutes SET NOT NULL, ALTER COLUMN extra_time_enabled SET NOT NULL,
  ALTER COLUMN extra_part_minutes SET NOT NULL, ALTER COLUMN extra_pause_minutes SET NOT NULL,
  ADD CONSTRAINT ck_tournaments_part_minutes CHECK (part_minutes BETWEEN 5 AND 60),
  ADD CONSTRAINT ck_tournaments_break_minutes CHECK (break_minutes BETWEEN 0 AND 30),
  ADD CONSTRAINT ck_tournaments_extra_part_minutes CHECK (extra_part_minutes BETWEEN 0 AND 30 AND (NOT extra_time_enabled OR extra_part_minutes >= 1)),
  ADD CONSTRAINT ck_tournaments_extra_pause_minutes CHECK (extra_pause_minutes BETWEEN 0 AND 30);

-- Torneios novos (qualquer INSERT, incluindo os de testes e demonstração): o que vier a NULL é preenchido com as predefinições.
CREATE FUNCTION tournaments_fill_durations() RETURNS trigger LANGUAGE plpgsql AS
$$
BEGIN
  NEW.part_minutes := COALESCE(NEW.part_minutes,
    platform_int('part_minutes_' || NEW.sport, CASE NEW.sport WHEN 'football7' THEN 25 WHEN 'football9' THEN 30 WHEN 'football11' THEN 45 ELSE 20 END));
  NEW.break_minutes := COALESCE(NEW.break_minutes, platform_int('break_minutes_' || NEW.sport, 15));
  NEW.extra_time_enabled := COALESCE(NEW.extra_time_enabled, NEW.format <> 'league');
  NEW.extra_part_minutes := COALESCE(NEW.extra_part_minutes,
    platform_int('extra_part_minutes_' || NEW.sport, CASE NEW.sport WHEN 'football11' THEN 15 ELSE 5 END));
  NEW.extra_pause_minutes := COALESCE(NEW.extra_pause_minutes, platform_int('extra_pause_minutes_' || NEW.sport, 5));
  RETURN NEW;
END
$$;

CREATE TRIGGER trg_tournaments_fill_durations BEFORE INSERT ON tournaments
  FOR EACH ROW EXECUTE FUNCTION tournaments_fill_durations();
