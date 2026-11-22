-- GameHall Torneios - migração 023 (fase 10d): auditoria do staff, só de ACRESCENTAR (append-only). Só ADITIVA.
-- Ver docs/PAINEL_DECISOES.md 2b. O audit_log dos jogadores não muda.

CREATE TABLE staff_audit_log (
  id            bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
  at            timestamptz NOT NULL,
  actor_id      uuid        NULL REFERENCES staff_users (id) ON DELETE RESTRICT,   -- NULL = sistema / comando no servidor
  actor_role    text        NOT NULL CHECK (actor_role IN ('admin', 'manager', 'referee', 'system')),
  club_id       uuid        NULL REFERENCES clubs (id) ON DELETE RESTRICT,         -- clube a que a ação diz respeito
  action        text        NOT NULL CHECK (char_length(action) BETWEEN 1 AND 100),
  target_type   text        NOT NULL CHECK (char_length(target_type) BETWEEN 1 AND 50),
  target_id     text        NULL CHECK (target_id IS NULL OR char_length(target_id) <= 100),
  before_data   jsonb       NULL,
  after_data    jsonb       NULL,
  reason        text        NULL CHECK (reason IS NULL OR char_length(reason) <= 1000),
  ip_hash       text        NULL,
  session_id    uuid        NULL,                                                  -- sem FK de propósito: as sessões podem ser limpas, a auditoria não
  CONSTRAINT ck_staff_audit_actor CHECK ((actor_role = 'system') = (actor_id IS NULL))
);
CREATE INDEX ix_staff_audit_at ON staff_audit_log (at DESC, id DESC);
CREATE INDEX ix_staff_audit_club ON staff_audit_log (club_id, at DESC) WHERE club_id IS NOT NULL;
CREATE INDEX ix_staff_audit_actor ON staff_audit_log (actor_id, at DESC) WHERE actor_id IS NOT NULL;

-- Append-only: nem o código da API consegue alterar ou apagar o que já foi escrito.
CREATE FUNCTION staff_audit_log_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  RAISE EXCEPTION 'staff_audit_log é só de acrescentar (% recusado)', TG_OP USING ERRCODE = 'restrict_violation';
END $$;

CREATE TRIGGER trg_staff_audit_no_update_delete
  BEFORE UPDATE OR DELETE ON staff_audit_log
  FOR EACH ROW EXECUTE FUNCTION staff_audit_log_immutable();

CREATE TRIGGER trg_staff_audit_no_truncate
  BEFORE TRUNCATE ON staff_audit_log
  FOR EACH STATEMENT EXECUTE FUNCTION staff_audit_log_immutable();
