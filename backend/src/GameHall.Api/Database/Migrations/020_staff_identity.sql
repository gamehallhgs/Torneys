-- GameHall Torneios - migração 020 (fase 10a): clubes, staff, convites e email único entre jogadores e staff.
-- Só ADITIVA: não apaga nem altera dados existentes. Ver docs/PAINEL_DECISOES.md 2b.
-- Ficam para os passos seguintes: sessões, MFA e auditoria do staff (10b a 10d).

-- ============================================================================
-- 1. Clubes
-- ============================================================================
-- Sem dados fiscais (ficam numa tabela própria na fase 12b). Nunca se apagam clubes: só se suspendem.
CREATE TABLE clubs (
  id            uuid        PRIMARY KEY,
  name          text        NOT NULL CHECK (char_length(btrim(name)) BETWEEN 2 AND 120),
  status        text        NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'suspended')),
  suspended_at  timestamptz NULL,
  created_at    timestamptz NOT NULL DEFAULT now(),
  updated_at    timestamptz NOT NULL DEFAULT now(),
  CONSTRAINT ck_clubs_suspended_at CHECK ((status = 'suspended') = (suspended_at IS NOT NULL))
);
CREATE UNIQUE INDEX ux_clubs_name ON clubs (lower(btrim(name)));

CREATE FUNCTION gh_forbid_delete() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  RAISE EXCEPTION 'Não se apagam linhas de %: usa um estado (ex.: suspenso).', TG_TABLE_NAME
    USING ERRCODE = 'restrict_violation';
END
$$;

CREATE TRIGGER trg_clubs_no_delete BEFORE DELETE ON clubs
  FOR EACH ROW EXECUTE FUNCTION gh_forbid_delete();

-- ============================================================================
-- 2. Staff (admins, gestores e árbitros). Vive à parte dos jogadores (tabela users).
-- ============================================================================
CREATE TABLE staff_users (
  id                  uuid        PRIMARY KEY,
  role                text        NOT NULL CHECK (role IN ('admin', 'manager', 'referee')),
  club_id             uuid        NULL REFERENCES clubs (id) ON DELETE RESTRICT,
  email               text        NOT NULL CONSTRAINT ck_staff_users_email_lower CHECK (email = lower(email)),
  display_name        text        NOT NULL CHECK (char_length(btrim(display_name)) BETWEEN 1 AND 100),
  password_hash       text        NOT NULL,                      -- Argon2id (nunca a palavra-passe)
  status              text        NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'disabled')),
  failed_login_count  integer     NOT NULL DEFAULT 0,
  locked_until        timestamptz NULL,
  disabled_at         timestamptz NULL,
  created_at          timestamptz NOT NULL DEFAULT now(),
  updated_at          timestamptz NOT NULL DEFAULT now(),
  -- admin não tem clube; gestor e árbitro têm sempre um.
  CONSTRAINT ck_staff_users_club_by_role CHECK (
    (role = 'admin' AND club_id IS NULL) OR (role IN ('manager', 'referee') AND club_id IS NOT NULL)),
  CONSTRAINT ck_staff_users_disabled_at CHECK ((status = 'disabled') = (disabled_at IS NOT NULL))
);
CREATE UNIQUE INDEX ux_staff_users_email ON staff_users (email);
CREATE INDEX ix_staff_users_club ON staff_users (club_id) WHERE club_id IS NOT NULL;
-- Um gestor ativo por clube.
CREATE UNIQUE INDEX ux_staff_one_active_manager ON staff_users (club_id) WHERE role = 'manager' AND status = 'active';

-- O papel e o clube de uma conta não mudam (a transferência do gestor muda o email e as credenciais, não o clube).
CREATE FUNCTION gh_staff_role_club_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  IF NEW.role IS DISTINCT FROM OLD.role OR NEW.club_id IS DISTINCT FROM OLD.club_id THEN
    RAISE EXCEPTION 'O papel e o clube de uma conta de staff não se alteram.'
      USING ERRCODE = 'restrict_violation';
  END IF;
  RETURN NEW;
END
$$;

CREATE TRIGGER trg_staff_users_role_club_immutable BEFORE UPDATE ON staff_users
  FOR EACH ROW EXECUTE FUNCTION gh_staff_role_club_immutable();

-- ============================================================================
-- 3. Convites de staff. Só o hash do token fica guardado (SHA-256 em hexadecimal do texto do token,
--    o mesmo que Hashing.Sha256Hex). A conta só nasce quando o convite é aceite (10b).
-- ============================================================================
CREATE TABLE staff_invitations (
  id                 uuid        PRIMARY KEY,
  token_hash         text        NOT NULL,
  email              text        NOT NULL CONSTRAINT ck_staff_invitations_email_lower CHECK (email = lower(email)),
  role               text        NOT NULL CHECK (role IN ('admin', 'manager', 'referee')),
  club_id            uuid        NULL REFERENCES clubs (id) ON DELETE RESTRICT,
  invited_by         uuid        NULL REFERENCES staff_users (id) ON DELETE RESTRICT,   -- nulo: criado no servidor (1.º admin)
  status             text        NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'accepted', 'revoked')),
  created_at         timestamptz NOT NULL DEFAULT now(),
  expires_at         timestamptz NOT NULL,
  accepted_at        timestamptz NULL,
  accepted_staff_id  uuid        NULL REFERENCES staff_users (id) ON DELETE RESTRICT,
  revoked_at         timestamptz NULL,
  CONSTRAINT ck_staff_invitations_club_by_role CHECK (
    (role = 'admin' AND club_id IS NULL) OR (role IN ('manager', 'referee') AND club_id IS NOT NULL)),
  CONSTRAINT ck_staff_invitations_expiry CHECK (expires_at > created_at),
  CONSTRAINT ck_staff_invitations_state CHECK (
    (status = 'pending'  AND accepted_at IS NULL     AND accepted_staff_id IS NULL     AND revoked_at IS NULL) OR
    (status = 'accepted' AND accepted_at IS NOT NULL AND accepted_staff_id IS NOT NULL AND revoked_at IS NULL) OR
    (status = 'revoked'  AND revoked_at IS NOT NULL  AND accepted_at IS NULL           AND accepted_staff_id IS NULL))
);
CREATE UNIQUE INDEX ux_staff_invitations_token ON staff_invitations (token_hash);
-- Só um convite pendente por email («reenviar» revoga o anterior).
CREATE UNIQUE INDEX ux_staff_invitations_pending_email ON staff_invitations (email) WHERE status = 'pending';
CREATE INDEX ix_staff_invitations_club ON staff_invitations (club_id) WHERE club_id IS NOT NULL;

-- ============================================================================
-- 4. Email único entre jogadores e staff, garantido pela base de dados.
--    Cada conta (jogador ou staff) tem exatamente uma linha aqui; o email é a chave primária.
-- ============================================================================
CREATE TABLE email_registry (
  email       text        NOT NULL,
  owner_type  text        NOT NULL CHECK (owner_type IN ('player', 'staff')),
  owner_id    uuid        NOT NULL,
  created_at  timestamptz NOT NULL DEFAULT now(),
  CONSTRAINT pk_email_registry PRIMARY KEY (email),
  CONSTRAINT ux_email_registry_owner UNIQUE (owner_type, owner_id)
);

-- Preenche com os jogadores que já existem. Se houver dois emails iguais a menos de maiúsculas/minúsculas,
-- esta instrução falha de propósito e a migração inteira é desfeita (nada fica a meio).
INSERT INTO email_registry (email, owner_type, owner_id)
SELECT lower(email), 'player', id FROM users;

CREATE FUNCTION gh_email_registry_sync() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
  v_type text := TG_ARGV[0];
BEGIN
  IF TG_OP = 'DELETE' THEN
    DELETE FROM email_registry WHERE owner_type = v_type AND owner_id = OLD.id;
    RETURN OLD;
  END IF;

  -- Um email já usado por outra conta viola pk_email_registry (código 23505), o que desfaz a operação inteira.
  INSERT INTO email_registry (email, owner_type, owner_id)
  VALUES (lower(NEW.email), v_type, NEW.id)
  ON CONFLICT (owner_type, owner_id) DO UPDATE SET email = EXCLUDED.email;
  RETURN NEW;
END
$$;

CREATE TRIGGER trg_users_email_registry
  AFTER INSERT OR UPDATE OF email ON users
  FOR EACH ROW EXECUTE FUNCTION gh_email_registry_sync('player');
CREATE TRIGGER trg_users_email_registry_delete
  AFTER DELETE ON users
  FOR EACH ROW EXECUTE FUNCTION gh_email_registry_sync('player');

CREATE TRIGGER trg_staff_users_email_registry
  AFTER INSERT OR UPDATE OF email ON staff_users
  FOR EACH ROW EXECUTE FUNCTION gh_email_registry_sync('staff');
CREATE TRIGGER trg_staff_users_email_registry_delete
  AFTER DELETE ON staff_users
  FOR EACH ROW EXECUTE FUNCTION gh_email_registry_sync('staff');

-- ============================================================================
-- 5. Os jogadores são sempre jogadores: o staff vive só em staff_users.
--    (A restrição antiga 0..3 mantém-se; esta junta-se a ela. Falha se existir algum utilizador com role <> 0.)
-- ============================================================================
ALTER TABLE users ADD CONSTRAINT ck_users_player_only CHECK (role = 0);
