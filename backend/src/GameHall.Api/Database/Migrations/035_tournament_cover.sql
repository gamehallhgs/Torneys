-- 13b-4: imagem de capa do torneio (uma, opcional). Guarda-se só a chave do ficheiro (muda a cada envio, serve de versão da cache).
ALTER TABLE tournaments ADD COLUMN IF NOT EXISTS cover_key uuid;
