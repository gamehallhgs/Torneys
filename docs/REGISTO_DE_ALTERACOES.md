# GameHall Torneios — Registo de alterações (desenvolvimento)

Registo temporal do que foi feito em cada passo, para poderes verificar. Cada entrada diz: **o quê**, **onde**, **como foi verificado** (e o que **não** foi), **como testar à mão**, **o que pode partir** e **que log colar** se algo correr mal.
Legenda: ✅ verificado a sério · ⚠️ escrito mas **não compilado nem executado** · 🟡 decisão tomada por mim, a confirmar.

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
