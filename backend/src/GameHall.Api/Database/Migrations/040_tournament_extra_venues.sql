-- 13c-4: um torneio pode ter mais do que um local. O local principal continua em tournaments.default_venue_id
-- (é ele que dá o nome/morada/concelho do torneio); os restantes ficam aqui, por ordem.
CREATE TABLE IF NOT EXISTS tournament_extra_venues (
  tournament_id uuid     NOT NULL REFERENCES tournaments (id) ON DELETE CASCADE,
  venue_id      uuid     NOT NULL REFERENCES venues (id) ON DELETE RESTRICT,
  position      smallint NOT NULL DEFAULT 0,
  PRIMARY KEY (tournament_id, venue_id)
);
CREATE INDEX IF NOT EXISTS ix_tournament_extra_venues_venue ON tournament_extra_venues (venue_id);
