-- GameHall Torneios - migração 030 (fase 13a-1): cada torneio pertence a um clube. Só ADITIVA.
-- Ver docs/PLANO_DE_FASES.md (requisitos 7 e 16): sem DELETE de clubes nem de torneios; FK com RESTRICT.

-- Clube «GameHall (demo)»: sem gestor, dono dos torneios que já existem e dos de demonstração (seeds).
INSERT INTO clubs (id, name)
VALUES ('00000000-0000-0000-0000-00000000de30', 'GameHall (demo)')
ON CONFLICT DO NOTHING;

ALTER TABLE tournaments ADD COLUMN club_id uuid NULL REFERENCES clubs (id) ON DELETE RESTRICT;
UPDATE tournaments SET club_id = '00000000-0000-0000-0000-00000000de30' WHERE club_id IS NULL;
ALTER TABLE tournaments ALTER COLUMN club_id SET NOT NULL;
CREATE INDEX ix_tournaments_club ON tournaments (club_id);

-- O nome do organizador passa a vir do clube (a coluna fica por compatibilidade, sem obrigatoriedade; já não é lida).
ALTER TABLE tournaments ALTER COLUMN organizer_name DROP NOT NULL;
