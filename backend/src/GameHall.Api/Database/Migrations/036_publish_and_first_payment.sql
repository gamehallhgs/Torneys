-- GameHall Torneios - migração 036 (fase 13c-1): publicar torneios e registar o primeiro pagamento. Só ADITIVA.
--  * published_at: quando o torneio saiu de rascunho (o 1.º torneio de um clube precisa de aprovação; depois publica-se direto).
--  * first_payment_at: quando um jogador pagou pela primeira vez. Nunca volta a null (um reembolso ou uma reserva expirada não
--    desbloqueia os campos bloqueados). É preenchido por um gatilho, para valer para QUALQUER via de pagamento (app, simulador, futuro fornecedor).

ALTER TABLE tournaments
  ADD COLUMN published_at     timestamptz NULL,
  ADD COLUMN first_payment_at timestamptz NULL;

UPDATE tournaments SET published_at = created_at WHERE status <> 'draft';

UPDATE tournaments t
SET first_payment_at = s.first_paid
FROM (SELECT tournament_id, min(paid_at) AS first_paid FROM team_members WHERE paid_at IS NOT NULL GROUP BY tournament_id) s
WHERE s.tournament_id = t.id;

CREATE FUNCTION gh_first_payment() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
  UPDATE tournaments SET first_payment_at = NEW.paid_at WHERE id = NEW.tournament_id AND first_payment_at IS NULL;
  RETURN NEW;
END
$$;

CREATE TRIGGER gh_first_payment_trg
  AFTER INSERT OR UPDATE OF paid_at ON team_members
  FOR EACH ROW WHEN (NEW.paid_at IS NOT NULL)
  EXECUTE FUNCTION gh_first_payment();
