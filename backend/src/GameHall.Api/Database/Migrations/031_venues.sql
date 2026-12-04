-- GameHall Torneios - migração 031 (fase 13a-2): locais de jogo por clube. Só ADITIVA.
-- Sem DELETE: um local deixa de ser usado ficando arquivado (archived_at), porque torneios e jogos o podem referenciar.

CREATE TABLE venues (
  id          uuid PRIMARY KEY,
  club_id     uuid NOT NULL REFERENCES clubs (id) ON DELETE RESTRICT,
  name        varchar(120) NOT NULL CHECK (length(btrim(name)) >= 2),
  address     varchar(200) NOT NULL CHECK (length(btrim(address)) >= 3),
  district    varchar(60)  NOT NULL,
  municipality varchar(80) NOT NULL,
  latitude    numeric(9,6) NULL CHECK (latitude  BETWEEN -90  AND 90),
  longitude   numeric(9,6) NULL CHECK (longitude BETWEEN -180 AND 180),
  archived_at timestamptz NULL,
  created_at  timestamptz NOT NULL DEFAULT now(),
  updated_at  timestamptz NOT NULL DEFAULT now(),
  CONSTRAINT ck_venues_coords CHECK ((latitude IS NULL) = (longitude IS NULL))
);
CREATE INDEX ix_venues_club ON venues (club_id);
-- Nomes únicos por clube (sem distinguir maiúsculas) entre os locais não arquivados.
CREATE UNIQUE INDEX ux_venues_club_name ON venues (club_id, lower(name)) WHERE archived_at IS NULL;

-- Local predefinido do torneio (o gestor escolhe-o ao criar o torneio, na 13b). games.venue_id fica para a 16b.
ALTER TABLE tournaments ADD COLUMN default_venue_id uuid NULL REFERENCES venues (id) ON DELETE RESTRICT;
