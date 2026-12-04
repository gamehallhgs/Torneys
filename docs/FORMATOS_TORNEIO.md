# GameHall Torneios — Formatos de torneio (rascunho para discussão)

O que o gestor poderá criar e parametrizar. Nada disto está implementado; **a classificação, o pódio e a lista de jogos já existem**
na app do jogador. Falta **gerar** os jogos e deixar o gestor **configurar**.
Legenda: ✅ decidido · 🟡 proposta · ❓ em aberto.
Última atualização: 2026-11-16 (equipa: fluxo do gestor, durações/intervalos/prolongamento com predefinições e alteráveis pelo gestor, relógio automático ou manual e descontos, propostas por algoritmo, verificador inteligente, sem aviso de «jogos por dia», datas livres, equipa que se retira).

## 1. Ponto de partida (o que já existe)
- `tournaments.format` aceita hoje: `single_elimination`, `double_elimination`, `groups_knockout`, `league`.
- `tournaments.tiebreakers` (ordem dos desempates), `has_third_place`.
- Modalidades: `football7`, `football9`, `football11`, `futsal` (todas com golos; um só motor de resultados).
- `games.stage`: `group`, `league`, `round`, `third_place`; `group_name`, `round_number`, `round_label`; penáltis nas eliminatórias; estados `scheduled`, `running`, `finished`, `cancelled`, `postponed`.
- `StandingsCalculator` (pontos 3/1/0, desempates: pontos, confronto direto, diferença de golos, golos marcados, golos sofridos, vitórias, fair play) e `PodiumCalculator`.
- **Falta:** gerar grupos, calendário e bracket; avançar equipas de fase; configuração pelo gestor; tratar desistências (W.O.).

## 2. Formatos pedidos (✅)
1. **Fase de grupos + eliminatórias** (variável com o número de equipas).
2. **Só eliminatórias.**
3. **Liga.**
4. **Liga + eliminatórias.**

O gestor **parametriza** cada um (ver secção 4). A estrutura proposta depende do número de equipas e o gestor pode alterá-la.

## 3. Um motor só: «fases»
Todos os formatos pedidos são combinações de **dois tipos de fase**:
- **Todos contra todos** (liga, ou grupos): cada equipa joga com as outras do mesmo grupo. **Liga = 1 grupo.**
- **Eliminatória**: quem perde sai.

| Formato | Fases |
|---|---|
| Grupos + eliminatórias | todos-contra-todos (G grupos) → eliminatória |
| Só eliminatórias | eliminatória |
| Liga | todos-contra-todos (1 grupo) |
| Liga + eliminatórias | todos-contra-todos (1 grupo) → eliminatória |

Ou seja, o formato 4 é o formato 1 com um só grupo. Dois motores (`todos-contra-todos` e `eliminatória`) cobrem tudo, e as ideias da secção 7 entram depois como tipos de fase novos, sem mexer nos existentes.
Na base de dados mantém-se `format` como «predefinição» e acrescenta-se a configuração das fases. O valor `league_knockout` é novo. ✅ `double_elimination` fica **fora da versão 1**: o valor existe no enum, mas não se oferece nem tem lógica.

## 4. Parâmetros que o gestor define

### Todos contra todos (liga / grupos)
| Parâmetro | Opções | Predefinição |
|---|---|---|
| Número de grupos | 1 (liga) a N, com sugestão automática | conforme a tabela da secção 5 |
| Voltas | 1 volta, ou ida e volta | 1 volta |
| Distribuição das equipas | sorteio com registo, por potes (cabeças de série), manual | sorteio |
| Pontos | vitória / empate / derrota | 3 / 1 / 0 |
| Desempates | ordem dos critérios (já existe) | pontos, confronto direto, diferença de golos, golos marcados |
| Quantos passam por grupo | 1, 2, 3… | 2 |
| Melhores terceiros (ou N-ésimos) | sim/não e quantos | não |

### Eliminatória
| Parâmetro | Opções | Predefinição |
|---|---|---|
| Emparelhamento | cruzado (1.º A × 2.º B), por classificação (1.º × último), sorteio, manual | cruzado após grupos; sorteio se for só eliminatória |
| Equipas que não são potência de 2 | «byes» (passam direto) para as melhores cabeças de série, ou ronda preliminar | byes |
| Jogo de atribuição do 3.º lugar | sim/não (já existe) | não |
| Empate (jogo único ou agregado) | ✅ **ordem de critérios definida pelo gestor**: prolongamento (opcional; duração predefinida por modalidade, secção 4c), golos fora, golos em casa, penáltis (já existem), cartões (fair play), sorteio. Critérios que não se aplicam (ex.: golos fora num jogo único) são ignorados. **O último critério tem de ser decisivo** (penáltis ou sorteio) | prolongamento (**ligado**, ✅ equipa 2026-11-16) → penáltis |
| Jogo único ou ida e volta | ✅ **configurável** | jogo único (sem ida e volta) |

### Ida e volta (eliminatória)
- ✅ Opcional por torneio. Cada confronto passa a ter 2 jogos (`leg` 1 e 2, coluna nova em `games`). O vencedor sai do **agregado**; se empatar, aplica-se a **lista de critérios do gestor** (tabela acima), na 2.ª mão quando for jogo (prolongamento, penáltis). **A final e o jogo do 3.º lugar nunca têm ida e volta.**

### Comum
- Jogadores por equipa (já existe), regras e desempates. **Duração do jogo, intervalo e prolongamento**: predefinidos por modalidade e alteráveis pelo gestor, para **todos** os jogos do torneio (secção 4c).
- Sorteios guardam a **semente** e ficam em auditoria, para ser possível mostrar que foi justo.

## 4b. Como o gestor cria o torneio (equipa, 2026-11-16)
- ✅ O gestor **tem de definir o formato**: por agora, um dos 4 da secção 2.
- ✅ **Formatos duplos** (grupos + eliminatórias, liga + eliminatórias): o gestor define **cada fase em separado** (grupos ou liga: nº de grupos, voltas, quantas passam; eliminatória: emparelhamento, ida e volta, 3.º lugar, desempates, prolongamento) e vê o **número de jogos** de cada fase.
- ✅ **Formatos únicos:** o mesmo, mas com **uma só fase**; nada para separar.
- ✅ O sistema **propõe formatos já definidos** a partir das equipas confirmadas (secção 5b); o gestor aceita ou ajusta.
- ✅ **Objetivo:** ser o mais prático possível para o gestor criar o torneio. Fluxo: escolher formato → (proposta automática) → ajustar parâmetros por fase → pré-visualização → confirmar.
- ✅ **Todos** os parâmetros da secção 4 são do gestor, incluindo duração, intervalo e prolongamento (com predefinições por modalidade, 4c).

## 4c. Duração dos jogos, intervalos e prolongamento (equipa, 2026-11-16)
✅ Cada modalidade tem **valores predefinidos** de tempo de jogo, intervalo e prolongamento, escolhidos de acordo com o que se usa em jogos reais. O **gestor pode alterá-los**, mas a alteração vale para **todos os jogos do torneio**: **não há jogos com durações diferentes no mesmo torneio.**

| Modalidade | Tempo regulamentar | Intervalo | Prolongamento (se ligado) | Pausa antes do prolongamento | Base |
|---|---|---|---|---|---|
| Futebol 7 | 2 × 25 min | 15 min | 2 × 5 min | 5 min 🟡 | Escolha da plataforma. As provas de futebol de 7 da FPF/associações que consultei usam 2 × 25 (Sub-9 a Sub-11) e 2 × 30 (Sub-12/13) e não preveem prolongamento; não há norma para adultos amadores. |
| Futebol 9 | 2 × 30 min | 15 min | 2 × 5 min | 5 min 🟡 | Escolha da plataforma (✅ equipa). Não encontrei regulamento oficial de futebol de 9. |
| Futebol 11 | 2 × 45 min | 15 min | 2 × 15 min | 5 min | IFAB Lei 7 e Lei 10; UEFA Champions League, art. 21: 2 períodos de 15 min e pausa de 5 min antes do prolongamento. |
| Futsal | 2 × 20 min de **tempo útil** | 15 min | 2 × 5 min | 5 min 🟡 | Leis do Futsal. O relógio **para** quando a bola sai, por isso o jogo real dura bem mais de 40 min (ver 4d). |

- ✅ Intervalo predefinido de **15 min** em todas as modalidades, ajustável (a lei permite até 15).
- ✅ O servidor valida limites quando o gestor altera (equipa, 2026-11-17): tempo por parte **5 a 60 min**, intervalo **0 a 30 min**, prolongamento **0 a 30 min** por período.
- ✅ (equipa, 2026-11-17) Os valores **fixam-se depois de aplicados ao primeiro jogo** (quando esse jogo começa); a partir daí não mudam, para nunca haver jogos com durações diferentes no mesmo torneio.
- 🔧 Guardam-se no torneio (tempo por parte, intervalo, prolongamento); as predefinições por modalidade ficam em `platform_settings`.
- 🟡 **O calendário não reserva só o tempo de jogo:** reserva «tempo de jogo + intervalo + margem» (a margem, para descontos e transições, é configuração da plataforma). Numa eliminatória com prolongamento ligado, o verificador **avisa** (não bloqueia) se o jogo seguinte no mesmo local começa antes do fim possível do prolongamento.
- Fontes: [IFAB Lei 7](https://theifab.com/laws/latest/the-duration-of-the-match), [FA, Lei 10 (prolongamento)](https://www.thefa.com/football-rules-governance/lawsandrules/laws/football-11-11/law-10---determining-the-outcome-of-a-match?pubDate=20250312), [FA, Futsal Lei 7](https://www.thefa.com/football-rules-governance/lawsandrules/laws/futsal/law-7---the-duration-of-the-match) e [desempate](https://www.thefa.com/football-rules-governance/lawsandrules/laws/futsal/procedure-to-determine-winner), [UEFA, Futsal](https://www.uefa.com/futsaleuro/news/02a1-1fb24e8f7cf0-770f187e1dd7-1000--football-vs-futsal-the-key-differences), [UEFA Champions League, art. 21](https://documents.uefa.com/r/Regulations-of-the-UEFA-Champions-League-2026/27/Article-21-Knockout-system-extra-time-and-penalty-shoot-outs-Online), [AF Porto, Futebol 7 (2022/23)](https://afporto.pt/wp-content/uploads/2022/09/Circular-AFP-no.55-2022-2023-Regulamento-Provas-C.D.-Futebol-Sete-1.pdf).

## 4d. Relógio do jogo e minutos de descontos (equipa, 2026-11-16)
- ✅ **Dois modos de contagem:**
  - **Automático:** a contagem calcula-se a partir da hora marcada e o jogo aparece «a decorrer» a partir daí.
  - **Manual:** o árbitro ou o gestor decide quando começa a 1.ª parte e a 2.ª (e as do prolongamento) carregando num botão. **Na app o jogo só aparece «a decorrer» depois de o árbitro carregar em «começar»**.
- ✅ **Minutos de descontos (acréscimos):** escolhidos **pelo árbitro ou gestor durante o jogo**, por parte (e por período do prolongamento). Podem ser atualizados enquanto a parte decorre. A app mostra «45+3'».
- ✅ Quem escolhe o modo (equipa, 2026-11-17): o torneio tem uma predefinição e o relógio manual é escolhido **por jogo** (árbitro ou gestor, antes de o jogo começar).
- ✅ **Futsal:** como o tempo é útil (o relógio pára), o modo é **manual por defeito** (equipa, 2026-11-17).
- 🔧 Impacto no código: hoje `game_events.minute` é um inteiro de 0 a 130 sem período, por isso não distingue 45+2 de 47. Acrescentar (aditivo) `period` e `minute_extra`, mais um registo por jogo com a hora real de início e fim de cada parte e os acréscimos. Não encontrei no código atual nenhum sítio que ponha o jogo «a decorrer» automaticamente; passa a ser derivado do relógio (automático) ou do botão (manual). O mesmo registo serve os dois modos.
- 🟡 **Jogo esquecido:** se um jogo está «a decorrer» muito depois do fim possível (tempo de jogo + descontos + prolongamento + margem), o gestor recebe um alerta. A plataforma **nunca fecha sozinha** o resultado.

## 4e. Jogo interrompido ou abandonado (🟡 proposta, a confirmar)
**Estado atual:** os jogos só têm `scheduled`, `running`, `finished`, `cancelled` e `postponed`. **Não está previsto** interromper nem abandonar um jogo a meio: o que desenhámos (relógio manual, intervalo, descontos) não cobre chuva, campo sem condições ou outro imprevisto.

**Intervalo sem limite (✅ equipa, 2026-11-17):** os 15 min servem só para **planear** o calendário. No jogo real o intervalo dura o que for preciso: no modo manual o árbitro/gestor carrega em «começar 2.ª parte» quando quiser; no modo automático, uma interrupção passa o jogo a manual nesse momento. Os limites de 4c aplicam-se ao intervalo **planeado**, não ao real.

**O que dizem os regulamentos**
- **UEFA Champions League, art. 27:** se um jogo não pode começar ou ser completado, joga-se, em regra, **no dia seguinte o tempo completo ou o que falta**; se não for possível, a administração fixa nova data, normalmente no mesmo estádio.
- **UEFA Liga dos Campeões Feminina, art. 29:** o jogo suspenso **recomeça onde parou**; as **sanções já aplicadas continuam válidas**; só restam as **substituições que ainda havia**; quem foi substituído ou expulso não volta.
- Nenhum dos textos que li fixa um limite de tempo para jogos que nunca se retomam.

**Proposta**
1. Dois estados novos: **interrompido** (parado, à espera de retoma no próprio dia) e **abandonado** (não continua hoje). Ambos guardam o **motivo** (mau tempo, campo sem condições, segurança, lesões ou falta de jogadores, outro + texto), o **minuto e o resultado** em que pararam e quem decidiu (árbitro ou gestor).
2. O árbitro ou o gestor tem «Interromper jogo» e depois «Retomar» ou «Abandonar jogo». A app mostra **«Interrompido»** ou **«Abandonado»** com o motivo e avisa os jogadores (**uma notificação**).
3. Depois de abandonado, o **gestor escolhe**: **(a) Continuar:** marca nova data e o jogo **recomeça no minuto e com o resultado em que parou** (mesmos plantéis, cartões e substituições já feitos); **(b) Repetir:** o jogo é anulado (eventos sem efeito) e joga-se de novo do início; **(c) Resultado administrativo**, se a culpa for de uma equipa (derrota 3–0, como já decidido para a desistência). **Predefinição: continuar**, como a UEFA.
4. Enquanto não houver decisão, o jogo conta como **por resolver**: o torneio **não termina**, a classificação não o conta e a votação não abre.
5. A nova data passa pelo verificador de calendário e avisa os jogadores como qualquer remarcação.
- ✅ (equipa, 2026-11-17) Predefinição **«continuar»**; em «repetir», os cartões do jogo anulado **não** contam para suspensões; **sem prazo máximo**: fica ao critério do gestor.
- 🔧 Código: requisitos 26 e 27 do `PLANO_DE_FASES.md`.

## 5. «Variável com o número de equipas» — sugestões automáticas (✅ entram na versão 1)
O sistema propõe uma estrutura a partir das equipas **confirmadas**; o gestor aceita ou muda. **A tabela abaixo são exemplos** (servem de testes), **não regras fixas**: a proposta é calculada por algoritmo (secção 5b). Exemplos para **grupos + eliminatórias** (passam 2 por grupo, salvo indicação):

| Equipas | Estrutura sugerida | Jogos de grupo | Eliminatória | Total (sem / com 3.º lugar) |
|---|---|---|---|---|
| 4 | liga de 1 grupo (+ final opcional dos 2 primeiros) | 6 | 0 ou 1 | 6–7 |
| 6 | 2 grupos de 3 | 6 | meias + final | 9 / 10 |
| 8 | 2 grupos de 4 | 12 | meias + final | 15 / 16 |
| 10 | 2 grupos de 5 | 20 | meias + final | 23 / 24 |
| 12 | 4 grupos de 3 | 12 | quartos + meias + final | 19 / 20 |
| 16 | 4 grupos de 4 | 24 | quartos + meias + final | 31 / 32 |

Só eliminatórias: N − 1 jogos (+1 se houver 3.º lugar). Liga com uma volta: N(N − 1) / 2 jogos (8 equipas = 28; 10 = 45; ida e volta o dobro).
Quando o número de equipas é estranho (7, 9, 11…), o sistema mostra as alternativas (grupos desiguais, byes, melhores terceiros) e o **número de jogos** de cada uma, para o gestor escolher com tempo e campos em mente.

## 5b. Como o sistema propõe formatos: algoritmo, não casos (equipa, 2026-11-16)
✅ **Sim, não é preciso listar todos os cenários.** Não se escreve uma regra por número de equipas: escrevem-se **poucos blocos gerais** que funcionam para qualquer N, e o resto é calculado.
1. **Todos contra todos para qualquer N** (método do círculo; com N ímpar uma equipa descansa em cada jornada). Ida e volta é repetir invertendo os campos.
2. **Grupos para qualquer N:** para um número de grupos G, distribuem-se as equipas o mais equilibradamente possível (tamanhos que diferem no máximo em 1).
3. **Eliminatória para qualquer N:** o quadro tem a menor potência de 2 ≥ N e os **byes** vão para as melhores cabeças de série; os emparelhamentos seguem a ordem padrão de sementes e, depois dos grupos, evitam repetir adversários do mesmo grupo na 1.ª ronda quando é possível.
4. **Quantos passam por grupo:** calcula-se o que falta para encher o quadro (inclui «melhores terceiros» e byes) em vez de se escolher a dedo.
5. **Propostas:** o sistema gera as combinações válidas (nº de grupos, quantos passam, byes ou melhores terceiros), **pontua-as** (mínimo de jogos por equipa, total de jogos, equilíbrio dos grupos, nº de byes, dias e campos disponíveis) e mostra as **2 ou 3 melhores** com o número de jogos. O gestor escolhe e ajusta.
6. **Testes por propriedades** em vez de tabelas de casos: para N de 2 a 64 verifica-se que nenhuma equipa joga contra si, que ninguém repete adversário na mesma fase, que o quadro fecha com um campeão, que o nº de jogos bate com a fórmula, etc. A tabela da secção 5 fica como exemplos de referência.
- Isto é **cálculo determinístico e explicável** (o gestor vê porquê), não inteligência artificial.

## 6. Regras de vida do torneio (🟡)
- **Quando se gera:** depois de fechar as inscrições, o gestor vê uma **pré-visualização** (grupos, bracket, número de jogos) e confirma. Pode gerar de novo até ao primeiro jogo começar; depois só o admin altera a estrutura.
- **Mínimo e máximo de equipas** ✅ definidos pelo gestor (coluna nova `min_teams`; o máximo é o das vagas que já existe). Quando as inscrições fecham: se há equipas confirmadas **≥ mínimo**, o gestor pode gerar o torneio com as que há (a estrutura sugerida adapta-se); se há **menos**, o torneio não arranca e o gestor decide entre **prolongar as inscrições** ou **cancelar** (reembolsos só na fase de pagamentos). A comissão não muda: calcula-se sobre as vagas. 🟡 O mínimo pode baixar-se sempre, mas não subir depois do primeiro pagamento.
- **Equipa excluída ou desistente depois de gerado:** ✅ **derrota administrativa**: os adversários ganham por **3–0** os jogos que faltam e, em eliminatória, **passam à fase seguinte**. Os jogos já jogados mantêm-se. Os golos 3–0 não contam para marcadores nem cartões. **Exceção (chat 3):** a equipa que **escolhe não continuar** depois da **suspensão e retoma** do torneio não dá 3–0: aplica-se a proposta da secção 6d.
- **Calendário:** ✅ versão 1 **manual** (o gestor marca data, hora e campo de cada jogo) com **gestão de conflitos** (secção 6b). ✅ **O gestor tem liberdade total para mudar a data do torneio e as datas dos jogos, sem pedido ao admin**; as consequências são do clube (`PAINEL_DECISOES.md` 5). Mudar data, hora ou campo já avisa os jogadores (já existe). A **estrutura** proposta automaticamente (secção 5b) entra na versão 1. ✅ **Sugestão automática do calendário: não é necessária por agora** (equipa, 2026-11-16).
- **Eliminatórias:** os jogos da ronda seguinte aparecem com equipas «por definir» (`home_team_id` nulo, como já está) e preenchem-se quando a ronda anterior acaba.
- **Disciplina (cartões):** ✅ **suspensões automáticas na versão 1** (secção 6c).
- **Regra de correção:** se corrigir um resultado altera quem passa à fase seguinte (grupos → eliminatória), só o admin o faz depois de a fase seguinte começar.

## 6b. Conflitos de calendário (parte crítica)
Todo o calendário passa por um **verificador de conflitos**, em classes puras e com testes exaustivos (é onde mais coisas podem correr mal). Ao marcar ou mover um jogo, o gestor vê logo os problemas.

✅ **O verificador é «inteligente» (equipa, 2026-11-16)**, no sentido de um **motor de regras**, não de uma lista fixa de casos:
- Cada regra é uma **função independente** que recebe o calendário e devolve conflitos **com explicação** («a equipa A já joga às 15:00 no campo 2»). Acrescentar uma regra não obriga a mexer nas outras.
- **Propõe alternativas:** quando há conflito, sugere os horários livres mais próximos em que a equipa, o local/campo e (se houver) o árbitro estão livres.
- Os recursos são genéricos (equipa, **local + campo**, árbitro, dependência de jogos), por isso funciona com qualquer formato e número de equipas.
- O mesmo motor serve depois para a **sugestão automática** do calendário (procura por tentativas, escolhendo a combinação com menos avisos). É **busca com regras, determinística e explicável**, não aprendizagem automática.

**Bloqueios** (não se grava sem resolver):
- A **mesma equipa em dois jogos que se sobrepõem** (considerando a duração do jogo e do prolongamento possível).
- O **mesmo local e campo ocupados** por dois jogos ao mesmo tempo (o tempo reservado inclui intervalo e margem, ver 4c).
- Um jogo de eliminatória marcado **antes** dos jogos de que depende (os da ronda anterior).
- Um jogo **fora das datas do torneio**.
- O **mesmo árbitro** em dois jogos ao mesmo tempo (quando houver árbitros atribuídos).

**Avisos** (o gestor pode confirmar mesmo assim, com registo):
- **Descanso mínimo** entre dois jogos da mesma equipa (configurável, ex.: 60 min).
- Jogo fora do horário habitual do campo.
- Jogo marcado já **depois de uma equipa ficar eliminada ou suspensa** (informativo).

✅ **O aviso «mais de X jogos da mesma equipa no mesmo dia» foi retirado** (há torneios de 1 ou 2 dias). O descanso mínimo entre jogos continua a ser um aviso configurável.
✅ **(2026-11-16)** Mesmo com liberdade total nas datas, os **bloqueios físicos** (mesma equipa ou mesmo local e campo em dois jogos ao mesmo tempo, jogo da eliminatória antes dos que dependem dele) **mantêm-se para o gestor**: são impossibilidades, não preferências. Só os **avisos** se podem confirmar à vontade.

Regras: o verificador corre no servidor (nunca só no ecrã); mudar o calendário de um jogo com jogadores avisados volta a notificá-los (já existe); jogos `cancelled` e `postponed` não ocupam campo.

## 6d. Equipa que se retira a meio: o que dizem os regulamentos e regra adotada (✅ equipa, 2026-11-17)
**O que consultei**
- **CAF, Taça das Nações Africanas, art. 61 e 85:** se a equipa se retira **antes de cumprir metade** dos seus jogos de grupo, **anulam-se os resultados de todos os jogos** em que participou. Se já cumpriu metade, os jogos que faltam são dados como **perdidos por 3–0** e os já jogados mantêm-se. Quem se recusa a jogar é excluído e aplica-se o mesmo.
- **UEFA, Regulamento Disciplinar 2024, art. 27:** quem causa um jogo não se realizar ou não se completar perde por **3–0** (**5–0** no futsal); se o resultado real for pior para a equipa faltosa, **mantém-se o real**.
- **FIFA, Campeonato do Mundo 2026, art. 6:** retirar-se depois de começar dá lugar a multas e medidas disciplinares (incluindo substituição por outra seleção); **não fixa** o que acontece aos resultados.
- **UEFA Champions League, art. 21:** prolongamento de 2 × 15 min, com pausa de 5 min, e depois penáltis. Não consegui abrir o artigo da Champions sobre desistências, por isso não afirmo o que diz.
- Em todos os exemplos o 3–0 é uma **sanção** a quem falta. Na GameHall a equipa sai por escolha **depois de o torneio ser suspenso** (não por culpa dela), por isso não faz sentido sancionar: é a razão do 1–0 neutro que a equipa propôs.

**Regra (aplica-se uma só vez, quando o prazo de resposta fecha ou o gestor confirma)**
1. **Fase de grupos (✅ equipa, 2026-11-17):** se a equipa se retira ou é excluída **antes do fim da fase de grupos**, **todos os resultados dos jogos já disputados por ela são anulados**: os pontos e os golos marcados ou sofridos contra ela **deixam de contar** para a tabela, e o grupo passa a ser disputado **apenas pelas equipas restantes**. É a regra do Campeonato do Mundo, tal como a equipa a indicou (não consegui confirmar o artigo na minha pesquisa; o resumo que li da FIFA, art. 6, só fala de multas e medidas disciplinares). **Substitui** a «regra da metade» da CAF nos grupos. ✅ A **fase de liga** (liga + eliminatórias) segue a mesma regra dos grupos. ✅ Se num grupo **sobrarem 2 equipas**, o gestor decide; a predefinição é **deixar passar as duas**, mas pode **refazer os grupos**. ✅ Regra geral (equipa, 2026-11-17): se sobrarem **apenas as equipas necessárias para passar** (ou menos), **passam todas**; o gestor pode sempre refazer os grupos.
2. **Eliminatória (✅):** o adversário **avança** (vitória administrativa 1–0). Se ainda não havia jogo, é um *bye*.
3. **As duas equipas de um jogo saem:** o jogo **ignora-se**; a equipa da ronda seguinte que o esperava avança sem jogar e o bracket recalcula-se.
4. **Antes de qualquer jogo da fase:** a equipa é simplesmente retirada e a fase gera-se de novo com as restantes.
5. Se o torneio ficar abaixo do **mínimo de equipas**, o gestor pode encerrá-lo (`PAINEL_DECISOES.md` 3b).
- 🔧 Código: marcar o jogo como «anulado» ou «decidido administrativamente» (sem eventos) e um cálculo único de classificação e bracket que respeite essas marcas (liga com 14e).
- ✅ A equipa confirmou esta regra em 2026-11-17 (grupos como acima; eliminatória, ambas saem e mínimo de equipas como na proposta).

## 6c. Suspensões por cartões (versão 1)
- Os cartões já ficam guardados (`game_events`) e o fair play já os conta.
- ✅ Regras **configuráveis por torneio** (predefinições): **vermelho direto = 1 jogo de suspensão**; **2 amarelos acumulados em jogos diferentes = 1 jogo**; **2.º amarelo no mesmo jogo = vermelho**; **os amarelos reiniciam quando começa a eliminatória** (configurável).
- A suspensão cumpre-se **no jogo seguinte da equipa no mesmo torneio** (não passa de um torneio para outro). Se a equipa não tem jogo seguinte, não há nada a cumprir.
- A **ficha do árbitro avisa** quando um jogador suspenso é inscrito, e o **gestor pode anular uma suspensão** com motivo (fica em auditoria).
- Na **app do jogador**: aviso de «suspenso» no plantel, e o líder não deve conseguir escolhê-lo como titular (ou vê um aviso claro). 🔧 Mexe em `SquadRules`.
- Lógica em classe pura (`SuspensionRules`) com testes; entra no plano na fase 17.

## 7. Ideias (ficam para depois da versão 1)
✅ **Nenhuma entra na versão 1.** Por ordem de valor para torneios amadores:
1. **Taça e Plate (consolação):** as equipas que não passam dos grupos jogam uma eliminatória secundária. Garante **jogos a todas as equipas**, o que importa quando cada uma pagou inscrição. É a minha recomendação para a primeira extensão.
2. **Formato livre:** o gestor cria os jogos à mão e define a classificação, para qualquer formato que não exista. É a **rede de segurança** quando um clube quer algo fora do comum.
3. **Melhores terceiros** (já nos parâmetros): permite grupos desiguais sem prejudicar ninguém.
4. **Sistema suíço:** rondas fixas, cada ronda emparelha equipas com pontuação parecida. Ótimo com muitas equipas e pouco tempo. Mais complexo de explicar aos jogadores.
5. **Dupla eliminação:** cada equipa só sai à segunda derrota. Todas jogam pelo menos 2 jogos. Já existe no enum; **decidido: fora da versão 1**.
6. **Festival de um dia:** jogos curtos (10–15 min) em grupos e finais no mesmo dia, com calendário por horas.
7. Ida e volta e golos fora: **já entram na versão 1** como critérios de desempate configuráveis (secção 4).
8. **Cabeças de série por histórico** (resultados de edições anteriores do mesmo clube), ligado à «duplicar torneio».

## 8. Impacto no código (para planear)
- **Backend:** módulo novo `Formats` com classes **puras** (sem base de dados) e muitos testes unitários: gerar jogos de liga/grupos (método do círculo), gerar bracket com byes, emparelhamentos cruzados, avançar equipas. Endpoints de pré-visualização e de confirmação. A classificação e o pódio **não mudam**.
- **Painel do gestor:** assistente «escolher formato → parâmetros → pré-visualização → confirmar», e depois o calendário.
- **App do jogador:** já mostra grupos, eliminatórias e classificação; verificar `league_knockout`, «melhores terceiros» e (mais tarde) a Taça/Plate.
- **Desempates de eliminatória:** cada confronto guarda **como foi decidido** (agregado, prolongamento, golos fora, penáltis, cartões, sorteio) e a app mostra-o (ex.: «venceu nos penáltis»); `PodiumCalculator` e o avanço de equipas usam esse resultado.
- **Testes:** como a lógica é pura, cada formato valida-se sem Docker e com tabelas de casos (4, 5, 6, 7, 8… 32 equipas).

## 9. Decisões da ronda de 2026-11-06 (alguns pontos revistos em 9b)
1. ✅ As **modalidades** ficam as que existem (futebol 7, 9, 11 e futsal). Outras mais tarde.
2. ✅ **Ida e volta** nas eliminatórias: **configurável**, predefinição **sem** ida e volta.
3. ✅ **Prolongamento** nas eliminatórias em caso de empate: **opcional**, e depois penáltis.
4. ✅ **Equipa que desiste:** os adversários ganham **3–0** e **passam à fase seguinte**.
5. ✅ **Calendário:** versão 1 **manual com gestão de conflitos** (parte crítica, ver secção 6b). Sugestão automática fica para depois.
6. ✅ **Suspensões por cartões** entram na **versão 1**.
7. ✅ O **gestor** configura o **número mínimo e máximo de equipas**.
8. ✅ **Dupla eliminação** fora da versão 1.
9. ✅ Versão 1 **simples** no calendário e nos formatos: só os 4 formatos pedidos. As ideias da secção 7 ficam para mais tarde.

## 9b. Decisões da equipa (2026-11-16)
1. ✅ O gestor **define o formato** (um dos 4). Em formatos duplos define **cada fase em separado**; nos únicos há uma só fase. O sistema propõe formatos já definidos (4b).
2. ✅ **Todos os parâmetros** são do gestor, incluindo duração, intervalo e prolongamento (predefinidos por modalidade; a alteração vale para todo o torneio, 4c).
3. ✅ **Prolongamento** nas eliminatórias em caso de empate: **ligado por defeito**.
4. ✅ **Predefinições:** futebol 7 = 2 × 25, futebol 9 = 2 × 30, futebol 11 = 2 × 45, futsal = 2 × 20 (tempo útil); **intervalo 15 min**; prolongamento: futebol 11 = 2 × 15, futsal, futebol 7 e 9 = 2 × 5.
5. ✅ **Propostas automáticas** de estrutura a partir das equipas confirmadas, calculadas por **algoritmo** (5b).
6. ✅ **Verificador de calendário inteligente**: motor de regras que propõe alternativas (6b).
7. ✅ **Retirado** o aviso «mais de X jogos da mesma equipa no mesmo dia».
8. ✅ **Datas do torneio e dos jogos livres** para o gestor, sem pedido ao admin.
9. ✅ **Local do jogo** (`PAINEL_DECISOES.md` 5c).
10. ✅ **Sugestão automática do calendário:** não é necessária por agora.
11. ✅ **Bloqueios físicos** do verificador mantêm-se para o gestor.
12. ✅ **Relógio do jogo:** automático ou manual; descontos escolhidos pelo árbitro/gestor durante o jogo (4d).
13. ✅ Equipa que não continua depois de uma suspensão: secção 6d (grupos: anulam-se os resultados; eliminatória: o adversário avança, 1–0 neutro).

## 10. Pontos confirmados em 2026-11-06
1. ✅ A **final** e o jogo do **3.º lugar** nunca têm ida e volta.
2. ✅ Na ida e volta decide o **agregado**. Se empatar, **o gestor escolhe como desempatar** (e a ordem): prolongamento, golos fora, golos em casa, penáltis, cartões (fair play) ou sorteio.
3. ✅ Na derrota administrativa (3–0) os **golos não contam** para marcadores nem cartões; os jogos já jogados mantêm-se.
4. ✅ **Mínimo de equipas:** para o gestor é uma regra (pode baixar sempre; **não pode subir depois do primeiro pagamento**). **Os admins podem configurar** este parâmetro, como os restantes da lista de campos bloqueados.
5. ✅ **Cartões:** os amarelos acumulados **reiniciam** quando começa a eliminatória por defeito, **configurável** por torneio.
6. ✅ O gestor é quem configura mínimo e máximo de equipas (o «líder» é o capitão de uma equipa).

---

## Atualização 2026-11-30 (passo 14d) — substitui o que está acima sobre desempates

- **Eliminatória** (jogo único ou agregado): resultado → prolongamento (se ligado) → penáltis. Sem golos fora, sem golos em casa, sem cartões e sem sorteio. Os penáltis são sempre o último recurso.
- **Classificação de liga e grupos**: pontos, diferença de golos, golos marcados, golos marcados fora de casa, vitórias, vitórias fora de casa, desempenho dos adversários (pontos, diferença de golos, golos marcados), fair play (amarelo 1, vermelho 3). Sem confronto direto. Empate total: o gestor decide à mão.
- **Campo neutro**: interruptor por torneio (ligado por defeito); ligado, os critérios «fora de casa» não se aplicam.

