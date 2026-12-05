# Revisão do agendamento de pedidos: catálogo consolidado (29/11/2026)

## 1. Veredito

- **28 BUGS** confirmados ou rebaixados: P0 0, P1 0, **P2 4**, P3 24. Back 11, front 17. F-18 foi refutado.
- P2: vaga presa (B-01), pedido sai na hora (F-01), hora errada fora de Brasília (F-02), motivo da recusa some (F-03).
- Prova: 24 bugs com teste vermelho e 4 só por leitura (B-09, F-07, F-08, F-14). Nada foi visto em navegador.
- Negativos: front 20 falhas em 52; aplicação 4 em 11; Postgres 16 em 48 (15 esperadas, N-43 sem resultado); API 4 em 12.
- **REPOSITÓRIO PÚBLICO: não publicar B-05 e B-05x sem decisão.**

## 2. Base e método

- Base: origin/master e2378bef9, 29/11/2026. Código de produto sem alteração.
- Escala: P0 perde dinheiro, dado ou tenant. P1 pedido errado sem contorno. P2 com contorno. P3 menor.
- Achados do back: só leitura. Achados do front: leitura e 52 casos no Node, em America/Sao_Paulo, UTC e Asia/Tokyo.
- Negativos .NET: filtro `NegAgendamento`. Postgres só por Testcontainers local.
- Bancas sem o contexto da sessão autora. A do back repetiu o .NET sem o N-43: aplicação 11 testes e 4 falhas; Postgres 47 e 15. A do front repetiu o Node em São Paulo e UTC, com os mesmos resultados.
- Onde banca e achado original divergem, vale a banca. A severidade antiga aparece como "era".
- Abreviações: `App/` = `EasyStock.Application/`, `Pg/` = `EasyStock.Infra.Postgre/`, `Api/` = `EasyStock.Api/`, `Dom/` = `EasyStock.Domain/`, `Web/` = `EasyStock.Web/`.
- Com hífen (F-16) é bug. Sem hífen (F16) é caso de teste do front.

## 3. Bateria

### Suítes existentes

| Suíte | Resultado | Pulados |
|---|---|---|
| Domínio | 2584 ok | 0 |
| Aplicação | 5665 ok | 0 |
| API unit | 2588 ok | 0 |
| Web unit | 372 ok | 0 |
| Integração Postgres do escopo | 96 ok | 0 |
| Console (provas do escopo) | 18 ok; 1 excetuada pelo próprio script (`prova-2395-entregas-navegador`, exige API e banco reais) | 0 |
| PWA | 575 testes em 6 rodadas: 2 verdes (574 ok) e 4 com 1 falha cada, não sempre a mesma (#3190 duas vezes, #3257 uma, uma não identificada em UTC). Mesmo código com resultado diferente: teste dependente de tempo, fora do agendamento | 1 |
| Integração API do escopo | 147 ok, 0 falhas (150 testes, 70 min) | 3 (fixtures manuais de navegador em `PedidoConversaConcorrenciaTests`) |

Total .NET existente: 11.452 ok, 0 falhas, 3 pulados.

Saídas resumidas em `anexos-agendamento-2026-11-29/saidas-suites.txt`.

### Testes negativos

| Frente | Casos ou testes | Passaram | Falharam | Pulados |
|---|---|---|---|---|
| Front (Node) | 52 | 32 | 20 | não medido |
| Aplicação | 11 | 7 | 4 | 0 |
| Postgres | 48 | 32 | 16 | 0 |

API (negativos): 12 testes, 8 passaram, 4 falharam, 0 pulados. Falhas: N-28 duas vezes (corpo sem a data apaga o agendamento, B-10), N-37 (confirma B-01 por HTTP) e N-39 (confirma B-08).

- Front: 32 passaram em todos os fusos em que rodaram. Das 20 falhas, 17 ocorrem em São Paulo e 3 só fora (W02, P01, P07). C09 rodou só em São Paulo.
- Postgres: 15 falhas pelo motivo esperado. O N-43 travou e não mediu o produto.
- Falhas que são melhoria, não bug: N-08 (M-03), N-25 (M-06) e P06 (MF-01).

### Casos não implementados ou parciais

| Caso | Assunto | Estado nos anexos |
|---|---|---|
| N-12 | checkout com data inválida | não implementado |
| N-15 | checkout em janela lotada | não implementado |
| N-23 | job de abandonados contra pagamento | não implementado |
| N-17 | disputa da última vaga | parcial: usa `OcuparAsync`, não o checkout inteiro |
| N-35 | liberar a vaga uma vez | parcial: só cancelamento; recusa, abandono e cobrança vencida não medidos |
| N-43 | falha na troca pela comanda | inconclusivo; a forma atual cobre menos que a comanda |
| C09 | prazo de 15 s | parcial: um fuso só |

## 4. Bugs

Na coluna de conserto, "não medido" quer dizer que nenhum anexo sugere conserto.

| Id | Severidade | O que acontece | Onde (arquivo:linha) | Prova | Conserto sugerido |
|---|---|---|---|---|---|
| B-01 | P2 | O celular cancela o pedido, mas a vaga de entrega continua ocupada. | `Api/Mobile/Services/Linkers/OrderLinker.cs:248` e `:415-424` | teste vermelho N-37 | Sugestão do coordenador: o cancelamento vindo do aparelho passar por `EfeitosCancelamentoPedido`. |
| F-01 | P2 | "Agendar para depois" sem data cria pedido para agora, sem aviso. | `Web/Views/Pedidos/Index.cshtml:1484` e `:1730-1732` | teste vermelho W01 | Sugestão do coordenador: exigir a data em `motivosBloqueio` quando "Agendar para depois" estiver marcado. |
| F-02 | P2 | Fora do horário de Brasília, o Web cria a entrega na hora errada. | `Web/Views/Pedidos/Index.cshtml:1731`; `Web/Controllers/PedidosController.cs:245` | teste vermelho W02 | MF-05: mandar a hora digitada e converter no servidor. |
| F-03 | P2 | Janela que deixou de valer vira "não sei se o pedido foi criado". | `CheckoutCoreService.cs:387,395`; `AtendimentoComandaController.cs:147-156`; `aplicacao/api/comanda.js:207` | teste vermelho C03 | MF-04: mostrar o motivo da API ou dar código próprio à recusa. |
| B-02 | P3 (era P2) | Mudou a data e o pedido continua confirmado pelo cliente, sem o alerta. | `Dom/Entities/Pedido.cs:254-276`; `VigiarOperacaoUseCase.cs:121-125` | teste vermelho N-34 (2) | não medido |
| B-03 | P3 | Data puxada para perto faz o sinal ser recusado ou deixa pedido sem pagamento na fila. | `App/Services/Pedidos/QuitacaoPedido.cs:39` e `:157` | teste vermelho N-32, N-33 | não medido |
| B-04 | P3 (era P2) | Três avisos à equipe saem na data antiga do pedido do celular, e não na nova. | `Pg/Notifications/Agendamento/LembretesPedidoAgendadoTick.cs:68-82` | teste vermelho N-40 (2) | não medido |
| B-05 | P3 (era P2) | O banco não impede uma empresa de ler e mudar vagas de outra; não foi achado caminho pela API. | `RlsTabelasFilhasBabaRo.cs:14-31` (falta `vaga_ocupada`) | teste vermelho N-44 (4), controle N-45 | Migration no molde de `RlsTabelasFilhasBabaRo` e guarda estendida às tabelas filhas. |
| B-05x | P3 (novo) | Os bloqueios de entrega também estão sem essa trava no banco. | `AddStorefront.cs:569-574`; `RlsTabelasFilhasBabaRo.cs:14-31`; `BloqueioEntregaConfiguration.cs` | teste vermelho N-44 política | A mesma migration, incluindo `bloqueio_entrega`. |
| B-06 | P3 | O histórico mostra 17:00 quando a escolha foi 14:00. | `AlterarAgendamentoPedidoUseCase.cs:60-61` | teste vermelho N-42 | não medido (causa: falta converter para Brasília) |
| B-07 | P3 | O lembrete não volta ao retornar à data antiga, ou fica com a hora velha. | `AvaliarLembretesUseCase.cs:77` e `:92` | teste vermelho N-41 (2) | não medido |
| B-08 | P3 | Nova data enviada pelo celular não chega ao pedido do sistema. | `Api/Mobile/Services/Linkers/OrderLinker.cs:141` | teste vermelho N-39 | não medido |
| B-09 | P3 | Falha no meio da troca pela comanda pode gravar a data nova com a vaga antiga. | `ConfirmarAlteracaoComandaUseCase.cs:331-338`; `TrocarJanelaPedidoUseCase.cs:78-101` | só leitura (N-43 inconclusivo) | não medido (causa: falta descartar alterações pendentes) |
| B-10 | P3 (era M-01) | Pedido de reagendamento sem o campo da data responde 200 e apaga o agendamento. Nenhuma tela atual dispara; só integração, script ou Swagger. | `AlterarAgendamentoPedidoUseCase.cs:11,55`; `Api/Controllers/PedidosController.cs:151` | teste vermelho N-28 (2) | `[property: JsonRequired]` em `AgendadoParaEm`; manter `null` explícito removendo. Não fecha o F-07. |
| F-04 | P3 (era P2) | Janela lotada ou sumida continua escolhida, com o botão ligado. | `aplicacao/useReagendamentoPedido.js:35,44-45,54`; `componentes/EscolhaJanelaPedido.jsx:28` | teste vermelho R03, R05 | MF-02: limpar a escolha, reler vagas e avisar a lista. |
| F-05 | P3 (era P2) | Depois de falha no reagendamento, a tela não relê e mostra o dado antigo. | `useReagendamentoPedido.js:44-45`; `aplicacao/api/comanda.js:359-364` | teste vermelho R04, C02 | MF-02: reler e avisar a lista em qualquer falha. |
| F-06 | P3 (era P2) | Ano com 5 dígitos derruba a agenda de encomendas. | `aplicacao/useAgendaEncomendasApi.js:13` | teste vermelho F16 | MF-03: validar a data antes de `somarDiasIso`. |
| F-07 | P3 (era P2) | Data com ano acima de 9999 apaga o agendamento de pedido sem vaga. | `Web/Controllers/PedidosController.cs:242-245` | só leitura | MF-05: checar `ModelState`. |
| F-08 | P3 (era P2) | O Web oferece "Reagendar" em pedido com vaga e sempre recusa. | `Web/Views/Pedidos/Detail.cshtml:143-156`; `AlterarAgendamentoPedidoUseCase.cs:48-49` | só leitura | MF-06: esconder o botão e apontar para o Console. |
| F-09 | P3 | Demora de 15 s aparece como "Sem conexão", e a troca pode ter sido gravada. | `infra/api/comandaApi.js:227`; `infra/api/prazo.js:18`; `cliente.js:155` | teste vermelho C09 | não medido |
| F-10 | P3 | Segunda janela escolhida durante o envio mostra sucesso, mas só a primeira vai. | `aplicacao/api/comanda.js:83` | teste vermelho C01 | não medido |
| F-11 | P3 | Resposta vazia mostra erro interno em inglês. | `infra/api/comandaApi.js:218-221`; `useReagendamentoPedido.js:36` | teste vermelho R07, R08 | não medido |
| F-12 | P3 | O aviso de sucesso antigo continua depois de trocar o dia. | `useReagendamentoPedido.js:52` | teste vermelho R06 | não medido |
| F-13 | P3 | Tela aberta na virada do dia continua em "ontem". | `useReagendamentoPedido.js:7`; `useAgendaEncomendasApi.js:7`; `features/ficha-cliente/SeletorJanelaApi.jsx:35` | teste vermelho R13, F17 | não medido (o achado cita que `useEntregasApi.js:85-90` já trata) |
| F-14 | P3 | O rascunho guarda uma janela que saiu da lista. | `features/ficha-cliente/SeletorJanelaApi.jsx:44`; `app/NovoPedidoJanela.jsx:70` | só leitura | não medido |
| F-15 | P3 | Ano com 5 dígitos na criação do pedido gera erro "Invalid time value". | `Web/Views/Pedidos/Index.cshtml:1731` | teste vermelho W03 | MF-01: pôr `max` no campo. |
| F-16 | P3 | O app do celular grava e mostra a hora no fuso do aparelho. | `Api/wwwroot/pwa/js/app-nucleo.js:1993` e `:13935-13941` | teste vermelho P01, P07 | não medido |
| F-17 | P3 | O selo do app não mostra o mês. | `Api/wwwroot/pwa/js/app-nucleo.js:1999` | teste vermelho P02 | não medido |

## 5. Detalhe dos P2

### B-01: vaga presa

- Cenário: pedido nascido no celular ganha vaga pelo Console. O aparelho envia "cancelado".
- Causa: `OrderLinker.cs:248` grava o status sem `EfeitosCancelamentoPedido` (`:415-424`). `TrocarJanelaPedidoUseCase.cs:59-105` não filtra origem.
- Efeito: a vaga segue contando, a janela lota antes da hora e o cancelado fica na agenda de entregas.
- Contorno: só aumentar a capacidade da janela, o que vale para todas as semanas. Não há saída pelo produto.
- Prova: N-37 vermelho com dispatcher, `OrderLinker` e use case reais.

### F-01: agendado vira imediato

- Cenário: a operadora marca "Agendar para depois", não preenche a data e cria.
- Causa: `Index.cshtml:1484` ignora `agendarAtivo`; `:1730-1732` envia `agendadoParaEm=null`.
- Efeito: o pedido sai para agora e movimenta estoque.
- Contorno: usar "Agendar" no detalhe, se alguém notar. O achado original o chama de P2 mais perto de P1.
- Prova: W01 vermelho. Trecho real avaliado no Node, sem abrir a tela.

### F-02: hora errada fora de Brasília

- Cenário: criar pedido num aparelho fora de Brasília, inclusive em Manaus, Cuiabá ou Acre.
- Causa: `Index.cshtml:1731` usa o fuso do aparelho. `PedidosController.cs:245` e `Index.cshtml:1003` usam Brasília.
- Efeito: em UTC a entrega fica 3 h antes; em Tóquio, 12 h antes.
- Contorno: reagendar pelo detalhe.
- Prova: W02 passa em São Paulo e falha em UTC e Asia/Tokyo.

### F-03: motivo da recusa some

- Cenário: a janela escolhida na comanda deixa de valer antes de gerar o pedido.
- Causa: `CheckoutCoreService.cs:387,395` recusa sem código; o controller não mapeia; `comanda.js:207` trata como incerto.
- Efeito: o console diz que não confirmou a criação e manda aguardar.
- Contorno: trocar a janela por tentativa.
- Prova: C03 vermelho com API simulada. O caminho até a exceção foi lido, não executado.

## 6. Refutados e inconclusivos

| Item | Situação | Motivo |
|---|---|---|
| F-18 (era P3) | refutado | Decisão #3328: `MobileOrdersController.cs:126` e `OrderLinker.cs:141-145`, fixada em `AgendaDoPedidoDoAparelhoTests.cs:26-35`. Avisar o aparelho é melhoria. |
| N-43 | inconclusivo | 2 rodadas pararam na montagem (`IRotaClient`, `IMercadoPagoClient`). 2 foram abortadas travadas (3 min e 90 s). Causa não diagnosticada. |
| N-43, causa | divergência | O resultado .NET diz que pode ser teste ou produto. A banca, por leitura, aponta o harness ou uma porta, e marca como não verificado. |
| B-09 | confirmado só por leitura | A banca vê o bug no código. O teste não reproduziu nem refutou. |

Hipóteses que o achado do back refutou na leitura (as bancas não deram veredito próprio):

| Hipótese | Motivo da refutação |
|---|---|
| Corrida de capacidade | Trava por janela, contagem na transação e índice único. N-16 e N-18 passaram. |
| Dois caminhos de reagendar em paralelo | Ambos travam o pedido; `/agendamento` recusa pedido com vaga. N-20 e N-21 passaram. |
| Fuso no Web | **Superada na criação:** a banca do front confirmou F-02. |
| Data passada na troca de janela | Barrada pelo horizonte da listagem. |
| Data de referência do dashboard financeiro | Usa `HorarioBrasil.HojeInstanteUtc()`. |
| Cobrança vencida segurando vaga | Sem conversa, cancela e libera. Com conversa, segurar é intencional. |

## 7. Melhorias

São 24 linhas e 22 ideias distintas. BB (banca do back) e BF (banca do front) são rótulos criados aqui.

### Datas, teto e fuso

- M-03: pôr teto de data e usar `TimeProvider` ao criar e alterar (N-08 vermelho). **Duplicada com MF-01 e BB-1.**
- MF-01: pôr `max` de data na PWA, no Web e na agenda (P06 vermelho). **Duplicada com M-03 e BB-1.**
- BB-1: pôr teto de data no servidor. **Duplicada com M-03 e MF-01.**
- MF-03: validar `AAAA-MM-DD` antes de `somarDiasIso`, `mudarInicio` e `mudarData`.
- M-04: recusar data sem fuso ou ler como Brasília; há teste que fixa o contrato atual. Relacionada com MF-05.
- MF-05: o Web manda a hora digitada, o servidor converte e confere `ModelState`. Relacionada com M-04 e M-01.

### Reagendamento e janela

- M-01: exigir intenção explícita para remover a agenda. Virou o bug B-10 (N-28 vermelho). Relacionada com MF-05.
- M-02: no caminho `/agendamento`, publicar `PedidoReagendado` e oferecer aviso ao cliente.
- M-05: dar ao gerente uma saída para soltar a vaga ou passar de 14 dias, sem cancelar pedido pago.
- M-06: ignorar o prazo de preparo em pedido `pronto` ou em entrega (N-25 vermelho).
- MF-02: em qualquer falha, limpar a escolha, reler vagas e avisar a lista.
- MF-04: na recusa da comanda, anexar o motivo da API ou dar código próprio.
- MF-06: no Web, esconder "Reagendar" em pedido com vaga e apontar para o Console.
- MF-07: dizer por que "Confirmar agendamento" está desligado e manter montadas as regiões de aviso.

### Falhas, avisos e rotinas

- M-07: publicar o reagendamento por outbox, para não perder o evento depois do commit.
- M-08: persistir a data pendente da comanda, para não sumir numa queda.
- M-09: confirmar se o atraso deve contar do fim da janela.
- M-10: com loja fechada na véspera, lembrar no último dia aberto.
- M-11: travar o pedido e reconferir a cobrança antes de cancelar por abandono.

### Celular e importação

- M-12: marcar para revisão o histórico importado com agenda vencida.
- BF-1: avisar o aparelho quando a agenda vencida é descartada no envio (F-18).

### Segurança e testes

- BB-2: estender a guarda de cobertura de RLS às tabelas filhas.
- BB-3: provar o B-09 injetando falha em `pedidos.UpdateAsync` ou no `CommitAsync` final.
- BB-4: rodar só o N-43 com dump de travamento ou olhar `pg_stat_activity` (também no resultado .NET).

## 8. Raízes comuns e ordem de correção

### Relações apontadas pelas bancas

| Raiz ou relação | Itens | Nota |
|---|---|---|
| Ano de 5 dígitos sem validação | F-06, F-07, F-15 | A banca do back junta o M-03 e diz que um teto no servidor fecha os quatro. |
| Fuso do aparelho | F-02, F-16 | Mesma classe no Web e na PWA. B-06 é outra: o servidor escreve em UTC. |
| Mesma troca com resultado incerto | F-05, F-09 | Um não relê; o outro rotula errado. |
| Recusa do servidor | F-03, F-04, F-14 | F-04 e F-14 terminam em recusa, ligada pela banca ao F-03. |
| Fluxo da comanda | B-09, F-03 | Causas diferentes: tracker sujo e código de erro sem mapa. |
| `OrderLinker.cs:141` | B-08, F-18 | Agenda mudada depois da criação e agenda vencida (refutado). |
| RLS em tabela filha | B-05, B-05x | Mesmo buraco. |

**Atenção sobre o teto no servidor:** pelos achados do front, F-06 e F-15 estouram no navegador, antes da API. No F-07, o valor já chega vazio ao Web. Os três pedem conserto no front ou no Web.

### Ondas sugeridas

Sugestão deste catálogo, por severidade e raiz. Não veio das bancas.

| Onda | Itens | Como atacar |
|---|---|---|
| 1 | B-01, F-01, F-02, F-03 (4) | Os P2. F-02 com MF-05; F-03 com MF-04. |
| 2 | B-05, B-05x (2) | Decidir a publicação. Uma migration e BB-2. |
| 3 | F-06, F-07, F-15, F-16 (4) | Datas e fuso: MF-01, MF-03, MF-05 e M-03. |
| 4 | F-04, F-05, F-08, F-09, F-10, F-11, F-12, F-13, F-14, F-17 (10) | Telas. Começar por MF-02 e MF-06. |
| 5 | B-02, B-03, B-04, B-06, B-07, B-08, B-09, B-10 (8) | Regras e avisos no back. Provar o B-09 antes (BB-3, BB-4). |

## 9. Ressalvas

- **REPOSITÓRIO PÚBLICO: não publicar B-05 e B-05x sem decisão.** Os anexos e os testes N-44 também descrevem o problema.
- Nada foi visto em navegador. No front, os hooks rodaram num React mínimo, o Web e a PWA em trechos no Node, com API simulada.
- B-09 vale só por leitura. O N-43 trava a rodada; para o restante, usar `--filter "FullyQualifiedName~NegAgendamento&FullyQualifiedName!~N43"`.
- Cozinha, produção e `sync.js` sem revisão funda.
- Front de cardápio ou storefront que escolha janela na API real: não achado no repositório.
- Sem revisão funda: frete e logística (além de liberar parada), numeração do dia no reagendamento, canhoto em PDF e ferramentas da IA além do caminho comum.
- `GET api/atendimento/agenda`: lado da API não conferido. Roteiro do dia: só as funções de data.
- Esta consolidação não rodou testes.

## 10. Anexos

Caminhos relativos a `docs/dev/`.

- `anexos-agendamento-2026-11-29/achados-backend.md`
- `anexos-agendamento-2026-11-29/achados-front.md`
- `anexos-agendamento-2026-11-29/banca-back.md`
- `anexos-agendamento-2026-11-29/banca-front.md`
- `anexos-agendamento-2026-11-29/resultado-negativos-dotnet.md`
- `anexos-agendamento-2026-11-29/saida-provas.txt`
- `anexos-agendamento-2026-11-29/neg-agendamento-base.mjs`
- `anexos-agendamento-2026-11-29/neg-agendamento-reagendar.mjs`
- `anexos-agendamento-2026-11-29/neg-agendamento-comanda.mjs`
- `anexos-agendamento-2026-11-29/neg-agendamento-fuso.mjs`
- `anexos-agendamento-2026-11-29/neg-agendamento-web-pwa.mjs`
- `anexos-agendamento-2026-11-29/testes-negativos-dotnet/NegAgendamentoAplicacaoTests.cs.txt`
- `anexos-agendamento-2026-11-29/testes-negativos-dotnet/NegAgendamentoPostgresTests.cs.txt`
- `anexos-agendamento-2026-11-29/testes-negativos-dotnet/NegAgendamentoMobilePostgresTests.cs.txt`
- `anexos-agendamento-2026-11-29/testes-negativos-dotnet/NegAgendamentoApiE2ETests.cs.txt`
