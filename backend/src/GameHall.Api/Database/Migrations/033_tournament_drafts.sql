-- GameHall Torneios - migração 033 (fase 13b): rascunhos de torneio criados pelo gestor. Só ADITIVA.
-- A comissão (%) é copiada das Definições quando o rascunho é criado e só o admin a altera (13c).
ALTER TABLE tournaments
  ADD COLUMN commission_percent numeric(5,2) NULL CHECK (commission_percent IS NULL OR commission_percent BETWEEN 0 AND 100),
  ADD COLUMN created_by uuid NULL REFERENCES staff_users (id) ON DELETE SET NULL;
