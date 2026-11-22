-- GameHall Torneios - migração 024 (fase 10e): passkeys (WebAuthn) do staff. Só ADITIVA.
-- Ver docs/PAINEL_DECISOES.md 2b. Uma passkey é uma linha de staff_mfa_methods com kind = 'passkey'.

ALTER TABLE staff_mfa_methods
  ADD COLUMN credential_id bytea  NULL,   -- identificador público da passkey (o autenticador devolve-o em cada login)
  ADD COLUMN public_key    bytea  NULL,   -- chave pública (COSE); a privada nunca sai do dispositivo do admin
  ADD COLUMN sign_count    bigint NULL,   -- contador do autenticador: se recuar, a passkey pode ter sido clonada
  ADD COLUMN aaguid        uuid   NULL;   -- modelo do autenticador (informativo)

-- Uma passkey só existe quando já foi verificada: tem tudo preenchido e está confirmada.
ALTER TABLE staff_mfa_methods ADD CONSTRAINT ck_staff_mfa_passkey
  CHECK (kind <> 'passkey' OR (credential_id IS NOT NULL AND public_key IS NOT NULL
                               AND sign_count IS NOT NULL AND confirmed_at IS NOT NULL));
-- Um credential_id nunca se repete na plataforma (nem entre contas).
CREATE UNIQUE INDEX ux_staff_mfa_credential ON staff_mfa_methods (credential_id) WHERE credential_id IS NOT NULL;

-- Desafios WebAuthn em curso: ligados à sessão, de uso único e de curta duração (5 min).
CREATE TABLE staff_webauthn_challenges (
  id           uuid        PRIMARY KEY,
  session_id   uuid        NOT NULL REFERENCES staff_sessions (id) ON DELETE CASCADE,
  purpose      text        NOT NULL CHECK (purpose IN ('register', 'login')),
  options_json text        NOT NULL,
  created_at   timestamptz NOT NULL,
  expires_at   timestamptz NOT NULL,
  used_at      timestamptz NULL
);
CREATE INDEX ix_staff_webauthn_challenges ON staff_webauthn_challenges (session_id, purpose, created_at DESC);
