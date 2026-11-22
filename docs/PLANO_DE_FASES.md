# GameHall Torneios — Plano de desenvolvimento do painel (por fases e passos)

Proposta, **ainda sem desenvolvimento**. Objetivo: avançar aos poucos, para ser fácil de testar, depurar e reportar.
Pagamentos reais ficam para a última fase (ver `PAGAMENTOS_REGRAS.md`). Decisões em `PAINEL_DECISOES.md`; formatos em `FORMATOS_TORNEIO.md`.
Última atualização: 2026-11-16 (decisões da equipa: formulário de clubes, local do jogo, durações, algoritmos, datas livres, fotos, votação).

## Como trabalhamos
- **Cada passo é pequeno e mexe numa só área** (por exemplo: tabelas, ou login, ou um ecrã), e vem num zip com o que mudou.
- **Antes de passar ao seguinte, tudo verde:** `make test`, `make test-integration`, `flutter analyze` e `flutter test` (e, no painel web, `npm run lint`, `npm test`, `npm run build`).
- **Cada passo traz:** o que muda, **como experimentar à mão** (3 a 5 passos), o que pode ter partido, e **que log colar** se algo falhar.
- **Migrações só aditivas** (nunca apagam nem mudam o que existe), para se poder recuar. Sugestão: um `git tag` por passo (`passo-10a`…) para voltares atrás num segundo.
- **Backend primeiro, com testes; interface depois.** A lógica de regras fica em classes puras, testadas sem base de dados.
- **Um passo, um problema:** se um passo falhar, só esse passo se corrige. Não se começa o seguinte.
- **Cada fase abre com uma conversa curta** para confirmar o que ainda falte decidir, e **fecha com os documentos atualizados**.

## Fases

| Fase | Conteúdo | Antes, discutir |
|---|---|---|
| **T** (adiada) | Teste num telemóvel real e Firebase (push de verdade). Sem aparelho por agora; não bloqueia nada | — |
| **10** | **Identidade do staff** (só backend) | ✅ chat 3 fechado (`PAINEL_DECISOES.md` 2b); falta a tua confirmação final |
| **11** | **Esqueleto do painel web** (login, MFA, sessões, layout, CI) | — |
| **12** | **Admin:** clubes, gestores, pedidos, dois admins, suspensão, definições | chat 6 (parte) |
| **13** | **Gestor:** torneios (rascunho, regras, bloqueios, publicar, aprovação do 1.º) | chat 4 (parte) |
| **14** | **Formatos:** gerar grupos, ligas e eliminatórias (ida e volta, prolongamento, mínimo/máximo de equipas, desistências 3–0) | — (decidido) |
| **15** | **Equipas no painel:** excluir, contestação, trocas de jogadores, comunicados | — |
| **16** | **Calendário manual com gestão de conflitos** (a sugestão automática fica para depois da versão 1) | — |
| **17** | **Árbitros:** contas, atribuição, ficha de jogo online, **suspensões por cartões** | chat 5 |
| **18** | **Correções e votação:** janelas, 48 h, «corrigido» (a votação mantém-se) | — |
| **19** | **Highlights** (vídeo e fotos) | ✅ decidido (equipa, 2026-11-16) |
| **20** | **Estatísticas, duplicar torneio, denúncias, eliminar contas** | — |
| **21** | **Endurecimento:** tolerância a falhas de rede, segurança, cópias | — |
| **Final** | **Pagamentos reais** | equipa, contabilista, advogado |

## Passos de cada fase

### Fase 10 — Identidade do staff (só backend)
- **10a** Migração `020`: `clubs`, `staff_users`, `staff_invitations`, `email_registry` (triggers em `users` e `staff_users`, com preenchimento dos jogadores existentes), `users.role` fixado a 0 e remoção da política `Admin` antiga. **Correção do registo de jogador** quando o email é de staff (resposta idêntica à de «email já existe»). Comando para criar o 1.º admin (`make admin-create`). Testes de base de dados e do registo.
- **10b** Login de staff por cookie (`HttpOnly`, `Secure`, `SameSite=Strict`), CSRF + `Origin`, tabela `staff_sessions`, estados `pending_mfa`/`active`, limite de 2 sessões para gestores (teto 10 para admin e árbitro), inatividade e validade configuráveis, palavra-passe de staff (mínimo 14, HIBP a bloquear, pepper versionado), bloqueio por falhas. Aceitar convites. Testes HTTP, incluindo dois logins simultâneos.
- **10c** ✅ (172/172) MFA: TOTP (segredo cifrado, anti-reutilização) e códigos de recuperação; código por email para árbitros (TOTP opcional); reautenticação (5 min) em ações críticas; `staff:reset-mfa` de emergência.
- **10d** ✅ (202/202) Políticas `StaffAdmin`/`StaffManager`/`StaffReferee`/`StaffAny`, **isolamento entre clubes** (`club_id` sempre da sessão), modo só de leitura do gestor de clube suspenso, `staff_audit_log` append-only, teste «todas as rotas `/staff` têm política». Testes de autorização.
- **10e** ✅ (219/219, teste manual com passkey real OK) Passkeys/WebAuthn para admins (*RP ID* `gestao.gamehall.pt`; em `localhost`, passkeys descartáveis) e regra de ≥ 2 métodos para admins.
- *Fora da fase 10:* aviso de novo dispositivo, cadeia de hashes na auditoria e aviso por email ao titular quando o MFA é reposto por comando (fase 21).

### Fase 11 — Esqueleto do painel web
- **11a** ✅ (make web-* e 219/219 OK; imagem de marca #111142 aplicada) Projeto React + TypeScript + Vite + Tailwind/shadcn em `web-admin/`, Docker (`make up` → http://localhost:5173), `make web-*`, CI. Tipos da API gerados a partir do OpenAPI (`make web-types`).
- **11b** (escrito, a aguardar testes) Ecrãs de login, MFA (TOTP, email, passkey, recuperação), aceitar convite, início e segurança. Sem lista de sessões ativas (a API não a tem). Menu por papel fica para os primeiros ecrãs de gestão.
- **11c** **Página inicial** com «és um clube e queres ser gestor?»: formulário (nome do clube, email de contacto, distrito/concelho/freguesia) e endpoint público que envia o pedido à GameHall por email, com limite por IP, proteção anti-robô e resposta sempre igual (`PAINEL_DECISOES.md` 1b). Listas de localidades a partir da CAOP.

### Fase 12 — Admin
- **12a** ✅ (240/240 e aprovar/rejeitar testados à mão) Módulo de **pedidos** + motor de **aprovação por dois admins** (ainda sem ecrãs; o ecrã vem na 12b).
- **12b** ✅ (backend 251/251; ecrãs, 21 testes web e teste manual OK) Criar clube, convidar gestor, transferir a conta. **Inclui o ecrã «Pedidos» do admin** (decidido 2026-11-21): lista por estado (por decidir, executados, rejeitados, cancelados, expirados), botões Aprovar (com reautenticação), Rejeitar (com nota) e Cancelar, e formulário para abrir pedidos (repor MFA, desativar admin). Menu do admin no painel.
- **12c** Suspender/reativar clube e torneio, em três partes (decidido 2026-11-22; suspender/retomar só por pedido de dois admins; reembolsos só como estado e registo «reembolso por fazer», o dinheiro vem na fase de pagamentos):
  - **12c-1** ⚠️ (escrito, a aguardar testes) servidor: `suspended_at` + regra central, trabalhos em segundo plano a ignorar torneios suspensos, pedidos suspender/reativar clube e suspender/retomar torneio, ecrãs Torneios e botões em Clubes. A cascata clube suspenso → torneios fica para a **13a** (os torneios ainda não têm `club_id`).
  - **12c-2** ⚠️ (escrito, a aguardar testes) Notificações aos jogadores e estados novos na app (a app aprende os estados/tipos ANTES de o servidor os mostrar; `PushTypes`/`EmailTypes`, `NOTIFICACOES.md`).
  - **12c-3** ⚠️ (escrito, a aguardar testes; âmbito reduzido por decisão de 2026-11-22: só cancelar torneio + tabela `refunds_due` + lista Reembolsos no painel + aviso aos jogadores; o formulário «Novo pedido» só oferece pedidos de contas) Fluxo de retoma (prazo suplementar de inscrições, devolver a escrita ao gestor) e cancelar torneio com reembolso por fazer (`PAINEL_DECISOES.md` 3b).
- **Planeado (a pedido do Hugo, 2026-11-22), página Torneios do admin:** filtro cumulativo por estado. Botões que se ligam/desligam (Inscrições abertas, Inscrições fechadas, A decorrer, Terminado, Suspenso); mostra os torneios em qualquer um dos escolhidos; sem nenhum ligado mostra todos; contador «X de Y torneios»; só no painel (filtra no browser a lista que já vem do servidor). Entra na parte de ecrãs do próximo passo, quando ele der «pode avançar».
- **Adiado (12c-3 reduzida):** «líder escolhe continuar» (48 h) ao retomar um torneio a decorrer, e devolver a escrita ao gestor (precisa do `club_id` dos torneios, 13a). Cascata clube suspenso → torneios na 13a.
- **12d** Definições: campos bloqueados, janelas de correção, taxa por defeito, ver auditoria.

### Fase 13 — Gestor: torneios
- **13a** Ligar torneios a clubes (os existentes passam para um clube «GameHall/demo») e **locais de jogo** por clube (`venues`; o local do torneio passa a ser o predefinido; ver `PAINEL_DECISOES.md` 5c).
- **13b** Criar/editar rascunho, regras numeradas, imagem.
- **13c** Bloqueios após o primeiro pagamento (simulado), publicar, aprovação do 1.º torneio.
- **13d** **Mudar a data do torneio é livre para o gestor** (sem pedido ao admin), com aviso aos jogadores; a «data de início» deixa de ser campo bloqueado. Cancelar, adiar, terminar torneio (o «torneio que nunca acaba»). **Retoma de torneio a decorrer** (3b): o gestor define novas datas, o líder de cada equipa escolhe continuar ou não (prazo por defeito 48 h, ajustável pelo admin), o gestor continua com quem aceitou ou encerra (reembolsa as equipas afetadas).

### Fase 14 — Formatos (lógica pura primeiro)
- **14a** Eliminatória (byes, emparelhamentos, 3.º lugar). **14b** Liga. **14c** Grupos + eliminatória e liga + eliminatória (avanço de equipas, melhores terceiros). **14d** Ida e volta (coluna `leg`), lista de desempates configurável do agregado (prolongamento, golos fora/em casa, penáltis, cartões, sorteio) e «decidido por». **14e** Mínimo/máximo de equipas e desistências (3–0). **14f** **Propostas automáticas de formato** a partir das equipas confirmadas (algoritmo, `FORMATOS_TORNEIO.md` 5b), configuração **por fase** e pré-visualização e confirmação (API e ecrã). Testes **por propriedades** de 2 a 64 equipas. **14g** Ajustes na app do jogador. **14h** **Durações, intervalo e prolongamento** com predefinições por modalidade (`FORMATOS_TORNEIO.md` 4c), alteráveis pelo gestor para todo o torneio (só antes do primeiro jogo) e validadas no servidor; prolongamento **ligado** por defeito nas eliminatórias. **14i** Equipa que se retira (`FORMATOS_TORNEIO.md` 6d): jogo «anulado» / «decidido administrativamente» e recálculo único de classificação e bracket. Grupos e fase de liga: anulam-se os resultados da equipa que sai; se sobrarem só as equipas necessárias para passar, passam todas; o gestor pode refazer os grupos. Eliminatória: o adversário avança (1–0).

### Fase 15 — Equipas no painel
- **15a** Ver equipas e jogadores (só nome, idade e género). **15b** Excluir equipa com regras violadas + aviso. **15c** Contestação (página nova na app do jogador + pedido + email aos admins). **15d** Troca de jogadores (limite 3, aviso ao gestor). **15e** Comunicados com limites.

### Fase 16 — Calendário
- **16a** **Verificador de conflitos** como **motor de regras** em classes puras (cada regra independente e com explicação, **propõe alternativas**), com testes exaustivos (bloqueios e avisos de `FORMATOS_TORNEIO.md` 6b). Sem o aviso de «jogos por dia». Reserva «tempo de jogo + intervalo + margem». **16b** API para marcar e mover jogos (o servidor valida sempre) e **remarcação em lote** com **uma só notificação por jogador** (o gestor pode continuar a mudar cada jogo à mão). **16c** Ecrã do calendário com os conflitos à vista. **16b** inclui `games.venue_id` (local do jogo) e o trigger de avisos passa a incluir o local. *(Sugestão automática do calendário: não é necessária por agora.)*

### Fase 17 — Árbitros
- **17a** Contas de árbitro (criadas pelo gestor), atribuição a torneios com permissões e expiração. **17b** Ficha de jogo online: golos, assistências, cartões, resultado, penáltis; **relógio automático ou manual** (começar/terminar cada parte; no modo manual a app só mostra «a decorrer» depois do primeiro clique), **minutos de descontos** escolhidos pelo árbitro/gestor durante o jogo e minuto com acréscimo («45+3'»). Alerta de jogo esquecido a decorrer. **17c** Plantéis por jogo, bracket, notas privadas. **17d** **Suspensões por cartões** (`SuspensionRules` pura, aviso na ficha, anulação pelo gestor). **17e** App do jogador mostra eventos e «suspenso» no plantel. **17f** **Jogo interrompido ou abandonado** (`FORMATOS_TORNEIO.md` 4e): estados novos, retomar / repetir / resultado administrativo, avisos, e o ciclo de vida do torneio a não terminar com jogos por resolver. Predefinição «continuar» (recomeça no minuto e resultado em que parou); em «repetir» os cartões não contam; sem prazo máximo; o intervalo real não tem limite.

### Fase 18 — Correções e votação
- **18a** Janelas e permissões de correção (árbitro 1 h, gestor 48 h, admin sempre). **18b** A votação **mantém-se** ao corrigir resultados (nada a anular; os prémios não se recalculam). **18c** Abrir/fechar rondas de votação no painel. **18d** Marca «corrigido» e recalcular classificação e bracket.

### Fase 19 — Highlights
- **19a** Armazenamento e upload (gestor por jogo ou no geral; árbitro se o gestor permitir; **ligação de envio** pública com **fila de validação** pelo gestor). **19b** Validação e conversão (vídeo: 1 min, 1080p; **fotos**: redimensionar e remover metadados, incluindo GPS). **19c** Moderação (admin elimina). **19d** Leitor na app do jogador.

### Fase 20 — Estatísticas e administração
- **20a** Estatísticas do gestor. **20b** Duplicar torneio. **20c** Eliminar contas (nome fica, dados apagados) e denúncias. **20d** Caixa de entrada de pedidos do admin.

### Fase 21 — Endurecimento
- **21a** Árbitro tolerante a falhas de rede (guarda e reenvia). **21b** Revisão de segurança (CSP, cabeçalhos, limites). **21c** Cópias de segurança e restauro. **21d** Teste de penetração.

### Fase final — Pagamentos reais
Só depois de tudo o resto: processador, métodos, comissão, reembolsos, faturas. Regras já em `PAGAMENTOS_REGRAS.md`.

## Requisitos transversais (da revisão do código, chat 3)
Encontrados ao ler o backend e a app. Cada um é feito na fase indicada.

| # | Fase | Requisito |
|---|---|---|
| 1 | 10a | O registo de jogador com email de staff tem de responder como «email já existe» (hoje daria erro 500 e revelaria que é staff). |
| 2 | 10b | O *fallback* da API exige `legal_ok` (JWT): as rotas de staff usam outro esquema, por isso cada uma declara política (teste que o garante). |
| 3 | 11 | O painel é um cliente de outra origem: CORS só para a origem do painel (com credenciais) e CSP própria para a parte estática. |
| 4 | 12c | Não existe estado «suspenso»: `suspended_at` + função central, em vez das ~15 comparações `== "registration_open"` no `TeamService`. |
| 5 | 12c | `RegistrationLifecycleService` (apaga equipas ao fechar inscrições), `GameStartingService` e `TournamentLifecycleService` ignoram torneios suspensos. |
| 6 | 12c, 15 | A app do jogador mostra estados e notificações desconhecidos em bruto: acrescentar estados e tipos novos **antes** de os ativar no servidor, e os tipos com dinheiro em `EmailTypes`. |
| 7 | 13a | `tournaments.organizer_name` passa a vir do clube; os torneios existentes e de demonstração vão para o clube «GameHall/demo». |
| 8 | 13b | `GET /games/{id}` não esconde jogos de torneios em rascunho (os outros endpoints escondem): corrigir antes de haver rascunhos reais. |
| 9 | 13c | O pagamento só bloqueia a linha da equipa: bloquear também a linha do torneio (`FOR SHARE` no pagamento, `FOR UPDATE` na edição) e testar em paralelo. |
| 10 | 13c | Hoje o pagamento só se simula por SQL (`dev_mark_paid.sql`): criar o fornecedor de pagamentos falso atrás de uma interface. |
| 11 | 13d | Torneios cancelados continuam acessíveis por id: tratar na função central do requisito 4. |
| 12 | 14 | O torneio termina sozinho quando não há jogos por jogar: gerar **todos** os jogos de todas as fases de uma vez, com equipas «por definir». |
| 13 | 14 | A classificação conta golos dos jogos: distinguir W.O. e vitórias administrativas (1–0) dos golos reais e dos marcadores. |
| 14 | 14, 16 | O trigger `gh_game_change_notify` dispara por jogo: gerar jogos sem data e agregar avisos nas remarcações em lote. |
| 15 | 17, 18 | `finished_at` depende de `updated_at` dos jogos: guardá-lo de forma explícita ou por trigger, para correções não mexerem na janela de 48 h. |
| 16 | 12–20 | Nunca há `DELETE` de clubes nem de torneios (cascata): só estados. FK `club_id` com `RESTRICT`. |
| 17 | 11c | O formulário de clubes é **público**: limite por IP, proteção anti-robô, escapar o texto no email e resposta sempre igual. |
| 18 | 13a, 16b | Local do jogo: hoje só existem `tournaments.location_*` e `games.field_name` (texto livre). Criar `venues` e `games.venue_id` (aditivo) e incluir o local no trigger de avisos. |
| 19 | 14h | Durações, intervalo e prolongamento: predefinições por modalidade em `platform_settings` e valores no torneio (limites 5–60 / 0–30 / 0–30; fixam-se quando se aplicam ao primeiro jogo); o calendário reserva tempo de jogo + intervalo + margem. |
| 20 | 19 | Fotos: ligação de envio pública (token com validade, revogável, limites por IP, tipo verificado, imagem recodificada) e fila de validação que nunca é pública; remover metadados (GPS); moderação pelo admin. Revisão de fotos e vídeos de menores **antes do lançamento** (`PAINEL_DECISOES.md` 17). |
| 21 | 18 | A votação já não se anula ao corrigir: remover da lógica e dos textos «votação anulada» e a aprovação de dois admins por esse motivo. |
| 22 | 13c | A «data de início» sai da lista de campos bloqueados; ao alterá-la, avisar os jogadores. |
| 23 | 17b | `game_events.minute` é um inteiro 0–130 sem período: acrescentar `period` e `minute_extra` (aditivo) e um registo por jogo com a hora real de início/fim de cada parte e os acréscimos. |
| 24 | 17b | Não encontrei nenhum sítio que ponha o jogo «a decorrer» automaticamente: passa a ser derivado do relógio (modo automático) ou do botão do árbitro (modo manual). Futsal: modo manual por defeito (tempo útil). O modo manual escolhe-se **por jogo**. |
| 25 | 14i | Jogos «anulados» e «decididos administrativamente» (1–0, sem eventos) têm de ser respeitados por `StandingsCalculator` e pelo recálculo do bracket. Nos grupos, a equipa que sai deixa de contar para a tabela (pontos e golos de e contra ela). |
| 26 | 17f | `TournamentLifecycleService` termina o torneio quando não há jogos `scheduled`/`running`/`postponed`: os estados novos (`interrupted`, `abandoned`) têm de contar como por resolver. O CHECK de `games.status` tem de ser substituído (os valores antigos continuam válidos) e o trigger de avisos tratar os estados novos. |
| 27 | 17f | A app do jogador tem de conhecer os estados e avisos novos (interrompido, abandonado, retomado, repetir) **antes** de o servidor os ativar. |

## O que bloqueia o quê
- **Para começar a fase 10:** a tua confirmação final depois de falares com a equipa. O chat 3 está fechado, com **um** ponto em aberto que não bloqueia a fase 10 (`PAINEL_DECISOES.md` 3b: predefinição para a equipa que não continua num torneio retomado).
- **Fase 14:** formatos decididos (equipa, 2026-11-16); só faltam os pontos ❓ de `FORMATOS_TORNEIO.md` 4c, 4d e 6d.
- **Pagamentos, retenção, IVA e faturas, contrato com clubes, campos finais do clube:** só bloqueiam a fase final.
- **Domínio:** não bloqueia; só é preciso antes de pôr o painel num servidor de teste.
