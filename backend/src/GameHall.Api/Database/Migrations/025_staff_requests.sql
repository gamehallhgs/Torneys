-- GameHall Torneios - migração 025 (fase 12a): pedidos ao admin e aprovação por dois admins. Só ADITIVA.
-- Ver docs/PAINEL_DECISOES.md 2 («aprovação por dois admins») e 12 («pedidos»).
-- Um pedido é aberto por um admin e só executa quando OUTRO admin o aprova (com reautenticação recente).

CREATE TABLE staff_requests (
  id              uuid        PRIMARY KEY,
  kind            text        NOT NULL CHECK (char_length(kind) BETWEEN 1 AND 50),      -- 'mfa_reset', 'admin_disable'... (o código conhece os tipos)
  status          text        NOT NULL DEFAULT 'pending'
                              CHECK (status IN ('pending', 'executed', 'rejected', 'cancelled', 'expired')),
  requested_by    uuid        NOT NULL REFERENCES staff_users (id) ON DELETE RESTRICT,
  target_staff_id uuid        NULL REFERENCES staff_users (id) ON DELETE RESTRICT,     -- a conta sobre a qual se pede a ação
  reason          text        NOT NULL CHECK (char_length(btrim(reason)) BETWEEN 1 AND 1000),
  payload         jsonb       NOT NULL DEFAULT '{}'::jsonb,                              -- dados extra de tipos futuros
  created_at      timestamptz NOT NULL,
  expires_at      timestamptz NOT NULL,
  decided_by      uuid        NULL REFERENCES staff_users (id) ON DELETE RESTRICT,     -- quem aprovou ou rejeitou
  decision_note   text        NULL CHECK (decision_note IS NULL OR char_length(decision_note) <= 1000),
  executed_at     timestamptz NULL,
  closed_at       timestamptz NULL,
  failure_code    text        NULL CHECK (failure_code IS NULL OR char_length(failure_code) <= 100),  -- porque ficou sem efeito na aprovação
  CONSTRAINT ck_staff_requests_expiry CHECK (expires_at > created_at),
  -- Quem pede nunca decide (também garantido na base de dados, não só no código).
  CONSTRAINT ck_staff_requests_two_people CHECK (decided_by IS NULL OR decided_by <> requested_by),
  -- Estados coerentes: um pedido aberto não tem decisão; executado tem decisão e data; cancelado/expirado não têm decisor.
  CONSTRAINT ck_staff_requests_state CHECK (
    (status = 'pending'   AND decided_by IS NULL     AND closed_at IS NULL     AND executed_at IS NULL) OR
    (status = 'executed'  AND decided_by IS NOT NULL AND closed_at IS NOT NULL AND executed_at IS NOT NULL) OR
    (status = 'rejected'  AND decided_by IS NOT NULL AND closed_at IS NOT NULL AND executed_at IS NULL) OR
    (status IN ('cancelled', 'expired') AND decided_by IS NULL AND closed_at IS NOT NULL AND executed_at IS NULL))
);

-- Só um pedido aberto do mesmo tipo para a mesma conta.
CREATE UNIQUE INDEX ux_staff_requests_open ON staff_requests (kind, target_staff_id) WHERE status = 'pending';
CREATE INDEX ix_staff_requests_status ON staff_requests (status, created_at DESC);
CREATE INDEX ix_staff_requests_expiry ON staff_requests (expires_at) WHERE status = 'pending';

INSERT INTO platform_settings (key, value) VALUES
  ('staff_request_expiry_hours', '24')   -- horas até um pedido por aprovar expirar
ON CONFLICT (key) DO NOTHING;
