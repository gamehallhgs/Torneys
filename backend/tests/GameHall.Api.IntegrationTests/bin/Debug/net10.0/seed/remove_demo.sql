-- Remove TODOS os dados de demonstração (e só esses). Seguro de correr várias vezes.
-- Equipas, jogos, eventos e destaques são apagados em cascata com os torneios; apagamos também por is_demo.
BEGIN;
-- Equipas criadas por "team-sim ACTION=fill-all" (líder falso sim.*@gamehall.sim). Os jogadores falsos são is_demo e saem abaixo.
DELETE FROM teams WHERE host_user_id IN (SELECT id FROM users WHERE email LIKE 'sim.%@gamehall.sim');
DELETE FROM teams WHERE is_demo;
DELETE FROM tournaments WHERE is_demo;
DELETE FROM users WHERE is_demo;
COMMIT;
SELECT 'Dados de demonstração removidos.' AS resultado;
