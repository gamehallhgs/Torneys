-- GameHall Torneios - migração 022 (fase 10c): MFA do staff. Só ADITIVA.
-- Ver docs/PAINEL_DECISOES.md 2b. As passkeys (WebAuthn) acrescentam as suas colunas no passo 10e.

-- Métodos de MFA de cada conta. Por agora só 'totp'; o tipo 'passkey' fica já permitido para o 10e.
CREATE TABLE staff_mfa_methods (
  id             uuid        PRIMARY KEY,
  staff_id       uuid        NOT NULL REFERENCES staff_users (id) ON DELETE RESTRICT,
  kind           text        NOT NULL CHECK (kind IN ('totp', 'passkey')),
  label          text        NOT NULL DEFAULT '' CHECK (char_length(label) <= 80),
  secret_enc     text        NULL,                 -- TOTP: segredo cifrado com AES-GCM (nunca em claro)
  confirmed_at   timestamptz NULL,                 -- NULL = registo começado mas ainda não confirmado com um código
  last_used_step bigint      NULL,                 -- TOTP: último intervalo de 30 s aceite (impede reutilizar o mesmo código)
  created_at     timestamptz NOT NULL,
  last_used_at   timestamptz NULL,
  CONSTRAINT ck_staff_mfa_totp_secret CHECK (kind <> 'totp' OR secret_enc IS NOT NULL)
);
-- Um só TOTP por conta (confirmado ou por confirmar).
CREATE UNIQUE INDEX ux_staff_mfa_one_totp ON staff_mfa_methods (staff_id) WHERE kind = 'totp';
CREATE INDEX ix_staff_mfa_staff ON staff_mfa_methods (staff_id);

-- Códigos de recuperação: só o hash (HMAC com a chave do MFA); cada um serve uma única vez.
CREATE TABLE staff_recovery_codes (
  id         uuid        PRIMARY KEY,
  staff_id   uuid        NOT NULL REFERENCES staff_users (id) ON DELETE RESTRICT,
  code_hash  text        NOT NULL,
  created_at timestamptz NOT NULL,
  used_at    timestamptz NULL
);
CREATE UNIQUE INDEX ux_staff_recovery_hash ON staff_recovery_codes (staff_id, code_hash);
CREATE INDEX ix_staff_recovery_unused ON staff_recovery_codes (staff_id) WHERE used_at IS NULL;

-- Código por email (árbitros sem TOTP): ligado a uma sessão, de uso único e de curta duração.
CREATE TABLE staff_email_codes (
  id         uuid        PRIMARY KEY,
  staff_id   uuid        NOT NULL REFERENCES staff_users (id) ON DELETE RESTRICT,
  session_id uuid        NOT NULL REFERENCES staff_sessions (id) ON DELETE CASCADE,
  purpose    text        NOT NULL CHECK (purpose IN ('login', 'reauth')),
  code_hash  text        NOT NULL,
  created_at timestamptz NOT NULL,
  expires_at timestamptz NOT NULL,
  used_at    timestamptz NULL
);
CREATE INDEX ix_staff_email_codes_session ON staff_email_codes (session_id, created_at DESC);

-- Reautenticação: quando foi a última vez que a sessão provou o MFA para uma ação crítica.
ALTER TABLE staff_sessions ADD COLUMN reauth_at timestamptz NULL;

INSERT INTO platform_settings (key, value) VALUES
  ('staff_reauth_minutes',    '5'),  -- janela em que uma reautenticação vale para ações críticas
  ('staff_admin_min_methods', '1')   -- métodos de MFA que um admin precisa para entrar; passa a 2 no passo 10e (passkey + TOTP)
ON CONFLICT (key) DO NOTHING;
