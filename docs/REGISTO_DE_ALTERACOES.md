# GameHall Torneios — Registo de alterações (desenvolvimento)

Registo temporal do que foi feito em cada passo, para poderes verificar. Cada entrada diz: **o quê**, **onde**, **como foi verificado** (e o que **não** foi), **como testar à mão**, **o que pode partir** e **que log colar** se algo correr mal.
Legenda: ✅ verificado a sério · ⚠️ escrito mas **não compilado nem executado** · 🟡 decisão tomada por mim, a confirmar.

---

## 2026-12-06 — Passo 15c-1: contestação da exclusão (servidor + painel do admin)

Estado: ⚠️ **escrito, a validar pelo Hugo.** Backend **não compilado nem executado por mim** (sem dotnet) e Flutter não corrido: contam `make test`, `make test-integration`, `flutter analyze/test`. Web (140 testes, tsc e eslint limpos) verificado por mim. A página da app do jogador é a **15c-2** (só depois de validares esta).

### Decisões do Hugo (2026-12-05)
Só a exclusão por violar as regras é contestável (a «retirada pelo gestor» não, porque não avisa a equipa). Só o líder contesta, em 7 dias desde a exclusão, uma vez por equipa e por torneio; se ninguém da equipa pagou não há contestação (a equipa fica só fora). O aviso de exclusão fica fixo na app do líder até ele recusar contestar, e desaparece passados os 7 dias sem contestar. Decisão por **2 admins diferentes**, ambos com reautenticação: um propõe (aceitar/rejeitar + resposta escrita), o outro confirma ou contraria (volta a pendente). Equipa excluída **nunca volta ao torneio** (jogos só são repostos se o gestor desfizer nos 30 s); contestação aceite gera pedido de reembolso (o que os jogadores pagaram). Avisos: admins por email; gestor vê no painel; resposta ao líder e membros por push, app e email. O gestor não decide nem responde.

### O que mudou
- Migração **049**: tabela `team_contests` (uma por equipa; estados `pending → proposed → accepted/rejected`) e `teams.contest_declined_at`. Usei uma tabela própria (e não o motor de pedidos) porque quem abre é um jogador e a decisão é «propor + confirmar».
- API do jogador (precisa de sessão de jogador): `GET /api/v1/teams/{id}/exclusion` (estado, `canContest`, `pinned`, prazo), `POST …/contest` (`message` 20–1000), `POST …/contest/decline`. Erros: 403 `contest_not_leader`, 409 `contest_not_allowed`. Auditoria `team.contested` e `team.contest_declined`; email a todos os admins ativos.
- API do admin: `GET /api/v1/staff/team-contests?status=open|accepted|rejected`, `POST …/{id}/propose` (`decision` accept|reject + `note`), `…/confirm`, `…/oppose`. Todas com reautenticação; erros 403 `contest_same_admin`, 409 `contest_wrong_status`. Ao confirmar «aceitar»: regista o reembolso em `refunds_due` (se houve pagamentos), a equipa continua excluída e os jogos ficam como estão. Auditoria `team.contest_proposed`, `team.contest_proposal_opposed`, `team.contest_accepted`, `team.contest_rejected`. Os membros recebem a notificação `team_contest_decided` (push, app e email) com a resposta; email aos outros admins quando há proposta.
- `team_excluded` passa a levar o `teamId` (para a app abrir a contestação). `GET …/roster` devolve `contest` por equipa (o gestor vê o estado).
- Painel: novo menu **Contestações** (só admin) com a lista «Por decidir / Aceites / Rejeitadas», proposta, confirmação, «Contrariar» e pedido de reautenticação; o ecrã «Jogos» do gestor mostra «Contestação: …» na equipa excluída.
- Flutter: só a constante do novo tipo de notificação.
- Testes: unitários +1 (**500**), integração +3 (407 → **410**), web +2 (**140**), Flutter 175.

### Como testar à mão (ainda não há ecrã na app: usa SQL e curl, ou espera pela 15c-2)
1. Preparar: excluir uma equipa com pagamentos (15b) e esperar 45 s pelo aviso; garantir que um jogador pagou: `UPDATE team_members SET paid_at = now() WHERE team_id = '<equipa>';` e `UPDATE teams SET payment_mode = 'split', share_cents = 500 WHERE id = '<equipa>';`
2. Contestar como líder (token de jogador): `curl -X POST …/api/v1/teams/<equipa>/contest -H "Authorization: Bearer <token>" -H "Content-Type: application/json" -d '{"message":"Peço que revejam a exclusão da nossa equipa."}'`. Alternativa sem curl: `INSERT INTO team_contests (id, tournament_id, team_id, message) VALUES (gen_random_uuid(), '<torneio>', '<equipa>', 'Peço que revejam a exclusão da nossa equipa.');`
3. Painel (admin) → **Contestações**: propor aceitar com resposta (pede o código); precisas de um 2.º admin para confirmar (receita SQL do convite de admin de testes) ou, para ver só o fluxo, verificar que o botão «Confirmar» não aparece a quem propôs.
4. Como 2.º admin: «Contrariar» (volta a pendente) ou «Confirmar decisão». Em «Reembolsos» aparece o valor (aceite). Nas notificações dos jogadores aparece «Contestação decidida».
5. Gestor: ecrã «Jogos» → «Gerir equipas»: a equipa mostra «Contestação: …».
6. Prazo: `UPDATE teams SET withdrawn_at = now() - interval '8 days' WHERE id = '<equipa>';` e o `POST …/contest` devolve 409.

### O que pode partir
Migração 049; SQL das listas (alias `x` no `/roster`, que agora junta `team_contests`); injeção de `IEmailSender`/`ILoggerFactory` nos endpoints; testes de regras de entrega.

### Logs a colar se falhar
Saída de `make test-integration`, `make test`, `make web-test` e `docker compose logs api --tail 100`.

---

## 2026-12-05 — Passo 15b: excluir uma equipa que violou as regras (com 30 s para desfazer)

Estado: ⚠️ **escrito, a validar pelo Hugo.** Backend **não compilado nem executado por mim** (sem dotnet) e Flutter não corrido: contam `make test`, `make test-integration`, `flutter analyze/test`. Web (138 testes, tsc e eslint limpos) verificado por mim. 14k, 15a e a correção do admin validadas.

### Decisões do Hugo (2026-12-05)
Só o gestor exclui (o admin só vê), só com inscrições fechadas ou torneio a decorrer e não suspenso; motivo obrigatório e regra violada opcional; mesma mecânica da 14i (jogos anulados / vitória 1–0, recálculo) com pré-visualização; **sem reembolso automático nem registo** na tabela de reembolsos (a equipa contacta a GameHall se quiser contestar); aviso por push, app e email a todos os membros; auditoria; o gestor pode **desfazer em 30 segundos** (era 5 min, depois 1 min, ficou 30 s); passado esse tempo só por contestação (15c). Desfazer é recusado se algum jogo afetado foi alterado entretanto; os avisos só saem passado esse tempo (se desfizer a tempo ninguém recebe nada).

### O que mudou
- Migração **048**: `teams.withdrawn_kind` passa a aceitar `excluded`; colunas `excluded_rule`, `exclusion_undo` (estado dos jogos antes/depois, em jsonb) e `exclusion_notified_at`.
- `POST …/teams/{id}/withdraw` aceita `kind = "excluded"` e `rule` (máx. 200). Com `preview` só mostra o que muda (e o aviso de reembolso). Auditoria `team.excluded`.
- `POST …/teams/{id}/exclusion/undo` (só gestor): repõe a equipa e os jogos. Erros 409: `exclusion_undo_expired` (passaram 30 s, já avisados, ou não é uma exclusão) e `exclusion_undo_conflict` (um jogo afetado foi alterado). Auditoria `team.exclusion_undone`.
- `GET …/roster` devolve `excludedRule` e `undoSecondsLeft` (e `undoSeconds`).
- Avisos: nova notificação `team_excluded` (app, push e email) criada pelo `NotificationDispatcher` (de 15 em 15 s) só 30 s depois da exclusão, uma vez por equipa; equipas de demonstração nunca avisam. O aviso pode por isso chegar até cerca de 45 s depois.
- Painel (ecrã «Jogos» → «Equipas e jogos especiais»): nova opção «Excluída por violar as regras» com «Regra violada (opcional)», aviso dos 30 s e do reembolso; botão «Desfazer exclusão» enquanto dura a janela (desaparece sozinho); a lista mostra «Saiu — Excluída por violar as regras: motivo (regra: …)». App Flutter: o tipo `team_excluded` aparece nas notificações como os outros avisos de torneio.
- Testes: unitários +1 (**499**; e 2 testes existentes das regras de entrega atualizados), integração **+3** (404 → **407**), web +2 (**138**), Flutter 175 sem alterações.

### Correção (2026-12-05, depois dos testes do Hugo)
Integração 406/407: o teste «An_excluded_team_is_annulled_…» esperava avisos para uma equipa sem jogadores (as equipas do `ClosedTournamentAsync` não têm membros). **Erro só do teste**: passa a juntar 2 jogadores à equipa e espera 2 avisos. Código de produção sem alterações.

### Como testar à mão
1. Torneio com jogos gerados e inscrições fechadas, gestor: «Jogos» → «Gerir equipas e jogos» → «Retirar» numa equipa → «Porquê sai» = «Excluída por violar as regras», regra e motivo → «Ver o que muda» → «Confirmar saída».
2. Desfazer: logo a seguir carregar em «Desfazer exclusão» (30 s): a equipa volta e os jogos ficam como estavam. Auditoria: `team.excluded` e `team.exclusion_undone`. Ninguém recebe aviso.
3. Aviso: excluir de novo e esperar mais de 45 s; os membros recebem na app (centro de notificações), push (se tiverem) e email («Equipa excluída… Regra violada…»). O botão «Desfazer» já desapareceu; a API responde 409 `exclusion_undo_expired`.
4. Alterar um jogo afetado dentro dos 30 s (por exemplo «Repor jogo») e tentar desfazer: recusado (`exclusion_undo_conflict`).
5. Admin: vê a equipa com «Saiu»/motivo na lista; não tem botões de alteração. Outro clube: 404.
6. SQL útil para não esperar: `UPDATE teams SET withdrawn_at = now() - interval '1 minute' WHERE id = '…';` (e esperar 15 s pelo envio).

### O que pode partir
Migração 048 (o `DO $$` apaga a restrição antiga de `withdrawn_kind` pelo nome encontrado); SQL do `desfazer` (casts de jsonb → colunas); testes de regras de entrega; serialização do estado dos jogos.

### Logs a colar se falhar
Saída de `make test-integration` (testes que falham) e `docker compose logs api --tail 100`; se a migração falhar, a mensagem completa do arranque da API.

---

## 2026-12-05 — Correção 15a: o admin não via equipas

Estado: ✅ só painel (tsc e eslint limpos, **136** testes web); backend sem alterações.
Causa: a API já deixava o admin ver equipas e jogadores, mas a página «Torneios» do admin não tinha botão (o «Ver equipas» só existia na página do gestor). Corrigido: cada torneio na página «Torneios» do admin tem «Ver equipas» e, em cada equipa, «Ver jogadores» (cada consulta auditada). +1 teste web.
Como testar: entrar como admin → Torneios → «Ver equipas» → «Ver jogadores».

---

## 2026-12-04 — Passos 14k e 15a: arranque só com jogos publicados; jogadores de cada equipa

Estado: ⚠️ **escrito, a validar pelo Hugo.** Backend **não compilado nem executado por mim** (sem dotnet): contam `make test` e `make test-integration`. Web (135 testes, tsc e eslint limpos) verificado por mim. 14j validada à mão.

### Decisões do Hugo (2026-12-04)
- **14k:** o torneio não passa a «A decorrer» se os jogos gerados não estiverem publicados.
- **15a:** por jogador mostra-se nome (completo, por agora), idade, género, papel (líder/jogador), se pagou e quando entrou; **sem** email, telefone nem data de nascimento completa. Abre em «Ver equipas» (torneios publicados) e no ecrã «Jogos». Gestor só vê equipas do próprio clube; admin vê todas. Cada consulta fica na auditoria. Equipas que saíram continuam na lista com «Saiu» e o motivo do gestor.

### O que mudou
- `TournamentLifecycleService`: jogos gerados só contam para arrancar o torneio quando `games_published_at` está preenchido (jogos criados à mão continuam a contar). Ecrã «Jogos»: nota «O torneio só passa a “A decorrer” quando os jogos estiverem gerados e publicados.» com as inscrições fechadas e jogos por publicar.
- `GET /api/v1/staff/club-tournaments/{id}/teams/{teamId}/members` (gestor do clube ou admin; outro clube → 404): devolve `team` e `members` (nome, idade, género, líder, pagou, entrou em; líder primeiro). Auditoria `team.members_viewed`. A lista `/teams` passa a incluir `withdrawn` e `withdrawnReason`.
- Painel: botão «Ver jogadores» (carrega só ao clicar) em cada equipa de «Torneios publicados» e na lista do cartão «Equipas e jogos especiais»; etiqueta «Saiu» e motivo.
- Testes: integração **401 + 1 (lifecycle) + 2 (15a) = 404**; web **135**; unitários 498 e Flutter 175 sem alterações.

### Como testar à mão
1. 14k: torneio com inscrições fechadas, jogos gerados mas **não** publicados; `UPDATE tournaments SET closes_at = now() - interval '1 hour'` não basta — pôr jogos com `scheduled_at` no passado e esperar 1 min: continua «Inscrições fechadas». Publicar os jogos: no minuto seguinte passa a «A decorrer».
2. 15a: «Torneios publicados» → «Ver equipas» → «Ver jogadores» numa equipa: tabela com líder primeiro, idade, género, pagou.
3. Retirar uma equipa (ecrã «Jogos»): continua na lista com «Saiu» e o motivo.
4. Admin: vê as equipas de qualquer clube. Gestor de outro clube: 404 na API.
5. Auditoria: uma linha `team.members_viewed` por consulta.

### O que pode partir
SQL do lifecycle (CTE `started`); consulta dos membros (colunas `users.birth_date/gender`); testes que dependiam de jogos gerados a pôr o torneio a decorrer sem publicar.

### Logs a colar se falhar
Saída de `make test-integration` (nomes dos testes que falham) e `docker compose logs api --tail 100`.

---

## 2026-12-04 — Passo 14j: capa de um torneio já publicado

Estado: ⚠️ **escrito, a validar pelo Hugo.** Backend **não compilado nem executado por mim** (sem dotnet): contam `make test` e `make test-integration`. Web (134 testes, tsc e eslint limpos) verificado por mim.
14i-3 validada nos testes (399 integração, 498 unitários, 133 web, 175 Flutter); testes à mão ficaram para depois.

### Decisões do Hugo (2026-12-04)
O gestor muda ou remove a capa em qualquer momento enquanto o torneio não estiver terminado, cancelado nem suspenso; **ninguém é avisado**; mesmas regras da imagem do rascunho (JPG, PNG ou WebP até 5 MB); auditoria («capa alterada», «capa removida», sem motivo); o admin só vê; botões no cartão de cada torneio publicado, com pré-visualização antes de guardar; a imagem antiga é apagada do armazenamento ao trocar ou remover.

### O que mudou
- `PUT/DELETE /api/v1/staff/club-tournaments/{id}/cover` (só o gestor do clube) e `GET …/cover?size=thumb` (gestor e admin). Erros: 409 `cover_wrong_status` (terminado/cancelado), 409 torneio suspenso, 400 imagem inválida, 413 grande de mais, 404 outro clube ou sem capa. Auditoria `tournament.cover_set` e `tournament.cover_removed`. Ficheiros antigos apagados. Os auxiliares das capas dos rascunhos passaram a `internal` para serem reutilizados.
- Painel: em «Torneios publicados» o botão «Capa» (só gestor, escondido se terminado, cancelado ou suspenso) abre a caixa com a capa atual, «Escolher outra imagem» com pré-visualização, «Guardar capa», «Cancelar» e «Remover capa».
- Testes: +2 integração (**401**), +1 web (**134**); unitários 498 e Flutter 175 sem alterações.

### Como testar à mão
1. Torneio publicado do clube (inscrições abertas): em «Torneios publicados» carregar em «Capa», escolher uma imagem JPG/PNG, ver a pré-visualização e «Guardar capa». A miniatura atual aparece; na app o torneio mostra a nova capa.
2. Escolher um PDF (recusado) e uma imagem com mais de 5 MB (recusada).
3. Trocar de novo e «Remover capa»: a app volta ao aspeto sem capa. Confirmar que os ficheiros antigos desapareceram do volume das imagens.
4. Auditoria do clube: `tournament.cover_set` (uma por troca) e `tournament.cover_removed`.
5. Torneio suspenso ou terminado/cancelado: o botão «Capa» não aparece (e a API responde 409).
6. Admin: não tem o botão «Capa» (a API recusa com 403).
7. Nenhuma notificação aos jogadores com equipa.

### Correção (2026-12-04, depois dos testes do Hugo)
- Teste de integração: o SQL que suspendia o torneio não respeitava `ck_tournaments_suspension` (exige `suspended_by` e motivo); corrigido.
- **Erro encontrado à mão:** ao trocar a capa, a app/painel continuava a mostrar a antiga. Causa: o endereço da capa pública (`/tournaments/{id}/cover`) era sempre o mesmo e a resposta tem `Cache-Control: private, max-age=3600`; a app (cache de imagens por endereço) e os navegadores reutilizavam a imagem antiga. Correção: a API pública passa a devolver `coverKey` (muda a cada troca) em cada torneio e a app pede `…/cover?v=<coverKey>`; o painel já usava a chave no endereço. Flutter: `TournamentSummary.coverKey`, `TournamentCover(version:)`.

- **Mesma causa, 2.ª correção:** a app em navegador mostrava a capa antiga mesmo depois de atualizar a página (só noutro navegador aparecia a nova), porque o navegador guardava a imagem uma hora com o mesmo endereço. O endpoint público da capa passa a responder `Cache-Control: private, no-cache` com `ETag` (a chave da capa): o navegador revalida sempre e recebe 304 se não mudou. Nota: a cópia já guardada no navegador (da versão antiga, 1 hora) só desaparece com «Ctrl+Shift+R» ou ao limpar a cache uma vez.

### O que pode partir
Os auxiliares de capa do rascunho passaram de `private` para `internal` (sem mudar o comportamento); nada de migrações.

### Logs a colar
Saída de `make test-integration` e `make web-test` se algo falhar.

---

## 2026-12-04 — Passo 14i-3: o gestor decide os empates totais e os melhores N-ésimos entre grupos

Estado: ⚠️ **escrito, a validar pelo Hugo.** Backend **não compilado nem executado por mim** (sem dotnet): contam `make test` e `make test-integration`. Web (133 testes, tsc e eslint limpos) verificado por mim; Flutter não corrido por mim.
14i-2 validada em 2026-12-04 (396/396 integração).

### Decisões do Hugo (2026-12-04)
Decide no cartão «Classificação» do ecrã «Jogos», com motivo obrigatório e auditoria. A decisão só vale enquanto **as mesmas equipas** continuarem empatadas; se um resultado corrigido mudar o empate, a decisão cai. Só se decide **depois de todos os jogos terminarem**. A decisão altera só a ordem da tabela (painel e app, que passa a dizer «Desempatado pelo gestor»); os lugares da eliminatória («1.º Grupo A») continuam a ser preenchidos à mão com «Pôr equipa num lugar». Tabela extra dos melhores N-ésimos (grupos + eliminatória com vagas extra), com as regras da 14c e a mesma decisão manual. O admin só vê.

### O que mudou
- **Migração 047**: tabela `tie_decisions` (torneio, âmbito `table:<grupo>` ou `best`, conjunto de equipas, ordem decidida, motivo, quem, quando; única por torneio + âmbito + conjunto).
- `StandingsCalculator`: `Compute` e `BuildGroups` aceitam as decisões; equipas com o mesmo lugar formam um conjunto (`TieGroup`), que só é desempatado se houver uma decisão para **exatamente** esse conjunto (`Decided = true`, `Tied = false`). `StandingsGroupDto.Complete` = todos os jogos do grupo terminados ou anulados e pelo menos um jogado. Novo `BuildBest` (tabela dos melhores N-ésimos: nos grupos maiores não contam os jogos contra a última do grupo; o N é «apuradas por grupo + 1» e as vagas vêm da configuração do formato). `TieDecisions` (chaves dos conjuntos).
- `GameStore.TieDecisionsAsync`; a classificação **pública** e a do pódio usam as decisões.
- `GET /api/v1/staff/club-tournaments/{id}/standings` devolve também `canEdit`, `best`, `decisions` (cada uma com `active`: só tem efeito se as mesmas equipas continuarem empatadas).
- `POST …/standings/decisions` (`scope` `table`|`best`, `group`, `teamIds` pela ordem final, `reason`) e `DELETE …/standings/decisions/{id}`: só o gestor do clube, torneio com inscrições fechadas ou a decorrer e não suspenso; erros `tie_not_open` (409), `tie_not_complete` (409), validação 400; tudo auditado (`standings.tie_decided`, `standings.tie_cleared`).
- Painel: no cartão «Classificação», botão «Decidir empate: …» por conjunto empatado (só o gestor e só com o grupo completo), escolher a ordem (Subir/Descer), motivo e «Guardar decisão»; tabela «Melhores N.os classificados» com «Apurado»; lista «Decisões de desempate» com «Desfazer decisão» e «Sem efeito (os resultados mudaram)».
- App: lê `tied`/`decided` e mostra «Equipas com o mesmo lugar: o gestor ainda vai desempatar.» / «Desempatado pelo gestor.».
- Testes: +7 unitários (**503**), +3 integração (**399**), +3 web (**133**), Flutter 175 (asserções novas num teste existente).

### Como testar à mão
1. `make up`. Liga de 3 equipas (`make team-sim ACTION=fill-all TORNEIO="…"`), fechar inscrições (`docker compose exec -T postgres psql -U gamehall -d gamehall -c "UPDATE tournaments SET registration_closes_at = now() - interval '1 minute' WHERE name ILIKE '%NOME%' AND status='registration_open'"`), esperar ~15 s e gerar os jogos no painel («Jogos»).
2. Ver os jogos: `docker compose exec -T postgres psql -U gamehall -d gamehall -c "SELECT g.match_number, h.name AS casa, a.name AS fora FROM games g JOIN teams h ON h.id=g.home_team_id JOIN teams a ON a.id=g.away_team_id WHERE g.tournament_id=(SELECT id FROM tournaments WHERE name ILIKE '%NOME%' LIMIT 1) ORDER BY 1"`.
3. Marcar **só 2 dos 3 jogos** (1–0 para a casa no jogo 1, 1–0 para a visitante no jogo 2): `docker compose exec -T postgres psql -U gamehall -d gamehall -c "UPDATE games SET status='finished', home_goals=1, away_goals=0 WHERE match_number=1 AND tournament_id=(SELECT id FROM tournaments WHERE name ILIKE '%NOME%' LIMIT 1)"` (e `home_goals=0, away_goals=1` no jogo 2).
4. Abrir «Ver classificação»: ainda não deve haver botão de decidir; se houver empate, aparece a nota «só se pode decidir depois de todos os jogos terminarem».
5. Marcar o 3.º jogo de modo a fechar um **ciclo** (A vence B, B vence C, C vence A, todos 1–0, escolhendo quem ganha com o comando do passo 3). Recarregar: as 3 equipas com «Empate por decidir» e o botão «Decidir empate: …».
6. Decidir: pôr a ordem com Subir/Descer, escrever o motivo, «Guardar decisão». A tabela passa à ordem escolhida com «Desempatado pelo gestor» e aparece a lista «Decisões de desempate».
7. Quebrar o empate: mudar um resultado (`UPDATE games SET home_goals=4, away_goals=0 WHERE match_number=1 …`) e recarregar: a decisão aparece «Sem efeito (os resultados mudaram)» e a tabela volta a seguir os critérios. «Desfazer decisão» remove-a.
8. Ver a auditoria do clube: `standings.tie_decided` e `standings.tie_cleared`, com o motivo.
9. Entrar como admin: vê a classificação e as decisões, sem botões.
10. Melhores N-ésimos: com um torneio de grupos + eliminatória com vagas extra (ex.: 2 grupos, 1 apurado por grupo + 1 melhor 2.º), marcar todos os jogos e abrir «Ver classificação»: aparece «Melhores 2.os classificados (1 vaga)». Dar resultados iguais nos dois grupos para criar empate e decidir como no passo 6.
11. App: publicar os jogos e abrir a classificação do torneio; com empate aparece a nota; depois de decidido, «Desempatado pelo gestor.»

### O que pode partir
`StandingRowDto`/`StandingsGroupDto` ganharam campos (o JSON público ganha `tieGroup`, `decided`, `complete`); a classificação do pódio e do voto usa agora as decisões; se o mesmo empate exato voltar a existir depois de ter caído, a decisão antiga volta a valer (fica a «Sem efeito» enquanto não voltar); nos formatos «grupos + eliminatória» o N dos melhores vem da configuração guardada (`perGroup`, `extraBest`).

### Logs a colar
Saída de `make test`, `make test-integration`, `make web-test` e `flutter test` se algo falhar.

---

## 2026-12-03 — Passo 14i-2: classificação real (motor da 14d) com critérios de desempate configuráveis

Estado: ✅ **validada pelo Hugo em 2026-12-04** (396 integração a passar). Web (130 testes, tsc e eslint limpos).

### Decisões do Hugo
Ordem por defeito fixa: pontos, diferença de golos, golos marcados, golos fora, vitórias, vitórias fora, adversários, fair play. Inalterável por defeito; o gestor carrega num botão para a poder alterar (ordem e critérios). Todos os torneios existentes passam à ordem fixa nova. Empate total: sinalizado («Empate por decidir») e ordenado por nome; a decisão manual é a 14i-3.

### O que mudou
- `Formats/Standings.cs`: catálogo `DefaultCriteria`, `NormalizeCriteria`; `Compute(…, criteria, fairPlay)` usa critérios ordenados; empatados partilham `Rank`. Campo neutro ignora critérios «fora».
- `Games/StandingsCalculator.cs` reescrito sobre o motor; `league`, `league_knockout` (tabela única) e `groups_knockout` (por grupo); só jogos `finished`. DTO ganha `Tied`.
- `TournamentRow.NeutralField` chega à classificação pública e ao voto.
- **Migração 046**: todos os torneios ficam com a ordem fixa; novo DEFAULT da coluna. Seeds atualizados. Chaves antigas (`head_to_head`, `goals_against`) deixam de ser válidas nos rascunhos.
- `GET /api/v1/staff/club-tournaments/{id}/standings` (gestor do clube e admin): inclui jogos ainda não publicados; o endpoint público continua só com publicados.
- Painel: formulário do rascunho com «Ordem fixa dos critérios» + «Personalizar a ordem dos critérios» / «Repor a ordem fixa»; ecrã «Jogos» com cartão «Classificação» (fechado até abrir) para liga, grupos e liga+eliminatória.
- Flutter: etiquetas dos novos critérios.
- Testes: +8 unitários (**496**), +3 integração (**396**), +2 web (**130**), Flutter 175 (asserções novas no teste existente).

### Como testar à mão
1. `make up`. Torneio de liga com 3–4 equipas (`make team-sim ACTION=fill-all …`), fechar inscrições (`UPDATE tournaments SET registration_closed_at…` como antes: `registration_closes_at = now() - interval '1 minute'`), gerar jogos no painel («Jogos»), sem publicar.
2. «Ver classificação»: todas a 0 pontos, empatadas.
3. Marcar resultados: `docker compose exec -T postgres psql -U gamehall -d gamehall -c "UPDATE games SET status='finished', home_goals=2, away_goals=0 WHERE match_number=1 AND tournament_id=(SELECT id FROM tournaments WHERE name ILIKE '%NOME%' LIMIT 1)"`; recarregar a classificação (a equipa da casa sobe).
4. Empate total: resultados em ciclo (A>B, B>C, C>A) → «Empate por decidir» nas três.
5. Rascunho: critérios bloqueados por defeito; «Personalizar» permite remover/reordenar; «Repor» volta à ordem fixa.
6. App: o torneio mostra os critérios com os nomes novos.

### O que pode partir
Qualquer sítio que ainda use as chaves antigas de desempate; testes de integração que assumam o nome de um critério antigo; `StandingsCalculator` em torneios de grupos (ordem dentro do grupo).

### Logs a colar
Saída de `make test` / `make test-integration` e do `flutter test` se falharem.

---

## 2026-12-03 — Passo 14i: equipa que se retira e jogos anulados / decididos administrativamente

Estado: ✅ **validada pelo Hugo em 2026-12-03** (488 unitários, 393 integração, 128 web, 175 Flutter; testada à mão). Correções durante a validação: rota `/roster` (a `/teams` já existia) e botão «Jogos» também com o torneio a decorrer. **Pedido para uma fase posterior:** o gestor não deve poder pôr o torneio a decorrer sem ter gerado e publicado os jogos (senão a página de jogos e a classificação dos jogadores ficam vazias).

### Decisões do Hugo (2026-12-02)
Dois estados especiais de jogo (anulado; decidido administrativamente 1–0 sem marcadores nem cartões). O gestor retira a equipa com motivo obrigatório e auditoria, sem pedido ao admin, e fica avisado de que um motivo inválido o obriga a reembolsar. Sem reembolso automático nem registo na página de reembolsos: se a equipa contestar junto da GameHall e for justo, reembolsa-se nessa altura. Saída por vontade própria (antes ou depois de começar, paga ou não) sem reembolso, registada pelo gestor no painel. Eliminatória: o adversário passa à fase seguinte, haja ou não 2.ª mão. Grupos e fase de liga: anulam-se os jogos da equipa. Só painel (sem avisos). Poderes manuais: anular/repor, decidir vencedor, pôr equipa num lugar, (refazer grupos: ver abaixo). Classificação real com campo neutro: 14i-2.

### O que mudou
- **Migração 045** (aditiva): `teams.withdrawn_at/withdrawn_kind('voluntary'|'manager')/withdrawn_reason` (com `ck_teams_withdrawn`); `games.annulled_at, status_before_annul, decided_administratively, admin_winner_team_id, admin_reason`. Um jogo anulado usa o estado que já existia (`cancelled`) com `annulled_at` preenchido; a app mostra «Cancelado» por agora.
- `Modules/Formats/Withdrawal.cs` (puro): `Plan` (retirada) e `DecideTie` (decidir um confronto; preenche «Vencedor/Perdedor do jogo N / confronto N» dos jogos seguintes). Grupos/liga: anula os jogos da equipa e avisa quantas restam; eliminatória: jogo único 1–0 para o adversário, ida e volta com jogos por jogar anulados e o confronto decidido a favor do adversário; adversário ainda por definir: só avisa; as duas saem: jogo ignorado; a equipa que sai não ocupa o lugar do derrotado (3.º lugar).
- `Modules/Staff/TournamentWithdrawals.cs`: `GET club-tournaments/{id}/roster` (gestor e admin; a rota `/teams` já existia na 13c-1); `POST …/teams/{teamId}/withdraw` (`kind`, `reason`, `preview`; com `preview:true` só mostra o plano); `POST …/games/{gameId}/annul`, `…/restore`, `…/administrative` (escolher o vencedor), `PUT …/games/{gameId}/teams` (pôr equipa num lugar simbólico). Só o gestor do clube, torneio em `registration_closed` ou `ongoing` e não suspenso. Tudo na mesma transação e auditado (`tournament.team_withdrawn`, `game.annulled`, `game.restored`, `game.decided_administratively`, `game.slot_set`).
- Equipas retiradas deixam de contar na geração de jogos, na lista de equipas e na classificação pública; jogos anulados não contam (a classificação só conta jogos `finished`); o 1–0 administrativo conta como vitória normal.
- `GET …/games` devolve `annulled`, `decidedAdministratively`, `adminReason`, `adminWinnerTeamId`, `homeWithdrawn`, `awayWithdrawn`.
- Painel: cartão «Equipas que saem e jogos especiais» no ecrã «Jogos» (fechado até abrir): lista de equipas com quem saiu, «Retirar» com «Ver o que muda» antes de confirmar (e o aviso de reembolso), e «Alterar um jogo» (anular, repor, decidir vencedor, pôr equipa num lugar). O admin só vê.
- O botão «Jogos» da lista de torneios publicados passa a aparecer também com o torneio **a decorrer** (antes só com inscrições fechadas).
- Testes: `WithdrawalTests` (+10 → **488 unitários**), 9 de integração (→ **393**), 8 web (→ **128**). Flutter sem alterações (175).

### O que ainda não está feito (a combinar)
- **Refazer os grupos** com as equipas que sobram num torneio já a decorrer: só funciona hoje com as inscrições fechadas e sem resultados (as equipas retiradas já ficam de fora). Refazer depois de haver resultados obriga a decidir o que acontece aos jogos jogados.
- Lugares vindos de grupos («1.º Grupo A») não se preenchem sozinhos: o gestor usa «Pôr equipa num lugar». O preenchimento automático depende do lançamento de resultados.
- Classificação real com os desempates da 14d e o campo neutro: **14i-2**.
- A app mostra «Cancelado» num jogo anulado e ainda não esconde equipas retiradas nas listas.

### Como testar à mão
1. Torneio com inscrições fechadas (`make team-sim ACTION=fill-all`, fechar inscrições), gera uma liga em «Jogos». Abre «Gerir equipas e jogos», carrega em «Retirar» numa equipa: «Ver o que muda» mostra 3 jogos anulados. Confirma: a equipa fica riscada e os jogos aparecem «Anulado».
2. Eliminatória de 4 equipas: gera, põe o torneio a decorrer (`UPDATE tournaments SET status='ongoing' …` via `docker compose exec -T postgres psql -U gamehall -d gamehall -c "…"`), retira uma equipa da meia-final: o jogo fica «Decidido administrativamente (0–1)» e o adversário aparece na final.
3. «Alterar um jogo»: anular com motivo, repor; decidir vencedor; pôr uma equipa num lugar «Vencedor do jogo N».
4. Com «Retirada pelo gestor» aparece o aviso do reembolso.

### O que pode partir
A compilação do C# (`Withdrawal.cs`, `TournamentWithdrawals.cs`), a migração 045 e as consultas de `GET games` e da classificação pública (agora com `withdrawn_at IS NULL`).

### Logs a colar se algo correr mal
`make test`, `make test-integration`, `make web-test` e `flutter test`; em erro de compilação, as linhas do `dotnet build`.

---

## 2026-12-01 — Passo 14h: durações do jogo, intervalo, prolongamento e campo neutro

Estado: ✅ **validada pelo Hugo em 2026-12-02** (478 unitários, 120 web, 175 Flutter; integração a passar e testada à mão). A 14g ficou validada pelo Hugo (468/376/113/175).

### Decisões do Hugo (2026-12-01)
Predefinições por modalidade em `platform_settings` e valores efetivos no torneio; o gestor altera até o 1.º jogo começar (só aí fixa); prolongamento ligado por defeito nas eliminatórias e desligado em liga/grupos (sem prolongamento, o empate vai para penáltis); margem do calendário em `platform_settings`; verificador de capacidade usa as durações do torneio e só **avisa** do prolongamento; interruptor «campo neutro» no painel; relógio do jogo (4d) e jogo interrompido (4e) fora; torneios existentes preenchidos com as predefinições.

### O que mudou
- **Migração 044** (aditiva): chaves em `platform_settings` (`part_minutes_<modalidade>`, `break_minutes_…`, `extra_part_minutes_…`, `extra_pause_minutes_…`, `schedule_margin_minutes`); colunas em `tournaments` (`part_minutes`, `break_minutes`, `extra_time_enabled`, `extra_part_minutes`, `extra_pause_minutes`) com limites (5–60 / 0–30 / 0–30 / 0–30); os torneios existentes são preenchidos com as predefinições; um *trigger* preenche os torneios novos (qualquer `INSERT`, incluindo testes e demonstração) com as predefinições da modalidade, e prolongamento ligado quando o formato tem eliminatória.
- `Modules/Formats/MatchDurations.cs` (puro): limites, validação, tempo extra possível, tempo reservado por jogo (2 partes + intervalo + margem); `GameCapacity.SlotMinutes(parte, intervalo, margem)`.
- `Modules/Staff/DurationSettings.cs`: lê as predefinições; `GET /api/v1/staff/formats/defaults` (margem, durações por modalidade e limites).
- `PATCH /api/v1/staff/club-tournaments/{id}/durations` (só o gestor do clube): altera durações, prolongamento e campo neutro; valida os limites; uma liga sem eliminatórias não liga o prolongamento (400); **fixas** quando o torneio está a decorrer/terminado/cancelado ou há um jogo a decorrer/terminado (409 `durations_locked`); auditoria `tournament.durations_changed`.
- `GET …/generation` passa a devolver `durations`, `durationsLocked`, `hasKnockout`, `defaults` e `limits`.
- `POST /formats/proposals/preview`: aceita `partMinutes`, `breakMinutes`, `extraTimeMinutes`; o que faltar vem das predefinições da plataforma (incluindo a margem); com prolongamento numa eliminatória devolve um aviso (`notes`), sem o reservar no calendário.
- Painel: cartão «Durações e campo neutro» no ecrã «Jogos» (tempo da parte, intervalo, prolongamento, campo neutro, «Repor predefinições»; fixo e sem botões quando já começou; o admin só vê); no ecrã «Formatos» (propostas) a margem predefinida vem da plataforma e há campos de parte, intervalo e prolongamento possível.
- Testes: `MatchDurationsTests` (+10 → **478 unitários**), 8 de integração (→ **384**), 7 web (→ **120**). Flutter sem alterações (175). `Seed.TournamentAsync` ganhou o parâmetro `sport` (por defeito `futsal`, como antes).

### O que ainda não está feito (a combinar)
- O admin **alterar as predefinições** pelo painel (hoje só na base de dados; seria pelo pedido de dois admins, como as outras definições críticas).
- O **campo neutro ainda não muda a classificação real** (`StandingsCalculator` é anterior ao motor da 14d); entra com o recálculo único da 14i.
- O relógio de jogo não usa ainda estas durações (4d, mais tarde).

### Como testar à mão
1. Torneio com inscrições fechadas → «Jogos» → cartão «Durações e campo neutro»: mudar a parte para 30, guardar; recarregar e confirmar. Num torneio só de liga não aparece prolongamento.
2. «Repor predefinições» devolve os valores da modalidade (F7 25/15…).
3. Tentar valores fora dos limites (parte 3 ou 61): aparece o erro junto ao campo.
4. Pôr um jogo «a decorrer» na base de dados: o cartão fica fixo e o PATCH devolve 409.
5. «Formatos» → «Propostas» → «Avisar se os jogos cabem»: a margem vem preenchida (20); com «Prolongamento possível» numa eliminatória aparece o aviso.

### O que pode partir
Compilação do C#; a migração 044 (*trigger* em `INSERT` de torneios: criação de torneios no painel, demonstração e testes); a leitura das propostas (agora assíncrona).

### Que log colar
`make test`, `make test-integration`, `make web-test`, `flutter test`.

---

## 2026-12-01 — Passo 14g: app do jogador com os jogos gerados

Estado: ✅ validado pelo Hugo (2026-12-01): 468 unitários, 376 integração, 113 web, 175 Flutter, `flutter analyze` limpo. Extra: `team-sim` passou a gerar cores quando a paleta de 16 acaba.

### Decisões do Hugo (2026-12-01)
Jogos sem equipa mostram o texto de origem; ida e volta com label e, no quadro, numa só caixa; sem data/local ficam «Agendado» e, quando houver, ordenam-se por data; grupos na classificação e jogos na aba própria (já existia); quadro com a eliminatória inteira; notificação «jogos publicados» só quando houver data e local (16c). Agregado: «faz como achares melhor» → **fica para depois** (só faz sentido com resultados).

### O que mudou
- **API dos jogadores** (`GameRow`/`GameDto`, `GameStore.GameSelect`): novos campos `homeSource`, `awaySource`, `leg` (0 único, 1 ida, 2 volta), `tieNumber`. Campos novos no fim do `GameDto`, com valor por omissão (nada existente parte).
- **App**: `GameTeam.source` (o rótulo é nome → origem → «A definir»); `Game.leg`, `tieNumber`, `legLabel` («Ida»/«Volta») e título «Meias-finais · Ida»; `BracketRound.ties`/`BracketTie` juntam ida e volta numa só caixa com «Ida e volta» e os golos de cada equipa por jogo («2 · 3»); tocar na caixa de ida e volta abre uma folha com os dois jogos; cartões sem data mostram «Data por definir».
- A ordenação por data já estava certa (jogos com data primeiro; sem data por ronda e número).
- Testes: +1 integração (jogos publicados expõem origem, ida/volta e confronto → **376**), +5 Flutter (→ **175**). Unitários 468 e web 113 sem alterações.

### Como testar à mão
1. Torneio com jogos gerados e **publicados**: na app, aba «Jogos»: os jogos da eliminatória mostram «Vencedor do jogo N»/«1.º Grupo A» e «Data por definir».
2. Aba «Quadro»: eliminatória inteira desde o início; com ida e volta (gerar com «Eliminatória em ida e volta»), cada confronto é uma só caixa «Ida e volta».
3. Antes de publicar, a app não mostra nada.

### O que pode partir
Compilação do C#/Dart; o quadro e o cartão de jogo (`bracket_tab.dart`, `game_widgets.dart`).

### Que log colar
`make test`, `make test-integration`, `flutter test`, `flutter analyze`.

---

## 2026-12-01 — Passo 14f-2: gravar os jogos gerados (gestor), voltar a gerar e publicar

Estado: ✅ validado pelo Hugo (2026-12-01, também à mão): 468 unitários, 375 integração, 113 web. Correções após a 1.ª corrida: numeração dos jogos dos grupos (já vinha seguida; deixou de se somar deslocamento) e teste da suspensão (`suspended_by` e motivo). A 14f-1b ficou validada pelo Hugo (451 unitários, 364 integração, 104 web).

### Decisões do Hugo (2026-12-01)
1. Só o gestor e os admins veem os jogos gerados; os jogadores só depois de o gestor os **publicar** (botão simples «Publicar jogos»; o «Publicar calendário» com horas e locais é a 16c). 2. Só se gera com o torneio em «inscrições fechadas», não suspenso, com equipas confirmadas ≥ mínimo do torneio; só o gestor gera (o admin só vê). 3. A eliminatória inteira grava-se de uma vez, incluindo jogos ainda sem equipas. 4. Um só ecrã de geração, com os controlos da pré-visualização e o botão «Confirmar e gerar jogos». 5. Pode voltar a gerar enquanto nenhum jogo tiver resultado; apaga os jogos gerados (e horas/campos já definidos) com aviso e confirmação. Campo neutro por defeito ligado, por torneio.

### O que mudou
- **Migração 043** (aditiva): `tournaments.neutral_field` (defeito true), `format_config` (jsonb: configuração escolhida + semente), `games_generated_at`, `games_published_at`; `games.leg` (0 único, 1 ida, 2 volta), `tie_number`, `home_source`, `away_source`, `generated`.
- `Modules/Formats/GameGeneration.cs` (lógica pura): transforma eliminatória, liga, grupos + eliminatória e liga + eliminatória em jogos. Equipas reais ficam com o id; os lugares por definir ficam com texto («1.º Grupo A», «1.º classificado», «Vencedor do jogo 5», «Perdedor do jogo 3»; em ida e volta «Vencedor do confronto N»). A numeração da eliminatória continua a seguir à dos grupos/liga. Erros do motor viram `GenerationException` (400).
- `Modules/Staff/TournamentGames.cs` (endpoints em `/api/v1/staff/club-tournaments/{id}/…`): `GET generation` (estado e elegibilidade; gestor e admin), `GET games`, `POST generation/preview` (não grava), `POST generation` (gera; se já há jogos exige `replace: true`; tranca o torneio, valida o estado, mínimo de equipas e ausência de resultados; guarda a semente), `DELETE generation`, `POST generation/publish`. Auditoria: `tournament.games_generated`, `tournament.games_deleted`, `tournament.games_published`. Gestor de outro clube: 404; admin a escrever: 403.
- `GameStore`: os jogos gerados ficam **invisíveis aos jogadores** até `games_published_at` (lista, próximo jogo, detalhe e classificação).
- Painel: página `/torneios/:id/jogos` («Jogos» em cada torneio com inscrições fechadas): propostas com «Usar», opções por formato (voltas, limite, grupos por sorteio ou **à mão**, quantos passam, 3.º lugar, ida e volta, quem passa direto ao acaso/à mão), «Ver os jogos» (mesma semente ao confirmar; «Sortear de novo»), «Confirmar e gerar jogos», «Publicar jogos», «Voltar a gerar» (com caixa de confirmação) e «Apagar jogos».
- Testes: `GameGenerationTests` (+17 → **468 unitários**), `TournamentGamesHttpTests` (+11 → **375 integração**), `games.test.tsx` (+9 → **113 web**).

### Escolhas minhas (🟡 a confirmar)
- Se já publicaste e voltas a gerar (sem resultados), os jogos novos ficam logo visíveis; o ecrã avisa.
- Apagar os jogos volta a escondê-los e limpa a configuração gravada.
- Os jogos gerados não têm hora nem campo: o ciclo de vida não os põe «a decorrer» sozinhos.

### Como testar à mão
1. Torneio com inscrições fechadas e equipas confirmadas → Torneios → «Jogos» → escolhe uma proposta → «Ver os jogos» → «Confirmar e gerar jogos». Na app dos jogadores os jogos **não** aparecem.
2. «Publicar jogos» → aparecem na app.
3. «Voltar a gerar» → só deixa confirmar com a caixa marcada; depois do 1.º resultado o botão desaparece.
4. Admin: vê a lista, sem botões. Gestor de outro clube: 404.
5. Eliminatória com 6 equipas, «Quem passa direto» à mão: as 2 escolhidas passam; os jogos das rondas seguintes aparecem com «Vencedor do jogo N».

### O que pode partir
Compilação do C# (nunca compilado aqui); a migração 043; a visibilidade dos jogos nos ecrãs dos jogadores (filtro no `GameStore`).

### Que log colar
Resultado de `make test`, `make test-integration`, `make web-test` e, se falhar, o erro completo.

---

## 2026-12-01 — Passo 14f-1b: propostas ajustadas à capacidade (dias, horário, campos, margem)

Estado: ⚠️ backend escrito mas **não compilado nem executado** (sem dotnet no meu ambiente); web ✅ (`tsc`, `eslint` e 104 testes a passar). A 14f-1 ficou validada pelo Hugo (364 integração, 103 web, **447 unitários**; a minha estimativa de 467 estava errada por 20, passa a valer 447 como base).

### Pedido do Hugo (2026-12-01)
Com 12 equipas, liga e capacidade de 20 jogos, as 3 propostas excediam a capacidade (66, 132 e 24 jogos). Decidido: (1) ajustar o limite de jogos ao que cabe; (2) esconder o que não cabe quando alguma proposta couber; (3) aviso claro quando o ajuste deixa menos de 3 jogos por equipa; (4) trocar «jogos por campo e por dia» por **horário de cada dia** (ajustável dia a dia) com **margem entre jogos ajustável, 20 min por defeito**.

### O que mudou
- `GameCapacity.cs` (novo, lógica pura): duração de um jogo = 2 partes + intervalo 15 min + margem (F7 85 min, F9 95, F11 125, futsal 75 com margem 20); jogos por campo e dia = minutos do horário ÷ duração (arredondado para baixo); leitura de «HH:mm».
- `FormatProposals`: com capacidade, a liga com limite oferece os **dois maiores limites de jogos que cabem** (em vez de 4/6/8); com liga + eliminatória o orçamento desconta os jogos da eliminatória; se alguma proposta cabe, **as que não cabem deixam de aparecer**; se nenhuma couber, mostram-se as mais próximas com «Precisa de X jogos e só cabem Y (aumenta os dias, os campos ou o horário)».
- Endpoint de propostas: deixa de receber `days/venues/gamesPerVenueDay`; recebe `modality` (f7, f9, f11, futsal), `days` (lista de `{start, end}`), `fields` e `marginMinutes` (0–120, defeito 20). Devolve também `slotMinutes` e `gamesPerFieldPerDay`.
- Painel → Formatos → «Propostas por formato»: caixa «Avisar se os jogos cabem», modalidade, campos, margem, horário por dia (adicionar e remover dias).
- Testes: `GameCapacityTests` (+3), `FormatProposalsTests` (+1, 1 ajustado), `FormatsHttpTests` (1 reescrito), web (1 reescrito + 1 novo). Esperado: **unitários 451**, **integração 364**, **web 104**.

### Como testar à mão (Formatos → Propostas por formato)
1. 12 equipas, Liga, marca «Avisar se os jogos cabem», F7, 1 campo, margem 20, 1 dia 10:00–19:00 + «Adicionar dia» com 10:00–19:00 → «Cabem 12 jogos (85 min por jogo; 6 + 6)». Só aparecem ligas de 2 e de 1 jogo por equipa, com aviso de menos de 3 jogos.
2. Muda para 2 dias × 2 campos ou alarga o horário até cada dia chegar às 6 jogos por campo e aparecem as de 3 jogos por equipa e mais.
3. Margem 0 → «65 min por jogo»; dia 10:00–19:00 → 8 jogos por campo.
4. Põe o fim antes do início → erro. Sem a caixa marcada → sem capacidade e sem avisos.
5. 8 equipas, Eliminatória, capacidade de 10: só aparece o jogo único (7); a ida e volta (13) esconde-se.

### O que pode partir
Compilação do C# (nunca compilado aqui). Nada na base de dados foi tocado.

---

## 2026-11-30 — Passo 14f-1: propostas de estrutura por formato

Estado: ✅ validado pelo Hugo (2026-12-01). A 14d ficou validada pelo Hugo (461 unitários, 363 integração, 101 web). **14e riscada** (mínimo/máximo de equipas já feitos na 13c-2b/13d; desistências na 14i; «gerar com as equipas que há» na 14f).

### Decisões do Hugo (2026-11-30)
1. Dentro do formato escolhido, o sistema dá **2 ou 3 alternativas**. 2. Pontuação como proposta (abaixo). 3. Dias e campos entram só como **aviso**, não bloqueiam. 4. Ao confirmar (14f-2) gravam-se os jogos **sem data nem local** («por marcar»). 5. O gestor pode **voltar a gerar** (apagar os jogos gerados e escolher outra proposta) enquanto não houver resultados.

### O que mudou (14f-1: só o motor de propostas + pré-visualização; nada gravado)
- `FormatProposals.cs` (lógica pura): para um formato (eliminatória, liga, grupos + eliminatória, liga + eliminatória) e N equipas confirmadas devolve até 3 propostas com título, resumo, total de jogos, mínimo de jogos garantidos por equipa, byes, pontuação, avisos e configuração (nº de grupos, quantas passam, melhores extra, quantas passam da liga, voltas, limite de jogos). Escolhe com variedade (primeiro uma por nº de grupos ou de apurados).
- Pontuação (100 no início): −40 se alguma equipa tem menos de 3 jogos garantidos (liga e grupos); −10 grupos de tamanhos diferentes; −5 por bye; −20 se passam mais de metade das equipas; −50 se os jogos não cabem na capacidade (dias × campos × jogos por campo e dia, quando indicada); −2 por ida e volta; −10 por liga com limite de jogos. Desempate: menos jogos.
- Nos grupos, junta-se automaticamente «melhores N-ésimos» para fechar o quadro sem byes, quando é possível.
- Endpoint `POST /api/v1/staff/formats/proposals/preview` (admin ou gestor, só leitura).
- Painel → Formatos → «Propostas por formato».
- Testes: `FormatProposalsTests` (+6; propriedades: os totais batem com os construtores reais — grupos, liga, liga com limite, eliminatória — para 2 a 64 equipas, 128 na eliminatória), `FormatsHttpTests` (+1), web (+2). Esperado: **unitários 467**, **integração 364**, **web 103**.

### Como testar à mão (Painel → Formatos → «Propostas por formato»)
1. 8 equipas, Eliminatória → 2 propostas: jogo único (7 jogos) e ida e volta (13).
2. 6 equipas, Liga → uma volta (15 jogos), ida e volta (30), 4 jogos por equipa (12). Com dias 1, campos 1, jogos por campo e dia 20 → a ida e volta (30) fica com aviso «só cabem 20» e desce na lista.
3. 12 equipas, Grupos + eliminatória → até 3 propostas com números de grupos diferentes, sem avisos de «menos de 3 jogos» nas primeiras.
4. 10 equipas, Liga + eliminatória → alternativas por nº de apurados (2, 4…) e voltas.
5. 3 equipas, Grupos → «não há nenhuma proposta possível».
6. Preenche só «Dias» sem os outros → erro.

### O que pode partir
Compilação do C# (nunca compilado aqui). Nada na base de dados foi tocado.

### Seguinte
14f-2: migração + gravar os jogos da proposta confirmada (sem data/local), voltar a gerar, ecrã de confirmação no painel e coluna `leg`. Só com o «pode avançar» do Hugo.

---

## 2026-11-30 — Passo 14d: classificação, desempates e decisão de confrontos

Estado: ✅ validado pelo Hugo (2026-11-30: 461 unitários, 363 integração, 101 web).

### Decisões do Hugo (2026-11-30)
- **Eliminatória, regra fixa** (substitui a «lista de critérios do gestor» e a regra de golos fora dos documentos): resultado (ou agregado da ida e volta) → prolongamento (se ligado no torneio) → penáltis. Os penáltis são sempre o último recurso; **não há sorteio, golos fora nem cartões**. O gestor só escolhe se há prolongamento. Vale também para o 3.º lugar e a final.
- **Classificação (liga e grupos)**, por esta ordem: pontos (3/1/0), diferença de golos, golos marcados, golos marcados fora de casa, vitórias, vitórias fora de casa, desempenho dos adversários enfrentados (pontos, depois diferença de golos, depois golos marcados deles), fair play (amarelo 1, vermelho 3; menos é melhor). **Sem confronto direto.** Com várias equipas empatadas segue a mesma ordem. Se continuar tudo igual, **o gestor decide à mão** (também nos melhores N-ésimos); não há sorteio.
- **«Campo neutro»**: interruptor por torneio, **ligado por defeito**; ligado, os critérios «fora de casa» não se aplicam. «Fora de casa» = a equipa que aparece em segundo no jogo.

### O que mudou
- `Standings.cs` (novo, lógica pura): `Compute` devolve a classificação com `Rank` partilhado e `Tied` quando há empate total (a ordem mostrada entre essas equipas é só alfabética). `GroupRanking` passa a usar este cálculo (`Compare` entre grupos com os mesmos critérios, sem os jogos contra o último dos grupos maiores, e com sinalização de empate por decidir).
- `TieDecision.cs` (novo, lógica pura): decide um confronto; erros `penalties_before_extra_time`, `unexpected_extra_time`, `unexpected_penalties`, `invalid_penalties`, `invalid_legs`, `invalid_score`, `invalid_teams`.
- Endpoints (admin ou gestor, só leitura): `POST /api/v1/staff/formats/standings/preview` (equipas + jogos + campo neutro + quantas passam → tabela, empates por decidir, empate na linha de apuramento) e `POST /api/v1/staff/formats/tie/preview`.
- Painel → Formatos: «Classificação e desempates» (escreves as equipas e os jogos «Casa 2-1 Fora», cartões opcionais «; 1,0,0,1») e «Decisão de um confronto» (jogo único ou ida e volta, prolongamento, penáltis).
- Ainda **sem** ecrã para a comparação entre grupos (`GroupRanking.Compare`): só testes unitários. O botão para o gestor decidir os empates fica para a 14f (quando houver jogos gravados).
- Testes: `StandingsTests` (+8, incl. propriedades com 200 temporadas aleatórias e independência da ordem dos jogos), `TieDecisionTests` (+5), `FormatsHttpTests` (+2), web (+4). Esperado: **unitários 461**, **integração 363**, **web 101**.

### Como testar à mão
Painel → Formatos → «Classificação e desempates»:
1. Equipas X, Y, P, Q; jogos «X 2-1 P» e «Q 1-2 Y»; campo neutro **ligado** → X e Y empatados (aviso «o gestor decide à mão»). Desliga o campo neutro → Y passa à frente (marcou 2 fora).
2. Equipas X, Y, P, Q; jogos «X 1-0 P ; 1,0,0,0» e «Y 1-0 Q» → Y à frente (menos fair play).
3. Põe «quantas passam» = 1 num empate no topo → aviso de que o gestor tem de decidir quem passa.
Painel → Formatos → «Decisão de um confronto»:
4. Jogo 1-1 → «falta o prolongamento». Prolongamento 1-0 → passa A no prolongamento. Prolongamento 0-0 → «falta os penáltis»; penáltis 4-3 → passa A nos penáltis; 3-3 → erro.
5. Desliga «O torneio tem prolongamento» e põe 1-1 → vai direto aos penáltis.
6. Ida e volta: 1-0 e 0-1 (golos de A-B em ambas) → empate, sem golos fora.

### O que pode partir
Compilação do C# (nunca compilado aqui). `GroupRanking.Table`/`Compare` mudaram de critérios (testes existentes mantidos). Nada na base de dados foi tocado.

### Log a colar se algo correr mal
Linhas `Failed` de `make test` e `make test-integration`, ou o erro de compilação do `make up`.

---

## 2026-11-29 — Passo 14c-4: separar «liga» de «liga + eliminatórias» no painel

Estado: ✅ validado pelo Hugo (2026-11-30).

### O que mudou (pedido do Hugo)
- Formatos → Liga: nova caixa **«Depois da liga há eliminatórias»**, desligada por defeito. Desligada: só o calendário da liga (termina na classificação final). Ligada: aparece o cartão «Depois da liga: eliminatória» e o quadro. Desligar limpa o quadro.
- A opção «Fase de grupos» passa a «**Grupos + eliminatória**»: não existem torneios só com grupos (decisão do Hugo), por isso o apuramento faz sempre parte deste formato.
- Testes: os 2 testes da liga + eliminatória passam a ligar a caixa; o 1.º verifica que o botão não existe com a caixa desligada. Esperado: **web 97** (igual), servidor sem alterações.

### Como testar à mão
Formatos → Liga: sem a caixa, não há cartão de eliminatória; marca-a e aparece; desmarca e desaparece. Formatos → «Grupos + eliminatória» mantém tudo como estava.

---

## 2026-11-29 — Passo 14c-3: liga + eliminatória

Estado: ✅ validado pelo Hugo (2026-11-29, todos os testes passaram).

### O que mudou
- `LeagueAdvance.cs` (lógica pura): os *k* primeiros da liga (2 até ao nº de equipas) entram na eliminatória **por classificação: 1.º contra o último, 2.º contra o penúltimo…** (mesmo quadro da 14a, lugares «1.º classificado»…). Se *k* não é potência de 2, passam direto por defeito os melhores classificados; o gestor pode mudar para ao acaso ou à mão. 3.º lugar opcional (só existe se as duas meias-finais forem confrontos).
- Endpoint `POST /api/v1/staff/formats/league/advance/preview` (admin ou gestor, só leitura).
- Painel → Formatos → Liga: cartão «Depois da liga: eliminatória» (equipas que passam, quem passa direto, 3.º lugar) e «Ver quadro da eliminatória».
- Testes: `LeagueAdvanceTests` (+5; propriedades para 2 a 64 equipas × todos os *k*), `FormatsHttpTests` (+1), web (+2). Esperado: **unitários 448**, **integração 361**, **web 97**.

### Como testar à mão
Painel → Formatos → Liga:
1. 8 equipas, 4 passam → meias-finais 1.º × 4.º e 2.º × 3.º, 3 jogos.
2. 12 equipas, 6 passam → passam direto o 1.º e o 2.º; 3.º × 6.º e 4.º × 5.º; 5 jogos.
3. 10 equipas, 8 passam → quartos 1.º × 8.º, 4.º × 5.º, 2.º × 7.º, 3.º × 6.º; 7 jogos.
4. 3 a passar com «3.º lugar» → erro (há bye nas meias-finais).
5. «À mão» com «3.º classificado» e «6.º classificado» (6 apurados) → esses dois passam direto.

### O que pode partir
Compilação do C# (nunca compilado aqui). Nada na base de dados foi tocado.

### Log a colar se algo correr mal
Linhas `Failed` de `make test` e `make test-integration`, ou o erro de compilação do `make up`.

---

## 2026-11-29 — Passo 14c-2: quem passa dos grupos + quadro da eliminatória

Estado: ✅ validado pelo Hugo (2026-11-29: 360 integração, 95 web).

### O que mudou
- `GroupAdvance.cs` (lógica pura): cada grupo apura *k* equipas (1 até o menor grupo − 1; predefinição 2) e, opcionalmente, as *n* melhores do lugar seguinte (ex.: melhores 3.os). O quadro reutiliza a eliminatória da 14a com lugares simbólicos («1.º Grupo A», «2.º melhor 3.º»).
  - **Byes** (se o nº de apurados não é potência de 2): por defeito os melhores 1.º classificados; o gestor pode mudar para ao acaso ou à mão.
  - **Emparelhamento cruzado**: tenta que ninguém apanhe, na 1.ª ronda, um adversário do próprio grupo (trocas dentro do mesmo lugar, depois quaisquer). Verificado à parte em Python para 1052 combinações (1 a 26 grupos, k = 1 a 3, melhores extra): só falha com **1 grupo** (inevitável).
- `GroupRanking.cs` (lógica pura, **sem ecrã por agora**): tabela do grupo (pontos 3/1/0, diferença de golos, golos marcados, nome; os desempates a sério são da 14d) e `Compare` para comparar o mesmo lugar entre grupos: nos grupos maiores ignoram-se os jogos contra a equipa em último lugar (decisão do Hugo). Só tem testes unitários: ainda não há resultados no sistema.
- Endpoint `POST /api/v1/staff/formats/groups/advance/preview` (admin ou gestor, só leitura).
- Painel → Formatos → Fase de grupos: depois do sorteio, cartão «Passar à eliminatória» (equipas por grupo, melhores do lugar seguinte, quem passa direto, 3.º lugar) e «Ver quadro da eliminatória». O quadro é um **exemplo com classificação fictícia** (grupos A, B, C… por ordem): na prática cada lugar é preenchido pela classificação real, e os byes vão para os melhores 1.º reais.
- Testes: `GroupAdvanceTests` (+7), `GroupRankingTests` (+5), `FormatsHttpTests` (+1), web (+2). Esperado: **unitários 443**, **integração 360**, **web 95**.

### Como testar à mão
Painel → Formatos → Fase de grupos:
1. 10 equipas, 3 grupos, «Sortear grupos»; no cartão novo: 2 por grupo, 0 melhores, «Os melhores 1.º» → 6 apuradas, quadro de 8, 5 jogos; passam direto «1.º Grupo A, 1.º Grupo B»; 0 jogos do mesmo grupo.
2. 16 equipas, 4 grupos de 4, 2 por grupo → 8 apuradas, 1.º Grupo A contra 2.º Grupo D, etc.
3. 18 equipas, 6 grupos, 2 por grupo + 4 melhores 3.os → 16 apuradas.
4. Muda para «À mão» e escreve lugares (ex.: 1.º Grupo C e 2.º Grupo A); uma escolha errada dá erro.
5. Com grupos de 2 equipas só aparece «1» por grupo.

### O que pode partir
Compilação do C# (nunca compilado aqui). Nada na base de dados foi tocado.

### Log a colar se algo correr mal
Linhas `Failed` de `make test` e `make test-integration`, ou o erro de compilação do `make up`.

---

## 2026-11-29 — Passo 14c-1: fase de grupos (distribuição + calendário de cada grupo)

Estado: ✅ validado pelo Hugo (2026-11-29, todos os testes passaram).

### O que mudou
- `Modules/Formats/GroupStage.cs` (novo, lógica pura): `Sizes` (tamanhos a diferir no máximo em 1, os primeiros grupos com mais uma equipa), `ValidGroupCounts` (1 a min(26, N/2): mínimo 2 equipas por grupo), `Draw` (sorteio com semente repetível) e `Manual` (grupos escolhidos pelo gestor; erros `group_too_small`, `unbalanced_groups`, `duplicate_team`, `empty_team_name`, `invalid_team_count`, `invalid_group_count`). Cada grupo é uma liga (`RoundRobin`, 1 ou 2 voltas); os jogos numeram-se de seguida de grupo em grupo (Grupo A primeiro).
- Endpoint `POST /api/v1/staff/formats/groups/preview` (admin ou gestor, só leitura, nada gravado).
- Painel → Formatos → «Fase de grupos»: nº de equipas ou nomes, nº de grupos (só os possíveis, com os tamanhos), voltas, semente; calendário de cada grupo; tabela «Mudar equipas de grupo» + «Aplicar grupos manuais» (avisa se os grupos diferem em mais de 1 equipa).
- Testes: `GroupStageTests` (+7, propriedades para N = 2 a 64 × todos os nºs de grupos válidos × 1/2 voltas), `FormatsHttpTests` (+1), web (+3). Esperado: **unitários 431**, **integração 359**, **web 93**.

### Como testar à mão
Painel → Formatos → Fase de grupos:
1. 10 equipas, 3 grupos → 4 + 3 + 3 equipas, 12 jogos; Grupo A com 6 jogos.
2. Mesma semente duas vezes → mesmos grupos; outra semente → diferentes.
3. Move uma equipa para outro grupo: aparece o aviso se ficar desigual; com grupos equilibrados, «Aplicar grupos manuais» mostra os teus grupos.
4. 2 voltas: cada par joga duas vezes.
5. 5 equipas: só 1 ou 2 grupos disponíveis.

### O que pode partir
Compilação do C# (nunca compilado aqui): se falhar, cola o erro. Nada na base de dados foi tocado.

### Log a colar se algo correr mal
Saída de `make test` e `make test-integration` (as linhas Failed).

---

## 2026-11-29 — Passo 14b-2: liga com limite de jogos por equipa

Estado: ✅ validado pelo Hugo (todos os testes passaram, 2026-11-29). O algoritmo foi verificado à parte em Python para **todos** os N de 2 a 64 e todos os limites válidos (1457 combinações): grau regular, nenhum par repetido, casa/fora com diferença ≤ 1, jornadas sem equipas repetidas, N par com exatamente *p* jornadas e N ímpar com no máximo *p*+1.

### O que mudou (pedido do Hugo)
- `RoundRobin.ValidGameLimits(N)`: os limites possíveis. Cada equipa joga *p* jogos contra *p* adversários diferentes: só existe se **p ≤ N−1 e N×p é par**. Sem mínimo; p = N−1 (liga completa) é sempre válido, por isso há sempre pelo menos uma alternativa. 8 equipas: 1 a 7; 7 equipas: 2, 4, 6; 9 equipas: 2, 4, 6, 8.
- `RoundRobin.BuildLimited(equipas, p, ordem, semente)`:
  - N par: as primeiras *p* jornadas do método do círculo (emparelhamentos perfeitos: ninguém descansa).
  - N ímpar (*p* par): cada equipa joga com os *p*/2 vizinhos de cada lado num anel; as jornadas saem de uma coloração de arestas de Misra-Gries (no máximo *p*+1 jornadas; em cada uma descansam as equipas sem jogo).
  - Casa/fora por orientação de trilhos fechados (diferença ≤ 1 por equipa; 0 se *p* é par).
  - Com sorteio, a ordem das equipas é baralhada com a semente (repetível); os adversários dependem dessa ordem. **Nota:** o sorteio escolhe quem é quem num padrão regular (não é uniforme sobre todos os grafos possíveis), mas todas as equipas têm o mesmo nº de jogos.
  - Limite impossível → erro `invalid_game_limit` com a lista de alternativas. *p* = N−1 devolve a liga normal.
- Endpoint `POST …/formats/league/preview`: novo `gameLimit`; resposta com `gameLimit`, `validLimits` (as alternativas para este nº de equipas) e `resting` (lista de quem descansa em cada jornada). **Limite + ida e volta** → `limit_with_two_legs` (decisão do Hugo: não se combinam).
- Painel: caixa «Jogos por equipa» com só as alternativas válidas para o nº de equipas e texto «Com N equipas, cada equipa pode fazer …»; com limite, «Voltas» fica bloqueado; se o nº de equipas muda e o limite deixa de ser possível, volta a «Todos contra todos».
- Regra futura (quando houver BD): o formato «liga com limite» só fica indisponível se `ValidGameLimits` estiver vazio (na prática nunca, para N ≥ 2).
- Testes: `RoundRobinTests` (+6; propriedades para todos os N de 2 a 64 × todos os limites válidos × ordem), `FormatsHttpTests` (+1), web (+3). Esperado: **unitários 424**, **integração 358**, **web 90**.

### Como testar à mão
Painel → Formatos → Liga:
1. 8 equipas: a lista «Jogos por equipa» mostra 1 a 6 (e a liga completa); escolhe 3 → 12 jogos em 3 jornadas, todas as equipas jogam em todas as jornadas.
2. 7 equipas: só 2, 4, 6 (3 e 5 não aparecem). Escolhe 2 → 7 jogos, até 3 jornadas, com equipas a descansar («Descansam: …»).
3. 7 equipas, 4 jogos, sorteio, semente 5 duas vezes → igual; semente 6 → diferente.
4. Confere que cada equipa aparece exatamente *p* vezes e que ninguém joga duas vezes com a mesma equipa.
5. Com limite escolhido, «Voltas» fica bloqueado.

### O que pode correr mal
Erro de compilação no servidor (sem compilador aqui): cola a saída de `make test`.

---

## 2026-11-29 — Passo 14a-2: eliminatória em ida e volta

Estado: ✅ validado pelo Hugo (357 integração, 418 unitários, 87 web).

### O que mudou (pedido do Hugo)
- `Modules/Formats/KnockoutBracket.cs`: `Build(..., twoLegs, hosting, swapTies)`. Com ida e volta, **todas as rondas menos a final e o jogo do 3.º lugar** têm jogo de ida e de volta (a final e o 3.º lugar são jogo único). Cada jogo tem agora `Tie` (confronto) e `Leg` (0 = único, 1 = ida, 2 = volta); os lados «vencedor/derrotado de» referem o **confronto**. Os jogos numeram-se pela ordem em que se jogam (numa ronda: todas as idas, depois todas as voltas; o 3.º lugar antes da final).
- **Campo da 1.ª mão** (sem «melhor colocada» numa eliminatória pura): **manual** (a 1.ª equipa do confronto recebe a 1.ª mão; `swapTies` troca confrontos à escolha) ou **sorteio** (`DrawFlips`: equilibrado por ronda, metade/metade, diferença ≤ 1 se houver confrontos ímpares; reproduzível com a semente). Limite conhecido: só equilibra dentro de cada ronda; entre rondas só com equipas reais (14f).
- Endpoint de pré-visualização: `twoLegs`, `hosting` (manual|draw), `swapTies`; resposta com `twoLegs`, e `tie`/`leg` em cada jogo. Erro `invalid_swap` se se trocar um confronto que não é em ida e volta (final, inexistente).
- Painel (Formatos → Eliminatória): caixa «Ida e volta», escolha «Quem recebe a 1.ª mão» e, em manual, botão «Trocar campo do confronto N» por confronto (mantém a semente: o quadro não muda).
- Fora do âmbito: desempate do agregado (prolongamento, golos fora…) → 14d.
- Testes: `KnockoutBracketTests` (+5; propriedades N = 2..64 em ida e volta × manual/sorteio × emparelhamento), `FormatsHttpTests` (+1), web (+2). Esperado: **unitários 418**, **integração 357**, **web 87**.

### Como testar à mão
Painel → Formatos → Eliminatória, 8 equipas, marca «Ida e volta»:
1. Quartos: 8 jogos (4 idas e depois 4 voltas); meias: 4 jogos; final: 1 jogo. Total 13 (14 com 3.º lugar).
2. Jogo da volta tem os campos trocados em relação à ida do mesmo confronto.
3. Manual: «Trocar campo do confronto 2» troca só esse confronto; as equipas não mudam.
4. Sorteio, 16 equipas, mesma semente duas vezes → igual; nos oitavos, 4 de 8 confrontos trocados.
5. Final e 3.º lugar nunca têm ida e volta. 3 equipas com 3.º lugar → erro como antes.

### O que pode correr mal
Erro de compilação no servidor (sem compilador aqui): cola a saída de `make test`.

---

## 2026-11-29 — Passo 14b: liga (todos contra todos) + pré-visualização

Estado: ⚠️ web **testada aqui** (85 testes, `tsc` e `eslint` limpos); servidor **não compilado nem executado aqui** (sem dotnet). O algoritmo foi verificado à parte em Python (N = 2 a 64: cada par joga uma vez, diferença casa/fora ≤ 1).

### O que mudou
- `Modules/Formats/RoundRobin.cs` (código puro): método do círculo (tabelas de Berger) para qualquer N de 2 a 64. N ímpar: uma equipa descansa em cada jornada (equipa «fantasma»). **1 volta ou ida e volta** (a 2.ª volta repete as jornadas com os campos trocados). Em cada volta, casa/fora de cada equipa difere no máximo em 1 (zero com ida e volta). Distribuição das equipas: ordem de inscrição ou sorteio com semente (mesmo `Shuffle` da 14a). Erros: `invalid_team_count`, `invalid_legs`, `duplicate_team`, `empty_team_name`.
- `POST /api/v1/staff/formats/league/preview` (admin e gestor, só leitura): `teamCount` ou `teams[]`, `legs` (1|2), `order` (registration|random), `seed`. Devolve jornadas, jogos (casa/fora) e quem descansa. O endpoint da eliminatória passou a partilhar a leitura das equipas (mesmo comportamento).
- Painel: «Formatos» tem agora um seletor **Formato** (Eliminatória | Liga) e o formulário `LeagueForm.tsx`.
- Fora do âmbito (de propósito): pontos e desempates (já existem em `StandingsCalculator`), liga + eliminatória (14c), `leg` na base de dados (14d/14f).
- Testes: `RoundRobinTests` (6; propriedades N = 2..64 × 1/2 voltas × ordem × sorteio), `FormatsHttpTests` (+1), web (+2). Esperado: **unitários 413**, **integração 356**, **web 85**.

### Como testar à mão
`make up`, painel → **Formatos** → Formato «Liga»:
1. 4 equipas, uma volta → 3 jornadas, 6 jogos: J1 Equipa 1–4 e 2–3; J2 4–2 e 3–1; J3 3–4 e 1–2.
2. 5 equipas → 5 jornadas, 10 jogos; em cada jornada uma equipa descansa (todas descansam uma vez).
3. 5 equipas, ida e volta → 10 jornadas, 20 jogos; a volta repete as jornadas com casa/fora trocados.
4. 6 equipas, sorteio, semente 5 duas vezes → igual; semente 6 → diferente.
5. 1 ou 65 equipas → erro; nomes repetidos → erro.
6. Confere que ninguém joga duas vezes na mesma jornada e que a Equipa 1 não joga sempre em casa.

### O que pode correr mal
Erro de compilação no servidor (sem compilador aqui): cola a saída de `make test`.

---

## 2026-11-29 — Passo 14a: eliminatória (lógica pura) + pré-visualização no painel

Estado: ✅ validado pelo Hugo (355 integração, 407 unitários, 83 web).

### O que mudou
- **Regra dos byes (Hugo, 2026-11-28):** se o nº de equipas não é potência de 2, o gestor escolhe quem passa direto: **por ordem de inscrição**, **ao acaso** (com semente) ou **à mão**. O sistema nunca decide sozinho. (A alternativa é mudar de formato.)
- `Modules/Formats/KnockoutBracket.cs` (código puro, sem BD): `PickByes`, `Build`, `SeedOrder`, `Shuffle` (determinístico, xorshift próprio), `KnockoutPlan`. Ordem padrão de sementes (1 contra o último…), byes nas melhores posições, jogo do 3.º lugar só se as duas meias-finais forem jogos (senão `third_place_unavailable`; com 2 equipas ou 3 não há). 2 a 128 equipas, nomes únicos.
- `Modules/Formats/FormatsEndpoints.cs`: `POST /api/v1/staff/formats/knockout/preview` (admin e gestor). **Não grava nada.** Corpo: `teamCount` ou `teams[]`, `byeMode` (registration|random|manual), `byeTeams[]`, `pairing` (registration|random), `thirdPlace`, `seed`. Devolve também a semente usada.
- Painel: página **Formatos** (`/formatos`, menu «Formatos» para admin e gestor), `FormatsPage.tsx`, `lib/admin.ts` (`previewKnockout`, `slotLabel`).
- Testes: `KnockoutBracketTests` (unitários; propriedades para N=2..64 × byes × emparelhamento × 2 sementes: n−1 jogos, cada equipa entra uma vez, ninguém joga contra si, byes não jogam na 1.ª ronda, um só jogo final, etc.), `FormatsHttpTests` (+3 de integração), `formats.test.tsx` (+3 web).
- Esperado: **unitários 398 + novos** (corre `make test` e diz-me o total), **integração 355** (352 + 3), **web 83**.

### Como testar à mão
`make up`, entrar no painel (gestor ou admin), menu **Formatos**:
1. 8 equipas → 7 jogos, quartos (1–8, 4–5, 2–7, 3–6), meias, final.
2. 6 equipas, «Por ordem de inscrição» → Equipa 1 e 2 passam direto (aparecem logo nas meias-finais).
3. 6 equipas, «À mão», uma só equipa escolhida → erro; duas → OK.
4. 11 equipas, «Ao acaso», semente 5 duas vezes → quadro igual; semente 6 → diferente.
5. 3 equipas com 3.º lugar → erro (não há meias-finais a sério). 6 equipas com 3.º lugar → 6 jogos.
6. Escreve nomes (um por linha) em vez do número.

### O que pode correr mal
Sem compilador aqui, o servidor pode ter um erro de compilação; se `make test` falhar, cola a saída. O comportamento de byes só a olho: diz-me se o quadro te parece justo.

---

## 2026-11-28 — Passo «Apagar conta de líder»: líder aleatório, confirmações e avisos

Estado: ✅ validado pelo Hugo (352 de integração, testado à mão).

### O que mudou
- **Correção ao meu relatório de revisão:** disse que ao apagar a conta o líder ficava sem substituto. Não era verdade: `AnonymizeUserAsync` já passava o cargo ao membro **mais antigo**. O que faltava era (a) escolha **aleatória** (pedido do Hugo), (b) passar as **confirmações de datas pendentes** ao novo líder (ficavam com o utilizador removido e expiravam em reembolso), (c) **avisar** os membros.
- `Modules/Auth/AuthStore.cs`: por cada equipa liderada com outros membros, escolhe um membro ao acaso (`ORDER BY random()`), passa o cargo, passa as confirmações pendentes, avisa o novo líder («Agora és o líder») e os restantes («A equipa tem novo líder»). Equipas só com o líder continuam a ser apagadas.
- `NotificationTexts.cs`: `LeaderChangedTitle/Text`. Usa o tipo `now_leader` já existente: **sem alterações na app**.
- Testes: `TeamFlowTests` (+2): líder aleatório + confirmação + avisos; líder sozinho apaga a equipa. Esperado: **352** de integração.

### Como testar à mão
Equipa com 3 jogadores; apagar a conta do líder (app: Perfil → apagar conta); ver na BD `host_user_id` e as notificações dos outros dois.

### O que pode correr mal
Não corre aqui; o `ORDER BY random()` e o `NOT IN (@UserId, @Host)` são SQL simples. Se `make test-integration` falhar, cola o erro.

### Também detetado (não alterado)
`SixLabors.ImageSharp 3.1.12` tem vulnerabilidades conhecidas (avisos NU1902/NU1903 em cada build) e `System.Formats.Cbor 9.0.0` uma moderada. Proposta: atualizar versões num passo à parte.

---

## 2026-11-28 — Fecho da 13d e notas de planeamento (só documentação)

Sem código. 13d-1 e 13d-2 validadas pelo Hugo (350 integração, 398 unitários, 80 web, Flutter, testes à mão).
- **Adiado para depois da Fase 14:** terminar torneio; retoma de torneio a decorrer (decisão final do gestor).
- **Pedido de datas:** bloqueado quando o torneio já tem jogos (a implementar na Fase 14); passará a ser por jogo depois da 14/16.
- **Novo 14j:** editar a capa de torneios publicados.
- **Torneio suspenso:** o servidor já bloqueia edição, cancelamento e prolongamento (`tournament_suspended`); o ponto levantado por mim não era um problema.
- Próximo: revisão completa do código (só relatório) antes da Fase 14.

---

## 2026-11-28 — Passo 13d-2: mudar as datas depois do 1.º pagamento + confirmação dos líderes

Estado: ⚠️ servidor e Flutter **não compilados nem executados aqui** (sem dotnet/flutter); painel: tsc e **80 testes web** ✔. A 13d-1 foi validada pelo Hugo (347/347).

### O que mudou
- **Pedido do gestor** `tournament_dates_request` (novo início/fim) para torneios publicados, não suspensos, que ainda não começaram e **já tiveram pagamentos** (antes do 1.º pagamento o gestor edita as datas diretamente). Decide **1 admin, sem reautenticação**.
- **Validações** (ao pedir e outra vez ao aprovar): início no futuro; fim ≥ início; o fim das inscrições tem de respeitar a regra do fecho para o novo início (até às 23:59 de 2 dias antes); as datas têm de ser diferentes das atuais; as datas podem andar para trás ou para a frente. Enquanto houver equipas por responder à mudança anterior não se abre outro pedido.
- **Aprovado:** as datas mudam; **todos os membros** recebem aviso (push + centro de notificações, `tournament_changed`). O **líder de cada equipa que já pagou** recebe também um pedido de confirmação (novo tipo `dates_confirmation`, push + central, sem email) com **prazo de 48 h**. Equipas sem pagamentos só recebem o aviso.
- **Resposta do líder** (`POST /api/v1/date-confirmations/{id}/answer`, `{ "continue": true|false }`): «continuar» confirma; «não», **ou silêncio até ao prazo**, = reembolso total (o que os jogadores realmente pagaram, em `refunds_due`), os membros são avisados e a equipa sai do torneio (é apagada). A expiração corre no trabalho de fundo do minuto a minuto.
- **Admin pode ajustar o prazo** (`POST /staff/club-tournaments/{id}/date-confirmations/deadline`, 1 a 168 h a contar de agora). Gestor e admin veem quem já respondeu (`GET …/date-confirmations`).
- **Painel:** gestor → botão «Mudar datas» (só com pagamentos) e «Confirmações das datas»; admin → «Confirmações das datas» com «Ajustar prazo» na página Torneios; o pedido aparece em Pedidos com as novas datas.
- **Flutter:** cartão «Confirma as novas datas» nas notificações com **Continuar** / **Sair e ser reembolsado** (enquanto pendente; depois mostra o resultado).
- Migração `042` (tabela `tournament_date_confirmations`).

### Testes
Unitários (+6 regras das datas, + lista de tipos de notificação atualizada); integração (+3: pedido com validações/permissões/aprovação sem reautenticação/avisos; confirmar vs sair com reembolso; expirar + ajuste do prazo); web (+6 desde a 13d-1: 3 da 13d-1 já contadas → agora 80); Flutter (+2). Esperado: integração 347 → **350**, web **80**, Flutter +2.

### Como testar à mão (o tempo simula-se por SQL)
1. Torneio aberto com pagamentos (equipas «confirmada» do `team-sim`, com preço de inscrição > 0 e `share_cents` > 0) e início longe (`starts_on = current_date + 20`).
2. Gestor → Mudar datas → data inválida mostra o erro; data válida abre o pedido. Admin aprova em Pedidos (sem pedir reautenticação).
3. `SELECT team_name, status, deadline_at FROM tournament_date_confirmations;` mostra 1 linha por equipa que pagou. No telemóvel do líder aparece o cartão.
4. Líder «Continuar» → `confirmed`. Outro líder «Sair» → equipa apagada + `refunds_due` com o valor pago.
5. Silêncio: `UPDATE tournament_date_confirmations SET deadline_at = now() - interval '1 minute' WHERE status='pending';` e em ≤ 1 min a equipa sai com reembolso.

### O que pode partir
- Compilação do servidor e do Flutter (nada compilado aqui). Logs: `make up`, `make test-integration`, `flutter analyze`/`flutter test`.
- A equipa que sai é **apagada** (os reembolsos guardam o nome da equipa). Se saírem equipas confirmadas, as vagas libertam-se e a fila de espera pode ocupá-las.
- A resposta HTTP do líder não tem teste de integração próprio (testado pelo serviço); validar à mão na app.

---

## 2026-11-28 — Passo 13d-1: torneio abaixo do mínimo de equipas «à espera de decisão do gestor»

Estado: ⚠️ servidor **não compilado nem executado aqui** (sem dotnet); painel: tsc e **77 testes web** ✔. A 13c-6 foi validada pelo Hugo.

### O que mudou
- **Estado «à espera de decisão»** (migração `041`: `awaiting_decision_at` e os dois carimbos de aviso). Um trabalho novo, minuto a minuto (`TournamentDecisionService`), marca os torneios com inscrições fechadas, abaixo do mínimo de equipas confirmadas, sem reservas a meio do pagamento, não suspensos e não de demonstração. As equipas por fechar continuam a ser eliminadas como já era. O gestor recebe email; o painel mostra o estado «À espera de decisão do gestor» e o prazo. Esses torneios não arrancam (o trabalho do ciclo de vida ignora-os).
- **Avisos** ao gestor ao 3.º e ao 6.º dia (uma vez cada).
- **7 dias sem decisão:** o torneio é cancelado automaticamente (ator «sistema»), os reembolsos de quem pagou ficam registados em `refunds_due` (sem pedido associado), as equipas são avisadas (`tournament_cancelled`) e um pedido de cancelamento ainda pendente é fechado.
- **Gestor — prolongar inscrições:** `POST /club-tournaments/{id}/extend-registration`. O novo fim tem de ser daqui a mais de 1 hora e até às 23:59 de 2 dias antes do início. O torneio volta a «inscrições abertas», quem já tinha equipa recebe aviso (push + centro de notificações). As equipas eliminadas não voltam, mas podem inscrever-se de novo.
- **Gestor — pedir cancelamento com reembolso:** novo pedido `tournament_cancel_request` (só para torneios à espera de decisão **e com pagamentos**). 🟡 **O motor de pedidos só tem aprovação de UM admin.** Para respeitar «o gestor nunca cancela sozinho», decide **um admin COM reautenticação** (novo `ManagerNeedsReauth`). Não é literalmente «2 admins»; se quiseres aprovação por dois admins diferentes é uma extensão do motor, à parte. Sem pagamentos o gestor cancela diretamente (13c).
- O cancelamento com reembolso passou para um helper partilhado (`TournamentRefunds`), usado pelo «reembolsar», pelo pedido do gestor e pelo cancelamento automático.

### Testes
Integração (+6): marcação e email (e o que não entra), avisos dia 3/6, cancelamento aos 7 dias, prolongar (validações, permissões, aviso), pedido do gestor com reautenticação e reembolsos, pedido recusado sem pagamentos. Web (+3). Esperado: integração 341 → **347**, web 74 → **77**.

### Como testar à mão
1. Cria um torneio com mínimo 2 e uma só equipa; deixa o prazo passar (ou muda `registration_closes_at` na BD). Em ≤1 min fica «À espera de decisão» e o gestor recebe email.
2. Gestor → Prolongar inscrições: data inválida dá erro no campo; data válida reabre o torneio.
3. Com pagamentos: «Pedir cancelamento com reembolso» → admin aprova (pede reautenticação) → torneio cancelado e reembolsos em `refunds_due`.
4. Para ver o automático: `UPDATE tournaments SET awaiting_decision_at = now() - interval '7 days 1 minute' WHERE id = '…'`.

### O que pode partir
- Compilação do servidor (nada foi compilado aqui). Logs: `make up` / `make test-integration`.
- Torneios antigos já fechados abaixo do mínimo ficam «à espera» na primeira volta do trabalho.
- Fica por fazer (13d-2): pedido do gestor para mudar início/fim e confirmação dos líderes.

---

## 2026-11-27 — Passo 13c-6: retomar bloqueado com clube suspenso, filtro e opacidade no gestor, rascunhos do admin

Estado: ⚠️ servidor por compilar/correr aqui; painel: tsc, lint e **74 testes web** ✔. A 13c-5 foi validada pelo Hugo (1 falha do teste de reembolso, corrigida: o pedido exige 2 admins ativos).

### O que mudou
- **Retomar com clube suspenso:** um torneio de um clube suspenso **não se retoma** (os admins não controlam os torneios de um clube suspenso). Vale ao criar o pedido e ao aprová-lo (um pedido aberto antes de o clube ser suspenso também falha). Só se aplica com o clube suspenso: reativado o clube, volta a ser possível retomar. **Reembolsar continua sempre possível.** No painel do admin o botão «Retomar torneio» fica desativado, com dica; a lista do admin traz `clubSuspended`.
- **Gestor, Torneios publicados:** filtro como o do admin: estado (vários ao mesmo tempo, inclui «Suspensos»), **datas de realização** («de/até»: o torneio aparece se cruzar o intervalo) e nome; contador «X de Y» e «Limpar filtros». Torneios **cancelados e terminados aparecem esmaecidos** (também na página Torneios do admin).
- **Admin, página de rascunhos:** mostra só rascunhos. A secção de torneios publicados (que trazia cancelados e terminados) deixou de aparecer ao admin; vê-os na página Torneios (com filtros).

### Testes
Integração: retomar recusado com clube suspenso (ao pedir e ao aprovar), reembolsar possível, retoma possível com o clube reativado, `clubSuspended` na lista. Web: retomar desativado com clube suspenso, esmaecimento, filtro do gestor (estado, datas, nome), admin sem lista de publicados. Esperado: integração 340 → **341**, web **74**.

### Como testar à mão
1. Suspende um clube com um torneio pago: «Retomar torneio» fica desativado; «Reembolsar torneio» continua ativo. Reativa o clube: já dá para retomar.
2. Gestor → Torneios publicados: experimenta os filtros (estado, datas de realização, nome); os cancelados e terminados estão mais claros.
3. Admin → Rascunhos: só aparecem rascunhos.

### O que pode partir
Compilação do servidor (`StaffRequestSuspensionActions.cs`, `StaffRequestService.cs`, `StaffRequestModels.cs`, `TournamentAdminEndpoints.cs`). **Log a colar:** `make test-integration` (os outros já passam).

---

## 2026-11-27 — Passo 13c-5: cancelar antes do 1.º pagamento; suspender e reembolsar só depois

Estado: ⚠️ servidor por compilar/correr aqui (sem .NET); painel: tsc, lint e **70 testes web** ✔. A 13c-4 foi validada pelo Hugo (depois de uma correção de compilação).

### Regra nova (decidida com o Hugo)
- **Antes do 1.º pagamento** o torneio só se **cancela** (é como apagá-lo, sem reembolsos). O **admin** passa a poder cancelar **logo**, sem pedido, com motivo obrigatório (5–500 caracteres): `POST /api/v1/staff/tournaments/{id}/cancel`. O gestor já podia (13c-3). O torneio fica «Cancelado», sai das listas dos jogadores e quem tinha equipa recebe aviso push + na app com o motivo. Reservas por pagar voltam à formação.
- **Depois do 1.º pagamento** já **não se cancela** (nem o gestor, nem o admin): só se **pede a suspensão** (pedido a 2 admins, ou pedido do gestor decidido por 1 admin) e, com o torneio suspenso, há duas saídas: **retomar** ou **«Reembolsar torneio»** (pedido a 2 admins; é o antigo «cancelar» do admin: cancela e regista os reembolsos devidos).
- A regra vale **no servidor**: os pedidos `tournament_suspend`, `tournament_suspend_request` e `tournament_cancel` («reembolsar») validam o 1.º pagamento (`first_payment_at`) ao criar e ao executar; reembolsar exige torneio suspenso. Mensagens de erro claras (`invalid_target`). Cancelar do admin depois do 1.º pagamento → 409 `tournament_has_payments`.
- **Suspensão de um clube:** os torneios do clube **sem pagamentos** deixam de ser suspensos: são **eliminados** (cancelados, sem reembolsos) e as equipas recebem «O torneio foi eliminado por motivo de suspensão do clube»; os que **já têm pagamentos** ficam suspensos como antes. Reativar o clube não os repõe. A auditoria do clube regista quantos foram suspensos e quantos cancelados.

### Painel
- Admin → Torneios: três botões por torneio ativo: **Suspender/Retomar** (Suspender só ativo com pagamentos), **Cancelar torneio** (só ativo sem pagamentos; pede motivo e confirmação) e **Reembolsar torneio** (só ativo com o torneio suspenso). Botões desativados têm uma dica a explicar porquê. A lista do admin traz `hasPayments`.
- Gestor: «Pedir suspensão» só aparece com pagamentos; sem pagamentos só há «Cancelar torneio».

### Testes
Integração: cancelar do admin (motivo, permissões, aviso, sem reembolsos, já cancelado, depois do 1.º pagamento recusado), suspender só depois do 1.º pagamento + `hasPayments` na lista, cascata do clube (suspende os pagos, cancela os não pagos, aviso e auditoria), pedido do gestor recusado antes do 1.º pagamento; testes de suspensão/reembolso existentes ajustados (torneio com 1.º pagamento; reembolsar passa por suspender). Web: 3 testes novos/ajustados. Esperado: integração 338 → **340**, web **70**.

### Como testar à mão
1. Torneio publicado sem pagamentos: no painel do admin só «Cancelar torneio» está ativo; cancelar com motivo → a equipa recebe o aviso e o torneio desaparece da app.
2. Fazer um pagamento (make pay-sim): «Cancelar» fica desativado (e no gestor desaparece); «Suspender» fica ativo.
3. Suspender (2 admins) → «Reembolsar torneio» fica ativo; retomar também.
4. Suspender um clube com um torneio pago e outro sem pagamentos: o pago fica suspenso, o outro é cancelado com o aviso «eliminado por motivo de suspensão do clube».

### O que pode partir
Compilação do servidor (`TournamentCancelling.cs` novo, `StaffRequestSuspensionActions.cs`, `StaffRequestService.cs`, `StaffRequestModels.cs`, `TournamentAdminEndpoints.cs`, `StaffEndpoints.cs`); testes de suspensão antigos. **Log a colar:** `make test`, `make test-integration`, `make web-test`.

---

## 2026-11-27 — Passo 13c-4: fecho das inscrições até à meia-noite de 2 dias antes, «Reembolsar torneio», vários locais

Estado: ⚠️ servidor e Flutter por compilar/correr (sem .NET/Flutter aqui); painel: tsc, lint e **69 testes web** ✔. Passo 13c-3 validado pelo Hugo (335 integração, 67 web, flutter 168 + analyze limpo).

### O que mudou
- **Nova regra do fecho das inscrições (substitui a das 2 horas):** o fecho é, no máximo, à **meia-noite (hora de Lisboa) do fim do dia de 2 dias antes** do início (início a 11/11 → fecho até às 23:59 de 09/11). O admin fica com pelo menos 1 dia para planear horas, datas e locais dos jogos. A mensagem de erro diz a data-limite. O gestor deixou de ter o campo «Hora de início» (painel, API, auditoria e avisos). **Migração 039** apaga a coluna `starts_at_time` (a 038 mantém-se no histórico).
- **«Reembolsar torneio» (admin):** o botão «Cancelar torneio» do painel do admin passou a «Reembolsar torneio» e só está **ativo com torneios suspensos** (desativado, com dica, nos outros). Por agora faz o mesmo que o cancelar (pedido `tournament_cancel`, cancela o torneio e regista os reembolsos devidos); mais tarde tratará dos reembolsos e eliminará o torneio. Só o nome mudou; o botão «Cancelar torneio» do **gestor** (antes do 1.º pagamento) mantém-se. 🟡 A regra «só suspensos» está só no painel; o servidor continua a aceitar o pedido noutros estados (para não partir os testes existentes) — diz-me se queres que o servidor a imponha também.
- **Vários locais:** o torneio continua com um local principal (dá nome, morada, distrito e concelho) e passa a poder ter até 10 **outros locais** do mesmo clube (migração 040, tabela `tournament_extra_venues`). O painel tem «Outros locais (opcional)» com caixas de seleção. Locais de outro clube, arquivados ou repetidos são recusados/limpos; publicar volta a verificar que todos estão ativos; o gestor não arquiva um local usado como extra por um torneio publicado; editar os outros locais de um torneio publicado conta como «local» (bloqueável nas Definições, avisa os jogadores). A app mostra «Outros locais» no detalhe do torneio.

### Testes (não corridos por mim, exceto web)
Integração: vários locais (ordem, repetidos, outro clube, arquivado, máximo, limpar), editar locais de torneio publicado (aviso, sem alteração, arquivo recusado), detalhe público com `otherVenues`; teste do limite de fecho ajustado. Unitários: limite de fecho, edição por data de início, bloqueio «location» inclui `extraVenueIds`. Web: reembolsar só com suspenso (2 testes), caixas de outros locais. Flutter: `otherVenues` no modelo. Contagem esperada: integração 335 → **338** (+3 novos: vários locais, editar locais, detalhe público); web **69**.

### Como testar à mão
1. Painel (gestor), criar/editar torneio: o campo «Hora de início» já não existe; tentar fechar as inscrições na véspera do início → erro com a data-limite; 23:59 de 2 dias antes → passa.
2. «Outros locais»: marcar 2 locais, guardar, reabrir; na app o detalhe mostra «Outros locais».
3. Painel (admin) → Torneios: «Reembolsar torneio» desativado num torneio normal; suspender (pedido + aprovação) → fica ativo → pedido de reembolso.

### O que pode partir
Compilação do servidor (`TournamentDraftEndpoints.cs`, `TournamentEdit.cs`, `TournamentPublishing.cs`, `VenueEndpoints.cs`, `TournamentStore.cs`); migrações 039/040; contagens de testes.
**Log a colar:** `make test`, `make test-integration`, `make web-test`, `flutter analyze` e `flutter test`.

---

## 2026-11-27 — Passo 13c-3: datas livres até ao 1.º pagamento, hora de início, «Cancelar torneio»

Estado: ⚠️ servidor e Flutter por compilar/correr (sem .NET/Flutter aqui); painel: tsc, lint e **67 testes web** ✔. Passo 13c-2b validado pelo Hugo (332/332 integração).

### O que mudou
- **Datas (decisão do Hugo):** até ao 1.º pagamento o gestor altera tudo, incluindo início e fim do torneio. Depois do 1.º pagamento, início, hora e fim só por pedido ao admin (a fazer na 13d; até lá ficam bloqueados) e o fim das inscrições só se adia.
- **Hora de início (migração 038, `starts_at_time`, existentes às 09:00):** campo novo «Hora de início» (hora de Lisboa). **Regra nova:** as inscrições podem fechar, no máximo, **2 horas antes do início** (ex.: início 11/11 às 14:00 → fecho até às 12:00). A mensagem de erro diz o limite exato. Um fecho que não se mexe não se revalida (corrige também editar torneios com as inscrições já fechadas).
- **Avisos:** quem está numa equipa, **mesmo sem ter pago**, recebe push + aviso na app quando muda algo que afeta a participação; mudar a hora conta como «datas do torneio». (A lista dos avisos é a da 13c-2: datas, preço, local, regras, idade/género.)
- **Cancelar torneio:** `POST /club-tournaments/{id}/cancel` (só o gestor do clube; motivo 5–500 caracteres). Só com inscrições abertas/fechadas, sem suspensão e **sem 1.º pagamento** (senão 409 `tournament_has_payments`; o botão desaparece). Fica «cancelado» (fora das listas dos jogadores; mantém-se no painel e na auditoria `tournament.cancelled` com o motivo), as reservas por pagar voltam à formação, e quem criou ou entrou numa equipa recebe push + aviso na app com o motivo (tipo novo `tournament_removed`, sem email, sem reembolsos porque ninguém pagou).
- **Painel:** botão «Cancelar torneio» junto de «Editar» e «Pedir suspensão» (motivo + confirmação); campos do formulário de edição conforme as regras acima.

### Testes novos (não corridos por mim)
Integração: datas livres + limite das 2 horas + push a quem não pagou, cancelar, cancelar depois do 1.º pagamento. Unitários: limite do fecho, hora de início, edição, tipos de aviso. Web: +1 e ajustes. Flutter: o aviso novo é reconhecido.

### Como testar à mão
1. Painel (gestor): publicar um torneio, criar equipa na app (sem pagar), «Editar» → mudar a hora e o início → o jogador recebe push/aviso; tentar fechar as inscrições a menos de 2 horas do início → erro com o limite.
2. «Cancelar torneio» → escrever o motivo → confirmar → o torneio some da app, os membros recebem o aviso.
3. `make pay-sim` (1.º pagamento) → o botão «Cancelar torneio» e os campos de data desaparecem/ficam desativados.

### O que pode partir
Compilação do servidor (ficheiros alterados: `TournamentEdit.cs`, `TournamentDraftEndpoints.cs`, `TournamentRules.cs`); fuso de Lisboa (se o servidor não tiver base de fusos usa UTC); contagens de testes.
**Log a colar:** `make test`, `make test-integration`, `make web-test`, `flutter analyze` e `flutter test`.

### Fica para a 13d
Pedido ao admin para mudar início/fim depois do 1.º pagamento; fluxo do prazo sem o mínimo de equipas (prolongar ou cancelar com reembolso; automático aos 7 dias).

---

## 2026-11-27 — Passo 13c-2b: mínimo de equipas (obrigatório) e máximo opcional

Estado: ⚠️ servidor e Flutter por compilar/correr (sem .NET/Flutter aqui); painel: tsc, lint e **66 testes web** ✔. Passo 13c-2a validado pelo Hugo (331 integração, 388 unitários).

### O que mudou
- **Migração 037:** `min_teams` (obrigatório, ≥ 2; torneios existentes ficam com 2), `max_teams` passa a aceitar NULL (= sem limite) e `max_teams >= min_teams`.
- **Rascunho/edição:** «Mínimo de equipas» obrigatório (2–128); «Máximo de equipas (opcional)», vazio = sem limite; máximo < mínimo é recusado. Na edição de um torneio publicado, o máximo não desce abaixo das vagas já ocupadas (como antes) e as duas definições continuam sob o bloqueio «Mínimo de equipas» das Definições após o 1.º pagamento.
- **Sem limite:** o torneio nunca aparece «lotado», não há fila e as equipas fechadas passam todas a vaga. Internamente o SQL lê `COALESCE(max_teams, 2147483647)`; para as apps vai `maxTeams: 0` (= sem limite) e `minTeams`; o painel recebe `maxTeams: null` e `freeSlots: null`.
- **Painel:** campos novos no formulário, resumo «N a ∞ equipas», lista de publicados «(mínimo N, máximo M ou sem limite)».
- **App:** o detalhe mostra «Mínimo para o torneio avançar» e, sem limite, «não há limite de equipas» e «9 equipas confirmadas» (sem «x/0»).
- **Ferramenta de testes:** `team-sim` `a_full` respeita o mínimo; `fill` num torneio sem máximo enche até ao mínimo.

### Testes novos (não corridos por mim)
Integração: validação do mínimo/máximo, torneio sem máximo nunca lotado (+1 ficheiro `AuthorizationHttpTests`). Unitários: edição (min/max) e `PublicMax`. Web: +1. Flutter: +1.

### Como testar à mão
1. Painel (gestor): novo rascunho com mínimo 6 e máximo vazio → guardar → ver «6 a ∞ equipas»; mínimo 6 com máximo 4 → erro no campo.
2. `make team-sim` com `fill` no torneio: enche até ao mínimo; na app o torneio mostra «N equipas confirmadas» sem «/máximo».
3. Publicar e editar: alterar o mínimo antes de haver pagamentos; depois de um pagamento ficam desativados (Definições).

### O que pode partir
Compilação do servidor (`DraftRequest` ganhou `MinTeams` no fim); contagens de testes; qualquer SQL novo que leia `max_teams` sem `COALESCE`.
**Log a colar:** `make test`, `make test-integration`, `make web-test`, `flutter analyze` e `flutter test`.

### Fica para a 13d
O que acontece no fim do prazo se o mínimo de equipas não for atingido (prolongar ou cancelar com reembolso; cancelamento automático aos 7 dias com avisos nos dias 3 e 6), e o pedido ao admin para mudar as datas do torneio.

---

## 2026-11-26 — Correção da 13c-2a: pedido de suspensão do gestor, datas bloqueadas, 4 testes

Resultado do Hugo: integração 328/331, unitários 387/388; o pedido de suspensão não funcionava à mão. Estado: ⚠️ correções do servidor por compilar (painel: tsc, lint e 65 testes web ✔).
- **Causa do pedido de suspensão:** `POST /requests` exigia papel de admin, por isso o gestor recebia 403. Passa a aceitar admin e gestor (árbitros não); o serviço continua a conferir que cada tipo só é aberto pelo papel certo.
- **Datas (pedido do Hugo):** num torneio publicado o gestor **já não altera o início e o fim do torneio** (só por pedido ao admin, a fazer mais tarde) e o **fim das inscrições só se pode adiar** (erro 400 por campo). O painel desativa os dois campos. Nota: isto substitui a ideia da 13d de o gestor mudar as datas livremente; o pedido ao admin para mudar as datas fica por fazer.
- **Testes corrigidos (erros dos testes, não do código):** auditoria usa as colunas `before_data`/`after_data`; o teste do local em uso conta as auditorias de arquivo antes e depois; o teste unitário dos nomes das modalidades aceita «futsal» (o nome é igual).
- Como testar à mão: como gestor, «Pedir suspensão» num torneio publicado → o admin vê o pedido em Pedidos e aprova sem reautenticar; em «Editar», início/fim do torneio aparecem desativados.

---

## 2026-11-26 — Passo 13c-2a: editar torneio publicado, mínimos por modalidade, capa na app, suspensão pedida pelo gestor

Estado: ⚠️ servidor e Flutter **não compilados nem executados** por mim (sem .NET/Flutter); painel: tsc, lint e **65 testes web** passam.

### O que mudou
- **Editar um torneio publicado** (gestor): `GET/PUT /club-tournaments/{id}`. Só com inscrições abertas/fechadas e sem suspensão. Até ao 1.º pagamento edita-se tudo; depois ficam bloqueados os campos das Definições (`locked_fields`) → 409 `tournament_field_locked` com erro por campo. A abertura das inscrições não muda depois de abrirem. Coerência com as equipas já inscritas (409 `tournament_has_teams`): modalidade/género/idade não mudam com equipas; preço não muda se alguma equipa já fechou; máximo de equipas ≥ vagas ocupadas; jogadores máx./mín. compatíveis com as equipas. Sem alterações → 200 com `changed: []`. Auditoria `tournament.updated` (antes/depois só do que mudou).
- **Avisos:** só aos jogadores com equipa e só se a alteração afeta a participação (datas, preço, local, regras, idade/género); **um aviso por edição** (push + na app, sem email). Tipo novo `tournament_changed`.
- **Mínimo de jogadores por modalidade:** F11 11, F9 9, F7 7, futsal 5 (validação no servidor e no painel; o campo sobe sozinho ao mudar de modalidade).
- **Etiqueta «Inscrições em breve»** (com «Abrem a …») na app e no painel enquanto as inscrições não abriram.
- **Locais:** o gestor não arquiva um local usado por torneio publicado (não terminado/cancelado): 409 `venue_in_use`; o admin continua a poder. A publicação lê o local com `FOR SHARE` para não correr contra o arquivo.
- **Pedido de suspensão do gestor:** tipo `tournament_suspend_request` (1 admin, sem reautenticação, só torneios do próprio clube); executa a mesma suspensão (reservas por pagar libertadas, aviso aos jogadores). Botão «Pedir suspensão» no painel do gestor. Retomar continua a ser pedido entre admins.
- **Capa na app:** `GET /tournaments/{id}/cover?size=thumb` (qualquer utilizador com sessão, só publicados), `hasCover` no resumo; cartão (miniatura) e detalhe (imagem grande) na app.

### Testes novos (não corridos por mim)
- Integração: mínimos por modalidade, local em uso, 5 de edição, capa (401/404/`hasCover`), pedido de suspensão do gestor. Unitários: regras de mínimos, regras de edição, lista de push. Web: +8. Flutter: +2.

### Como testar à mão
1. Painel (gestor): publicar torneio → «Editar» → mudar preço → ver aviso «jogadores avisados»; depois de um pagamento (`make pay-sim`) os campos bloqueados ficam desativados.
2. App: o jogador com equipa recebe a notificação «Torneio alterado».
3. Painel: «Pedir suspensão» → admin aprova em Pedidos sem reautenticar → torneio suspenso.
4. Capa: carregar imagem no rascunho, publicar → aparece no cartão e no detalhe na app.

### O que pode partir
Compilação do servidor (ficheiros novos `TournamentEdit.cs`, endpoint da capa); contagens de testes; a imagem da app usa o token em memória (se expirar, a imagem some até ao próximo refresco).
**Log a colar:** `make test`, `make test-integration`, `make web-test`, `flutter analyze` e `flutter test`.

### Fica para a 13c-2b / 13d
`min_teams` (obrigatório ≥ 2) e `max_teams` opcional (migração 037); fluxo do prazo (prolongar ou cancelar com reembolso, auto-cancelamento aos 7 dias). A capa de um torneio já publicado ainda não se altera (só em rascunho).

---

## 2026-11-26 — Ferramenta de testes: jogadores e equipas falsas (`team-sim fill` / `fill-all`)

Só para testes (SQL em `backend/seed/dev_team_sim.sql`, nada na app nem na API). Resolve a falta de contas para completar equipas.
- `make team-sim ACTION=fill TEAM="Nome" [TO=max]`: junta jogadores falsos (género e idade compatíveis com o torneio) à equipa até ao mínimo (ou máximo) e marca todos como preparados; o líder só tem de fechar na app.
- `make team-sim ACTION=fill-all TORNEIO="parte do nome" [ESTADO=formacao|fila|a_pagar|confirmada]`: cria as equipas que faltam até ao máximo, completas e com líder falso. Equipas normais (não demo). Respeita as vagas: sem vaga, `a_pagar`/`confirmada` passam a `fila`.
- Os jogadores falsos têm email `sim.xxxxxxxx@gamehall.sim` e `is_demo`; `make seed-remove` (e `make seed`) apagam-nos e às equipas com líder falso. Num `fill` a uma equipa tua, só os jogadores falsos saem.
- `Makefile` e `scripts/dev.ps1` passam `ESTADO` e `TO`.
- Não verificado: SQL escrito sem acesso a PostgreSQL.

## 2026-11-25 — Correção da 13c-1: construtor do TeamService nos testes

`DbTest.Teams()` (`tests/GameHall.Api.IntegrationTests/Infrastructure.cs`) não passava o novo `IPaymentProvider`, o que impedia compilar os testes de integração. Passa agora `new FakePaymentProvider()`. Resultados do Hugo antes da correção: unit 373 ✔, web 57 ✔, flutter analyze/test ✔ (165).

## 2026-11-25 — Passo 13c-1: publicar torneios, equipas inscritas e primeiro pagamento

Estado: ⚠️ servidor **não compilado nem executado** por mim (sem .NET); painel: tsc, lint e 57 testes web passam. A 13b-4 ficou validada (317/317, `make test` 364/364 depois da correção).

### Divisão da 13c
A 13c foi dividida: **13c-1** (esta) e **13c-2** (editar um torneio já publicado respeitando os campos bloqueados, avisos às equipas antes do 1.º pagamento).

### O que mudou
- **Migração 036:** `tournaments.published_at` e `first_payment_at`. O 1.º pagamento é registado por um **gatilho** em `team_members.paid_at` (vale para a app, para o `make pay-sim` e para um futuro fornecedor); **nunca volta a null** (reembolso ou reserva expirada não desbloqueia).
- **Publicar:** `POST /tournament-drafts/{id}/publish` (gestor). Verifica no momento: clube ativo, fim das inscrições no futuro, local ainda ativo. O **1.º torneio do clube** abre um pedido `tournament_publish` (1 admin, sem reautenticação, 24 h, email ao gestor); os seguintes publicam-se logo. Auditoria `tournament.published` (com o clube). A aprovação volta a validar tudo e, se o rascunho ficou velho, o pedido cancela-se.
- **Inscrições abrem a:** depois de publicado o torneio é visível na app, mas ninguém se inscreve antes de `registration_opens_at` (estado efetivo interno «registration_not_open»; o jogador vê «As inscrições não estão abertas»). A app mostra «Inscrições abrem a …» no detalhe.
- **Equipas inscritas (painel):** nova secção «Torneios publicados» (`GET /club-tournaments`, `GET /club-tournaments/{id}/teams`): equipa, líder, jogadores, pagos, estado, vagas livres, aviso «já há pagamentos». O admin vê todas.
- **Pagamentos:** `IPaymentProvider` + `FakePaymentProvider` (aceita sempre); o `PayAsync` passa por ele. **Desvio ao que combinámos:** o `make pay-sim` continua a ser SQL, mas como o registo do 1.º pagamento é um gatilho na base de dados, os bloqueios valem igualmente.
- **Outros:** o alvo «torneio» dos pedidos passa a ter o clube (auditoria por clube); a capa também se vê nos torneios publicados; seed `demo_tournaments.sql` marca os torneios demo como publicados.
- **Não incluído (13c-2):** editar torneios publicados e os campos bloqueados em si (a `lockedFields` das Definições ainda só se guarda); avisar as equipas ao editar antes do 1.º pagamento.
- **Testes:** +5 servidor (publicar com aprovação/direto, recusas, aprovação velha, equipas inscritas, 1.º pagamento), +4 unitários (estado efetivo e fornecedor falso; +1 teste Dart), +3 web.

### Como testar à mão
1. Gestor → Torneios: num rascunho carrega em «Publicar». No 1.º torneio do clube aparece «Pedido enviado»; como admin, Pedidos → aprovar. O torneio passa a «Torneios publicados».
2. Cria outro rascunho e publica: é direto.
3. Na app, o torneio publicado com abertura futura mostra «Inscrições abrem a …» e não deixa criar equipa.
4. `make pay-sim` de uma equipa: «Torneios publicados» passa a mostrar «Já há pagamentos».

### O que pode partir
O `PayAsync` agora recebe o fornecedor por injeção (se algum teste construir o `TeamService` à mão, falha ao compilar). Clubes sem nenhum torneio publicado têm de aprovar o 1.º (o clube demo está coberto pela migração e pelo seed).

### Log a colar
`make test-integration` (esperado 322), `make test` (unitários), `make web-test` (57) e `flutter analyze` + `flutter test`.

---

## 2026-11-25 — Passo 13b-4: imagem de capa do torneio

Estado: servidor 317/317 e web 54 (corridos por ti); `make test` deu 1 falha (363/364): o processador **ampliava** imagens pequenas (ResizeMode.Max também amplia). Corrigido: só reduz. A 13b-3 ficou validada (314/314, 53 web).

### Decidido contigo
1 capa por torneio, opcional, JPG/PNG/WebP até 5 MB; ficheiros num volume do servidor atrás de uma interface (trocável por S3/Blob); só painel e API (a app mostra a capa depois da publicação, 13c).

### O que mudou
- **Migração 035:** `tournaments.cover_key` (a chave muda a cada envio: serve de versão da cache).
- **Servidor:** `Modules/Images` (`IImageStorage` + `LocalImageStorage`; `CoverImageProcessor`). Valida **pelo conteúdo** (não pelo Content-Type), recusa GIF/outros e imagens com mais de 8000 px de lado, roda pela orientação, **remove metadados (EXIF/GPS)**, recodifica para WebP (máx. 1600 px) e gera miniatura (480 px). Nova dependência `SixLabors.ImageSharp 3.1.*`.
- **Rotas (só rascunhos):** `PUT /tournament-drafts/{id}/cover` (corpo = bytes da imagem; gestor), `DELETE` (gestor), `GET ...?size=thumb` (gestor do clube e admin). Erros: 400 `image_invalid`, 413 `image_too_large`, 404 sem imagem. Auditoria `tournament.draft_cover_set` / `tournament.draft_cover_removed` (com clube). Apagar o rascunho apaga os ficheiros; trocar apaga os antigos.
- **Docker:** volume `images` montado em `/data/images` (`Storage__ImagesPath`); o `Dockerfile` cria a pasta para o utilizador sem privilégios.
- **Painel:** em cada rascunho, miniatura, «Imagem de capa (opcional)» / «Trocar», «Remover imagem»; valida tipo e tamanho antes de enviar. O admin só vê.
- **Testes:** +3 servidor (enviar/trocar/remover/ver, recusas, apagar rascunho), +4 unitários (processador), +1 web.

### Como testar à mão
1. `make up` (o volume `images` é novo). Gestor → Torneios → num rascunho, escolhe uma imagem: aparece a miniatura. Troca por outra, remove.
2. Tenta um PDF, um GIF e uma foto com mais de 5 MB: erro claro, nada é gravado.
3. Admin → Rascunhos: vê a miniatura mas não tem botões.
4. Apaga o rascunho: `docker compose exec api ls /data/images` deixa de listar os ficheiros dele.

### O que pode partir
O `dotnet restore` tem de descarregar o ImageSharp (versão flutuante 3.1.*). Se o volume for criado com outro dono, o envio dá erro 500: avisa-me e vejo o log da API.

### Log a colar
`make test-integration` (esperado 317), `make test` (**unitários, ainda não os correste desde a 13b-3: inclui os de freguesias e os da imagem**) e `make web-test` (54).

---

## 2026-11-25 — Passo 13b-3 (correção): freguesias preenchidas

Estado: 13b-3 validada por ti (314/314, 53 web, auditoria boa). Faltava só a lista de freguesias.

- `freguesias.json` preenchido com o teu ficheiro: 18 distritos, 278 concelhos, 3049 freguesias (formato distrito → concelho → lista). Confirmei que todos os distritos e concelhos coincidem com `PortugalGeo`.
- Única diferença: «Castanheira de Pera» passou a «Castanheira de Pêra» em `PortugalGeo.cs` (grafia oficial do teu ficheiro).
- A freguesia passa a ser lista fechada em todos os concelhos (o texto livre só aparece se a lista não carregar).
- Novo teste unitário: todos os concelhos têm freguesias no ficheiro (esperado +1: 315 não muda no integrado; unitários +1).
- Como testar: Admin → Novo clube → Distrito → Concelho → a Freguesia é uma lista.
- Pode partir: nada de relevante; clubes novos só aceitam freguesias do ficheiro.

---

## 2026-11-25 — Passo 13b-3: auditoria por clube e listas geográficas

Estado: ⚠️ servidor **não compilado nem executado** por mim (sem .NET); painel: tsc, lint e 53 testes web passam. A 13b-2 ficou fechada (312/312, 51 web, flutter 164).

### Causa do ponto 9
O atalho «Ver auditoria» do clube filtrava por alvo (o próprio clube), por isso não mostrava locais nem rascunhos (que têm outro alvo). Além disso, linhas antigas podem ter `club_id` vazio e **não são corrigíveis** (a auditoria é só de acrescentar).

### O que mudou
- **Auditoria:** `StaffAudit.AppendAsync` deduz o clube do alvo (clube, torneio, local, utilizador, convite, pedido) quando a ação não o indica; `GET /audit` e `/audit/export` aceitam `clubId`; «Ver auditoria» no clube abre `/auditoria?clubId=…` com aviso e botão «Ver todos os clubes».
- **Criar clube:** distrito → concelho → freguesia em listas (se as listas não carregarem, texto livre). O servidor valida distrito e concelho (grafia oficial gravada) e, se o concelho tiver lista de freguesias, a freguesia também. Novo `GET /api/v1/staff/geo/parishes`.
- **Freguesias:** `Modules/Geo/freguesias.json` (embutido) está **vazio**: não consegui descarregar a CAOP daqui. Formato: `{ "Braga": { "Guimarães": ["Azurém", "..."] } }`. Enviado o ficheiro, é só preencher.
- **Testes:** +1 servidor (auditoria do clube: local e rascunho criado/editado/apagado, sem misturar clubes), +1 servidor (distrito/concelho válidos), +4 unitários (freguesias), +2 web.

### Como testar à mão
1. Gestor cria um local e um rascunho, edita e apaga; admin → Clubes → «Ver auditoria» deve mostrar `venue.created`, `tournament.draft_*`.
2. Admin → Novo clube: escolhe distrito, concelho; a freguesia é texto até haver lista.

### O que pode partir
Qualquer teste/cliente que crie clubes com distrito ou concelho fora da lista oficial passa a receber 400.

### Log a colar
`make test-integration` (esperado 312 + 2 = 314 no integrado; mais 4 nos unitários) e `make web-test` (53).

---

## 2026-11-25 — Passo 13b-2: formatos, desempates, datas e limite de torneios

Estado: ⚠️ servidor **não compilado nem executado** por mim (sem .NET); painel: tsc, lint e 51 testes web passam. A 13b ficou fechada (308/308, 49 web). Os pontos 7 (freguesias ao criar clube) e 9 (auditoria por clube) ficam para a **13b-3**.

### Decidido contigo
- «Eliminatória dupla» **não** é «Liga + eliminatórias» (dupla eliminação = só sai à segunda derrota, fora da versão 1). A lista passa a: Eliminatória simples, Grupos + eliminatória, Liga, **Liga + eliminatórias**.
- Limite de 3 torneios em simultâneo por clube: conta **rascunhos e torneios não terminados nem cancelados**; é uma **definição global** (predefinido 3, entre 1 e 50) que o admin altera nas Definições por pedido de dois admins.

### O que mudou
- **Migração 034:** troca a regra dos formatos (`double_elimination` sai, `league_knockout` entra; o torneio demo que usava dupla passa a eliminatória simples), impede jogo do 3.º lugar na liga (e corrige dados existentes) e cria a definição `max_tournaments_per_club = 3`.
- **Rascunhos:** na liga não há 3.º lugar (erro `hasThirdPlace`); desempates = lista **ordenada** e não vazia, sem repetidos (a ordem enviada é a que fica); a abertura e o fecho das inscrições têm de ser **depois do momento atual**; limite de torneios do clube → 409 `tournament_limit_reached`.
- **Definições:** novo campo «Máximo de torneios em simultâneo por clube» (também no ecrã Pedidos e na auditoria `settings.changed`).
- **Painel (Torneios do gestor):** o 3.º lugar fica desativado quando o formato é Liga; desempates como lista ordenada (adicionar, subir, descer, remover); «Mínimo/Máximo de jogadores **por equipa**».
- **App (Flutter):** etiqueta «Liga + eliminatórias» no lugar de «Dupla eliminação».
- **Testes:** +3 no servidor em `TournamentDraftHttpTests` (formatos/ordem, limite, limite por clube), +1 em `PlatformSettingsHttpTests`, validações novas no teste de dados (as datas dos testes passam a ser relativas a hoje); +2 no painel.

### Como testar à mão
1. Gestor → Torneios → Novo rascunho: escolhe **Liga** (o 3.º lugar fica cinzento); escolhe **Liga + eliminatórias**. Confirma que «Eliminatória dupla» já não existe.
2. Desempates: adiciona, sobe/desce, remove; guarda e reabre: a ordem mantém-se. Sem nenhum critério dá erro.
3. Datas de inscrição no passado: erro junto ao campo.
4. Cria 3 rascunhos; o 4.º dá o erro do limite. Apaga um e já deixa criar. Como admin, Definições → muda o limite para 5 (pedido, outro admin aprova) e confirma que deixa criar mais.

### O que pode partir
- Torneios com formato «dupla eliminação» (só o demo) passam a eliminatória simples.
- O motor de jogos/classificação para «Liga + eliminatórias» ainda não existe (jogos só na fase 16): por agora só escolhe-se o formato.
- O limite conta também rascunhos esquecidos: o gestor tem de os apagar ou o admin subir o limite.

### Que log colar
`make test-integration` (esperado 312 = 308 + 3 + 1) e `make web-test` (51). Se tiveres Flutter: `flutter analyze` e `flutter test`.

---

## 2026-11-24 — Passo 13b: rascunhos de torneio (gestor)

Estado: ⚠️ servidor **não compilado nem executado** por mim (sem .NET); painel: tsc, lint e 49 testes web passam. A 13a-4 ficou fechada (301/301, 46 web).

### Decidido contigo
- Âmbito: rascunho + regras numeradas; a **imagem fica para um passo próprio**; **publicar fica para a 13c**.
- A localidade (nome, morada, distrito, concelho) vem do **Local** escolhido.
- Regras editadas como lista no painel e gravadas em `rules_text`; comissão copiada das Definições (só o admin a altera, na 13c); o gestor edita os rascunhos do seu clube e o admin só os lê.

### O que mudou
- **Migração 033:** `tournaments.commission_percent` e `created_by`.
- **API (`TournamentDraftEndpoints.cs`):** `GET /api/v1/staff/tournament-drafts` (gestor: os do seu clube; admin: todos, `?clubId=`), `GET …/{id}`, `POST`, `PUT …/{id}`, `DELETE …/{id}` (só gestor). Só se mexe em estado `draft` (senão 409 `tournament_not_draft`); outro clube = 404; clube suspenso = só leitura. O local tem de ser ativo e do clube. Validações por campo (nome, modalidade, formato, género, desempates, idades 13–99, vagas 2–128, jogadores 1–40, preço 0–1000 €, fim ≥ início, inscrições a fechar até ao dia de início, abertura antes do fecho, regras até 50 de 3–500 caracteres). Auditoria `tournament.draft_created/updated/deleted`. Os rascunhos continuam escondidos dos jogadores e da lista de Torneios do admin.
- **Painel:** menu **Torneios** do gestor (página de rascunhos com formulário completo e editor de regras: adicionar, subir, descer, remover); o admin vê «Ver rascunhos dos clubes» na página Torneios (só leitura, com o clube).
- **Testes:** +7 no servidor (`TournamentDraftHttpTests`), +3 no painel.

### Como testar à mão
1. Como gestor (com pelo menos um local), menu **Torneios** → Novo rascunho: preenche tudo, adiciona 2–3 regras, troca a ordem e guarda. Edita-o, muda o local e confirma.
2. Tenta datas inválidas (fim antes do início; inscrições a fechar depois do início): erros junto ao campo.
3. Apaga um rascunho (pede confirmação). Como admin, **Torneios → Ver rascunhos dos clubes**: vês só leitura. Os rascunhos não aparecem na app dos jogadores nem na lista de Torneios do admin.
4. Auditoria: `tournament.draft_created/updated/deleted`.

### O que pode partir
- Rascunhos antes da 13c não têm como ser publicados (por desenho).
- Se o texto antigo de `rules_text` não estiver numerado, ao editar as regras ficam numeradas uma por linha.
- Rascunho sem Locais ativos: o botão «Novo rascunho» fica desativado com um aviso.

### Que log colar
`make test-integration` (esperado 308 = 301 + 7) e `make web-test` (49).

---

## 2026-11-24 — Passo 13a-4: local arquivado pelo admin só volta por pedido do gestor

Estado: ⚠️ servidor **não compilado nem executado** (não há .NET onde trabalho). ✅ painel: tsc, lint e 46 testes web passam. A 13a-3 ficou fechada (294/294, 43 web).

### Decidido contigo
- Só os locais **arquivados por um administrador** exigem pedido; o que o gestor arquivou ele recupera sozinho.
- O gestor é avisado por **email** e no ecrã (local «arquivado pelo administrador», motivo, estado do pedido); também recebe email quando o pedido é aceite ou rejeitado.
- **Um admin** decide, sem reautenticação, pelo motor de pedidos existente (aparece em «Pedidos», expira em 24 h, leva o motivo do gestor).

### O que mudou
- **Migração 032:** `venues.archived_by_role/archived_by/archive_reason`; `staff_requests.target_venue_id` (o CHECK de «um só alvo» e o índice de pedido aberto únicos passam a contar o local).
- **Motor de pedidos:** novo tipo `venue_restore`. Primeiro pedido **aberto por um gestor** (`ManagerRequest` na ação): decide 1 admin, sem reautenticação; o gestor só pede para o seu clube (outro = 404); admin não o abre (403 `request_wrong_role`). Aprovar ou rejeitar envia email ao gestor.
- **Locais (`VenueEndpoints.cs`):** arquivar pelo admin guarda quem/porquê e envia email aos gestores ativos do clube; `POST /api/v1/staff/venues/{id}/restore` do gestor num local arquivado pelo admin → 409 `venue_restore_needs_request`; novo `POST /api/v1/staff/venues/{id}/restore-request` (motivo); a lista do gestor traz sempre os arquivados pelo admin, com `archivedByAdmin`, `archiveReason` e `restoreRequest` (estado, nota; `expired` calculado). Se o nome já estiver ocupado ao aprovar, o pedido fecha sem efeito (`request_no_longer_valid`) e o local fica arquivado. Auditoria `venue.restored` com o admin como autor e o motivo do gestor.
- **Painel:** nos Locais do gestor, botão **Pedir recuperação** (com motivo) em vez de Recuperar, motivo do admin e estado do pedido; em Pedidos, cartão «Recuperar um local arquivado».
- **Testes:** +7 no servidor (`VenueHttpTests`), +3 no painel.

### Como testar à mão
1. Como gestor cria um local. Como admin, em Clubes → Locais, arquiva-o com motivo. O gestor recebe o email (ver o log da API / MailHog) e em Locais vê «arquivado pelo administrador» e o motivo; «Recuperar» foi substituído por «Pedir recuperação».
2. Pede a recuperação com um motivo; o botão fica desativado. Como admin, em Pedidos aparece «Recuperar um local arquivado»: **Aprovar** (sem pedir MFA) e o local volta; o gestor recebe email. Repete e **Rejeita** com nota: o gestor vê a nota e pode pedir de novo.
3. Em Auditoria: `venue.archived` (admin, com motivo) e `venue.restored` (admin, motivo do gestor).

### O que pode partir
- Locais arquivados antes desta migração ficam sem «quem arquivou»: contam como arquivados pelo gestor (recuperam-se sem pedido).
- Se o gestor perder o email, continua a ver tudo no ecrã Locais.
- Se um pedido expirar, o gestor tem de pedir de novo (não há aviso por email da expiração).

### Que log colar
`make test-integration` (esperado 301 = 294 + 7) e `make web-test` (46). Se falhar, o primeiro erro de cada teste.

---

## 2026-11-24 — Passo 13a-3: admin gere os locais + filtros em Clubes e Torneios

Estado: ⚠️ servidor **não compilado nem executado** (não há .NET onde trabalho). ✅ painel: tsc, lint e 43 testes web passam. A 13a-2 ficou fechada (292/292).

### Decidido contigo
- O admin vê e edita os locais de qualquer clube, **com motivo obrigatório** (auditado; um admin chega, sem pedido de dois), antes da 13b.
- Filtros cumulativos nas páginas Torneios e Clubes (estado, concelho, distrito…). Este era o filtro dos Torneios que estava só planeado desde a 12c.

### O que mudou
- **Servidor** (`VenueEndpoints.cs`): rotas do admin `POST /api/v1/staff/clubs/{clubId}/venues`, `PUT .../venues/{id}`, `POST .../venues/{id}/archive` e `/restore`; o motivo (3 a 1000 caracteres) é obrigatório (`400` com `errors.reason`); local de outro clube ou clube inexistente = 404; o gestor continua só com as rotas do seu clube (nas do admin dá 403). A auditoria `venue.*` guarda o motivo e o clube. A lista de torneios do admin passa a trazer distrito e concelho.
- **Painel:** em Clubes cada cartão tem o atalho **Locais** (`/clubes/:id/locais`): a mesma página do gestor, com o campo **Motivo** obrigatório. **Filtros** (componente comum): botões ligáveis (vários ao mesmo tempo; nenhum = todos), distrito/concelho, pesquisa por texto sem acentos, contador «X de Y» e «Limpar filtros». Torneios: Estado (Inscrições abertas/fechadas, A decorrer, Terminado, Cancelado, **Suspensos**). Os estados somam-se (OU) e «Suspensos» apanha os suspensos de qualquer estado; os outros filtros restringem (E). Clubes: Estado (Ativos/Suspensos), Gestor (Com gestor / Convite pendente / Sem gestor nem convite), distrito, concelho, nome.
- **Testes:** +2 no servidor (`VenueHttpTests`), +5 no painel (total 43).

### Como testar à mão
1. `make up`. Como admin, em **Clubes** abre **Locais** de um clube: cria um local (sem motivo o botão fica desativado), edita, arquiva e recupera. Em **Auditoria** aparecem `venue.*` com o motivo e o autor admin; o gestor desse clube vê as alterações.
2. Em **Torneios**: liga «Inscrições abertas» e «Suspensos» ao mesmo tempo, depois escolhe um distrito e um concelho; o contador mostra «X de Y» e «Limpar filtros» repõe tudo. Em **Clubes**: experimenta Suspensos, «Sem gestor nem convite» e o distrito.

### O que pode partir
- Torneios antigos sem distrito/concelho (os seeds antigos) só aparecem se não filtrares por local.
- Os filtros ficam no painel: se um dia houver milhares de torneios, passam para o servidor.

### Que log colar
`make test-integration` (esperado 294 = 292 + 2) e `make web-test` (43). Se falhar, o primeiro erro de cada teste.

---

## 2026-11-24 — Correção 13a-2: lista de distritos vazia no ecrã Locais

Estado: ⚠️ servidor não compilado nem executado; painel: tsc, lint e 38 testes passam.

- **Causa:** o ecrã Locais pedia os distritos a `/api/v1/geo/districts`, que exige o login de **jogador** (política por defeito do servidor). Com a sessão de staff dava 401 e a lista ficava vazia, e o erro era engolido. Os testes não viram isto porque simulam a resposta.
- **Correção:** nova rota `GET /api/v1/staff/geo/districts` (mesma lista, com a sessão de staff); o painel usa-a e passa a **mostrar o erro** se a lista falhar. +1 teste no servidor (esperado 292).
- **Testar:** `make test-integration` (292) e, no painel como gestor, **Locais → Novo local**: o distrito mostra os 18 distritos e o concelho os do distrito escolhido.

---

## 2026-11-24 — Passo 13a-2: locais de jogo e menu do gestor

Estado: ⚠️ servidor **não compilado nem executado** (não há .NET onde trabalho). ✅ painel: tsc, lint e 38 testes web passam. A 13a-1 ficou fechada (286/286).

### Decidido
- Locais por clube, com API do gestor e ecrã simples; menu próprio do gestor (Início, Locais, Segurança). Detalhes que escolhi (diz se queres mudar): campos nome, morada, distrito/concelho (validados pela lista oficial), latitude/longitude opcionais (juntas ou nenhuma); nomes únicos por clube sem distinguir maiúsculas; **não há apagar**, só arquivar/recuperar; o admin só lê (`?clubId=`); o árbitro não vê; clube suspenso ⇒ gestor só lê.

### O que mudou
- **Migração 031:** tabela `venues` (FK `RESTRICT`, índice único do nome por clube entre os ativos, coordenadas validadas) e `tournaments.default_venue_id` (ainda sem uso: a 13b escolhe-o ao criar torneios).
- **Servidor** (`Modules/Staff/VenueEndpoints.cs`): `GET /api/v1/staff/venues` (`?includeArchived=true`; admin com `?clubId=`), `POST /venues`, `PUT /venues/{id}`, `POST /venues/{id}/archive`, `POST /venues/{id}/restore`. Auditoria: `venue.created`, `venue.updated`, `venue.archived`, `venue.restored`. Locais de outro clube dão 404.
- **Painel:** página **Locais** (só gestor; lista, criar, editar, arquivar/recuperar, «mostrar arquivados»; concelho depende do distrito) e item «Locais» no menu do gestor.
- **Testes:** 5 novos no servidor (`VenueHttpTests`), 4 novos no painel (total 38).

### Como testar à mão
1. `make up`. Cria um clube com gestor (como admin, em Clubes), aceita o convite e entra como gestor: o menu mostra **Início · Locais · Segurança**.
2. Em **Locais**: cria um local (escolhe distrito e depois concelho), edita-o, arquiva-o (some da lista), marca «Mostrar arquivados» e recupera-o. Tenta o mesmo nome duas vezes (recusa).
3. Como admin, suspende esse clube (2 admins): o gestor continua a ver os locais mas os botões ficam desativados. Em **Auditoria** aparecem os `venue.*`.

### O que pode partir
- A migração 031 só acrescenta (tabela nova e uma coluna); nada existente muda.
- O filtro geral de «clube suspenso» tem de bloquear mesmo estas escritas novas (há teste).

### Que log colar
`make test-integration` (esperado 291 = 286 + 5) e `make web-test` (38). Se falhar, o primeiro erro de cada teste.

---

## 2026-11-23 — Passo 13a-1: torneios ligados a clubes e cascata da suspensão

Estado: ⚠️ escrito, **não compilado nem executado** (não há .NET onde trabalho). A 12d-2 ficou fechada com 284/284.

### Decidido contigo
- Os torneios atuais e de demonstração ficam no clube **«GameHall (demo)»**, criado pela migração. `club_id` passa a obrigatório.
- A cascata «clube suspenso ⇒ torneios suspensos» entra já. Locais de jogo e menu do gestor ficam para a 13a-2.

### O que mudou
- **Migração 030:** cria o clube «GameHall (demo)» (id fixo `…de30`), `tournaments.club_id` (FK `RESTRICT`, índice), liga todos os torneios existentes a ele e passa a obrigatório; `organizer_name` deixa de ser obrigatório (já não é lido).
- **Servidor:** `organizerName` na app do jogador e no painel vem do nome do clube. `ClubSuspendAction` suspende os torneios do clube (motivo «Clube suspenso: …»), usando a mesma lógica da suspensão de um torneio (agora em `TournamentSuspender`: liberta reservas por pagar, avisa os jogadores, regista `tournament.suspended` com o clube). `club.suspended` guarda quantos torneios suspendeu. Reativar o clube **não** retoma os torneios.
- **Seeds:** `demo_tournaments.sql` e `demo_voting.sql` ligam os torneios de demonstração ao clube demo. Nota: o nome do organizador mostrado passa a ser «GameHall (demo)».
- **Testes:** `Seed.TournamentAsync` aceita `club:`; 2 testes novos em `StaffSuspensionHttpTests` (cascata; torneio↔clube e organizador).

### Como testar à mão
1. `make up`, depois os seeds demo (`make seed`). Na app e no painel os torneios aparecem com «GameHall (demo)» como organizador.
2. No painel (Clubes) suspende o clube «GameHall (demo)» com 2 admins: em Torneios ficam todos os que estavam abertos/a decorrer suspensos com o motivo «Clube suspenso: …»; na app aparece «Suspenso» e chega o aviso. Em Auditoria há `club.suspended` e vários `tournament.suspended`.
3. Reativa o clube: os torneios continuam suspensos; retoma-os um a um em Torneios.

### O que pode partir
- A migração falha se houver `INSERT INTO tournaments` sem `club_id` fora do repositório (scripts próprios): têm de passar o clube.
- A cascata corre dentro da aprovação do pedido: um clube com muitos torneios demora mais (um por um, com avisos).

### Que log colar
`make test-integration` (esperado 286 = 284 + 2). Se falhar, o primeiro erro de cada teste.

---

## 2026-11-23 — Passo 12d-2: Definições da plataforma

Estado: ⚠️ **servidor escrito mas não compilado nem executado** (não há .NET onde trabalho). ✅ painel: tsc, lint e 34 testes web passam. A 12d-1 ficou fechada com 277/277.

### Decidido contigo
- Só 3 definições novas: campos bloqueados, janela de correção do gestor (48 h) e comissão por defeito (15 %, de 0 a 100 %, por decisão tua de 2026-11-23; na prática 10–20 %).
- Um único pedido de dois admins com várias alterações; campos bloqueados por caixas de marcar (lista fixa de 10 campos).
- O filtro cumulativo de estados dos Torneios fica para depois.

### O que mudou
- **Migração 029:** valores por defeito em `platform_settings` (`locked_fields`, `correction_window_manager_hours`, `default_commission_percent`); `staff_requests` aceita o tipo `settings_change` sem alvo; só um pedido de definições aberto de cada vez.
- **Servidor:** `Modules/Staff/PlatformConfig.cs` (leitura/validação, `SettingsChangeAction`, `GET /api/v1/staff/settings`); `RequestKinds.SettingsChange`, `TargetTypes.Platform`; o pedido leva `settings` (`lockedFields`, `correctionWindowManagerHours`, `defaultCommissionPercent`; o que vier a null não muda). Ao aprovar, só se gravam valores que realmente mudam; a auditoria `settings.changed` guarda antes e depois.
- **Painel:** página **Definições** (menu do admin) e, em Pedidos, o cartão mostra as alterações pedidas.
- **Testes novos:** 7 no servidor (`PlatformSettingsHttpTests`), 3 no painel.

### Como testar à mão
1. `make up`; entra como admin (precisas de 2 admins ativos) e abre **Definições**.
2. Muda a comissão para 12 %, desmarca «Preço», escreve um motivo e carrega **Pedir alteração**. Os valores não mudam.
3. Entra com o 2.º admin, vai a **Pedidos**: vês as alterações pedidas. Aprova (confirma a identidade).
4. Em **Definições** os novos valores aparecem; em **Auditoria** há `settings.changed` com antes/depois.
5. Tenta -1 % ou 101 % (recusa), e abrir 2 pedidos seguidos (o botão fica desativado).

### O que pode partir
- A migração 029 troca a constraint `ck_staff_requests_one_target` e o índice `ux_staff_requests_open` (os pedidos de contas, clubes e torneios devem continuar iguais: os testes da 12a–12c cobrem).
- O pedido «sem alvo» é novo no motor (`StaffTarget.PlatformTarget`).

### Que log colar
`make test-integration` (esperado 284 = 277 + 7), `make web-test` (34) e, se algo falhar, o primeiro erro de cada teste.

---

## 2026-11-23 — Correção 12d-1: rota da auditoria duplicada

Estado: ⚠️ escrito mas **não compilado nem executado**.

- **Causa:** `GET /api/v1/staff/audit` estava registado duas vezes: a rota antiga (fase 10d, `StaffDataEndpoints.cs`) e a nova (`AuditViewEndpoints.cs`). O ASP.NET não escolhe e lança `AmbiguousMatchException` (500). Daí a exceção no painel e os 5 testes a falhar.
- **Correção:** removida a rota antiga. A nova aceita agora também `clubId`, `before` (sinónimo de `beforeId`) e devolve `next` além de `nextBefore`, por isso o teste antigo `Only_admins_read_the_audit_and_it_can_be_filtered_by_club_and_paged` continua válido.
- **Testar:** `make test-integration` (esperado: tudo verde, 277 testes) e abrir a página Auditoria no painel.
- **Pode partir:** o limite máximo passou de 100 para 200 (só a nova). `StaffAudit.ListAsync` ficou sem uso (inofensivo).
- **Se falhar:** cola a lista de testes falhados e o primeiro erro.

---

## 2026-11-22 — Passo 12d-1: ver a auditoria

Estado: ⚠️ **servidor escrito mas não compilado nem executado** (não há .NET onde trabalho). ✅ painel: tsc, lint e 31 testes web passam. A 12c ficou fechada com 271/271.

### Decidido contigo
- 12d em dois passos; as Definições (12d-2) alteram-se por pedido de dois admins, com janela de 48 h e taxa de 15 % por defeito.
- Auditoria com filtros, exportar CSV e atalhos por conta/torneio/clube.

### O quê
- `GET /api/v1/staff/audit` (admin): filtros cumulativos `action`, `actor` (parte do email, sem distinguir maiúsculas), `targetType`, `targetId`, `from`, `to` (exclusivo); mais recente primeiro; paginação por cursor (`beforeId` / `nextBefore`, 50 por página, máx. 200). `GET /audit/actions` (lista de ações para o filtro) e `GET /audit/export` (CSV até 5000 linhas; células protegidas contra «injeção de fórmulas» do Excel; a exportação fica registada como `audit.exported`).
- Painel: página **Auditoria** (menu do admin) com filtros, antes/depois expansíveis, «Carregar mais», «Limpar» e «Exportar CSV»; «Ver auditoria» nos cartões de Clubes e de Torneios (abre já filtrado).
- Sem migração nova: só lê `staff_audit_log`.
- Ainda **sem** atalho por conta de gestor/admin (não há página de contas); fica para quando existir.

### Como testar
1. `make test-integration` (esperado: 271 + 6 novos em `AuditViewHttpTests`), `make web-lint`, `make web-test` (esperado 31), `make web-build`.
2. À mão: abre **Auditoria** e vê as ações que já fizeste (suspensões, cancelamentos); filtra por ação, por parte do teu email e por datas; carrega mais; exporta o CSV e abre-o numa folha de cálculo; volta a abrir a Auditoria e confirma a linha `audit.exported`. Em **Torneios** e **Clubes**, o link «Ver auditoria» abre a página já filtrada.

### O que pode partir
- Compilação do servidor (ficheiro novo `AuditViewEndpoints.cs`), a pesquisa por email (`ILIKE`) e a leitura dos campos JSON (antes/depois).

### Log a colar
- `make test-integration` e `make web-*`.

---

## 2026-11-22 — Correção 12c-3: o reembolso é o valor realmente pago

- Problema (apanhado por ti): equipa de 9 a dividir 60 € pagou 9 × 6,67 = 60,03 €, mas o reembolso registava 60,00 €. Agora o valor é o que foi pago de facto: pagamento dividido = parte arredondada × jogadores que pagaram; «o líder paga tudo» = o valor que o líder pagou. Os cêntimos de arredondamento fazem parte.
- Teste novo com 9 jogadores (6003 cêntimos) e outro com o líder a pagar tudo (6000). Para a fase dos pagamentos fica a regra: o reembolso nunca pode ser inferior nem superior ao cobrado.
- Como testar: `make test-integration` (esperado 270 + 1); à mão, repete o teu cenário: o reembolso deve mostrar 60,03 €.

---

## 2026-11-22 — Passo 12c-3: cancelar torneio e reembolsos por fazer

Estado: ⚠️ **servidor e app escritos mas não compilados nem executados** (não há .NET nem Flutter onde trabalho). ✅ painel: tsc, lint e 28 testes web passam.

### Decidido contigo
- Só **cancelar torneio** (sem «líder escolhe continuar» por agora); reembolsos numa **tabela própria**; o formulário «Novo pedido» deixa de oferecer suspender/retomar (pediam um email que não faz sentido).

### O quê
- **Migração 028** `refunds_due` (equipa, valor, motivo, `pending`/`done`; um por equipa e torneio). Não mexe em dinheiro.
- **Pedido `tournament_cancel`** (dois admins, reautenticação): torneio com inscrições abertas/fechadas ou a decorrer, também se suspenso. Passa a `cancelled`, limpa a suspensão, devolve reservas por pagar à formação e regista um reembolso por equipa com pagamentos (equipa: o valor realmente pago (parte arredondada × quem pagou, ou o que o líder pagou); equipas demo nunca).
- Aviso `tournament_cancelled` (app, push, email) aos jogadores com equipa.
- `GET /api/v1/staff/refunds` (admin) e página **Reembolsos** no painel (só consulta, com total por fazer); botão **Cancelar torneio** em Torneios.
- **Novo pedido:** só mostra repor MFA, desativar admin e transferir gestor, com uma nota a dizer onde se suspende/retoma/cancela.
- App Flutter: estado «Cancelado» e o novo tipo de notificação.

### Como testar
1. `make test-integration` (esperado 267 + 3 novos) e `make web-lint`, `make web-test` (esperado 28), `make web-build`; `flutter analyze` e `flutter test`.
2. À mão (2 admins): em **Torneios**, Cancelar torneio (motivo) → aprovar em **Pedidos** → o torneio passa a «Cancelado»; **Reembolsos** mostra as equipas pagas; a app mostra «Cancelado» e a notificação.

### O que pode partir
- Compilação do servidor (ação nova e endpoint), a migração 028 e a contagem do valor a devolver (mede-se com `share_cents`: se o pagamento for «o líder paga tudo» o valor pode diferir; confirma com um caso real).

### Log a colar
- `make test-integration`, `make web-*`, `flutter analyze` e `flutter test`.

---

## 2026-11-22 — Passo 12c-2: a app do jogador e os avisos de suspensão

Estado: ⚠️ **servidor e app escritos mas não compilados nem executados** (não há .NET nem Flutter onde trabalho).

### Decidido contigo
- Torneio suspenso continua **visível** na app com etiqueta «Suspenso» (sem criar equipa nem pedir para entrar).
- Avisos (app + push + email) aos **jogadores com equipa** no torneio (equipas demo nunca avisam).
- O **motivo** escrito pelos admins é mostrado aos jogadores.

### O quê
- API do jogador: o torneio passa a trazer `suspended` e `suspensionReason` (o `status` continua o estado real). Erros novos: `tournament_suspended` (em vez de «inscrições fechadas») ao criar equipa, entrar, fechar equipa, etc.
- Notificações novas `tournament_suspended` e `tournament_resumed` (push e email), gravadas na mesma transação do pedido aprovado. O email usa o texto da app.
- App Flutter: etiqueta vermelha «Suspenso» na lista e no detalhe, aviso com o motivo, sem texto de inscrições nem botões de criar equipa; mensagens para `tournament_suspended`; os dois tipos novos são reconhecidos na central de notificações.
- Seeds: os dois torneios suspensos já mostram o motivo «Suspenso para demonstração».
- Docs: `NOTIFICACOES.md` e `PLANO_DE_FASES.md` (inclui o plano do filtro cumulativo de Torneios).

### Como testar
1. `make test-integration` (esperado 265 + 3 novos) e, se usares, os testes unitários `GameHall.Api.Tests`.
2. `flutter analyze` e `flutter test` na pasta `mobile`.
3. À mão: `make seed`; na app, abre «Taça Inverno Sub-17 (suspensa)»: etiqueta «Suspenso», aviso com motivo, sem «Criar equipa». No painel, suspende e retoma um torneio onde a tua conta tem equipa: aparecem 2 notificações na app (e emails no MailHog em ~15 s).

### O que pode partir
- Compilação do servidor (muitos `return` mudaram para `TeamErrors.NotOpen`), o teste que fixa as listas de push/email, e a app (`flutter analyze`).

### Log a colar
- Saída de `make test-integration`, `flutter analyze` e `flutter test`.

---

## 2026-11-22 — Seeds com torneios suspensos

- `backend/seed/demo_tournaments.sql`: dois torneios demo suspensos (`Taça Inverno Sub-17 (suspensa)`, inscrições abertas; `Liga Fut9 Centro (suspensa)`, a decorrer). Precisam de um admin ativo (`make admin-create`).
- As datas dos seeds são relativas ao dia em que corres `make seed`: corre-o outra vez para refrescar datas e estados.
- A app do jogador só mostra «suspenso» na 12c-2 (hoje mostra o estado real).

---

## 2026-11-22 — Passo 12c-1: suspender e retomar clubes e torneios (servidor + ecrãs)

Estado: ✅ validado por ti (265/265 no servidor, 25 testes web, suspensão/retoma testadas à mão nos ecrãs do painel).

### O quê
- **Migração 027**: `tournaments.suspended_at/suspended_by/suspension_reason` (tudo-ou-nada; só em estados abertos, fechados, a decorrer ou cancelado; o CHECK de `status` não muda); `clubs.suspension_reason`; os pedidos passam a ter alvo clube ou torneio (`target_club_id`, `target_tournament_id`, exatamente um alvo) e o índice «um pedido aberto por tipo e alvo» é refeito.
- **Quatro tipos de pedido** (sempre dois admins, aprovação com reautenticação): `club_suspend`, `club_reactivate`, `tournament_suspend`, `tournament_resume`.
- **Suspender torneio**: marca `suspended_at`; as reservas por pagar voltam à formação (nada foi cobrado); equipas confirmadas ficam. **Retomar**: se as inscrições estão abertas e o prazo já passou (ou acaba em menos de 1 h), o pedido tem de trazer um novo prazo (senão o trabalho de fecho de inscrições apagava equipas).
- **Regra central**: `EffectiveStatus` («suspended» quando há `suspended_at`) usado em todas as decisões do `TeamService`; as listas de convites e pedidos de entrada ignoram torneios suspensos; os trabalhos em segundo plano (reservas, fecho de inscrições, ciclo do torneio, início de jogos) ignoram-nos.
- `GET /api/v1/staff/tournaments` (admin).
- **Ecrãs**: página **Torneios** (Suspender/Retomar torneio com motivo e, ao retomar, novo prazo); botões **Suspender/Reativar clube** em Clubes; **Pedidos** mostra o clube/torneio e o novo prazo.
- Ainda **não** há cascata clube → torneios (os torneios só ganham `club_id` na 13a). Os jogadores ainda veem o estado real e nenhuma notificação (12c-2). Cancelar com reembolso vem na 12c-3.

### Como testar
1. `make test-integration` (esperado: 251 + os novos: `StaffSuspensionHttpTests`, `SuspensionDbTests`, `SuspensionRulesTests`). Se algo não compilar, cola o erro.
2. `make web-lint`, `make web-test` (esperado 25), `make web-build`.
3. À mão (com um 2.º admin): **Torneios** → Suspender torneio (motivo) → na outra janela, **Pedidos → Aprovar** → o torneio aparece «Suspenso»; **Retomar torneio** (com novo prazo se já passou) → aprovar. Igual em **Clubes** (Suspender/Reativar clube).

### O que pode partir
- Tudo o que toca no `TeamService` (muitas mudanças de `TournamentStatus` para `EffectiveStatus`), nos trabalhos em segundo plano e na migração 027 (como o servidor não foi compilado, é a primeira coisa a ver).

### Log a colar
- Saída de `make test-integration` (erros de compilação ou testes falhados) e `make web-*`.

---

## 2026-11-22 — Passo 12b (parte 2, ecrãs): menu do admin, «Clubes» e «Pedidos»

### O quê
- **Menu** (`AppShell`): Início, Clubes, Pedidos (só admin) e Segurança, com tema e «Terminar sessão». Início e Segurança passam a usá-lo. Rotas `/clubes` e `/pedidos` só para admins (um gestor é reencaminhado para o início).
- **Clubes** (`/clubes`): lista (local, contacto, gestor ativo, convite por aceitar com validade/expirado, transferência por aceitar); **Novo clube** (dados mínimos + email do gestor, erros por campo); **Reenviar convite** (com o email editável num convite normal, ou «Convidar gestor» num clube sem convite).
- **Pedidos** (`/pedidos`): separadores por estado (Por decidir, Executados, Rejeitados, Cancelados, Expirados); **Aprovar** (se a API pedir reautenticação, aparece a caixa «Confirmar identidade» e a aprovação repete-se sozinha), **Rejeitar** (com nota), **Cancelar pedido** (só o autor); **Novo pedido** (repor MFA, desativar administrador, transferir a conta de um gestor, com o email do novo titular).
- Backend: o pedido passa a devolver `newEmail` (para quem aprova ver para quem vai a conta numa transferência).
- Corrigido o aviso CS0108 do `StaffClubAdminDbTests` (duplicava o `ExecAsync` da classe base).

### Como testar
1. `make web-lint`, `make web-test` (esperado 21 testes), `make web-build`; `make test-integration` (251, o backend só mudou o DTO).
2. À mão (`make up`, `http://localhost:5173`): entra como admin → menu **Clubes** → **Novo clube** com um email teu → abre o MailHog (`http://localhost:8025`) e o link do convite numa janela anónima, aceita e configura o MFA. Volta a **Clubes**: aparece o gestor.
3. **Reenviar convite** num clube com convite pendente: chega um email novo e o link antigo deixa de funcionar.
4. Para os pedidos precisas de um segundo admin (janela anónima, ver o passo a passo da 12a): **Pedidos → Novo pedido** (por exemplo, transferir a conta do gestor para outro email) → na outra janela, **Aprovar** (pede o código TOTP) → o novo titular recebe o convite no MailHog.
5. Estados: confirma que o pedido passa a «Executados»; **Rejeitar** com nota; **Cancelar pedido** pelo autor.

### O que pode partir
- O menu mudou o cabeçalho do Início e da Segurança (o botão «Voltar» foi substituído pelo menu).
- As datas usam o fuso do teu browser (formato pt-PT).
- Ainda não há ecrã para desativar clubes nem para ver a auditoria (12c/12d).

### Que log colar
- `make web-lint`, `make web-test`, `make web-build`, e o que vires de estranho nos ecrãs (captura de ecrã ajuda).

### Ficheiros tocados
Novos: `web-admin/src/lib/admin.ts`, `components/AppShell.tsx`, `pages/ClubsPage.tsx`, `pages/RequestsPage.tsx`, `admin.test.tsx`.
Alterados: `App.tsx`, `pages/HomePage.tsx`, `pages/SecurityPage.tsx`, `StaffRequestModels.cs`, `StaffClubAdminDbTests.cs`.

---

## 2026-11-21 — Passo 12b (parte 1, backend): clubes, convite do gestor e transferência da conta

Decidido por ti: dados mínimos do clube (nome, email de contacto, distrito/concelho/freguesia); criar clube e convidar o gestor **num só passo**; transferência da conta pelo motor de pedidos (dois admins). Os ecrãs («Clubes», «Pedidos», menu do admin) vêm na **parte 2**.

### O quê
- ⚠️ Migração `026_club_admin.sql`: `clubs` ganha `contact_email`, `district`, `municipality`, `parish` (opcionais na BD, a API exige-os ao criar); `staff_invitations` ganha `for_staff_id` (convite de transferência).
- ⚠️ `POST /api/v1/staff/clubs` (admin): `{name, contactEmail, district, municipality, parish, managerEmail}` → cria o clube e o convite do gestor (72 h) na mesma transação; o email sai depois de gravado. 201 com `emailSent` (false = o email falhou, reenvia).
- ⚠️ `GET /api/v1/staff/clubs` (admin): lista com gestor ativo e/ou convite por aceitar (`expired`, `forTransfer`).
- ⚠️ `POST /api/v1/staff/clubs/{id}/resend-invitation` (admin): revoga o convite pendente e cria outro. Corpo opcional `{managerEmail}` (corrigir um email errado, ou clube ainda sem convite). Também serve para um convite de transferência que expirou.
- ⚠️ Novo tipo de pedido **`manager_transfer`** (`{kind, targetEmail (gestor atual), newEmail, reason}`), aprovado por outro admin com reautenticação. Ao aprovar: **a mesma conta** (mesmo id, clube e historial) muda para o email novo, a palavra-passe fica inutilizada, o MFA e os códigos de recuperação são apagados, as sessões terminam, e o novo titular recebe um convite (72 h) para escolher nome e palavra-passe. Sem convite aceite, ninguém entra nessa conta.
- Motor de pedidos: tipos podem ter dados extra (`payload`) e passos pós-gravação (emails). Os tipos da 12a não mudam.
- Email do convite: o link é `<primeira origem do painel>/convite?token=...` (em dev, `http://localhost:5173`).
- Auditoria: `club.created`, `staff.invited`, `staff.invitation_resent`, `staff.manager_transferred`.
- 🟡 Criar clube **não** exige reautenticação nem segundo admin (só as ações já decididas como críticas).
- 🟡 Um convite pendente já expirado não bloqueia o email: é revogado ao criar/reenviar/transferir.

### Como testar
1. `make test-integration`: os 240 anteriores + os novos (≈ 13: `StaffClubAdminDbTests`, `StaffClubAdminHttpTests`).
2. Manual (consola, como na 12a, com `window.gh`): `await gh('POST','/clubs',{name:'Clube X',contactEmail:'c@x.pt',district:'Braga',municipality:'Guimarães',parish:'Azurém',managerEmail:'gestor.novo@teste.pt'})`; vê o email no MailHog (http://localhost:8025) e abre o link `…/convite?token=…` numa janela anónima. Depois `await gh('GET','/clubs')`.
3. Transferência: `await gh('POST','/requests',{kind:'manager_transfer',targetEmail:'gestor.novo@teste.pt',newEmail:'outra.pessoa@teste.pt',reason:'Saiu do clube'})`; o outro admin reautentica e aprova; o MailHog mostra o convite para `outra.pessoa@teste.pt`.

### O que pode partir
- ⚠️ **Nada compilado aqui** (sem .NET). Pode haver erros de compilação pequenos.
- A interface das ações de pedidos mudou (`ExecuteAsync` leva `ActionHooks`); só as 3 ações do projeto a usam.
- Aceitar convites: o caminho normal não mudou; o de transferência só atualiza a conta se ainda tiver a palavra-passe inutilizada (`!`).
- Falta o ecrã: até à parte 2, só pela consola.

### Que log colar
- Resultado de `make test-integration` (últimas ~40 linhas ou erros de compilação).

### Ficheiros tocados
Novos: `026_club_admin.sql`, `StaffInvitations.cs`, `ClubAdminModels.cs`, `ClubAdminService.cs`, `ClubAdminEndpoints.cs`, `StaffClubAdminDbTests.cs`, `StaffClubAdminHttpTests.cs`.
Alterados: `StaffRequestModels.cs`, `StaffRequestActions.cs`, `StaffRequestService.cs`, `StaffModels.cs`, `StaffStore.cs`, `StaffEndpoints.cs`, `ModuleRegistration.cs`, `EmailTemplates.cs`.

---

## 2026-11-21 — Passo 12a: pedidos ao admin e aprovação por dois admins

### O quê
- ⚠️ Migração `025_staff_requests.sql`: tabela `staff_requests` (quem pede, conta alvo, motivo, estado, validade, decisor). A base de dados garante que **quem pede nunca decide**, estados coerentes e **um só pedido aberto** por tipo e conta.
- ⚠️ Módulo `Modules/Staff/StaffRequest*.cs`: motor genérico + 2 ações: `mfa_reset` (repor o MFA de uma conta) e `admin_disable` (desativar outro admin).
- Regras (decididas por ti): validade **24 h** (`platform_settings.staff_request_expiry_hours`); aprova **qualquer outro admin ativo**, com **reautenticação recente** (5 min); só se abre pedido se houver **≥ 2 admins ativos**; ao aprovar, tudo é revalidado (se quem pediu deixou de ser admin ativo ou o alvo mudou, o pedido é cancelado com `failure_code`).
- ⚠️ Rotas (só admin com MFA feito), prefixo `/api/v1/staff`: `POST /requests`, `GET /requests?status=&limit=`, `GET /requests/{id}`, `POST /requests/{id}/approve|reject|cancel`. Corpo do pedido: `{kind, targetEmail, reason}`.
- Auditoria na mesma transação: `staff.request_created/approved/rejected/cancelled/expired/invalidated`, mais `staff.mfa_reset` / `staff.disabled` com o **aprovador** como autor. Email aos outros admins quando um pedido é aberto.
- Expiração «preguiçosa»: pedidos fora de prazo são fechados ao listar/ver/abrir/aprovar (ainda não há tarefa em segundo plano).
- 🟡 Rotas de escrita usam o limite `auth` (30/min), não `sensitive` (5 por 15 min), porque era demasiado apertado para aprovações.

### Como testar à mão
1. `make test-integration`: devem passar todos os anteriores (219) e os novos (≈ 20: `StaffRequestsDbTests`, `StaffRequestHttpTests`).
2. À mão (precisas de 2 admins ativos; hoje o segundo cria-se com convite/SQL): com o admin A autenticado, `POST /api/v1/staff/requests` `{"kind":"mfa_reset","targetEmail":"...","reason":"Perdeu o telemóvel"}` → 201. O admin B recebe email.
3. Com B: `POST .../approve` sem reautenticar → 403 `reauth_required`; faz `POST /mfa/reauth` e repete → 200 `executed`. A conta alvo fica sem MFA e sem sessões.
4. A a aprovar o próprio pedido → 403 `cannot_decide_own_request`.

### O que pode partir
- ⚠️ **Nada disto foi compilado aqui** (sem .NET neste ambiente). Esperam-se, no máximo, erros de compilação pequenos; cola-mos.
- `StaffSettings` ganhou um parâmetro (`RequestExpiryHours`); se algum teste antigo construir o registo à mão, falha a compilar.
- O teste do `Every_staff_route_declares_its_policy…` deve continuar a passar (as rotas novas declaram `PolicyAdmin`).
- A salvaguarda «não ficar com menos de 2 admins» em `admin_disable` é defensiva: na prática a regra dos 2 admins ao abrir já a cobre, por isso não tem teste próprio.

### Que log colar
- Resultado de `make test-integration` (últimas ~40 linhas ou erros de compilação).

### Ficheiros tocados
Novos: `025_staff_requests.sql`, `StaffRequestModels.cs`, `StaffRequestActions.cs`, `StaffRequestService.cs`, `StaffRequestEndpoints.cs`, `StaffRequestsDbTests.cs`, `StaffRequestHttpTests.cs`.
Alterados: `StaffSettings.cs`, `StaffEndpoints.cs`, `ModuleRegistration.cs`, `EmailTemplates.cs`.

---

## 2026-11-21 — Passo 11b: ecrãs de login, MFA e conta (`web-admin/`)

**Resultado do 11a (corrido por ti):** `make web-lint`, `make web-test`, `make web-build` e `make test-integration` (219/219) OK. Escolheste o âmbito «login, MFA, convite, logout, início protegido; **sem** lista de sessões ativas» (a API ainda não a tem).

**Aditamento 2026-11-21 (pedido teu): botão de tema.** Três botões (Sistema · Claro · Escuro) no canto dos ecrãs de entrada e no cabeçalho do início e da segurança. A escolha fica guardada **neste browser** (`localStorage`, chave `gh-theme`) e aplica-se logo ao carregar; «Sistema» volta a seguir o tema do aparelho. O logótipo troca para a versão de texto branco no escuro. Ficheiros: `lib/theme.ts`, `lib/useTheme.ts`, `components/ThemeToggle.tsx` (+ teste), `index.css`, `AuthLayout.tsx`, `HomePage.tsx`, `SecurityPage.tsx`, `main.tsx`. Verificado: 14 testes, lint, build e captura (escolher Escuro, recarregar, continua escuro). **Testar à mão:** nos ecrãs do painel, carrega nos ícones (monitor / sol / lua), recarrega a página e confirma que a escolha se mantém.
**Decisão tua:** o aviso por email ao titular quando o MFA é reposto (`make staff-reset-mfa`) fica para a **fase 21**.

### O que o 11b faz
Liga o painel à API de sessões do staff (fases 10b–10e). **Só frontend; o backend não foi tocado.**

| Rota do painel | Ecrã |
|---|---|
| `/entrar` | Email + palavra-passe. Mostra a mensagem da API em caso de erro e avisos (ex.: «demasiadas tentativas») |
| `/verificar` | Sessão pendente: separadores só com os métodos que a API permite (aplicação TOTP, código por email, passkey, código de recuperação) |
| `/configurar-mfa` | Primeiro acesso: configurar TOTP (QR code + chave escrita + confirmação), adicionar passkey, ver os **códigos de recuperação uma única vez** (só se continua depois de marcar «Guardei os códigos») |
| `/convite?token=…` | Aceitar convite: mostra papel/clube/email, nome, palavra-passe (14+, repetida), erros por campo vindos da API |
| `/` | Início (placeholder): nome, papel, clube, aviso de clube suspenso, «Terminar sessão» |
| `/seguranca` | Conta já ativa: acrescentar TOTP/passkey, gerar novos códigos de recuperação |

Comportamentos importantes:
- **Guardas de rota:** sem sessão → `/entrar`; sessão pendente → `/verificar`; ativa em `/entrar` → `/`.
- **Prova recente:** se a API responde `reauth_required` (ação sensível), aparece a caixa «Confirma a tua identidade» (código ou passkey) e, depois de confirmada, a ação **repete-se sozinha**.
- **Token CSRF:** guardado de cada resposta de sessão e enviado só nos pedidos de escrita; depois de ações que mudam o cookie (ativar a sessão) o painel volta a pedir `/session` para ter o token novo.
- **5 falhas de MFA:** a API termina a sessão; o painel volta ao login com a explicação.
- **Passkeys:** o botão só aparece se o browser as suporta. O fluxo é o mesmo da página `/dev/passkeys` (que continua a existir), agora tipado em `src/lib/webauthn.ts`.

### Ficheiros (todos novos, em `web-admin/src/`, exceto `App.tsx`, `lib/api.ts`)
`App.tsx` (rotas e guardas) · `auth/` (contexto da sessão) · `lib/staff.ts` (chamadas à API e tipos) · `lib/webauthn.ts` · `lib/useMfaStatus.ts` · `components/` (`AuthLayout`, `Field`, `MfaSetup`, `ReauthBox`, `RecoveryCodes`, `ui/input|card|alert`) · `pages/` (6 ecrãs) · `test-utils.tsx` · `App.test.tsx` (9 testes) · `lib/webauthn.test.ts` (2 testes). Novas dependências: `react-router-dom`, `qrcode.react` (`npm audit`: 0 vulnerabilidades).

### Como foi verificado
- ✅ Aqui (Node 22): `tsc` sem erros, **lint sem avisos**, build, **13 testes** (2 do cliente HTTP + 9 de ecrãs + 2 de base64url; os 2 testes da página de estado da 11a foram substituídos pelos dos ecrãs), capturas de ecrã dos ecrãs em modo claro e escuro.
- Os testes usam um **servidor falso** (as respostas da API estão escritas à mão a partir do código do backend). Provam a lógica dos ecrãs, **não** a ligação à API verdadeira.
- ⚠️ **Não verificado:** a ligação real à API (cookie, CSRF, Origin), o QR code lido por uma app verdadeira e as passkeys reais no painel. É o que fazes nos passos abaixo.

### Como testar à mão (com `make up` a correr, em http://localhost:5173)
Usa o teu admin atual (já tem TOTP e passkey).
1. **Entrar:** abre http://localhost:5173 (deve ir para «Entrar»). Palavra-passe errada → mensagem vermelha «Email ou palavra-passe incorretos.».
2. **Verificação:** entra com os dados certos → «Verificação em dois passos» com separadores. Escreve o código da app → chegas ao início («Olá, …»).
3. **Passkey:** «Terminar sessão», entra de novo, separador «Passkey» → «Usar passkey» → início.
4. **Recuperação:** repete e usa um código de recuperação (gasta-o; depois gera novos no passo 6).
5. **Bloqueio:** (opcional) 5 códigos errados seguidos → volta ao login com «Demasiadas tentativas…». A conta fica bloqueada 15 min (`make staff-reset-mfa EMAIL=…` repõe).
6. **Segurança:** no início, «Segurança» → «Gerar novos códigos». Se passaram mais de 5 min desde a última prova, pede «Confirma a tua identidade»; depois mostra 10 códigos novos (só uma vez, copia-os).
7. **Primeiro acesso completo (opcional, repõe o MFA):** `make staff-reset-mfa EMAIL=…`, entra → vai sozinho para «Configurar verificação em dois passos». Lê o QR code com a app da Apple (ou usa a chave escrita), escreve o código → aparecem os códigos de recuperação.
8. **Convite:** precisas de um convite válido (ver «O que pode partir»). Abre `http://localhost:5173/convite?token=O_TOKEN`.
9. **Modo escuro:** usa o botão de tema (ícones monitor / sol / lua) e confirma que o logótipo passa a ter o texto branco; recarrega e vê se a escolha se mantém.

### O que pode partir
- **Convite:** o email com a ligação do convite só existe na fase 12b; até lá o convite tem de ser criado à mão (token em texto). Se não tiveres como, salta o passo 8: o fluxo está coberto por testes automáticos.
- **QR code com a app da Apple:** se não ler, a chave escrita por baixo funciona sempre.
- **Cookie `SameSite=Strict`:** funciona porque o Vite reencaminha `/api` (mesma origem). Se abrires o painel por outro endereço (ex.: `127.0.0.1:5173`), a API recusa o Origin.
- **Sessão expira por inatividade** (30 min): o painel ainda não avisa antes; o próximo pedido leva ao login.
- Alterar o `package.json`/dependências: `make web-install`.

### Decisões minhas (🟡 a confirmar)
1. 🟡 Sem estado global de dados (sem TanStack Query) nem biblioteca de formulários: ainda não há dados de negócio. Entram quando houver listas (fase 12).
2. 🟡 Mensagens e textos todos em português de Portugal, sem sistema de traduções.
3. 🟡 O painel **não** mostra «sessões ativas» (decidido contigo) nem «novo dispositivo» (fase 21).
4. 🟡 O ecrã de início é um placeholder; a navegação real (menu por papel) vem com os primeiros ecrãs de gestão.

### Que log colar
O que vires no browser (e a consola F12, separador Console e Network, se algo falhar), mais `docker compose logs --tail=50 api web`.

---

## 2026-11-20 — Passo 11a: projeto do painel web (`web-admin/`)

**Atualização 2026-11-21 (verificado por ti):** `make web-lint`, `make web-test` (4/4), `make web-build` e `make test-integration` (**219/219**, o OpenAPI compila) passaram. **Imagem de marca aplicada:** cor principal `#111142`; degradê subtil no fundo (claro: branco → lilás muito claro; escuro: azul `#1a1a66` → `#0a0a2b`); logótipo sem o fundo branco (`web-admin/public/logo.png`), variante com texto branco para fundos escuros (`logo-on-dark.png`) e ícone do separador (`favicon.png`). Verificado por captura de ecrã (claro e escuro). **Ainda não vi** o resultado de `make up` + http://localhost:5173 nem do `curl .../openapi/v1.json` (passos 2, 3 e 6 abaixo).

**Resultado do 10e (corrido por ti):** 219/219 e teste manual com passkey real e TOTP OK. Deste «pode avançar» e escolheste: **Tailwind + shadcn/ui**, painel **dentro do Docker** (`make up`), CI com **compilar + lint + testes**.

### O que o 11a faz
Cria o esqueleto do painel: uma página que mostra o estado da API, o cliente HTTP que o painel vai usar (cookie de sessão + token CSRF) e toda a infraestrutura (Docker, `make`, CI). **Ainda não há login nem ecrãs de negócio** (11b).

### Alterações
| Ficheiro | O que muda |
|---|---|
| `web-admin/` (novo) | React 19 + TypeScript + Vite + Tailwind 4 + componentes estilo shadcn/ui (`components.json`, `Button`), ESLint, Vitest |
| `web-admin/src/lib/api.ts` | `apiFetch`: `credentials: same-origin`, `X-CSRF-Token` só em escritas, erros como `ApiError` (status + code) |
| `web-admin/vite.config.ts` | O Vite reencaminha `/api`, `/health` e `/dev` para a API: o browser vê **uma só origem** (como em produção, atrás do Caddy), por isso o cookie `SameSite=Strict` e o cabeçalho `Origin` (`http://localhost:5173`, já permitido) funcionam **sem CORS** |
| `web-admin/Dockerfile.dev`, `docker-compose.yml` | Serviço `web` na porta 5173, código montado como volume (recarrega ao gravar), dependências num volume à parte |
| `Makefile` | `web-lint`, `web-test`, `web-build` (imagem Node descartável), `web-install`, `web-types` |
| `.github/workflows/web-admin.yml` (novo) | `npm ci` (versões exatas do lockfile), lint, compilar, testes, `npm audit` (falha com severidade alta) |
| `backend/.../GameHall.Api.csproj`, `Program.cs` | **Único toque no backend:** `Microsoft.AspNetCore.OpenApi` + `AddOpenApi()` e `MapOpenApi()` **só em Development** → `/openapi/v1.json`, para gerar os tipos do painel |
| `.gitignore` | `web-admin/node_modules`, `dist` |

### Como foi verificado
- ✅ Aqui, com Node 22: `npm ci`, **lint sem avisos**, **compilação (tsc + vite build)**, **4 testes** (2 da página, 2 do cliente HTTP) e `npm audit` com 0 vulnerabilidades.
- ⚠️ **Não verificado aqui** (não tenho Docker nem .NET neste ambiente): a imagem Docker do painel, o `docker compose up`, os alvos `make web-*`, e a compilação da alteração do backend (OpenAPI). Ver «O que pode partir».

### Como testar à mão
1. Extrai o zip por cima do projeto. `make test-integration` (esperado: **219/219**, para confirmar que o OpenAPI não partiu a API).
2. `make up` (a primeira vez demora, constrói a imagem do painel). Abre **http://localhost:5173**: deve aparecer «GameHall · Painel de gestão» e **API: disponível**.
3. Pára a API (`docker compose stop api`) e carrega em «Verificar outra vez»: deve passar a **indisponível**. Volta com `docker compose start api`.
4. Recarregamento: edita o texto em `web-admin/src/App.tsx`, grava, e a página muda sozinha.
5. `make web-lint`, `make web-test` (4 testes) e `make web-build`.
6. `curl -s http://localhost:8080/openapi/v1.json | head -c 300` deve devolver JSON (`"openapi": "3.x"`).
7. `make web-types`: cria `web-admin/src/api/schema.d.ts`. **Aviso:** as rotas do staff devolvem objetos sem tipo declarado, por isso os tipos gerados ainda são pouco precisos; o 11b acrescenta `.Produces<...>()` às rotas que o painel usa.
8. A página `/dev/passkeys` continua a funcionar em http://localhost:8080 **e** em http://localhost:5173/dev/passkeys.

### O que pode partir
- **A compilação do backend** com o pacote OpenAPI (3 linhas). Se der erro, cola-o: tiro essas linhas e o painel continua a funcionar (só ficam por gerar os tipos).
- **Build da imagem do painel** (`npm ci` dentro do Docker, precisa de rede). Cola o erro.
- **Porta 5173 ocupada** na tua máquina.
- No Windows sem WSL o `make` não existe (o `scripts/dev.ps1` ainda **não** tem os comandos do painel; usas WSL, por isso não os fiz).
- Se alterares o `package.json`, corre `make web-install`, senão o volume das dependências fica desatualizado.

### Decisões minhas (🟡 a confirmar)
1. 🟡 **TypeScript fixado em 5.9** (`~5.9.3`): o npm instalaria o 7.0, que o ESLint (typescript-eslint) e o gerador de tipos ainda não suportam.
2. 🟡 **Sem router nem estado global ainda:** entram no 11b, com os primeiros ecrãs reais.
3. ✅ Identidade visual aplicada (ver atualização acima). O botão principal é `#111142` em modo claro e branco em modo escuro (para ter contraste).

### Que log colar
O resultado de `make test-integration`, do `make up` (se a imagem falhar) e do que vires em http://localhost:5173.

---

## 2026-11-20 — Passo 10e: passkeys (WebAuthn) dos admins

**Resultado do 10d (corrido por ti):** `make test-integration` → **Passed 202/202** e verificação manual OK. O 10e: a API **compilou** com a Fido2NetLib na tua máquina; o projeto de testes falhou com CS0123 em `StaffPasskeyHttpTests.cs` (linha 39, `Select(Base64Url.EncodeToString)` como method group). Corrigido com lambda. Aviso NU1902 (`System.Formats.Cbor` 9.0.0, severidade moderada, dependência transitiva da Fido2): não bloqueia; fica registado como aviso conhecido, a rever na fase 21 (revisão de segurança). 1.ª corrida dos testes: 78 falhas (141/219), todas com a mesma causa: `IFido2` da biblioteca é *scoped* e `IWebAuthn`/`StaffPasskeyService` estavam registados como *singleton* (a aplicação nem arrancava). Corrigido: ambos passam a *scoped* em `ModuleRegistration.cs` (só os endpoints os usam, por pedido). Sem impacto na segurança. **Resultado final:** `make test-integration` → **Passed 219/219**; teste manual com passkey real e TOTP OK (login só com passkey, login só com TOTP, regra dos 2 métodos com `N=2` e dois métodos registados). Notas: autenticadores de plataforma/sincronizados devolvem contador 0 (aceite, sem proteção por contador); a tabela `staff_webauthn_challenges` não apaga linhas antigas (limpeza periódica na fase 21); aviso NU1902 por rever na fase 21.

### O que o 10e faz
Admins (e, opcionalmente, gestores) passam a poder registar e usar **passkeys** (chave de segurança, Windows Hello, telemóvel...). Fica pronta a regra «admin precisa de 2 métodos (passkey + TOTP)», **desligada por defeito** (como combinaste: opção 1).

### Limites do ambiente (⚠️ lê)
- A **Fido2NetLib** não está disponível aqui (sem NuGet): **não consegui compilá-la nem corrê-la**. Escrevi a ligação de memória da API da versão 4 (`Fido2` e `Fido2.AspNet` 4.0.*). Todo o código que a usa está **isolado num único ficheiro** (`Fido2WebAuthn.cs`) atrás de uma interface (`IWebAuthn`): se o `dotnet build` der erro, será aí (e em `ModuleRegistration.cs`, no `AddFido2`), e é um ajuste pequeno: cola-me o erro.
- ✅ Verificado aqui: migração `024` e `backend/tests/sql/024_staff_passkeys_checks.sql` em PostgreSQL 16; o resto do C# compila contra o ASP.NET sem erros.
- Os testes automáticos usam um **autenticador de mentira** (`FakeWebAuthn`) no lugar da biblioteca: provam todas as **regras** à volta das passkeys, não a criptografia. **A criptografia real (atestação, assinatura, origem, RP ID, contador) só se prova com um autenticador a sério**: por isso criei a página de teste `/dev/passkeys` (só em Development), ver «Como testar à mão».

### Alterações
| Onde | O quê |
|---|---|
| `Migrations/024_staff_passkeys.sql` ✅ | Passkeys em `staff_mfa_methods` (`credential_id`, `public_key`, `sign_count`, `aaguid`); `credential_id` único na plataforma; tabela `staff_webauthn_challenges` (desafio ligado à sessão, uso único, 5 min) |
| `Modules/Staff/WebAuthn.cs`, `Fido2WebAuthn.cs` (novos) | Interface `IWebAuthn` e a implementação com a Fido2NetLib: verificação do utilizador **obrigatória**, sem atestação, só ES256/RS256 |
| `Modules/Staff/StaffPasskeyService.cs` (novo) | Regras: quem pode registar, desafio, contador, falhas, ativação da sessão |
| `StaffMfaEndpoints.cs` | Rotas `POST /api/v1/staff/mfa/passkey/register/options`, `.../register/finish`, `.../passkey/options`, `.../passkey/verify` |
| `StaffMfaService.cs`, `StaffMfaStore.cs`, `StaffModels.cs` | A regra dos métodos conta **tipos distintos** (TOTP e passkey; duas passkeys = 1 tipo); acrescentar um método exige prova recente (ver abaixo); estado MFA mostra `passkeyEnrolled`/`passkeyCount` |
| `Options.cs`, `appsettings*.json`, `ModuleRegistration.cs`, `GameHall.Api.csproj`, `Program.cs` | Configuração `Staff:Passkeys` (RP ID, nome, origens, máx. 5 por conta). **Produção: RP ID = `gestao.gamehall.pt`** e a API **recusa arrancar em produção com `localhost`**. Dev: `localhost`, passkeys descartáveis |
| `Modules/Staff/DevPasskeyPage.cs` (novo) | Página `/dev/passkeys` **só em Development** |
| `Makefile` | `make admin-min-methods N=2` (e `N=1`): sobe/desce a regra dos 2 métodos |

### Regras (🟡 as decisões minhas)
1. **Só admin e gestor** têm passkeys; o **gestor só com a sessão já ativa** (para ele é opcional); árbitros não.
2. **Login do admin = palavra-passe + UM método** (passkey **ou** TOTP **ou** código de recuperação). A regra dos 2 métodos diz respeito ao que **tem registado**, não ao que usa em cada login. A passkey já exige PIN/biometria, é por si só multifator.
3. **Buraco que fechei:** sem isto, quem só soubesse a palavra-passe de uma conta já configurada podia registar o **seu próprio** TOTP/passkey e entrar. Agora **acrescentar um método a uma conta que já tem outros exige prova recente de um deles** (reautenticação); só a **primeira** configuração dispensa a prova. Provar um método sem ter os necessários deixa a sessão `pending_mfa` mas **com prova fresca**, o que permite registar o que falta (sem ficar trancado).
4. Contador da passkey guardado: se o autenticador devolver um contador que não avança, a autenticação é recusada (possível clone).
5. Falhas de passkey contam para o limite de 5 por sessão (termina a sessão e bloqueia a conta, como nos outros métodos).
6. Os **códigos de recuperação** passam a funcionar também em contas só com passkey (e ao registar a primeira passkey recebem-se os 10 códigos).
7. **Remover** uma passkey/TOTP fica de fora (só o `staff-reset-mfa`); entra com o painel/12a.
8. **RP ID:** passkeys registadas em `localhost` não valem em produção (domínio diferente) e as de produção ficam presas a `gestao.gamehall.pt`: mudar o domínio mais tarde invalida-as todas. **Não registes passkeys reais de admin antes de o domínio estar definido** (como decidido).

### Testes novos (⚠️ não corridos por mim)
`StaffPasskeyHttpTests.cs` (17 casos, com `FakeWebAuthn`): registo como primeiro método (sessão ativa, códigos, cookie trocado, auditoria); desafio de uso único (registo e login); gestor pendente e árbitro recusados; gestor ativo só com reautenticação fresca; credencial duplicada entre contas; resposta inválida; limite de 5; login com passkey e contador que não avança; passkey de outra conta + 5 falhas; conta sem passkeys; códigos de recuperação em conta só com passkey; reautenticação com passkey; **regra dos 2 métodos** (passkey sozinha = pending até haver TOTP; 2 passkeys = 1 tipo); **o buraco da prova** (conta com passkey e conta com TOTP).

### Como testar à mão (passkey a sério)
1. Extrai o zip por cima do projeto, adiciona os pacotes e compila: `make test-integration` (esperado: 202 + novos).
2. `make up`, abre no **Chrome**: `http://localhost:8080/dev/passkeys`.
3. DevTools (F12) → ⋮ → More tools → **WebAuthn** → «Enable virtual authenticator environment» → «Add authenticator»: protocolo **ctap2**, transport **internal**, marca **Supports resident keys** e **Supports user verification**, e **Automatic presentation simulation** (assim não pede toque). Em alternativa, usa o Windows Hello ou o telemóvel.
4. Passo a passo da página (e o que esperar): ver a mensagem no chat.
5. Para ligar a regra dos 2 métodos: `make admin-min-methods N=2` (e `N=1` para desligar).

### O que pode partir
- **Erro de compilação na ligação à Fido2NetLib** (o mais provável). Cola-me o erro.
- **Em Development a página só funciona em `http://localhost:8080`** (o RP ID `localhost` não vale noutro endereço, p. ex. `127.0.0.1`).
- Com `N=2` e um admin só com TOTP: no login, o TOTP deixa a sessão `pending_mfa` mas permite registar a passkey; **não ficas trancado**.

### Que log colar
O resultado de `make test-integration`; e o resultado de cada passo da página `/dev/passkeys`.

---

## 2026-11-19 — Passo 10d: políticas por papel, isolamento por clube, só-leitura e auditoria

**Resultado do 10c (corrido por ti):** `make test-integration` → **Passed 172/172** e verificação manual por `curl` OK. O 10d ainda **não foi corrido**.

### O que o 10d faz
Fecha a identidade do staff: quem pode fazer o quê, nunca ver outro clube, gestor de clube suspenso só lê, e **tudo o que importa fica registado numa auditoria que ninguém consegue alterar**.

### Limite do ambiente
✅ Verificado a sério: migração `023` e `backend/tests/sql/023_staff_audit_checks.sql` e o script `staff-reset-mfa` (agora com auditoria) em PostgreSQL 16. ⚠️ O C# compila contra o ASP.NET sem erros de sintaxe/API, mas **os testes novos não foram executados**.

### Alterações
| Onde | O quê |
|---|---|
| `Migrations/023_staff_audit_log.sql` ✅ | `staff_audit_log`: quem (`actor_id`/`actor_role`, «system» para comandos no servidor), clube, ação, alvo, antes/depois (JSON), motivo, IP em hash, sessão. **Triggers recusam UPDATE, DELETE e TRUNCATE** (erro `23001`) |
| `Modules/Staff/StaffAudit.cs` (novo) | `AppendAsync(conn, tx, ...)`: escreve **na mesma transação** da alteração (para as ações de negócio das fases seguintes); `TryAppendAsync`: para eventos de segurança já ocorridos; `ListAsync` |
| `Modules/Staff/StaffScope.cs` (novo) | O clube de gestor/árbitro vem **sempre da sessão**; só o admin indica o clube; pedir outro clube = `404` igual a um clube inexistente |
| `Program.cs`, `StaffSessionService.cs` | Políticas `StaffAny`, `StaffAdmin`, `StaffManager`, `StaffReferee` (todas exigem MFA feito). A política `StaffActive` do 10c foi substituída por `StaffAny` |
| `StaffAuth.cs` (guarda) | **Modo só de leitura:** gestor de clube suspenso não faz POST/PUT/PATCH/DELETE (`403 club_suspended`), exceto em endpoints marcados `AllowWhenClubSuspended` (MFA, logout; mais tarde «abrir pedido») |
| `StaffDataEndpoints.cs` (novo) | `GET /api/v1/staff/clubs/{id}` (qualquer papel, com escopo) e `GET /api/v1/staff/audit?clubId=&before=&limit=` (**só admin**, paginado) |
| Eventos auditados | `staff.login`, `staff.logout`, `staff.invitation_accepted`, `staff.totp_enrolled`, `staff.mfa_verified`, `staff.reauth`, `staff.recovery_codes_regenerated`, `staff.mfa_locked`, `staff.mfa_reset` (script do servidor). **Nunca** inclui segredos nem códigos |
| `backend/seed/staff_reset_mfa.sql`, `scripts/staff-reset-mfa.sh` | Passam a registar `staff.mfa_reset` (autor «system») |

### Decisões minhas (🟡 diz-me se discordas)
1. **Eventos de segurança** (login, MFA...) são escritos **logo depois** da ação, não na mesma transação; se a escrita falhar fica no log de erros e o pedido continua. As ações **de negócio** (fases 12+) têm de usar `AppendAsync(conn, tx, ...)`: ou muda e fica registado, ou nada acontece.
2. **Logins falhados não são auditados** (já há bloqueio, email e rate limit); só o que muda estado ou dá acesso. Se quiseres, acrescenta-se.
3. **Árbitro de clube suspenso** continua a receber `401` (sessão recusada), como no 10b; só o gestor tem modo só de leitura.
4. Fora do alcance do 10d (como combinado): aviso de novo dispositivo e cadeia de hashes da auditoria (fase 21).
5. As rotas `clubs/{id}` e `audit` são as **primeiras de leitura** do painel; servem também para provar o isolamento e a política de admin por HTTP.

### Testes novos (⚠️ não corridos por mim)
`StaffAuthorizationTests.cs` (+ um reforço em `StaffAuthHttpTests`):
- matriz de políticas (papel × estado × política, 20 casos), incluindo papel inventado e sessão sem MFA;
- isolamento: admin vê qualquer clube, gestor e árbitro só o seu, outro clube = `404` com a mesma resposta que um inexistente;
- clube suspenso: gestor lê, árbitro é recusado; a guarda recusa escritas do gestor suspenso (exceto endpoints permitidos) e continua a exigir CSRF;
- auditoria: UPDATE/DELETE/TRUNCATE recusados; escrita na mesma transação desfaz-se com a transação; só admin lê, filtra por clube e pagina; login → TOTP → logout deixam as entradas certas, com o clube, **sem segredos**;
- o teste de rotas passa a exigir que cada rota `/api/v1/staff` não anónima use uma **política do staff** conhecida.

### Como testar à mão
1. Extrai o zip por cima do projeto e corre `make test-integration` (esperado: 172 + novos).
2. Com o admin ativo (como no guia do 10c, passos 2–6), vê a auditoria: `curl -s -b jar.txt http://localhost:8080/api/v1/staff/audit` → devem aparecer `staff.login`, `staff.totp_enrolled`, `staff.mfa_verified`... mais recente primeiro.
3. `curl -s -b jar.txt http://localhost:8080/api/v1/staff/clubs/<ID-DE-UM-CLUBE>` → 200 (ou 404 se não existir).
4. Prova o append-only: `docker compose exec -T postgres psql -U gamehall -d gamehall -c "UPDATE staff_audit_log SET reason='x'"` → tem de dar erro `staff_audit_log é só de acrescentar`.
5. `make staff-reset-mfa EMAIL=...` e vê que aparece `staff.mfa_reset`.

### O que pode partir
- Falhas nos testes novos que não consegui ver; a mensagem de cada uma diz o que esperava.
- Qualquer rota nova de staff **tem** de declarar uma política do staff (o teste falha se não o fizer): é de propósito.
- A auditoria cresce sempre (não se apaga): a política de retenção fica para a fase 21.

### Que log colar
O resultado de `make test-integration` (e, se falhar, o erro completo).

---

## 2026-11-19 — Passo 10c: MFA do staff

**Resultado:** ainda por correr por ti (`make test-integration`: esperado 142 antigos + novos).

### O que o 10c faz
É o passo que leva uma sessão de `pending_mfa` a `active`. Com o 10c já se consegue **entrar de verdade** no painel (ainda sem ecrãs: só pela API).

### Limite do ambiente
Sem NuGet, não corri `dotnet test`. ✅ Verificado a sério aqui: a migração `022` e as verificações SQL (`backend/tests/sql/022_staff_mfa_checks.sql`) e o script de reposição em PostgreSQL 16; o **TOTP e a cifra AES-GCM foram compilados e corridos** contra os 6 vetores oficiais do RFC 6238. ⚠️ O resto do C# (serviço, rotas, testes HTTP) compila contra o ASP.NET (sem erros de sintaxe/API) mas **não foi executado**.

### Alterações
| Onde | O quê |
|---|---|
| `Migrations/022_staff_mfa.sql` ✅ | Tabelas `staff_mfa_methods` (TOTP com segredo **cifrado**, último intervalo usado), `staff_recovery_codes` (só hashes), `staff_email_codes` (código por email, preso a uma sessão); coluna `staff_sessions.reauth_at`; definições `staff_reauth_minutes=5` e `staff_admin_min_methods=1` |
| `Infrastructure/Security/Totp.cs`, `SecretBox.cs` ✅ (novos) | TOTP RFC 6238 (SHA-1, 6 dígitos, 30 s, janela ±1, anti-reutilização) e AES-256-GCM com chave derivada de `Security:StaffMfaKey` |
| `Modules/Staff/StaffMfaStore.cs`, `StaffMfaService.cs`, `StaffMfaEndpoints.cs` (novos) | SQL, regras e rotas do MFA |
| `Program.cs`, `Options.cs`, `StaffSessionService.cs` | Chave `Security:StaffMfaKey` (≥ 32 caracteres; em produção recusa «dev-only»); políticas `StaffPending` e `StaffActive`; claim `reauth_at` |
| `StaffSettings`, `StaffModels`, `StaffStore`, `EmailTemplates`, `ModuleRegistration` | Definições novas, modelos/erros do MFA, email «código de acesso ao painel» |
| `docker-compose.yml`, `docker-compose.prod.yml`, `.env.example`, `appsettings.json` | `STAFF_MFA_KEY` (dev: valor por defeito «dev-only»; produção: obrigatória) |
| `scripts/staff-reset-mfa.sh`, `backend/seed/staff_reset_mfa.sql`, `Makefile` ✅ | `make staff-reset-mfa EMAIL=...`: apaga métodos e códigos de recuperação, termina todas as sessões, desbloqueia |

### Rotas novas (`/api/v1/staff/mfa/...`)
- `GET status` (qualquer estado) · `POST totp/enroll` · `POST totp/confirm` {code} (qualquer estado)
- `POST email/send` (árbitros sem TOTP) · `POST verify` {method: totp|recovery|email, code} (**só pending**)
- `POST reauth` {method, code} · `POST recovery-codes/regenerate` (**só active**; precisa de reautenticação fresca)

### Regras implementadas
- **Gestor/admin:** sem TOTP a sessão fica `pending_mfa` e só pode registar o TOTP. Confirmar o TOTP com um código da app ativa a sessão e devolve **10 códigos de recuperação** (formato `XXXXX-XXXXX`, só aparecem uma vez; na base só o hash HMAC).
- **Árbitro:** código de 6 dígitos por email em cada login (15 min, uso único, só o mais recente vale, 1 pedido/minuto, preso à sessão). Se registar TOTP (já com sessão ativa e reautenticação fresca), o TOTP **substitui** o email.
- **Anti-reutilização do TOTP:** guarda-se o último intervalo aceite; só passos maiores passam (atómico, dois pedidos simultâneos com o mesmo código não passam os dois).
- **5 falhas** na sessão: termina-a (`mfa_failed`), termina as outras sessões por verificar, **bloqueia a conta 15 min** e avisa por email.
- **Ao ativar, o cookie é trocado** por um novo (o do login deixa de valer).
- **Reautenticação:** provar o MFA dá 5 min para ações críticas (ao ativar a sessão já conta).

### Decisões minhas (🟡 diz-me se discordas)
1. **Admin antes das passkeys:** as passkeys só chegam no 10e, por isso `staff_admin_min_methods` está a **1** (basta o TOTP). No 10e passa a **2** (passkey + TOTP). Até lá um admin entra só com TOTP: se isto não te serve, diz.
2. **Árbitro com TOTP:** o TOTP *substitui* o código por email (não pede os dois). Li «passa a ser obrigatório» assim.
3. **Os códigos de recuperação servem para entrar** (gestor/admin/árbitro com TOTP), cada um uma vez. Regenerar exige reautenticação e invalida os antigos.
4. **Registar o TOTP na primeira sessão** (pending) é permitido a gestor/admin: quem conhece a palavra-passe de uma conta *nova* poderia registar o seu. Mitigação: a conta só nasce com convite e o primeiro login faz-se logo a seguir. Para **trocar** o TOTP existe `staff-reset-mfa` (não há troca por API ainda).
5. **Falhas de MFA bloqueiam a conta** (reaproveitei o bloqueio do login), para não se poder tentar adivinhar códigos entrando outra vez com a palavra-passe.
6. O `staff-reset-mfa` **não regista auditoria** (a tabela chega no 10d); fica no histórico do terminal. O fluxo entre dois admins fica para a fase 12a.
7. Se mudares `Security:StaffMfaKey`, os TOTP já registados **deixam de decifrar** (ficam inúteis: usa `staff-reset-mfa`). Não a rodes sem planear.

### Testes novos (⚠️ não corridos por mim)
- `TotpTests.cs` (sem base de dados): vetores RFC, base32, janela e reutilização, códigos mal formados, cifra (adulteração, outra chave, outro registo).
- `StaffMfaHttpTests.cs` (14 testes pela API): gestor pendente só regista; confirmar ativa, troca o cookie e dá 10 códigos; segredo e códigos nunca em claro; TOTP e código de recuperação (uso único); 5 falhas; reautenticação e regenerar códigos; árbitro (email, só uma vez, só na própria sessão, reenvio, TOTP opcional); admin com 2 métodos exigidos; CSRF/sessão.

### Como testar à mão
1. Extrai o zip por cima do projeto. Se tiveres `.env`, **não precisas** de mexer (o dev usa um valor por defeito); em produção define `STAFF_MFA_KEY` (`openssl rand -base64 48`).
2. `make test-integration`.
3. `make up`, convite (`make admin-create`), aceitar, `login` → `pending_mfa`. Depois `POST /api/v1/staff/mfa/totp/enroll` (com `Cookie`, `Origin` e `X-CSRF-Token` do login): devolve `secret`; mete-o numa app (ou gera o código) e `POST .../mfa/totp/confirm` {"code":"123456"} → `active` + 10 códigos. `GET /session` com o cookie NOVO mostra `active`.
4. `make staff-reset-mfa EMAIL=...` repõe e termina as sessões.

### O que pode partir
- O `make up` usa a chave de desenvolvimento; a API **recusa arrancar** sem `Security:StaffMfaKey` de 32+ caracteres (qualquer outro ambiente que arranque a API tem de a definir).
- Falhas nos testes novos por tempos de TOTP (passos de 30 s): se um teste falhar ao calhar na fronteira de um intervalo, repete.

### Que log colar
O resultado de `make test-integration` (e, se falhar, o erro completo).

---

## 2026-11-18 — Passo 10b: login e sessões do staff

**Resultado (corrido por ti, 2026-11-19):** `make test-integration` → **Passed! Failed: 0, Passed: 142, Total: 142**. Decisão confirmada por ti: **aceitar o convite não inicia sessão** (depois faz-se login). A verificação manual com `curl` ainda por fazer (o primeiro ensaio usou o texto `<TOKEN>` em vez do token real).

### O que o 10b faz (e o que ainda não)
Login do staff por **cookie de sessão** (separado do JWT dos jogadores), aceitar convites, sessão, logout, CSRF, limites de sessões e prazos. **O MFA chega no 10c**, por isso uma sessão nasce em `pending_mfa` e **ainda não há maneira de a passar a `active`**: com o 10b só se consegue entrar, ver `/session` e sair. É de propósito (seguro por defeito: ninguém fica «ativo» sem MFA).

### Limite do ambiente (igual ao 10a)
Sem NuGet, **não corri `dotnet test`**. Fiz: (1) a migração `021` e a lógica SQL dos limites testadas em PostgreSQL 16; (2) o meu C# compilado contra as bibliotecas do ASP.NET — sem erros de sintaxe nem de uso da API do ASP.NET (só falham os tipos de Dapper/Npgsql/etc., que não existem aqui). **Os testes novos têm de ser corridos por ti.**

### Alterações
| Onde | O quê |
|---|---|
| `Migrations/021_staff_sessions.sql` ✅ (PostgreSQL) | Tabela `staff_sessions` (só o hash do cookie; estados `pending_mfa`/`active`; motivos de fim; `active` exige MFA feito) e 5 definições em `platform_settings`: inatividade gestor/admin 30 min, árbitro 120 min, duração máxima 12 h, gestor 2 sessões, admin/árbitro 10. Verificações em `backend/tests/sql/021_staff_sessions_checks.sql` |
| `Modules/Staff/*` (novo) | `StaffStore` (SQL), `StaffSessionService` (cookie, prazos, CSRF), `StaffAuthService` (login, convites), `StaffAuth` (esquema de autenticação + guarda CSRF/Origin), `StaffEndpoints`, `StaffSettings`, `StaffModels` |
| `Infrastructure/Security/StaffPasswordHasher.cs` (novo) | Argon2id como nos jogadores, mas o hash leva a **versão do pepper** (`pp1:$argon2id...`). Rodar o pepper: passar o antigo para `Security:OldPeppers`, subir `Security:PepperVersion` |
| `PasswordHasher`, `PasswordPolicy`, `PwnedPasswordChecker`, `Options.cs` | Pepper explícito no hasher; mínimo configurável (staff **14**); novo `CheckAsync` que distingue «indisponível» (o staff **bloqueia** se o serviço de fugas falhar; jogadores continuam a deixar passar) |
| `Program.cs`, `ModuleRegistration.cs`, `appsettings*.json` | Segundo esquema de autenticação `StaffSession`, política `StaffSession`, `Staff:AllowedOrigins` (produção `https://gestao.gamehall.pt`; dev `localhost:5173/3000`) |
| Rotas | `POST /api/v1/staff/invitations/inspect`, `.../invitations/accept`, `/login`, `GET /session`, `POST /logout` |

### Regras implementadas
- **Cookie:** `HttpOnly`, `SameSite=Strict`, `Path=/`, `Secure` e prefixo `__Host-` fora de Development. O valor tem 32 bytes aleatórios e **só o hash** fica na base de dados.
- **Escritas (POST/PUT/PATCH/DELETE):** o `Origin` tem de ser uma das origens do painel (lista vazia = recusa tudo) e, havendo sessão, o cabeçalho `X-CSRF-Token` tem de ser o da sessão (derivado do id da sessão por HMAC; `/session` devolve-o).
- **Login:** palavra-passe errada, email inexistente, conta bloqueada, conta desativada e árbitro de clube suspenso respondem **todos igual** (`invalid_credentials`) e com tempo igualado. 5 falhas bloqueiam 15 min (email de aviso).
- **Limites:** gestor 2 sessões, admin/árbitro 10; ao passar do limite termina-se a **menos recente** (motivo `replaced`); dois logins em simultâneo nunca passam o limite (a conta é bloqueada na transação).
- **Prazos:** inatividade 30 min (gestor/admin) ou 2 h (árbitro) e 12 h absolutas. Em **cada pedido** valida-se a conta (desativada = sessão termina) e o clube (árbitro de clube suspenso = recusado, e volta quando o clube for retomado; o gestor entra em modo só de leitura, que o 10d aplica).
- **Convites:** `inspect` mostra email/papel/clube só se o convite estiver pendente e dentro do prazo; `accept` cria a conta com nome + palavra-passe (**≥ 14**, sem conter o email, verificada contra fugas), uso único (convite bloqueado na transação), `409 email_in_use` / `409 manager_exists` sem gravar nada.
- **Duas portas:** as rotas do staff só aceitam o cookie; um token JWT de jogador não abre rotas de staff e o cookie não abre rotas de jogador. Um teste garante que **todas** as rotas `/api/v1/staff` declaram política ou `AllowAnonymous`.

### Decisões minhas (🟡 diz-me se discordas)
1. **Aceitar o convite não inicia sessão**; depois faz-se login. A conta nasce só com palavra-passe; o MFA fica para o primeiro login (10c). Sem MFA a conta não faz nada.
2. Quando se passa o limite, termina-se a sessão **menos recentemente usada** («menos recente»).
3. Um árbitro de clube suspenso **não perde a sessão**, só é recusado enquanto o clube estiver suspenso.
4. As definições de sessão vivem em `platform_settings` (como combinado), lidas com cache de 30 s: uma mudança demora até 30 s a notar-se.
5. Ficou **por fazer** (não estava no 10b): auditoria do staff (10d), «sessões ativas» no ecrã (11b), limpeza de sessões antigas.
6. Para a sessão por cookie funcionar o painel tem de estar **no mesmo site** da API (ex.: `gestao.gamehall.pt` com `/api` por trás do mesmo domínio), por causa de `SameSite=Strict` e `__Host-`. Se o painel ficar noutro domínio, é preciso rever. Fica para a fase 11.

### Testes novos (⚠️ não corridos por mim)
- `StaffAuthHttpTests.cs` (18 testes pela API real): cookie e estado, respostas iguais, bloqueio, Origin, CSRF e logout, as duas portas, limite de 2 (sequencial e com 6 logins em simultâneo), teto de 10, prazos (inatividade, 12 h, árbitro 2 h), conta desativada, clube suspenso, convites (inspecionar, aceitar uma vez, 14 caracteres, conflitos, 5 aceitações em simultâneo) e a verificação de políticas das rotas.
- `StaffPasswordTests.cs` (5 testes, sem base de dados): hash com versão, rotação do pepper, versão desconhecida, hash de jogador ≠ hash de staff, 14 vs 12 caracteres.
- `ApiCollection.cs` + `[Collection("Api")]` em `AuthorizationHttpTests`: as classes que arrancam a API inteira passam a correr uma de cada vez (usam variáveis de ambiente do processo).

### Como testar à mão
1. Extrai o zip por cima do projeto e corre `make test-integration`: devem passar os 119 antigos + 23 novos (142). Se compilar mal, cola-me o erro.
2. `make up` e `make admin-create EMAIL=teu@email.pt` (do 10a). Com o link/token, `curl -X POST http://localhost:8080/api/v1/staff/invitations/accept -H 'Origin: http://localhost:5173' -H 'Content-Type: application/json' -d '{"token":"<TOKEN>","displayName":"O Meu Nome","password":"uma-palavra-passe-longa-123"}'` deve dar 204. Depois `.../staff/login` (com o mesmo `Origin`) devolve o estado `pending_mfa` e um `Set-Cookie`.
3. `GET /api/v1/staff/session` com esse cookie (`-H 'Cookie: gh_staff=...'`) devolve a sessão; sem cookie dá 401.

### O que pode partir
- Os testes novos podem ter falhas que não consegui ver (nomes de utilizador, tempos, ordem de sessões). A mensagem de cada falha diz o que esperava.
- `Staff:AllowedOrigins` em produção tem de ser a origem real do painel, senão **todos os logins do staff são recusados** (`bad_origin`).
- A palavra-passe do staff é recusada com `503 password_check_unavailable` se o serviço de fugas (HIBP) não responder: é o que combinámos, mas pode surpreender.

### Que log colar
- Resultado de `make test-integration` (últimas ~40 linhas ou erros de compilação).
- Se o arranque falhar: `make api-logs` (procura «Migrator», «021» ou «StaffSession»).

### Ficheiros tocados
Novos: `021_staff_sessions.sql`, `Modules/Staff/{StaffAuth,StaffAuthService,StaffEndpoints,StaffModels,StaffSessionService,StaffSettings,StaffStore}.cs`, `Infrastructure/Security/StaffPasswordHasher.cs`, `StaffAuthHttpTests.cs`, `StaffPasswordTests.cs`, `ApiCollection.cs`, `backend/tests/sql/021_staff_sessions_checks.sql`.
Alterados: `Program.cs`, `ModuleRegistration.cs`, `Common/Options.cs`, `PasswordHasher.cs`, `PasswordPolicy.cs`, `PwnedPasswordChecker.cs`, `appsettings.json`, `appsettings.Development.json`, `AuthorizationHttpTests.cs`.

---

## 2026-11-17 — Passo 10a: base de dados da identidade do staff

**Resultado final (corrido por ti, 2026-11-17 20:02):** `make test-integration` → **Passed! Failed: 0, Passed: 119, Skipped: 0, Total: 119** (o código C# compila e os testes novos passam). `make up` também arrancou a API com a migração `020` (contentor `gamehall-api-1` iniciado, base de dados saudável). **O passo 10a está concluído.** As marcas ⚠️ abaixo eram do momento em que escrevi o código, antes de o compilares.

### Contexto e limite do ambiente
- O ambiente onde desenvolvi **não tem acesso ao NuGet**, por isso **não consegui compilar o projeto C# nem correr `dotnet test`**.
- Consegui instalar o SDK .NET 10 e um **PostgreSQL 16 real**. Por isso tudo o que é SQL foi testado a sério; o C# foi escrito com cuidado e rastreado contra o código existente, mas **tens de compilar e correr os testes** (`make test-integration` ou `.\scripts\dev.ps1 test-integration`) e colar-me o resultado.

### 1. Migração `020_staff_identity.sql` (nova) — ✅ testada em PostgreSQL 16
Ficheiro: `backend/src/GameHall.Api/Database/Migrations/020_staff_identity.sql`. Só **aditiva**: não apaga nem altera dados. Cria:

| Tabela / objeto | Para quê | Regras que a própria base de dados impõe |
|---|---|---|
| `clubs` | Clubes (sem dados fiscais; esses ficam na fase 12b) | nome 2–120 caracteres e único (sem distinguir maiúsculas/espaços); estado `active`/`suspended` coerente com `suspended_at`; **nunca se apagam** (trigger recusa `DELETE`) |
| `staff_users` | Admins, gestores e árbitros, **separados** dos jogadores | papel `admin`/`manager`/`referee`; admin **sem** clube, gestor e árbitro **com** clube; email em minúsculas e único; **um gestor ativo por clube**; papel e clube **não mudam** depois de criada a conta; `disabled` exige `disabled_at`; já tem `failed_login_count` e `locked_until` para o 10b |
| `staff_invitations` | Convites (72 h; o 1.º admin 1 h) | só o **hash** do token (SHA-256 hex do texto do token, igual a `Hashing.Sha256Hex`); **um convite pendente por email** («reenviar» revoga o anterior); estados `pending`/`accepted`/`revoked` coerentes com as datas; expiração depois da criação |
| `email_registry` | **Email único entre jogadores e staff**, garantido pela base de dados | chave primária = email (minúsculas), uma linha por conta; triggers em `users` e `staff_users` (inserir, mudar email, apagar); **preenchida** com os jogadores existentes |
| `ck_users_player_only` | Os jogadores são sempre jogadores | `users.role = 0` (a restrição antiga 0–3 mantém-se) |

**Decisões minhas (🟡 diz-me se discordas):**
- Não criei ainda sessões, MFA nem auditoria do staff: ficam para 10b–10d, como no plano.
- Os clubes não têm ainda localização nem estado além de ativo/suspenso.
- O backfill do `email_registry` falha de propósito (e a migração inteira é desfeita) se existirem dois jogadores com o mesmo email a menos de maiúsculas/minúsculas.

**Verificação ✅:** migrações 001→020 aplicadas por ordem, uma transação cada (como o `Migrator`), sobre uma base com 300 utilizadores de demonstração → o registo ficou com 300 linhas. Corri ~50 verificações SQL (ficheiro `backend/tests/sql/020_staff_identity_checks.sql`): email de staff bloqueia jogador e vice-versa (também com maiúsculas), mudança e libertação de email, anonimização, apagar utilizador, regras de papel/clube, um gestor ativo por clube, clubes não se apagam, convites, `role` dos jogadores. Também corri os seeds de demonstração (`demo_tournaments`, `demo_voting`) e `remove_demo` depois da `020`: funcionam e o registo fica a 0.

### 2. Registo de jogador com email de staff — ✅ compilado e testado por ti (119/119)
- `Modules/Auth/AuthStore.cs`: novo método `FindStaffDisplayNameByEmailAsync` (consulta `staff_users`).
- `Modules/Auth/AuthService.cs` (`RegisterAsync`): se o email for de staff, responde **exatamente como um email que já existe** (mesma resposta 202, envia o email «já tens conta» ao dono, não cria nada). Se o staff aparecer entre a verificação e o `INSERT`, o trigger recusa (`pk_email_registry`) e o ramo `EmailTaken` que já existia trata-o da mesma forma.
- **Porque é seguro:** o ramo `EmailTaken` só trata `ux_users_username` à parte; qualquer outro `23505` é «email em uso», que é o que queremos.

### 3. Política `Admin` removida — ✅ compilado e testado por ti (119/119)
- `Program.cs`: apagada a política `"Admin"` (baseada em `users.role`). Pesquisei o código todo e **nada a usava**.

### 4. Primeiro admin: `make admin-create EMAIL=...` — ✅ testado contra PostgreSQL local
- Novos: `scripts/admin-create.sh`, `backend/seed/admin_create.sql`, alvo no `Makefile`.
- Gera um token aleatório de 32 bytes, guarda só o hash, cria um convite de admin válido **1 hora** e imprime o link. Recusa se **já existir um admin** ou se o email já estiver em uso. Pedir outro link revoga o anterior.
- Testei: criar, pedir de novo (revoga o primeiro), email inválido, já existe admin.
- 🟡 O link impresso (`https://gestao.gamehall.pt/convite#TOKEN`, ou `ADMIN_PANEL_URL`) é **provisório**: a página que o aceita só existe a partir do 10b/11.
- Não fiz o equivalente em `dev.ps1` (Windows): usa Git Bash/WSL, ou diz-me e acrescento.

### 5. Testes novos — ✅ compilado e testado por ti (119/119)s
- `backend/tests/GameHall.Api.IntegrationTests/StaffIdentityDbTests.cs` (10 testes à base de dados: os mesmos cenários do SQL).
- `AuthorizationHttpTests.cs`: 1 teste novo, `Registering_with_a_staff_email_answers_like_an_existing_email_and_creates_nothing` (regista um jogador normal para controlo e depois com o email do staff; ambos têm de dar 202 e não pode nascer jogador).

### Como testar à mão
1. `make test-integration` (ou `.\scripts\dev.ps1 test-integration`): **todos** os testes devem passar (os antigos e os 11 novos). Se compilar mal, cola-me o erro.
2. `make up`, depois `make admin-create EMAIL=teu@email.pt`: deve imprimir um link. Repete: gera outro link e revoga o anterior.
3. Depois de um admin existir (hoje só por SQL), `make admin-create` recusa.
4. SQL puro, sem .NET: numa base **nova** com as migrações aplicadas, `psql -f backend/tests/sql/020_staff_identity_checks.sql`; deve acabar em «TODOS OS TESTES SQL PASSARAM».

### O que pode partir
- **Arranque da API em produção/dev com dados antigos:** a `020` falha (e desfaz-se tudo) se existir algum utilizador com `role <> 0` ou dois emails iguais a menos de maiúsculas. Não é esperado, mas se acontecer a API não arranca até se corrigir.
- Código que **insira jogadores com `role` ≠ 0** deixa de funcionar (não encontrei nenhum).
- A política `Admin` já não existe (não encontrei usos).
- O teste HTTP novo usa um nome de utilizador e palavra-passe que podem ser recusados por regras que não consegui executar; se o registo «de controlo» falhar, a mensagem do teste mostra a resposta.

### Que log colar
- Resultado de `make test-integration` (as últimas ~40 linhas, ou os erros de compilação).
- Se o `make up` não arrancar a API: `make api-logs` (procura «Migrator» ou «020»).
- `docker compose exec postgres psql -U gamehall -d gamehall -c "select version, applied_at from schema_migrations order by 1 desc limit 3"` (a `020` deve aparecer).

### Ficheiros tocados
Novos: `020_staff_identity.sql`, `StaffIdentityDbTests.cs`, `backend/tests/sql/020_staff_identity_checks.sql`, `scripts/admin-create.sh`, `backend/seed/admin_create.sql`, `docs/REGISTO_DE_ALTERACOES.md`.
Alterados: `Program.cs`, `AuthStore.cs`, `AuthService.cs`, `AuthorizationHttpTests.cs`, `Makefile`.
