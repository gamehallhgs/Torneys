-- GameHall Torneios - migração 026 (fase 12b): dados mínimos do clube e transferência da conta do gestor. Só ADITIVA.
-- Ver docs/PAINEL_DECISOES.md (clube e gestor) e 12a (pedidos com dois admins).

-- Dados mínimos do clube (os restantes campos ficam à espera da decisão da equipa). Todos opcionais na base de dados;
-- a API exige nome, email de contacto e localidade quando o admin cria o clube.
ALTER TABLE clubs
  ADD COLUMN contact_email text NULL CHECK (contact_email IS NULL OR char_length(contact_email) <= 254),
  ADD COLUMN district      text NULL CHECK (district     IS NULL OR char_length(btrim(district))     BETWEEN 1 AND 100),
  ADD COLUMN municipality  text NULL CHECK (municipality IS NULL OR char_length(btrim(municipality)) BETWEEN 1 AND 100),
  ADD COLUMN parish        text NULL CHECK (parish       IS NULL OR char_length(btrim(parish))       BETWEEN 1 AND 100);

-- Convite de TRANSFERÊNCIA: em vez de criar uma conta nova, o convite entrega a conta existente (mesma linha de
-- staff_users, para manter o historial e a auditoria) ao novo titular, que escolhe nome e palavra-passe.
ALTER TABLE staff_invitations
  ADD COLUMN for_staff_id uuid NULL REFERENCES staff_users (id) ON DELETE RESTRICT,
  ADD CONSTRAINT ck_staff_invitations_transfer_manager CHECK (for_staff_id IS NULL OR role = 'manager');
