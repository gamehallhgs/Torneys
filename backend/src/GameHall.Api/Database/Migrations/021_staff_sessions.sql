-- GameHall Torneios - migração 021 (fase 10b): sessões do staff por cookie. Só ADITIVA.
-- Ver docs/PAINEL_DECISOES.md 2b. O MFA que passa uma sessão de «pending_mfa» a «active» chega no 10c.

CREATE TABLE staff_sessions (
  id                uuid        PRIMARY KEY,
  staff_id          uuid        NOT NULL REFERENCES staff_users (id) ON DELETE RESTRICT,
  token_hash        text        NOT NULL,                 -- SHA-256 (hex) do cookie; o cookie em si nunca é guardado
  state             text        NOT NULL DEFAULT 'pending_mfa' CHECK (state IN ('pending_mfa', 'active')),
  created_at        timestamptz NOT NULL,
  last_seen_at      timestamptz NOT NULL,
  mfa_verified_at   timestamptz NULL,
  mfa_failed_count  integer     NOT NULL DEFAULT 0,
  ip_hash           text        NULL,
  user_agent        text        NULL CHECK (user_agent IS NULL OR char_length(user_agent) <= 200),
  ended_at          timestamptz NULL,
  ended_reason      text        NULL CHECK (ended_reason IN
    ('logout', 'idle', 'expired', 'replaced', 'mfa_failed', 'account_disabled', 'password_changed', 'revoked')),
  CONSTRAINT ck_staff_sessions_ended CHECK ((ended_at IS NULL) = (ended_reason IS NULL)),
  CONSTRAINT ck_staff_sessions_state_mfa CHECK ((state = 'active') = (mfa_verified_at IS NOT NULL))
);
CREATE UNIQUE INDEX ux_staff_sessions_token ON staff_sessions (token_hash);
CREATE INDEX ix_staff_sessions_open ON staff_sessions (staff_id, last_seen_at) WHERE ended_at IS NULL;

-- Valores por defeito (o admin muda-os na tabela; o painel de admin vem mais tarde). ON CONFLICT: não pisa valores já mudados.
INSERT INTO platform_settings (key, value) VALUES
  ('staff_idle_minutes_manager_admin', '30'),   -- inatividade máxima: gestor e admin
  ('staff_idle_minutes_referee',       '120'),  -- inatividade máxima: árbitro (por causa dos jogos)
  ('staff_absolute_hours',             '12'),   -- duração máxima de uma sessão, haja ou não atividade
  ('staff_max_sessions_manager',       '2'),    -- sessões em simultâneo do gestor
  ('staff_max_sessions_other',         '10')    -- teto de segurança para admin e árbitro
ON CONFLICT (key) DO NOTHING;
