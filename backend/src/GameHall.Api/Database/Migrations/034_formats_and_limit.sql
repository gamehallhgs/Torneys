-- GameHall Torneios - migração 034 (fase 13b-2): lista de formatos e limite de torneios por clube.
-- «Eliminatória dupla» sai da lista (dupla eliminação fica fora da versão 1) e entra «Liga + eliminatórias».
DO $$
DECLARE c text;
BEGIN
  FOR c IN SELECT conname FROM pg_constraint
           WHERE conrelid = 'tournaments'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%double_elimination%'
  LOOP
    EXECUTE format('ALTER TABLE tournaments DROP CONSTRAINT %I', c);
  END LOOP;
END $$;

UPDATE tournaments SET format = 'single_elimination' WHERE format = 'double_elimination';
-- Na liga não há jogo do 3.º e 4.º lugar.
UPDATE tournaments SET has_third_place = false WHERE format = 'league' AND has_third_place;

ALTER TABLE tournaments ADD CONSTRAINT ck_tournaments_format
  CHECK (format IN ('single_elimination', 'groups_knockout', 'league', 'league_knockout'));
ALTER TABLE tournaments ADD CONSTRAINT ck_tournaments_league_third_place
  CHECK (NOT (format = 'league' AND has_third_place));

-- Limite de torneios em simultâneo por clube (rascunhos e não terminados): definição global, alterada por pedido de dois admins.
INSERT INTO platform_settings (key, value) VALUES ('max_tournaments_per_club', '3') ON CONFLICT (key) DO NOTHING;
