# Inventário de bugs e melhorias do EasyStok

Data: 20/12/2026. Base: `master` em `ce8e57cbf`. Supersede o `inventario-bugs-2026-12-13.md` (base `3e880c4c0`), cujos 126 achados tiveram destino na issue #3753; o resumo desse destino está na seção 6.

Método, somente leitura: 3 revisores leram os cerca de 60 commits de correção entre `3e880c4c0` e `ce8e57cbf` atrás de regressão e de correção pela metade; 5 revisores fizeram revisão nova por dimensão (desempenho do backend com medida de produção, console React, PWA e aparelho, manutenção e testes, resiliência e operação); 2 verificadores independentes tentaram refutar no código cada P2. Nenhum revisor recebeu a conclusão de outro.

Gravidade: **P0** perda de dinheiro ou de dado, vazamento entre empresas, falha de segurança explorável ou operação parada. **P1** fluxo principal quebrado ou resultado errado visível, sem contorno. **P2** caso de borda ou com contorno, lentidão que o operador sente, incoerência que confunde. **P3** dívida, código morto ou duplicado, melhoria de manutenção.

Verificação: *confirmado por verificador* foi relido no código por quem não escreveu o achado e não achou guarda; *plausível* não foi provado nem refutado; *refutado* tem a guarda citada; *não verificado* ficou só com a leitura do revisor (*medido* tem número de produção, *lido no código* cobre o caminho inteiro, *hipótese* é leitura parcial).

Tier (regra do `CLAUDE.md`): **alto** é migração, auth, RLS, `Program.cs`, `*.csproj`, workflows, breaking e refactor transversal sem spec; **baixo** é fix e perf localizados, teste e chore.

Status: *aberto* (sem dono), *issue* (registrado, sem código), *em correção* (PR aberta), *corrigido* (PR mergeada), *refutado*. Este arquivo é a fotografia do dia; depois dele, o estado vive nas issues.

## Diagnóstico

Nenhum P0 em 55 achados brutos. Depois da verificação ficam 1 P1, 4 P2 e 48 P3, e 2 caíram. O sistema está em melhor estado do que em 13/12: a força-tarefa da #3753 fechou os defeitos de fluxo, e o que sobra é sobretudo dívida de desempenho e de manutenção. Cinco leituras resumem o resultado.

1. **A correção de 14/12 abriu um defeito novo no estoque.** A trava de saída da #3755 olha todos os lotes do produto, de qualquer loja e variação, inclusive os zerados. Um lote descartado antigo passa a barrar para sempre a venda com descoberto daquele produto (`reg-aparelho-1`, P1 confirmado). É o único achado que para uma venda.
2. **A quantidade fracionada ficou pela metade.** Entradas, saídas e reposição aceitam decimal, mas o dashboard, o analytics de estoque e a sugestão de reposição ainda convertem para inteiro linha a linha, então quantidade e valor do mesmo cartão divergem (`reg-atendimento-1`, P2 confirmado).
3. **A saúde das notificações não diz o que tem.** Em produção o `/health/notificacoes` responde degradado e a descrição sai nula, porque o detalhe só é escrito em desenvolvimento (`operacao-1`, P2 confirmado, medido).
4. **O PWA e o aparelho concentram o risco que resta.** São 13 achados: a fila nunca aciona o limite de tentativas (`pwa-aparelho-3`, P2 confirmado), cada salvamento regrava e compara o estado inteiro, e a troca de service worker recarrega a tela em edição. O `app-nucleo.js` tem 15 mil linhas. Esta área está com outra frente e não foi corrigida aqui.
5. **O desempenho ainda não dói, e vai doer com volume.** O pull do aparelho faz 4 consultas por pedido e traz todos os pedidos sem filtro de tempo; o dashboard agrupa em memória; o console inteiro sai num único pacote e soma devoluções com 1+N requisições. Com o volume de uma loja, a verificação rebaixou todos a P3. Há índices duplicados medidos em produção em 4 tabelas.

Manutenção: três classes passam de mil linhas ou têm métodos de mais de 150 (`ComandaClienteUseCase`, `OrderLinker`, `SyncMutationDispatcher`), o arredondamento de dinheiro está repetido 32 vezes no backend e 5 no console, e 27 testes dormem com `Thread.Sleep` porque entidades do domínio leem o relógio direto.

Ordem de ataque sugerida:

1. `reg-aparelho-1`: restringir a trava ao escopo da saída (mesma loja, mesma variação, lote com saldo).
2. `reg-atendimento-1`: quantidade decimal nas três consultas de analytics e na reposição.
3. `operacao-1`: descrição do check de notificações em produção e decisão do canal de e-mail.
4. Fila do PWA (`pwa-aparelho-3`, `-5`, `-6`) junto com a frente do aparelho.
5. Dívida: relógio injetado no domínio, `Dinheiro.Arredondar` como regra única e carregamento sob demanda no console.

Limite desta leitura: só os 18 P2 passaram por verificação independente. Os 37 P3 de origem ficaram com a leitura do revisor; trate cada um como hipótese com endereço.

## 1. Resumo

| Tipo | P0 | P1 | P2 | P3 | Total |
|---|---:|---:|---:|---:|---:|
| Bug | 0 | 1 | 3 | 11 | 15 |
| Desempenho | 0 | 0 | 0 | 16 | 16 |
| Manutenção | 0 | 0 | 0 | 13 | 13 |
| Teste | 0 | 0 | 0 | 2 | 2 |
| Segurança | 0 | 0 | 0 | 1 | 1 |
| Operação | 0 | 0 | 1 | 5 | 6 |
| **Total** | **0** | **1** | **4** | **48** | **53** |

Achados brutos: 55. Refutados na verificação: 2. No inventário: 53. Verificação: 37 não verificado, 15 confirmado por verificador, 2 refutado, 1 plausível. Status: 48 aberto, 3 em correção, 2 issue, 2 refutado.

| Área | P0 | P1 | P2 | P3 | Total | Refutados |
|---|---:|---:|---:|---:|---:|---:|
| Regressão: caixa, financeiro, cobrança e relatórios | 0 | 0 | 0 | 3 | 3 | 1 |
| Regressão: aparelho, estoque e entregas | 0 | 1 | 1 | 1 | 3 | 0 |
| Regressão: atendimento, acesso, site e console | 0 | 0 | 1 | 3 | 4 | 1 |
| Desempenho do backend | 0 | 0 | 0 | 7 | 7 | 0 |
| Console React | 0 | 0 | 0 | 9 | 9 | 0 |
| PWA e aparelho | 0 | 0 | 1 | 12 | 13 | 0 |
| Manutenção, arquitetura e testes | 0 | 0 | 0 | 10 | 10 | 0 |
| Resiliência e operação | 0 | 0 | 1 | 3 | 4 | 0 |

## 2. Achados

Uma linha por achado, do mais grave ao menos grave. O detalhe de cada um (cenário, evidência e correção) está na seção 3, pelo mesmo ID.

| ID | G | Tipo | Tier | Onde | O que acontece | Verificação | Status | Issue | PR |
|---|---|---|---|---|---|---|---|---|---|
| `reg-aparelho-1` | P1 | Bug | baixo | `EasyStock.Application/UseCases/RegistrarSaidaEstoque/RegistrarSaidaEstoqueUseCase.cs:270` | Trava nova de saída (#3755) barra venda com descoberto por lote Bloqueado/Descartado de outra variação, de outra loja ou já zerado | confirmado por verificador | em correção | #3904 |  |
| `reg-aparelho-2` | P2 | Bug | baixo | `EasyStock.Api/Mobile/Services/SyncMutationDispatcher.cs:461 (efeito no teste de conflito da linha 373)` | Reenvio com data velha marca o pedido como 'console' e faz o próximo envio do mesmo aparelho cair em conflito falso | plausível | issue | #3908 |  |
| `reg-atendimento-1` | P2 | Bug | baixo | `EasyStock.Infra.Postgre/Repositories/DashboardAnalyticsQueries.cs:71 e :213` | Quantidade fracionada corrigida só no Web: Analytics e Reposição seguem em int e arredondam o estoque | confirmado por verificador | em correção | #3905 |  |
| `pwa-aparelho-3` | P2 | Bug | baixo | `EasyStock.Api/wwwroot/pwa/queue-store.js:33,264-284` | Dead-letter por tentativas (incrementAttempts, MAX_ATTEMPTS=50) nunca e acionado | confirmado por verificador | issue | #3907 |  |
| `operacao-1` | P2 | Operação | baixo | `EasyStock.Api/Hosting/HealthCheckResponseWriter.cs:29` | /health/notificacoes esta 503 Degraded em producao e a resposta nao diz por que | confirmado por verificador | em correção | #3906 |  |
| `reg-dinheiro-2` | P3 | Bug | baixo | `EasyStock.Application/UseCases/Caixa/CaixaSaldoCalculator.cs:102` | Movimento de caixa mobile com forma ifood ainda soma no saldo esperado e na lista | não verificado (hipótese) | aberto |  |  |
| `reg-dinheiro-3` | P3 | Manutenção | alto | `EasyStock.Infra.Postgre/Data/Configurations/PedidoConfiguration.cs:227-230` | Indice unico (PedidoId, Referencia) recusa pagamento manual repetido e nao normaliza a referencia | não verificado (hipótese) | aberto |  |  |
| `reg-dinheiro-4` | P3 | Manutenção | baixo | `EasyStock.Infra.Postgre/Repositories/DashboardAnalyticsQueries.cs:117-134` | Dashboard resumo mede receita e unidades vendidas em janelas e filtros de loja diferentes | não verificado (lido no código) | aberto | 3830 |  |
| `reg-aparelho-3` | P3 | Segurança | alto | `EasyStock.Api/Mobile/Controllers/DevicePairingController.cs:174` | Pareamento: 409 'deviceId já está em uso' continua sendo oráculo de existência de deviceId entre empresas | não verificado (lido no código) | aberto |  |  |
| `reg-atendimento-3` | P3 | Desempenho | baixo | `EasyStock.Infra.Postgre/Repositories/KdsPedidoQueries.cs (NaJanela e o ramo `abertos`, mudança do commit 53a2…` | KDS: pedido aberto não tem limite inferior nem teto, pedido abandonado fica para sempre na cozinha | não verificado (hipótese) | aberto |  |  |
| `reg-atendimento-4` | P3 | Bug | baixo | `EasyStock.Web/Views/Saidas/Historico.cshtml:169` | Quantidade fracionada formatada sem cultura em Saídas e nos CSVs, enquanto Entradas usa pt-BR | não verificado (hipótese) | aberto |  |  |
| `reg-atendimento-5` | P3 | Bug | baixo | `EasyStock.Application/UseCases/Notifications/Plataforma/ResponderMensagemRecebidaPlataformaUseCase.cs:31` | Resposta automática da plataforma conta antes de enviar: falha de envio apaga a resposta daquela janela | não verificado (lido no código) | aberto |  |  |
| `perf-backend-1` | P3 | Desempenho | baixo | `EasyStock.Api/Mobile/Controllers/SyncController.cs:503-504 e 627-628` | Pull do aparelho calcula o a receber de cada pedido com 4 consultas, uma pedido por vez (N+1) | confirmado por verificador | aberto | #3710 (remove o espelho mobile e o pull reverso); #3706 (me… |  |
| `perf-backend-2` | P3 | Desempenho | baixo | `EasyStock.Api/Mobile/Controllers/SyncController.cs:518-531 (AdicionarAReceberDosPedidosPagosNoErpAsync) e 582…` | Todo pull carrega todos os pedidos do app ligados ao ERP, sem filtro de tempo, e nenhuma das leituras do pull tem limite | confirmado por verificador | aberto | #3710 (remove o espelho mobile); #3706 |  |
| `perf-backend-3` | P3 | Desempenho | baixo | `EasyStock.Infra.Postgre/Repositories/DashboardAnalyticsQueries.cs:197-200, 593-616, 647-659, 685-694` | Dashboard traz linhas do banco para contar e agrupar em memoria (pedidos, top produtos, top clientes, operadores) | não verificado (lido no código) | aberto |  |  |
| `perf-backend-4` | P3 | Desempenho | alto | `Banco de producao (pg_indexes)` | Indices duplicados em usuarios, pedido_itens, pedido_pagamentos e pedidos: cada escrita atualiza dois | não verificado (medido) | aberto |  |  |
| `perf-backend-5` | P3 | Desempenho | baixo | `EasyStock.Infra.Postgre/Repositories/PedidosResumoQuery.cs:30-79` | Resumo da lista de pedidos dispara ~8 consultas sequenciais, repete a mesma subconsulta e tem subconsulta correlacionada | não verificado (hipótese) | aberto |  |  |
| `perf-backend-6` | P3 | Desempenho | baixo | `EasyStock.Infra.Postgre/Repositories/Atendimento/ConversaRepository.cs:356-377` | Contagem de conversas aguardando roda duas subconsultas iguais para cada conversa aberta, sem paginar | não verificado (lido no código) | aberto |  |  |
| `perf-backend-7` | P3 | Desempenho | alto | `EasyStock.Infra.Postgre/Repositories/Operacao/DeckMensagemRepository.cs:23-31` | Deck de mensagens: filtro Estado != Respondida nao usa o indice e a tabela so cresce | não verificado (medido) | aberto |  |  |
| `console-1` | P3 | Desempenho | alto | `EasyStock.Console/src/app/App.jsx:1-85 (81 imports estáticos de todas as telas e modais)` | Console inteiro no chunk principal: nenhuma rota ou modal carrega sob demanda | confirmado por verificador | aberto | nenhuma sobre lazy; #1573 cobre o console sem memo e sem vi… |  |
| `console-2` | P3 | Desempenho | baixo | `EasyStock.Console/src/aplicacao/devolucoesPendentes.js:11-25` | Soma de devoluções pendentes feita no cliente com 1+N requisições a cada abertura | confirmado por verificador | aberto | nenhuma; relacionada: #3800 (aviso de estorno ao cancelar) |  |
| `console-3` | P3 | Desempenho | alto | `EasyStock.Console/src/infra/api/eventosOperacao.js:11-47` | Uma conexão SSE de operação por hook, sem compartilhar, e cada evento dispara várias recargas | confirmado por verificador | aberto | nenhuma |  |
| `console-4` | P3 | Desempenho | baixo | `EasyStock.Console/src/aplicacao/useWppConnectApi.js:30 (3 s)` | Polling que não pausa com a aba oculta em 4 pontos | não verificado (lido no código) | aberto | nenhuma |  |
| `console-5` | P3 | Desempenho | baixo | `EasyStock.Console/src/infra/api/hubApi.js:7-17` | Hall lê a inbox inteira, página por página em série, a cada 60 s só para contar | não verificado (hipótese) | aberto | nenhuma; #1573 cita inbox paginada no polling do Balcão, nã… |  |
| `console-6` | P3 | Bug | baixo | `EasyStock.Console/src/app/NovoPedidoJanela.jsx:378 e :462` | Total do pedido registrado vem do cliente, soma por preço do cardápio, quando a simulação não respondeu | não verificado (hipótese) | aberto | nenhuma |  |
| `console-7` | P3 | Manutenção | alto | `EasyStock.Console/src/app/NovoPedidoJanela.jsx:113-691` | Componentes gigantes: Montagem (NovoPedidoJanela) com ~580 linhas e 62 hooks, Composicao (App) com ~300 | não verificado (lido no código) | aberto | nenhuma |  |
| `console-8` | P3 | Manutenção | baixo | `EasyStock.Console/src/dominio/caixa.js:372` | Arredondamento de centavos copiado em 5 arquivos de domínio | não verificado (lido no código) | aberto | nenhuma |  |
| `console-9` | P3 | Manutenção | baixo | `EasyStock.Console/package.json:29` | Dependência @xyflow/react declarada e sem nenhum uso no código | não verificado (lido no código) | aberto | nenhuma |  |
| `pwa-aparelho-1` | P3 | Desempenho | baixo | `EasyStock.Api/wwwroot/pwa/sync.js:1533,1549,1572,1588,1610` | applyServerMutations regrava a colecao inteira no localStorage a cada mutacao do pull | confirmado por verificador | aberto |  |  |
| `pwa-aparelho-2` | P3 | Desempenho | alto | `EasyStock.Api/wwwroot/pwa/sync.js:185-188,660-720` | Cada salvamento clona e compara o estado inteiro (custo proporcional a todos os dados) | confirmado por verificador | aberto |  |  |
| `pwa-aparelho-4` | P3 | Bug | baixo | `EasyStock.Api/wwwroot/pwa/js/app-arranque.js:476-480,486-504` | Troca de service worker recarrega a pagina na hora, sem checar se ha tela em edicao | confirmado por verificador | aberto |  |  |
| `pwa-aparelho-5` | P3 | Operação | baixo | `EasyStock.Api/wwwroot/pwa/sync.js:1019-1029,940-950` | Backup pre-sync que falha bloqueia todo o envio da fila no APK | confirmado por verificador | aberto |  |  |
| `pwa-aparelho-6` | P3 | Bug | baixo | `EasyStock.Api/wwwroot/pwa/sync.js:1262,1008,1061-1069` | 401 no pull marca o pareamento invalido sem avisar a tela, e o flush passa a sair em silencio | confirmado por verificador | aberto |  |  |
| `pwa-aparelho-7` | P3 | Bug | baixo | `EasyStock.Api/wwwroot/pwa/js/app-nucleo.js:14628-14642` | parseMoneyInput trata '1.500' como 1,50 | confirmado por verificador | aberto |  |  |
| `pwa-aparelho-8` | P3 | Desempenho | baixo | `EasyStock.Api/wwwroot/pwa/sync.js:574-596` | saveQueue regrava a fila inteira a cada mutacao, no localStorage e no IDB | não verificado (lido no código) | aberto | #400 (generica sobre hardening da fila, nao cobre este pont… |  |
| `pwa-aparelho-9` | P3 | Bug | baixo | `EasyStock.Api/wwwroot/pwa/sync.js:1120-1127,1180-1188,1520` | Conflito de sync em modo degradado nunca sai da fila e prende o pull da entidade | não verificado (lido no código) | aberto |  |  |
| `pwa-aparelho-10` | P3 | Bug | baixo | `EasyStock.Api/wwwroot/pwa/sync.js:1233-1236,1289-1296` | Retidos do pull perdidos quando o localStorage esta cheio, e o cursor avanca mesmo assim | não verificado (hipótese) | aberto |  |  |
| `pwa-aparelho-11` | P3 | Bug | baixo | `EasyStock.Api/wwwroot/pwa/sw.js:76-82,110-116,94-100` | Service worker: activate apaga o cache de render de etiquetas e o cache.put do SWR nao e esperado | não verificado (lido no código) | aberto |  |  |
| `pwa-aparelho-12` | P3 | Bug | baixo | `EasyStock.Api/wwwroot/pwa/queue-store.js:20,46-64` | IndexedDB da fila sem tratamento de onversionchange, onblocked e fechamento da conexao | não verificado (lido no código) | aberto |  |  |
| `pwa-aparelho-13` | P3 | Manutenção | baixo | `EasyStock.Api/wwwroot/pwa/js/app-nucleo.js:8801,570,1940 (totais)` | Total do pedido soma floats sem arredondar e app-nucleo.js concentra 15 mil linhas | não verificado (hipótese) | aberto |  |  |
| `manutencao-testes-1` | P3 | Manutenção | alto | `EasyStock.Application/UseCases/Atendimento/Comanda/ComandaClienteUseCase.cs:369 (EnviarAsync, 127 linhas), :1…` | ComandaClienteUseCase concentra 1072 linhas e métodos de 100+ linhas | não verificado (lido no código) | aberto | #2298 |  |
| `manutencao-testes-2` | P3 | Manutenção | alto | `EasyStock.Api/Mobile/Services/Linkers/OrderLinker.cs:65-318` | OrderLinker.ExecuteAsync (253 linhas) e SyncMutationDispatcher.ApplyOrder (154 linhas) misturam vínculo, estoque, caixa e status | não verificado (lido no código) | aberto |  |  |
| `manutencao-testes-3` | P3 | Manutenção | baixo | `EasyStock.Api/Mobile/Services/SyncMutationDispatcher.cs:508-509 e OrderLinker.cs:294, comparando com EasyStoc…` | Regra "status que baixa estoque" duplicada como string mágica fora do domínio | não verificado (hipótese) | aberto |  |  |
| `manutencao-testes-4` | P3 | Manutenção | baixo | `EasyStock.Domain/ValueObjects/Dinheiro.cs:15` | Arredondamento de dinheiro repetido 32 vezes em vez de usar Dinheiro.Arredondar | não verificado (lido no código) | aberto | #2373 |  |
| `manutencao-testes-5` | P3 | Manutenção | baixo | `EasyStock.Application/UseCases/Financeiro/Pagamentos/EstornarPagamentoParcelaUseCase.cs:22-85 (Pagar) e :103-…` | Estorno de parcela a pagar e a receber é cópia, e o lado Pagar não usa transação nem trava | não verificado (hipótese) | aberto |  |  |
| `manutencao-testes-6` | P3 | Teste | baixo | `EasyStock.Domain.Tests/Entities/Storefront/CardapioItemTests.cs:351,365,380 (7 no arquivo)` | 27 Thread.Sleep em testes, causados por entidades do Domain que chamam DateTime.UtcNow direto | não verificado (lido no código) | aberto | #829 |  |
| `manutencao-testes-7` | P3 | Manutenção | baixo | `EasyStock.Application/Services/Storefront/CheckoutCoreService.cs:283,647,672` | Classes com TimeProvider injetado ainda chamam DateTime.UtcNow direto | não verificado (lido no código) | aberto |  |  |
| `manutencao-testes-8` | P3 | Operação | baixo | `EasyStock.Application/UseCases/Atendimento/Comanda/ComandaClienteUseCase.cs:641-678 (catch em 674)` | Compensação do envio da comanda engole qualquer falha e só registra log | não verificado (hipótese) | aberto |  |  |
| `manutencao-testes-9` | P3 | Manutenção | baixo | `EasyStock.Application/Services/Storefront/CheckoutCoreService.cs:276-283` | Total do pedido atribuído direto no serviço de checkout, contornando o domínio | não verificado (hipótese) | aberto |  |  |
| `manutencao-testes-10` | P3 | Teste | baixo | `EasyStock.Application.Tests/UseCases/Financeiro/BancaContasFinanceiras2095Tests.cs:158,183` | Casos de uso de estorno com cobertura rasa ou só indireta | não verificado (hipótese) | aberto |  |  |
| `operacao-2` | P3 | Operação | baixo | `EasyStock.Infra.Postgre/Hosting/MobileAlertService.cs:78-109` | Alerta de aparelho offline so vai para o log, repete a cada 30 min e nunca silencia | não verificado (medido) | aberto |  |  |
| `operacao-3` | P3 | Operação | baixo | `EasyStock.Api/BackgroundServices/ (MensagensProgramadasBackgroundService, ReenvioMensagensBackgroundService,…` | Varios jobs que enviam mensagem ou escrevem estado nao usam trava de advisory lock | não verificado (hipótese) | aberto |  |  |
| `operacao-4` | P3 | Operação | baixo | `scripts/deploy/observabilidade/ e scripts/deploy/whisper/ (compose)` | otel, openobserve e whisper rodam sem healthcheck e o deploy nao os verifica | não verificado (medido) | aberto | 2107 |  |

## 3. Detalhe por achado

### Regressão: caixa, financeiro, cobrança e relatórios

#### reg-dinheiro-2 · P3 · Movimento de caixa mobile com forma ifood ainda soma no saldo esperado e na lista

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Application/UseCases/Caixa/CaixaSaldoCalculator.cs:102; EasyStock.Application/UseCases/RegistrarMovimentoCaixa/RegistrarMovimentoCaixaUseCase.cs:65-69`
- **Cenário:** A F1.6 (#3862) manteve de fora a regra para o mobile: o RegistrarMovimentoCaixa recusa 'ifood' na origem web, mas aceita na origem mobile 'como fato ja gravado', com o argumento de que a forma nao dinheiro 'fica fora da gaveta'. A decisao 1 e 2 da PR diz que o iFood nao entra no total do caixa nem na lista de movimentos. Porem o calculador soma qualquer movimento Tipo 'entrada' sem olhar a forma. Um aparelho que sincronize uma entrada com Metodo 'ifood' (por exemplo um APK futuro, ou um lancamento antigo reenviado) infla o SaldoEsperado e o total do caixa em valor que o iFood so repassa depois, e a linha 'Pago no iFood' ainda soma o pagamento do pedido, contando duas vezes na tela. So a grade da gaveta usa GavetaCaixa.EhDinheiro. Hoje nenhum aparelho envia essa forma e a producao nao tem pagamento ifood, por isso P3.
- **Evidência:** CaixaSaldoCalculator.cs:102 `decimal totalEntradas = movList.Where(m => m.Tipo == "entrada").Sum(m => m.Valor);` (sem filtro de Metodo) e saldoEsperado = saldoInicial + totalVendas + totalPagamentosPedidos + totalEntradas - totalSaidas. RegistrarMovimentoCaixaUseCase.cs:65-69 `if (origem != "mobile" && MetodosPagamentoCaixa.EhIfood(cmd.Metodo)) throw ...`.
- **Correção sugerida:** Ou recusar 'ifood' tambem no mobile com resposta aceita (para nao virar rejeicao permanente, gravar e ignorar), ou filtrar Metodo ifood em totalEntradas e na lista. Cobrir com teste do calculador com movimento mobile ifood.
- **Verificação:** não verificado (hipótese).

#### reg-dinheiro-3 · P3 · Indice unico (PedidoId, Referencia) recusa pagamento manual repetido e nao normaliza a referencia

- **Tipo:** Manutenção. **Tier:** alto. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Infra.Postgre/Data/Configurations/PedidoConfiguration.cs:227-230; EasyStock.Application/UseCases/RegistrarPagamentoPedido/RegistrarPagamentoPedidoUseCase.cs (catch de violacao de unicidade, #3764)`
- **Cenário:** O indice unico parcial foi pensado para o webhook repetido do provedor, mas vale para qualquer pagamento com Referencia, inclusive o digitado. A atendente registra o sinal e o restante de um pedido na mesma maquininha com a mesma referencia de comprovante: o segundo pagamento volta 400 'Ja existe pagamento com esta referencia'. Ao mesmo tempo, 'ABC' e 'abc' ou 'ABC ' passam, porque o indice e sensivel a caixa e a referencia nao e aparada, e o tratamento so compara igualdade exata. A protecao de repeticao fica ao mesmo tempo estreita para o webhook (caixa e espaco) e ampla para o operador.
- **Evidência:** Migration 20261214073322_AddIndicesUnicosIdempotencia3764: `CreateIndex("ix_pedido_pagamentos_pedido_referencia_unica", columns: PedidoId, Referencia, unique: true, filter: "Referencia" IS NOT NULL AND "Referencia" <> ''")`. RegistrarPagamentoPedidoUseCase: `catch (Exception ex) when (!string.IsNullOrEmpty(cmd.Referencia) && uow.EhViolacaoDeUnicidade(ex))` ... `p.Referencia == cmd.Referencia`.
- **Correção sugerida:** Aparar a referencia ao gravar e comparar sem diferenca de caixa; decidir se o unico vale so para ConfirmadoPeloProvedor (indice filtrado por origem) e manter o manual so com aviso.
- **Verificação:** não verificado (hipótese).

#### reg-dinheiro-4 · P3 · Dashboard resumo mede receita e unidades vendidas em janelas e filtros de loja diferentes

- **Tipo:** Manutenção. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto. **Issue:** 3830.
- **Onde:** `EasyStock.Infra.Postgre/Repositories/DashboardAnalyticsQueries.cs:117-134`
- **Cenário:** Depois da #3792, receitaEstimada usa FaturamentoAsync com a janela de dias civis de Brasilia (JanelaUltimosDiasUtc) e DaLoja (pedido ou lote sem loja conta na loja unica). Logo abaixo, as unidades vendidas e a media diaria seguem com a janela de/ate rolante e com o filtro estrito `m.ItemEstoque.LojaId == lojaId`. Numa empresa de uma loja com lote legado de LojaId nulo e filtro de loja ativo, a receita inclui a venda e as unidades nao. O mesmo cartao mostra media diaria e receita que nao fecham entre si, justamente o problema 'um numero em dois lugares' que a #3792 queria acabar. Ja registrado como pendencia geral.
- **Evidência:** DashboardAnalyticsQueries.cs:117-118 `var (faturadoDe, faturadoAte) = HorarioBrasil.JanelaUltimosDiasUtc(periodoDias); var receitaEstimada = ... FaturamentoAsync(...)` e :132 `movQuery.Where(m => m.ItemEstoque != null && m.ItemEstoque.LojaId == lojaId.Value)`.
- **Correção sugerida:** Aplicar a mesma janela e DaLoja a movQuery, como o custo da margem ja faz na mesma PR.
- **Verificação:** não verificado (lido no código).

### Regressão: aparelho, estoque e entregas

#### reg-aparelho-1 · P1 · Trava nova de saída (#3755) barra venda com descoberto por lote Bloqueado/Descartado de outra variação, de outra loja ou já zerado

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** em correção. **Issue:** #3904.
- **Onde:** `EasyStock.Application/UseCases/RegistrarSaidaEstoque/RegistrarSaidaEstoqueUseCase.cs:270`
- **Cenário:** A atendente vende um produto com PermitirDescoberto ligado, num produto que a loja produz sob demanda e que tem zero lotes utilizáveis na loja e variação pedidas. Esse mesmo produto tem um lote antigo Descartado (vencido jogado fora, saldo 0), ou um lote Bloqueado de outra variação ou de outra loja. O novo guarda consulta o produto inteiro e lança EstoqueInsuficienteException. A venda que antes virava descoberto auditável passa a falhar para sempre nesse produto.
- **Evidência:** Os lotes vêm filtrados por variação e loja: `GetLotesDisponiveisParaSaidaAsync(command.EmpresaId, comandoItem.ProdutoId, comandoItem.ProdutoVariacaoId, fefo, permitirVencido, command.LojaId)` (linha 221). O guarda usa `itemEstoqueRepository.GetByProdutoAsync(command.EmpresaId, comandoItem.ProdutoId).Any(l => l.Status is Bloqueado or Descartado)` (270-272). `GetByProdutoAsync` (ItemEstoqueRepository.cs:241) filtra só por empresa e produto. Não há filtro de loja, de variação nem de saldo > 0, e o `throw` ocorre mesmo com PermitirDescoberto. O teste do commit cobre só o caso feliz (produto só com lote bloqueado), sem variação, loja ou lote zerado.
- **Correção sugerida:** Restringir o guarda ao mesmo escopo da consulta de lotes (mesma loja e variação). Exigir `QuantidadeAtual > 0` no lote Bloqueado, ou checar só o Bloqueado. Melhor ainda: fazer o repositório devolver também a contagem de lotes indisponíveis no mesmo escopo. Acrescentar testes para variação diferente, loja diferente e lote Descartado zerado.
- **Verificação:** confirmado por verificador. RegistrarSaidaEstoqueUseCase.cs:270-273: com lotes.Length==0 o guarda chama itemEstoqueRepository.GetByProdutoAsync(EmpresaId, ProdutoId).Any(l => l.Status is Bloqueado or Descartado) e lanca EstoqueInsuficienteException antes do teste de PermitirDescoberto (linha 278). ItemEstoqueRepository.cs:241-247 GetByProdutoAsync filtra so EmpresaId e ProdutoId (sem loja, variacao ou saldo). Ja a lista de saida (ItemEstoqueRepository.cs:305 e seguintes, SQL) exige QuantidadeAtual > 0, Status NOT IN ('Bloqueado','Descartado'), a mesma variacao (ou IS NULL) e LojaId = loja ou NULL. Um lote Descartado (mesmo zerado) de outra loja ou variacao barra para sempre a venda com descoberto daquele produto.
- **Correção mínima (verificador):** No guarda, aplicar o mesmo escopo da consulta de saida: mesma ProdutoVariacaoId (ou nula), mesma loja (ou LojaId nulo) e so lote Bloqueado/Descartado com QuantidadeAtual > 0. Pode ser filtro em memoria sobre o retorno de GetByProdutoAsync, so em RegistrarSaidaEstoqueUseCase.cs.
- **Teste que prova:** EasyStock.Application.Tests (ou Infra.Postgre.IntegrationTests): RegistrarSaida_com_descoberto_nao_falha_por_lote_descartado_zerado_de_outra_variacao_ou_loja. Produto sem lote utilizavel na loja/variacao, com um lote Descartado saldo 0 de outra variacao e outro Bloqueado de outra loja; PermitirDescoberto=true; hoje lanca EstoqueInsuficienteException, com a correcao registra descoberto. Manter o teste do #3755 (so lote bloqueado com saldo no mesmo escopo) lancando.
- **Risco da correção:** Baixo. Se o filtro de loja/variacao divergir da regra EstoqueDaLoja.Pertence, o #3755 volta a deixar passar lote bloqueado no escopo certo; cobrir os dois lados no teste.

#### reg-aparelho-2 · P2 · Reenvio com data velha marca o pedido como 'console' e faz o próximo envio do mesmo aparelho cair em conflito falso

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** meio dia. **Status:** issue. **Issue:** #3908.
- **Onde:** `EasyStock.Api/Mobile/Services/SyncMutationDispatcher.cs:461 (efeito no teste de conflito da linha 373)`
- **Cenário:** A dona reagenda o pedido no console enquanto o celular está offline. O celular volta e envia na mesma fila: (1) order.upsert com a data velha e ts T1, (2) order.upsert com status 'entregue' e ts T2, feito offline minutos antes. O passo 1 grava `LastDeviceId = "console"` porque a data difere, e o interceptor põe ServerUpdatedAt = agora. No passo 2, `serverTsMs > m.Ts + 2000 && LastDeviceId != null && LastDeviceId != deviceId` é verdadeiro e lança ConflictException contra o próprio aparelho. A entrega não é aplicada: o pedido fica sem venda e sem baixa até alguém refazer. O mesmo ocorre quando o aparelho de versão antiga não manda a data (dto null contra data no servidor). O autor do PR registrou esse risco como 'Important' na #3894, mas a #3894 foi fechada com outro escopo (janela do carimbo) e não há issue aberta para ele.
- **Evidência:** Linha 461: `if (dataDoServidorMs != dto.ScheduledDeliveryAt) existing.LastDeviceId = Order.AlteradoPeloConsole;`. Linha 373: `if (serverTsMs > m.Ts + 2000 && existing.LastDeviceId != null && existing.LastDeviceId != deviceId) throw new ConflictException(...)`. O texto do PR 83aec2678 diz: 'uma mutação do mesmo aparelho com ts mais de 2 s anterior ao carimbo cai em conflito editado por ele mesmo (lote lento e edição durante o envio)'. `gh issue view 3894` retorna CLOSED com o título 'Feche a janela do carimbo no sync e endureça os testes do reagendamento'.
- **Correção sugerida:** No teste de conflito, tratar `LastDeviceId == Order.AlteradoPeloConsole` combinado com mutation do mesmo aparelho no mesmo lote como não conflitante (por exemplo, guardar o deviceId original em campo próprio). Alternativa: não alterar o autor no reenvio e devolver a data pelo pull por um carimbo separado. Abrir issue para registrar a pendência e cobrir com teste de integração de dois upserts seguidos.
- **Verificação:** plausível. O cenario descrito (dois upserts no MESMO lote) nao gera conflito: SyncController.cs:163-181 aplica as mutacoes em sequencia e so grava no SaveChanges final (linha 285); ServerUpdatedAt e carimbado no SavingChanges (SyncController.cs:546), entao o segundo upsert le em memoria o carimbo antigo do console (anterior a T2) e serverTsMs > m.Ts + 2000 e falso. Resta a variante entre lotes: o lote 1 grava LastDeviceId='console' (SyncMutationDispatcher.cs:461) com ServerUpdatedAt=S1; uma mutacao do mesmo aparelho feita durante o envio (ts < S1 - 2 s) e mandada no lote seguinte cai em SyncMutationDispatcher.cs:373 como conflito contra si mesmo, exatamente o risco que o autor registrou no PR de 83aec2678. Aparelho antigo sem data (dto null vs data no servidor) marca 'console' em todo upsert, ampliando a janela. Nao provei a frequencia.
- **Correção mínima (verificador):** Nao trocar LastDeviceId no reenvio com data divergente; em vez disso tocar so o carimbo usado pelo pull (por exemplo, marcar a entidade como modificada para o ServerUpdatedAt subir e deixar o pull incluir o pedido quando a data do aparelho difere), ou no teste de conflito tratar LastDeviceId == Order.AlteradoPeloConsole gravado por reenvio deste deviceId como nao conflitante (exige guardar o deviceId original). Abrir issue para a pendencia.
- **Teste que prova:** EasyStock.Api.IntegrationTests/Mobile: Sync_reenvio_com_data_velha_nao_gera_conflito_no_lote_seguinte_do_mesmo_aparelho: console reagenda; push 1 do aparelho com data velha; push 2 do mesmo aparelho com ts 5 s anterior ao carimbo do push 1 e status entregue; hoje rejected com 'conflict:', esperado accepted.
- **Risco da correção:** Se o pull deixar de excluir o pedido do proprio aparelho, o aparelho pode ficar sem a data do console (regressao do #3895/#3898); cobrir com o teste de pull existente.

#### reg-aparelho-3 · P3 · Pareamento: 409 'deviceId já está em uso' continua sendo oráculo de existência de deviceId entre empresas

- **Tipo:** Segurança. **Tier:** alto. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Api/Mobile/Controllers/DevicePairingController.cs:174`
- **Cenário:** Um operador autenticado de uma empresa chama a criação de código de pareamento com `req.DeviceId` escolhido por ele. A consulta roda com bypass de RLS e IgnoreQueryFilters, então enxerga os dispositivos de todas as empresas. Se o id existir em qualquer empresa, a resposta é 409 `deviceId já está em uso`. Se não existir, o fluxo segue com sucesso. A distinção continua observável entre 'existe' e 'não existe', embora a mensagem seja a mesma para os dois casos de existência. Os ids são aleatórios, então o risco prático é baixo.
- **Evidência:** Linhas 172-179: `using (_db.UseRowLevelSecurityBypass()) idEmUso = await _db.Set<MobileDevice>().IgnoreQueryFilters().AnyAsync(d => d.Id == req.DeviceId, ct); if (idEmUso) return Conflict(new { error = "deviceId já está em uso" });`. O comentário do commit diz que a recusa evita revelar que o id existe em outra empresa, mas o 409 revela do mesmo jeito.
- **Correção sugerida:** Ignorar o `deviceId` enviado pelo cliente e gerar o id no servidor. Se precisar aceitar, devolver o mesmo corpo de sucesso e só falhar no pareamento real. Tier alto por ser autenticação.
- **Verificação:** não verificado (lido no código).

### Regressão: atendimento, acesso, site e console

#### reg-atendimento-1 · P2 · Quantidade fracionada corrigida só no Web: Analytics e Reposição seguem em int e arredondam o estoque

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** meio dia. **Status:** em correção. **Issue:** #3905.
- **Onde:** `EasyStock.Infra.Postgre/Repositories/DashboardAnalyticsQueries.cs:71 e :213; EasyStock.Infra.Postgre/Repositories/EstoqueAnalyticsQueries.cs:76; EasyStock.Application/UseCases/Analytics/Reposicao/ReposicaoMapper.cs:20; EasyStock.Web/Models/Api/ReposicaoSugerida.cs:9; EasyStock.Web/Models/Api/ValidadeAlerta.cs:9; EasyStock.Web/Views/Inteligencia/Index.cshtml:132`
- **Cenário:** A dona tem lotes vendidos por peso (ex.: 0,4 kg e 0,4 kg do mesmo produto). Em #3847 o histórico de Entradas, Saídas e os CSVs passaram a mostrar 2,5 em vez de 2, mas o painel, a reposição, os alertas de validade e a tela de Inteligência calculam por linha com (int)QuantidadeAtual. Cada lote de 0,4 vira 0 (ou 0 ou 1 pela conversão do SQL, que arredonda) e g.Sum(i => (int)i.QuantidadeAtual) soma o resultado já arredondado. O estoque total aparece menor ou zerado e a reposição sugere comprar o que existe.
- **Evidência:** DashboardAnalyticsQueries.cs:71 `Quantidade = g.Sum(i => (int)i.QuantidadeAtual)`; ReposicaoMapper.cs:20 `QuantidadeAtual: (int)item.QuantidadeVigente`; Web ReposicaoSugerida.cs:9 `public int QuantidadeAtual`; IAnalyticsRepository.cs:55 records com `int QuantidadeAtual`. A própria #3847 mudou só Movimentacao.Qty e QuantidadeDto para decimal. Ainda são int: MovimentacoesViewModel.cs:21, DashboardViewModel.cs:79, EntradaFormViewModel.cs:18, SaidaFormViewModel.cs:20.
- **Correção sugerida:** Trocar QuantidadeAtual para decimal nos records de Analytics, no ReposicaoMapper e nos modelos Web correspondentes; somar a coluna decimal antes de qualquer arredondamento; um teste com dois lotes de 0,4 que deve somar 0,8.
- **Verificação:** confirmado por verificador. DashboardAnalyticsQueries.cs:71 'Quantidade = g.Sum(i => (int)i.QuantidadeAtual)' e :213 'Total = g.Sum(i => (int)i.QuantidadeAtual)' convertem por linha antes de somar (CAST para integer no Postgres arredonda); EstoqueAnalyticsQueries.cs:76 'Quantidade = (int)x.i.QuantidadeAtual'; ReposicaoMapper.cs:20 'QuantidadeAtual: (int)item.QuantidadeVigente' (trunca). Na mesma consulta o custo usa (decimal)i.QuantidadeAtual, entao quantidade e valor divergem para lote fracionado. Nao achei guarda que impeca lote fracionado.
- **Correção mínima (verificador):** Trocar para (decimal)i.QuantidadeAtual nas somas e projecoes e tipar como decimal os records de IAnalyticsRepository e o DTO de reposicao; nos modelos Web (ReposicaoSugerida, ValidadeAlerta) so se ainda consumidos. Somar a coluna decimal e arredondar so na exibicao.
- **Teste que prova:** EasyStock.Infra.Postgre.IntegrationTests/Analytics: Dashboard_soma_lotes_fracionados_sem_arredondar_por_linha: dois lotes de 0,4 do mesmo produto; hoje Quantidade = 0 (ou 0/1), esperado 0,8. EasyStock.Application.Tests: ReposicaoMapper_preserva_quantidade_fracionada com QuantidadeVigente 2,5.
- **Risco da correção:** Mudanca de tipo int para decimal no contrato JSON de analytics: console e Web que fazem conta inteira ou formatam sem casas podem exibir 0.8000; conferir consumidores do console.

#### reg-atendimento-3 · P3 · KDS: pedido aberto não tem limite inferior nem teto, pedido abandonado fica para sempre na cozinha

- **Tipo:** Desempenho. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Infra.Postgre/Repositories/KdsPedidoQueries.cs (NaJanela e o ramo `abertos`, mudança do commit 53a2428ee)`
- **Cenário:** Depois da #3765, a consulta padrão do KDS passa dataInicial nulo para status não terminais e removeu o Take. Um pedido que ficou em status não terminal (ex.: aguardando, preparando) e nunca foi encerrado, por exemplo cliente que sumiu ou pedido de teste, aparece todo dia na tela da cozinha, e a consulta de abertos cresce sem limite com AsSplitQuery e Include. A correção resolve o pedido atrasado legítimo mas troca o problema por pedido zumbi.
- **Evidência:** Diff de 53a2428ee: `var iniUtc = dataInicial is { } d ? ... : DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc)` e o comentário `Pedido aberto nunca é cortado`; o Take(Limite) fica só no ramo `encerrados`.
- **Correção sugerida:** Pôr um piso (ex.: 14 a 30 dias) para abertos e um Take de segurança, ou mostrar os antigos em uma faixa Atrasados com ação de encerrar. Medir antes com baba-db quantos abertos antigos existem hoje.
- **Verificação:** não verificado (hipótese).

#### reg-atendimento-4 · P3 · Quantidade fracionada formatada sem cultura em Saídas e nos CSVs, enquanto Entradas usa pt-BR

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Web/Views/Saidas/Historico.cshtml:169; EasyStock.Web/Controllers/EntradasController.cs:243; EasyStock.Web/Controllers/SaidasController.cs:130`
- **Cenário:** A #3847 trocou `Qty.ToString()` por `ToString("0.###")` no CSV e na tela de Saídas, sem passar a cultura. Entradas/Historico.cshtml usa `ToString("0.###", ptBr)`. Se a thread do servidor não for pt-BR (container com cultura invariante), a coluna vira `2.5` no CSV e na tela de Saídas, e `2,5` na tela de Entradas. O comentário do próprio CSV diz que o export promete Excel pt-BR com separador `;`, e `2.5` abre como data ou texto no Excel (mesmo problema da issue 807).
- **Evidência:** EntradasController.cs:243 `m.Qty.ToString("0.###")` ao lado de `m.Custo?.ToString("F2")`; Saidas/Historico.cshtml:169 `@s.Qty.ToString("0.###")` sem ptBr. Não confirmei a cultura efetiva do servidor.
- **Correção sugerida:** Passar CultureInfo pt-BR explícita nos três pontos, e um teste do CSV com a cultura invariante.
- **Verificação:** não verificado (hipótese).

#### reg-atendimento-5 · P3 · Resposta automática da plataforma conta antes de enviar: falha de envio apaga a resposta daquela janela

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Application/UseCases/Notifications/Plataforma/ResponderMensagemRecebidaPlataformaUseCase.cs:31`
- **Cenário:** O número escreve para o WhatsApp da plataforma, o use case incrementa o contador (vira 1) e só então chama EnviarTextoPlataformaAsync. Se o envio falha (Meta fora do ar, limite), só vai um LogWarning. Durante toda a janela o contador está em 1 e as mensagens seguintes saem por `!= 1` sem resposta, então o número fica sem resposta automática mesmo sem ter recebido nenhuma.
- **Evidência:** Linha 31 `if (await cache.IncrementAsync(chave, Janela) != 1) return;` seguida do envio na linha 33 e do log na 35. Depois da 2238a5e35 a janela passou a ser fixa e não é mais estendida, então o efeito dura o prazo inteiro.
- **Correção sugerida:** Quando o Desfecho não for Enviado, remover a chave (cache.RemoveAsync) para a próxima mensagem tentar de novo; teste com o cliente falhando.
- **Verificação:** não verificado (lido no código).

### Desempenho do backend

#### perf-backend-1 · P3 · Pull do aparelho calcula o a receber de cada pedido com 4 consultas, uma pedido por vez (N+1)

- **Tipo:** Desempenho. **Tier:** baixo. **Esforço:** meio dia. **Status:** aberto. **Issue:** #3710 (remove o espelho mobile e o pull reverso); #3706 (mede o sincronismo do APK).
- **Onde:** `EasyStock.Api/Mobile/Controllers/SyncController.cs:503-504 e 627-628; EasyStock.Application/Services/Pedidos/SaldoFinanceiroPedido.cs:21-25; EasyStock.Api/Mobile/Services/AReceberDoPedidoMobile.cs:20`
- **Cenário:** Aparelho novo, reinstalado ou com cursor zerado faz GET /sync/pull?since=0. O pull carrega todos os mobile_orders da empresa e, para cada pedido ERP com pagamento (TotalPago > 0), chama CalcularAsync. Isso chega em saldos.AReceberAsync, que faz 4 idas ao banco: estornos.ListarAsync, RecebimentosAsync, ListarEstornosManuaisAsync e creditos.TotaisDoPedidoAsync. Com 500 pedidos pagos sao 2000 consultas sequenciais num unico request. O mesmo laco roda em AdicionarAReceberDosPedidosPagosNoErp para os pedidos alterados desde o cursor. O pull corre em polling continuo pelos aparelhos.
- **Evidência:** SyncController.cs:503-504: foreach (var p in pedidos) resultado[p.Id] = await AReceberDoPedidoMobile.CalcularAsync(p, _saldos, CancellationToken.None); SaldoFinanceiroPedido.cs:21-25: var online = await estornos.ListarAsync(...); var recebimentos = await estornos.RecebimentosAsync(...); var manual = await pedidos.ListarEstornosManuaisAsync(...); var cupons = await creditos.TotaisDoPedidoAsync(...). Ja existe SaldosFinanceirosEmLote.ConsultarAsync (Infra.Postgre/Repositories/SaldosFinanceirosEmLote.cs), usado em PedidosResumoQuery.cs:125 e KdsPedidoQueries.cs:86 para fazer isso em lote. Hoje mobile_orders tem 16 linhas, entao o custo e pequeno; cresce linear com o historico de pedidos do app.
- **Correção sugerida:** Trocar o laco por uma consulta em lote: reaproveitar SaldosFinanceirosEmLote (hoje internal em Infra) atras de uma porta de Application e calcular o a receber de todos os ids de uma vez. Antes, decidir se vale a pena: a #3710 remove o espelho mobile e este pull junto.
- **Verificação:** confirmado por verificador. SyncController.cs:499-504 carrega os Pedido e faz `foreach (var p in pedidos) resultado[p.Id] = await AReceberDoPedidoMobile.CalcularAsync(p, _saldos, ...)`; AReceberDoPedidoMobile.cs:19-20 so pula a consulta quando TotalPago<=0, e senao chama saldos.AReceberAsync; SaldoFinanceiroPedido.cs:21-25 faz 4 awaits sequenciais (estornos.ListarAsync, RecebimentosAsync, ListarEstornosManuaisAsync, creditos.TotaisDoPedidoAsync). Nao ha cache nem lote no caminho. O laco roda duas vezes por pull (linhas 627 e 533). Hoje sao 16 mobile_orders, o custo real e pequeno e o espelho mobile tem saida prevista (#3710).
- **Correção mínima (verificador):** Em AReceberDosPedidosAsync, trocar o laco por uma consulta em lote: expor SaldosFinanceirosEmLote (Infra.Postgre) atras de uma porta de Application (ex.: ISaldosFinanceirosEmLote.ConsultarAsync(empresaId, ids)) e aplicar SaldoFinanceiroPedido.AReceber(pedido, saldo) estatico para cada pedido. Arquivos: SyncController.cs, nova porta em Application/Ports, registro em DI. Avaliar antes se a #3710 nao torna isso descartavel.
- **Teste que prova:** EasyStock.Api.Tests (ou IntegrationTests com Postgres): Pull_ComNPedidosPagos_FazNumeroConstanteDeConsultas, contando comandos via DbCommandInterceptor com 1 e com 20 pedidos pagos; hoje cresce 4 por pedido, com a correcao fica constante.
- **Risco da correção:** Divergencia entre a conta em lote e a conta unitaria (estorno legado, cupom, QuitadoHistorico) mudaria o aReceber mostrado no app; exige teste de equivalencia entre os dois caminhos.

#### perf-backend-2 · P3 · Todo pull carrega todos os pedidos do app ligados ao ERP, sem filtro de tempo, e nenhuma das leituras do pull tem limite

- **Tipo:** Desempenho. **Tier:** baixo. **Esforço:** meio dia. **Status:** aberto. **Issue:** #3710 (remove o espelho mobile); #3706.
- **Onde:** `EasyStock.Api/Mobile/Controllers/SyncController.cs:518-531 (AdicionarAReceberDosPedidosPagosNoErpAsync) e 582-655 (Pull)`
- **Cenário:** A cada GET /sync/pull de qualquer aparelho da empresa, AdicionarAReceberDosPedidosPagosNoErpAsync le Id e ErpPedidoId de todos os mobile_orders da empresa com ErpPedidoId != null, traz tudo para memoria e so depois filtra por alterados. O filtro de tempo (AlteradoEm, Eventos, Pagamentos desde o cursor) so entra na segunda consulta, sobre os pedidos ja listados. Com 20 mil pedidos do app no historico, cada poll de cada aparelho transfere 20 mil linhas e manda um IN com 20 mil ids. Alem disso, as consultas de produtos, clientes, pedidos, lotes e caixa do pull usam ToListAsync sem Take e sem paginacao. Com since=0 (aparelho novo) a resposta traz o banco inteiro da empresa num JSON so, com Include de Items em pedidos e lotes.
- **Evidência:** SyncController.cs:518-523: var orders = (await ordersQ.Select(o => new { o.Id, ErpPedidoId = o.ErpPedidoId!.Value }).ToListAsync()).Where(o => !idsJaEnviados.Contains(o.Id)).ToList(); linhas 585, 614, 624, 655, 674: await ...ToListAsync() sem Take. O proprio comentario da linha 525 admite o custo (Parte dos pedidos do app, pela chave: pedido da web e do PDV fica fora da conta de cada pull). Medido: pg_stat_user_tables.mobile_orders tem 47.871 seq_scan e 536.025 tuplas lidas com 16 linhas vivas; o numero mostra a frequencia do polling, nao dano hoje.
- **Correção sugerida:** Mover o filtro de tempo para o SQL da primeira consulta (join com pedidos alterados desde o cursor) e paginar o pull por lote com cursor (hasMore, como MobileOrdersController.cs:189 ja faz). Ou esperar a #3710 e nao investir no pull atual.
- **Verificação:** confirmado por verificador. SyncController.cs:518-523 le Id e ErpPedidoId de todos os mobile_orders da empresa com ErpPedidoId != null, sem filtro de tempo, e so filtra alterados na segunda consulta (527-531) com `pedidoIds.Contains(p.Id)` sobre a lista inteira. As leituras do pull em 585, 614, 624 (Include Items), 655 (Include Items) e 674 usam ToListAsync sem Take nem paginacao; com since=0 sinceDate = UnixEpoch (551). Nenhuma guarda de limite no caminho. Impacto atual baixo (16 linhas), cresce linear com o historico.
- **Correção mínima (verificador):** Em AdicionarAReceberDosPedidosPagosNoErpAsync, fazer uma unica consulta com join mobile_orders x Pedido filtrando no SQL por AlteradoEm/Eventos/Pagamentos > sinceDate (sem materializar a lista inteira). Paginar o pull (Take + hasMore + cursor, como MobileOrdersController) fica para depois ou fica descartado pela #3710.
- **Teste que prova:** EasyStock.Api.Tests: Pull_AReceberDosPagosNoErp_SoLePedidosAlteradosDesdeOCursor, com 50 pedidos antigos e 1 alterado, assertando via interceptor que a consulta de mobile_orders traz so 1 linha (hoje traz 50).
- **Risco da correção:** Paginar o pull muda o contrato com o APK (cursor e hasMore); aparelho antigo que nao entende hasMore perderia o restante. O join no SQL precisa manter o filtro de loja (LojaId nulo ou igual) e o desconto dos ja enviados.

#### perf-backend-3 · P3 · Dashboard traz linhas do banco para contar e agrupar em memoria (pedidos, top produtos, top clientes, operadores)

- **Tipo:** Desempenho. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Infra.Postgre/Repositories/DashboardAnalyticsQueries.cs:197-200, 593-616, 647-659, 685-694`
- **Cenário:** A dona abre o dashboard com periodo de 12 meses. GetTopProdutosAsync materializa uma linha por movimentacao de venda do periodo (ProdutoId, Quantidade, Valor) e so depois agrupa e faz Take(top) no C#. O resumo de pedidos materializa o Status de cada pedido do periodo para fazer Count em memoria (linha 197). Top clientes e operadores seguem o mesmo molde. Com dezenas de milhares de movimentacoes por ano o request transfere e aloca tudo para devolver 5 linhas.
- **Evidência:** DashboardAnalyticsQueries.cs:197: var pedidosData = await pedidosQuery.Select(p => new { p.Status }).ToListAsync(); seguido de pedidosData.Count(p => p.Status == "entregue"). Linhas 593-616: var raw = await query.Select(m => new { ProdutoId = m.ItemEstoque!.ProdutoId, Quantidade = (int)m.Quantidade, ... }).ToListAsync(); depois raw.GroupBy(m => m.ProdutoId)...OrderByDescending(x => x.Quantidade).Take(top). Ha cache (DashboardTtl), o que reduz a repeticao. Tabela hoje: movimentacoes_estoque 127 linhas, pedidos 112; sem impacto medido, so com volume.
- **Correção sugerida:** Fazer GroupBy, Sum, Count e Take no SQL (GroupBy(i => i.ProdutoId).Select(...).OrderByDescending(...).Take(top)) e buscar os nomes so dos top. Para o resumo de pedidos, usar GroupBy(p => p.Status).Select(g => new { g.Key, N = g.Count() }).
- **Verificação:** não verificado (lido no código).

#### perf-backend-4 · P3 · Indices duplicados em usuarios, pedido_itens, pedido_pagamentos e pedidos: cada escrita atualiza dois

- **Tipo:** Desempenho. **Tier:** alto. **Esforço:** meio dia. **Status:** aberto.
- **Onde:** `Banco de producao (pg_indexes); configuracoes em EasyStock.Infra.Postgre/Data/Configurations (pedido, pedido item, pagamento, usuario)`
- **Cenário:** Todo INSERT ou UPDATE em pedido_itens, pedido_pagamentos, pedidos e usuarios mantem dois indices identicos, o que custa escrita e espaco sem ganhar leitura. Hoje as tabelas sao pequenas e isso e invisivel; passa a pesar com volume.
- **Evidência:** Medido em pg_indexes: usuarios tem IX_usuarios_Email e ix_usuarios_email, os dois UNIQUE na mesma coluna. pedido_itens tem IX_pedido_itens_PedidoId e ix_pedido_itens_pedido (mesma coluna) e IX_pedido_itens_ProdutoId junto de ix_pedido_itens_produto (parcial). pedido_pagamentos tem IX_pedido_pagamentos_PedidoId e ix_pedido_pagamentos_pedido. pedidos tem IX_pedidos_VendaId e ix_pedidos_venda_id (parcial), IX_pedidos_EmpresaId (prefixo de ix_pedidos_empresa_criado e ix_pedidos_empresa_status) e ix_pedidos_empresa_status (prefixo de ix_pedidos_empresa_status_criado_em). Origem provavel: indice do EF por convencao mais indice criado por nome em migracao.
- **Correção sugerida:** Confirmar com idx_scan por indice (pg_stat_user_indexes) qual e usado e remover o redundante numa migracao; remover tambem a declaracao duplicada no mapeamento para o EF nao recriar. Nao remover antes de conferir os nomes usados em HasDatabaseName.
- **Verificação:** não verificado (medido).

#### perf-backend-5 · P3 · Resumo da lista de pedidos dispara ~8 consultas sequenciais, repete a mesma subconsulta e tem subconsulta correlacionada

- **Tipo:** Desempenho. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Infra.Postgre/Repositories/PedidosResumoQuery.cs:30-79`
- **Cenário:** Cada vez que o operador abre ou refiltra a lista de pedidos, ResumirAsync executa em sequencia: GroupBy por status, SumAsync de a receber, CountAsync da MESMA consulta de a receber (linhas 45-46), contagem de atrasados, contagem de compras com cliente, contagem de primeira compra e mais vendidos. A de primeira compra usa uma subconsulta correlacionada por pedido (!comprasDaEmpresa.Any(q => q.ClienteId == p.ClienteId && q.CriadoEm < p.CriadoEm)), que cresce com o quadrado do periodo sem indice em (EmpresaId, ClienteId, CriadoEm).
- **Evidência:** PedidosResumoQuery.cs:45-46: var aReceberValor = await saldos.SumAsync(s => (decimal?)s, ct) ?? 0m; var aReceberPedidos = await saldos.CountAsync(ct); linha 54: .CountAsync(p => !comprasDaEmpresa.Any(q => q.ClienteId == p.ClienteId && q.CriadoEm < p.CriadoEm), ct). Indice existente: ix_pedidos_empresa_cliente (EmpresaId, ClienteId) parcial, sem CriadoEm. Com 112 pedidos nao pesa; sem medida de latencia por falta de pg_stat_statements.
- **Correção sugerida:** Juntar soma e contagem de a receber numa so consulta (GroupBy(_ => 1) com Sum e Count). Se o periodo crescer, medir a primeira compra com EXPLAIN e, se preciso, adicionar CriadoEm ao indice por cliente.
- **Verificação:** não verificado (hipótese).

#### perf-backend-6 · P3 · Contagem de conversas aguardando roda duas subconsultas iguais para cada conversa aberta, sem paginar

- **Tipo:** Desempenho. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Infra.Postgre/Repositories/Atendimento/ConversaRepository.cs:356-377`
- **Cenário:** O pulso do atendimento chama ContarAguardandoAtendimentoAsync em polling. Para cada conversa nao encerrada, calcula UltimaDirecao e UltimaEnviadaEm com duas subconsultas ordenadas identicas (mesmo Where, mesmo OrderBy), e traz as datas de todas as que aguardam para tirar o Min em memoria. Com muitas conversas abertas (campanha, pico de WhatsApp) o custo dobra sem necessidade.
- **Evidência:** ConversaRepository.cs:364-373: duas subconsultas db.AtendimentoMensagens.Where(...).Where(UltimaPalavraConversa.Conta).OrderByDescending(m => m.EnviadaEm).ThenByDescending(m => m.Id) projetando Direcao numa e EnviadaEm na outra; linha 377: .ToListAsync(ct) e desde.Min() em memoria. Medido: atendimento_conversas tem 6.432.180 idx_scan e atendimento_mensagens 6.695.051 idx_scan, ou seja, o polling usa indice (ix_atendimento_mensagens_conversa_enviada), e com 49 conversas vivas nao ha custo medivel hoje.
- **Correção sugerida:** Projetar uma so subconsulta (Direcao e EnviadaEm do mesmo registro, via Select anonimo no FirstOrDefault) e calcular a contagem e o Min no SQL (Count e Min).
- **Verificação:** não verificado (lido no código).

#### perf-backend-7 · P3 · Deck de mensagens: filtro Estado != Respondida nao usa o indice e a tabela so cresce

- **Tipo:** Desempenho. **Tier:** alto. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Infra.Postgre/Repositories/Operacao/DeckMensagemRepository.cs:23-31; indice ix_deck_mensagens_empresa_estado_criada`
- **Cenário:** O painel consulta as mensagens abertas (Estado != Respondida e ExpiraEm > agora) e conta as abertas a cada criacao. O indice (EmpresaId, Estado, CriadaEm) nao serve a desigualdade, entao o Postgres le a tabela inteira. Como respondidas e vencidas nao saem da tabela (nao achei limpeza no Worker nem no Application), o custo por consulta cresce todo dia.
- **Evidência:** Medido: deck_mensagens tem 266.724 seq_scan e 359.032.100 tuplas lidas (segunda maior leitura sequencial do banco), com 2.308 linhas vivas, ou seja, ~1.346 linhas por varredura, contra 17.966 idx_scan. Repositorio linha 24 e 28: m.Estado != EstadoDeckMensagem.Respondida && m.ExpiraEm > agora. Busca por Deck no EasyStock.Worker nao retornou nada.
- **Correção sugerida:** Indice parcial (EmpresaId, CriadaEm) WHERE Estado <> respondida (ou Estado IN (pendente, entregue) no filtro) e um job de purga das respondidas e vencidas antigas. Confirmar antes se ha purga em outro lugar.
- **Verificação:** não verificado (medido).

### Console React

#### console-1 · P3 · Console inteiro no chunk principal: nenhuma rota ou modal carrega sob demanda

- **Tipo:** Desempenho. **Tier:** alto. **Esforço:** meio dia. **Status:** aberto. **Issue:** nenhuma sobre lazy; #1573 cobre o console sem memo e sem virtualização, mas não code splitting.
- **Onde:** `EasyStock.Console/src/app/App.jsx:1-85 (81 imports estáticos de todas as telas e modais)`
- **Cenário:** A operadora abre o console no celular ou no notebook da loja. O navegador baixa e interpreta Gestão, Financeiro, Cozinha, Entregas, Cardápio, Ficha e todos os modais antes de mostrar o Hall ou o login. Quem só abre o Balcão paga também as telas que nunca usa.
- **Evidência:** git grep de React.lazy e lazy( em EasyStock.Console/src devolve zero. Os únicos import() dinâmicos são baixarPlanilha, baixarCsv e a massa de demonstração. App.jsx importa de forma estática PainelCardapio, ModalGestao, TelaEntregasApi, TelaCozinhaApi, HallDeModulos, EditorCadastro, DetalhePedido, ModalEncerrar e outras. Medido em 25/11: maior chunk de 1,60 MB (493,7 kB gzip) com o Balcão no chunk principal (docs/dev/plano-usabilidade-atendimento-desktop-2026-11-25.md:17 e :115, F35). O @xyflow/react já saiu, então hoje não há nenhum lazy.
- **Correção sugerida:** Medir o build atual (vite build com visualizador de chunks) e envolver em React.lazy com Suspense e LimiteDeErro as telas por rota (Gestão, Financeiro, Cozinha, Entregas, Cardápio) e os modais pesados (ModalGestao, ModalEncerrar, EditorCadastro). Manter Hall, Moldura e login no chunk principal. Mudar também o rótulo de carregamento para não gerar tela em branco (existe a prova tela-sem-branco).
- **Verificação:** confirmado por verificador. git grep de 'lazy(' e 'React.lazy' em EasyStock.Console/src: zero. Os unicos import() dinamicos sao app/demonstracao.js:6, infra/demonstracao.js:12, BotaoExcel.jsx:27 e PainelFinanceiro.jsx:358. App.jsx tem 81 linhas de import estatico. Nao ha manualChunks no vite.config. Impacto e de desempenho (download e parse), sem defeito funcional; tamanho atual nao remedido.
- **Correção mínima (verificador):** Medir com vite build e visualizador; envolver em React.lazy + Suspense as telas por rota (Gestao, Financeiro, Cozinha, Entregas, Cardapio) e modais pesados, mantendo Hall, moldura e login no chunk principal.
- **Teste que prova:** Prova de build: script/arch-test no console que falha se o maior chunk gzip passar de um teto (ex.: 300 kB) e passa apos o split; e2e tela-sem-branco cobrindo a navegacao para uma rota lazy.
- **Risco da correção:** Tela em branco ou erro de chunk apos deploy (hash velho em aba aberta); exige fallback de Suspense e LimiteDeErro com recarga.

#### console-2 · P3 · Soma de devoluções pendentes feita no cliente com 1+N requisições a cada abertura

- **Tipo:** Desempenho. **Tier:** baixo. **Esforço:** meio dia. **Status:** aberto. **Issue:** nenhuma; relacionada: #3800 (aviso de estorno ao cancelar).
- **Onde:** `EasyStock.Console/src/aplicacao/devolucoesPendentes.js:11-25; useDevolucoesPendentes.js:12-24; infra/api/estornosManuaisApi.js:12-16; PainelFinanceiro.jsx:317`
- **Cenário:** A dona abre o extrato do Financeiro, ou o modal de fechar o caixa, ou o Caixa do dia. Cada tela chama useDevolucoesPendentes e dispara GET /api/pedidos?status=cancelado (pageSize=200, 90 dias). Depois, para cada cancelado com totalPago>0, dispara um GET de estornos manuais, 4 por vez, e soma o dinheiro no navegador. Com 60 cancelamentos pagos são cerca de 61 requisições a cada abertura, sem cache e sem AbortSignal: ao sair da tela elas continuam. Cancelados acima de 200 em 90 dias ficam de fora da soma sem aviso, e o valor em reais sai incompleto.
- **Evidência:** devolucoesPendentes.js:2-3 diz "A API não tem uma soma pronta: o aDevolver é por pedido". Linhas 11-25: fila de ids e Promise.all de 4 trabalhadores somando Number(await aDevolverDoPedido(id)). useDevolucoesPendentes.js:17-23 só usa o flag vivo, sem AbortController. PainelFinanceiro.jsx:317 chama useDevolucoesPendentes(true) ao montar.
- **Correção sugerida:** Criar na API uma rota de agregado (total a devolver e quantidade de pedidos, com filtro de período) que calcule no servidor com a mesma regra de aDevolverDe e aDevolverDoDia. O console passa a fazer 1 GET e apaga a fila local. Enquanto isso, passar o sinal de cancelamento e compartilhar a leitura entre as 3 telas.
- **Verificação:** confirmado por verificador. devolucoesPendentes.js:10-19 lista cancelados e faz 1 GET por pedido com totalPago>0, 4 por vez; useDevolucoesPendentes.js:14-23 so usa o flag 'vivo', sem AbortController; estornosManuaisApi.js:12-15 pede pageSize=200 em 90 dias, cortando o excedente sem aviso. Chamado em PainelFinanceiro.jsx:317, ModalFecharCaixa.jsx:45 e AbaCaixaApi.jsx:511. Corte de 200 e improvavel no volume atual; o custo e de N requisicoes.
- **Correção mínima (verificador):** Rota agregada na API (total a devolver e quantidade, com periodo) usando a regra de aDevolverDe/aDevolverDoDia no servidor; o hook passa a 1 GET. Interino: AbortController no efeito e aviso quando a lista vier com 200 itens.
- **Teste que prova:** Vitest em EasyStock.Console: useDevolucoesPendentes_faz_uma_requisicao: com 60 cancelados pagos, hoje o mock de fetch registra 61 chamadas, esperado 1. Teste de API para a rota agregada com estornos parciais.
- **Risco da correção:** Divergencia entre a regra do servidor e aDevolverDe/aDevolverDoDia do console (centavos, estorno parcial, periodo); portar com os mesmos casos de teste.

#### console-3 · P3 · Uma conexão SSE de operação por hook, sem compartilhar, e cada evento dispara várias recargas

- **Tipo:** Desempenho. **Tier:** alto. **Esforço:** meio dia. **Status:** aberto. **Issue:** nenhuma.
- **Onde:** `EasyStock.Console/src/infra/api/eventosOperacao.js:11-47; consumidores em useSincronizacaoApi.js:128, useComandasCliente.js:40, useCozinhaApi.js:137, useEntregasApi.js:148 e recargaAoVivo.js (via useCaixaDoDiaApi, useTurnoDeHoje, useAgendaEncomendasApi)`
- **Cenário:** A operadora abre o Balcão (sincronização), uma conversa com comandas, e o Caixa do dia. Cada hook abre o seu fetch em stream para /api/operacao/eventos. Pedido novo gera pedido.* e todas as conexões recarregam ao mesmo tempo. Com 2 abas ou janelas do console, as conexões longas no servidor dobram, e cada uma tem o seu heartbeat, vigia de silêncio e reconexão independentes.
- **Evidência:** conectarEventosOperacao cria um AbortController e um fetch novos a cada chamada (eventosOperacao.js:11-22), sem singleton nem lista de assinantes. Há 4 chamadas diretas e 3 telas por ligarRecargaAoVivo. Não medi o custo no servidor nem o limite de conexões do Caddy, por isso o efeito é hipótese.
- **Correção sugerida:** Um único canal por aba (singleton com contagem de assinantes e abertura/fechamento sob demanda). Cada hook assina por tipo de evento. Mantém a API de aoEvento e aoCair para não mexer nos consumidores.
- **Verificação:** confirmado por verificador. eventosOperacao.js:11-24 cria AbortController e fetch novos a cada chamada, sem singleton nem lista de assinantes. Chamadores diretos: useSincronizacaoApi.js:128, useComandasCliente.js:40, useCozinhaApi.js:137, useEntregasApi.js:148; e via ligarRecargaAoVivo (recargaAoVivo.js:40): useAgendaEncomendasApi.js:27, useCaixaDoDiaApi.js:40, useTurnoDeHoje.js:37. A multiplicidade de conexoes e fato; o custo no servidor e hipotese (com HTTP/2 nao ha o limite de 6 conexoes do navegador).
- **Correção mínima (verificador):** Transformar conectarEventosOperacao em canal unico por aba com contagem de assinantes (abre no primeiro, fecha no ultimo), mantendo a assinatura aoEvento/aoCair para nao mexer nos consumidores.
- **Teste que prova:** Vitest: duas_assinaturas_compartilham_uma_conexao: chamar conectarEventosOperacao duas vezes com fetch mockado; hoje fetch e chamado 2 vezes, esperado 1; fechar uma assinatura nao aborta a outra.
- **Risco da correção:** Reconexao e vigia de silencio passam a ser compartilhadas: um aoCair precisa chegar a todos os assinantes e a reconexao nao pode duplicar; risco de vazamento se a contagem errar.

#### console-4 · P3 · Polling que não pausa com a aba oculta em 4 pontos

- **Tipo:** Desempenho. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto. **Issue:** nenhuma.
- **Onde:** `EasyStock.Console/src/aplicacao/useWppConnectApi.js:30 (3 s); useComandasCliente.js:47 (15 s); useIntegracoesApi.js:28; recargaAoVivo.js:50 (15 s e 30 s)`
- **Cenário:** A operadora deixa o console em segundo plano com a Gestão ou o Canal aberto. useWppConnectApi, com a sessão vinculada e desconectada, continua batendo a cada 3 s no servidor. useComandasCliente relê as comandas a cada 15 s mesmo oculta. Nada disso é útil sem alguém olhando.
- **Evidência:** useWppConnectApi.js:30 setInterval(atualizar, sessao.conectado ? 15000 : 3000) sem checar document.visibilityState. useComandasCliente.js:47 setInterval(carregar, 15000) idem. useIntegracoesApi.js:28 setInterval(recarregar, intervaloMs). recargaAoVivo.js:50 polling = setInterval(recarregar, ms). Exemplos de quem faz certo: useViagemDoCliente.js:15 (document.hidden), useLembretesApi.js:28 e usePulsoDoHall.js:22.
- **Correção sugerida:** Extrair um helper de intervalo que pausa com a aba oculta e relê ao voltar (já há o padrão em useLembretesApi e usePulsoDoHall) e usá-lo nesses 4 pontos. Em useComandasCliente, passar AbortSignal para listarComandasCliente.
- **Verificação:** não verificado (lido no código).

#### console-5 · P3 · Hall lê a inbox inteira, página por página em série, a cada 60 s só para contar

- **Tipo:** Desempenho. **Tier:** baixo. **Esforço:** meio dia. **Status:** aberto. **Issue:** nenhuma; #1573 cita inbox paginada no polling do Balcão, não o Hall.
- **Onde:** `EasyStock.Console/src/infra/api/hubApi.js:7-17; aplicacao/usePulsoDoHall.js:46-47`
- **Cenário:** A loja acumula conversas encerradas e assumidas (a leitura aceita Assumida e Encerrada). Com 350 conversas, o cartão Atendimento do Hall faz 4 GETs em série de 100 conversas com nome e foto, uma vez por minuto, só para somar quantas aguardam resposta. O teto é 10 páginas (1.000) e acima disso o cartão marca parcial e o número fica errado.
- **Evidência:** hubApi.js:9-15: for (pagina = 1; pagina <= 10) { await chamarApi(...limite=100&pagina) } com return só quando a página vem incompleta. O ciclo é window.setInterval a cada 60000 ms (usePulsoDoHall.js:47). Não medi o tamanho real da inbox em produção, por isso é hipótese.
- **Correção sugerida:** Endpoint de contagem na API (aguardando resposta, assumidas) ou filtro por situação e aguardaResposta no servidor, lido em 1 chamada. Mínimo: filtrar por aguardaResposta no servidor para a lista ser curta.
- **Verificação:** não verificado (hipótese).

#### console-6 · P3 · Total do pedido registrado vem do cliente, soma por preço do cardápio, quando a simulação não respondeu

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto. **Issue:** nenhuma.
- **Onde:** `EasyStock.Console/src/app/NovoPedidoJanela.jsx:378 e :462`
- **Cenário:** A operadora registra um pedido em que simulacaoVale(pedido) é falso ou a simulação ainda não chegou (retirada, ou resposta lenta). O total vira soma de itens pelo preço atual do cardápio, sem frete nem desconto de primeiro pedido, e o recibo e o painel de pedido registrado (setRegistrado) guardam esse valor, não o que o servidor gravou.
- **Evidência:** Linha 378: const total = simulacao?.total ?? itens.reduce(... preco * qtd). Linha 462: setRegistrado({ ..., total, ... }) dentro de aoRegistrar(pedidoNovo), sem usar um total que venha de pedidoNovo. O bloqueio por calculando/erro (motivoDeBloqueio, linha 511) só vale quando há cliente. Não confirmei se pedidoNovo traz o total, por isso é hipótese.
- **Correção sugerida:** Usar o total devolvido pelo servidor ao registrar (pedidoNovo.total) em setRegistrado e no recibo; manter a soma local só como pré-visualização e rotulada como estimativa.
- **Verificação:** não verificado (hipótese).

#### console-7 · P3 · Componentes gigantes: Montagem (NovoPedidoJanela) com ~580 linhas e 62 hooks, Composicao (App) com ~300

- **Tipo:** Manutenção. **Tier:** alto. **Esforço:** mais de meio dia. **Status:** aberto. **Issue:** nenhuma.
- **Onde:** `EasyStock.Console/src/app/NovoPedidoJanela.jsx:113-691; src/app/App.jsx:99-395`
- **Cenário:** Qualquer mudança no novo pedido (frete, comanda aberta, endereço, recebimento) passa por uma função única com 62 useState/useEffect/useRef; um estado novo re-renderiza a janela inteira, e o risco de dependência errada de efeito cresce a cada correção (muitos comentários #NNNN em linha). A janela é o fluxo que mais gera pedido.
- **Evidência:** git grep -c de useState, useEffect e useRef em NovoPedidoJanela.jsx: 62. Montagem começa na linha 113 e a próxima função, CampoDeQuantidade, na 691. Composicao em App.jsx vai da linha 99 à 395. Há 14 desabilitações de exhaustive-deps no projeto (ultimoPedidoDoCliente.js:18, ModalEncerrar.jsx:74 e :77, SeletorDeModelo.jsx:45 e :55, entre outras).
- **Correção sugerida:** Extrair por responsabilidade em hooks e subcomponentes dentro de features/novo-pedido: endereço e frete, comanda aberta, recebimento, revisão. Um por vez, com a prova existente de cada área, sem mudar o comportamento.
- **Verificação:** não verificado (lido no código).

#### console-8 · P3 · Arredondamento de centavos copiado em 5 arquivos de domínio

- **Tipo:** Manutenção. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto. **Issue:** nenhuma.
- **Onde:** `EasyStock.Console/src/dominio/caixa.js:372; aberturaDaLoja.js:58; financeiro.js:34 (centavosDe); painelDoCaixa.js:13; pedidosCadastro.js:181 (em aplicacao)`
- **Cenário:** Uma regra de arredondamento de dinheiro (Math.round(Number(v)*100)) vive em 5 cópias, uma delas com nome diferente e com tratamento diferente de nulo (Number(v ?? 0) contra Number(v) || 0). Mudar a regra, ou corrigir um caso como NaN ou string com vírgula, exige lembrar de todas.
- **Evidência:** const centavos = (v) => Math.round((Number(v) || 0) * 100) em caixa.js:372, aberturaDaLoja.js:58 e painelDoCaixa.js:13; centavosDe em financeiro.js:34 com o mesmo corpo; pedidosCadastro.js:181 usa Number(v ?? 0). Já existe domínio de formato (dominio/formato.js) com centavosDoTexto.
- **Correção sugerida:** Um único centavos em dominio/dinheiro.js (ou formato.js), exportado e usado pelos 5 arquivos, com teste de NaN, nulo e negativo.
- **Verificação:** não verificado (lido no código).

#### console-9 · P3 · Dependência @xyflow/react declarada e sem nenhum uso no código

- **Tipo:** Manutenção. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto. **Issue:** nenhuma.
- **Onde:** `EasyStock.Console/package.json:29`
- **Cenário:** Quem instala o console baixa e audita uma biblioteca de grafo que ninguém importa mais. Se o lockfile ou o Dependabot sinalizar uma vulnerabilidade nela, vira ruído de segurança e a equipe pode ser tentada a reativá-la sem necessidade. O plano de 25/11 dizia que só CanvasDoFluxo era lazy, e esse componente já não existe.
- **Evidência:** grep de xyflow e reactflow em EasyStock.Console (js, jsx, mjs, css, sem node_modules) devolve apenas a linha do package.json. git grep de CanvasDoFluxo em EasyStock.Console devolve zero. Não toca o bundle (nada a importar), por isso é só dívida.
- **Correção sugerida:** Remover "@xyflow/react" do package.json e atualizar o package-lock.json.
- **Verificação:** não verificado (lido no código).

### PWA e aparelho

#### pwa-aparelho-3 · P2 · Dead-letter por tentativas (incrementAttempts, MAX_ATTEMPTS=50) nunca e acionado

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** meio dia. **Status:** issue. **Issue:** #3907.
- **Onde:** `EasyStock.Api/wwwroot/pwa/queue-store.js:33,264-284; EasyStock.Api/wwwroot/pwa/sync.js:1071-1081`
- **Cenário:** Uma mutacao que o servidor nao consegue processar faz o lote inteiro voltar com HTTP nao-ok. O flush devolve 'retry' e reenvia queue.slice(0,100), que sempre contem a mesma mutacao. A fila nunca avanca, as vendas seguintes ficam presas atras dela, e o pull de toda entidade pendente fica adiado (sync.js:1520). Hoje so abre um ticket automatico. O codigo de dead-letter existe e tem teste de cap, mas ninguem o chama.
- **Evidência:** grep de incrementAttempts em todo o PWA: so a definicao e o export em queue-store.js:264 e 499; sync.js nao tem nenhuma chamada. Em sync.js:1071-1081 o ramo !resp.ok so incrementa _consecutiveFlushFailures. O cenario depende de o servidor responder erro de lote por uma unica mutacao, que nao verifiquei no SyncController.
- **Correção sugerida:** Chamar cdbQueueStore.incrementAttempts(ids do lote) quando o flush falhar com status 4xx/5xx, ou isolar o item (reenviar em lotes menores) para achar o culpado e mandar so ele ao dead-letter. Se a decisao for nao usar, remover o codigo morto.
- **Verificação:** confirmado por verificador. Grep de incrementAttempts no PWA: so queue-store.js:264 (definicao) e 499 (export); sync.js nao chama. Ramo !resp.ok em sync.js:1071-1081 so incrementa _consecutiveFlushFailures e retorna 'retry'. Mitigacao parcial: o servidor isola o erro por mutacao (SyncController.cs:241-243 `catch (Exception ex) { rejected.Add(...) }`) e o PWA manda recusadas ao dead-letter (sync.js:1190-1198), entao a pilula venenosa so ocorre quando o lote inteiro falha de forma deterministica: SaveChangesAsync em SyncController.cs:285 com erro nao transitorio (constraint, FK) nao e capturado pelos catch de 306/310 e vira 500 em todo reenvio, ou BadRequest de 93-94. Nesses casos a fila trava sem fim.
- **Correção mínima (verificador):** No ramo !resp.ok com status 4xx (exceto 401/408/429) ou 500 repetido, chamar `await cdbQueueStore.incrementAttempts(queue.slice(0, MAX_LOTE_FLUSH).map(m => m.id))`; o cap MAX_ATTEMPTS=50 ja move ao dead-letter. Melhor: no servidor, capturar falha nao transitoria do SaveChanges e responder por mutacao. Arquivos: sync.js (e opcionalmente SyncController.cs).
- **Teste que prova:** Teste JS: flush_ComServidorDevolvendo500SempreParaOLote_MoveAoDeadLetterAposMaxAttempts (mock fetch 500 x 50, assert fila vazia e item no dead-letter). Hoje a fila fica com o item para sempre.
- **Risco da correção:** Contar tentativa em 5xx transitorio (servidor fora por 25 min com flush a cada 30s) mandaria vendas boas ao dead-letter; precisa excluir 503 transitorio ou contar so com resposta deterministica, e o cap por lote pune as 99 mutacoes inocentes junto com a culpada.

#### pwa-aparelho-1 · P3 · applyServerMutations regrava a colecao inteira no localStorage a cada mutacao do pull

- **Tipo:** Desempenho. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Api/wwwroot/pwa/sync.js:1533,1549,1572,1588,1610`
- **Cenário:** Aparelho novo ou reinstalado faz o pull completo (since=0) com N pedidos, clientes e produtos. Para cada mutacao do forEach o codigo faz JSON.stringify da colecao inteira e localStorage.setItem, na thread principal. Com 2000 pedidos sao 2000 serializacoes de um array que cresce, e o app congela no primeiro login. O ramo 'registro ja igual' (1587-1590) faz o mesmo em todo pull que reenvia a janela do cursor, mesmo sem mudanca.
- **Evidência:** mutations.forEach(m => { ... if (idx >= 0 && _localContem(coll[idx], _paraComparar(type, m.payload))) { localStorage.setItem(map.storage, JSON.stringify(coll)); return; } ... localStorage.setItem(map.storage, JSON.stringify(coll)); })
- **Correção sugerida:** Marcar as colecoes tocadas num Set dentro do forEach e gravar cada uma uma unica vez depois do laco. Manter a regra do #3325 (regravar quando o registro estava so na memoria) gravando uma vez por colecao tocada. Falha na gravacao continua contando erro e segurando o cursor.
- **Verificação:** confirmado por verificador. sync.js:1517 `mutations.forEach(m => {` e dentro de cada ramo `localStorage.setItem(map.storage, JSON.stringify(coll))` (1533, 1549, 1572, 1588, 1610), inclusive no ramo 'registro ja igual' (1587-1589). O pull nao e paginado no servidor (perf-backend-2), entao since=0 entrega tudo num lote e o custo e O(N^2) de serializacao na thread principal. Nenhuma guarda agrega as gravacoes.
- **Correção mínima (verificador):** Dentro do forEach, trocar cada setItem por `tocadas.add(map)` e, apos o laco, gravar cada colecao tocada uma vez dentro de try/catch que incrementa errorsThisBatch em falha (preservando o efeito do #3325 de segurar o cursor). Arquivo: sync.js.
- **Teste que prova:** Teste JS do PWA (pasta de testes do PWA, ex.: tests/pwa/sync-apply.test.js): applyServerMutations_ComMilMutacoesDePedido_GravaCadaColecaoUmaVez, espionando localStorage.setItem; hoje chama 1000 vezes, com a correcao 1 vez. Mais um caso: setItem lancando na gravacao final ainda conta erro e nao avanca o cursor.
- **Risco da correção:** Se a gravacao final falhar, todas as mutacoes do lote ficam so na memoria (hoje as anteriores ao erro ja estavam gravadas); a contagem de erro precisa segurar o cursor para o lote inteiro ser reaplicado.

#### pwa-aparelho-2 · P3 · Cada salvamento clona e compara o estado inteiro (custo proporcional a todos os dados)

- **Tipo:** Desempenho. **Tier:** alto. **Esforço:** mais de meio dia. **Status:** aberto.
- **Onde:** `EasyStock.Api/wwwroot/pwa/sync.js:185-188,660-720; EasyStock.Api/wwwroot/pwa/js/app-nucleo.js:491`
- **Cenário:** Operador registra uma venda ou muda o status de um pedido. save() chama cdbOnPersist, que faz JSON.parse(JSON.stringify()) de produtos, clientes, pedidos, caixa e lotes para o snapshot, e depois JSON.stringify de cada registro dos dois lados para achar o que mudou. Com milhares de pedidos acumulados no aparelho, cada toque que salva custa dezenas a centenas de ms no celular, e a tela engasga.
- **Evidência:** snapshotForSync: return JSON.parse(JSON.stringify({ products: ..., clients: state.clients, orders: state.orders, cashEntries: state.cashEntries, batches: ... })); diffCollection compara JSON.stringify(p) !== JSON.stringify(item) para todos os itens
- **Correção sugerida:** Rastrear ids sujos na camada de salvamento (ou comparar updatedAt/versao antes do stringify) e clonar so o que mudou. Medir com 5 mil pedidos antes de mexer. Mexe no nucleo do diff de mutacoes, por isso precisa de spec e teste de caracterizacao.
- **Verificação:** confirmado por verificador. sync.js:1652-1654 `window.cdbOnPersist = function (state) { const muts = computeMutations(lastSnapshot, state); lastSnapshot = snapshotForSync(state);` ; snapshotForSync (185-188) faz JSON.parse(JSON.stringify(...)) de products, clients, orders, cashEntries e batches; diffCollection (684-700) faz JSON.stringify(p) !== JSON.stringify(item) para todo item, mesmo quando updatedAt e igual (693: `a !== b || JSON.stringify...`). Custo proporcional ao estado inteiro em cada save. Nao medido em aparelho; impacto depende do volume local.
- **Correção mínima (verificador):** Primeiro medir com 5 mil pedidos. Se confirmar engasgo: em diffCollection de orders e clients, so stringificar quando updatedAt/lastOrder difere ou o objeto mudou de referencia, e no snapshot clonar so os itens que geraram mutacao (atualizando lastSnapshot por id). Arquivo: sync.js. Exige teste de caracterizacao do diff antes.
- **Teste que prova:** Teste JS de caracterizacao: computeMutations_ComPedidoEditadoSemTrocarUpdatedAt_AindaGeraUpsert (garante a regra atual), mais benchmark cdbOnPersist_Com5000Pedidos_AbaixoDe50ms que falha hoje.
- **Risco da correção:** Alto: e o nucleo que transforma edicao local em mutacao. Edicao que nao troca updatedAt (varias telas mexem no objeto direto) deixaria de subir ao servidor, perdendo venda ou status.

#### pwa-aparelho-4 · P3 · Troca de service worker recarrega a pagina na hora, sem checar se ha tela em edicao

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Api/wwwroot/pwa/js/app-arranque.js:476-480,486-504; EasyStock.Api/wwwroot/pwa/sw.js:68-74`
- **Cenário:** Operadora esta no meio de um pedido (cliente escolhido, itens digitados) e o app volta ao primeiro plano depois de um deploy. O visibilitychange chama reg.update(), o SW novo instala, recebe SKIP_WAITING (e ja chama skipWaiting no install), assume o controle e dispara controllerchange. O listener faz location.reload() sem condicao e o formulario nao salvo some. O sync.js tem a guarda _telaOcupada para o reload por mutacao do servidor (sync.js:1499), mas este caminho nao a usa.
- **Evidência:** navigator.serviceWorker.addEventListener('controllerchange', () => { if (refreshing) return; refreshing = true; location.reload(); });
- **Correção sugerida:** Reaproveitar a mesma guarda de tela ocupada: se ocupada, adiar o reload ate a tela ficar livre (como _recarregarQuandoLivre) e avisar com toast. Nao tirar o skipWaiting do install sem decidir o que fazer com a pagina velha.
- **Verificação:** confirmado por verificador. app-arranque.js:476-480 `navigator.serviceWorker.addEventListener('controllerchange', () => { if (refreshing) return; refreshing = true; location.reload(); });` sem checar _telaOcupada; sw.js:72 chama self.skipWaiting() no install e 80 clients.claim(), e app-arranque.js:502-503 dispara reg.update() a cada visibilitychange. Atenuante: o bloco so roda fora do APK (`window.CDB_CONFIG?.isPilot !== true`, linha 474), ou seja, no PWA de navegador, que e backup offline (ADR-0059).
- **Correção mínima (verificador):** No listener de controllerchange, delegar a recarga a window.cdbSync._recarregarQuandoLivre (exposta) ou reimplementar a espera: se a tela estiver ocupada, marcar pendente e recarregar quando livre, com toast 'Atualizacao pronta'. Arquivo: app-arranque.js (e export em sync.js).
- **Teste que prova:** Teste JS/jsdom: controllerchange_ComModalDePedidoAberto_NaoRecarregaAteFechar (stub location.reload e _telaOcupada=true; hoje reload e chamado na hora).
- **Risco da correção:** Pagina velha rodando com SW novo ja ativo (skipWaiting + claim) pode buscar asset de versao nova com JS velho; adiar muito o reload aumenta essa janela.

#### pwa-aparelho-5 · P3 · Backup pre-sync que falha bloqueia todo o envio da fila no APK

- **Tipo:** Operação. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Api/wwwroot/pwa/sync.js:1019-1029,940-950`
- **Cenário:** No APK, o usuario revoga a permissao de armazenamento ou o disco enche, e localBackupToFile('pre-sync') falha sem nem o armazenamento interno funcionar. Cada flush devolve 'backup-failed' antes do fetch. Nenhuma venda sai do aparelho, e o aviso e um toast que so reaparece a cada 5 minutos. O app parece funcionar, mas o console fica sem as vendas do dia ate alguem mexer no aparelho.
- **Evidência:** if (!backup || !backup.ok) { _avisarBackupFalhou(); _relatarBackup('falhou', backup, excecao, queue.length); return 'backup-failed'; }
- **Correção sugerida:** Manter o bloqueio por poucas tentativas e depois enviar mesmo assim (a fila ja esta em IDB e localStorage), mantendo o aviso persistente e o relato ao servidor. Decisao de produto: o #2184 escolheu bloquear de proposito.
- **Verificação:** confirmado por verificador. sync.js:1019-1029: com canal nativo, se localBackupToFile('pre-sync') falha, `_avisarBackupFalhou(); _relatarBackup('falhou', ...); return 'backup-failed';` antes do fetch; _avisarBackupFalhou (940-949) limita o toast a 1 a cada 5 min. O comportamento e o descrito, mas e decisao deliberada do #2184 (comentario 1016-1018) e ha relato ao servidor (_relatarBackup, 955-964, #2877), entao o servidor ve a fila parada. Defeito real e de produto, nao de codigo.
- **Correção mínima (verificador):** Decisao do Felipe: apos N falhas consecutivas de backup (ex.: 3), enviar mesmo assim mantendo aviso persistente (banner, nao toast) e o relato. Arquivo: sync.js. Sem decisao, nao mexer.
- **Teste que prova:** Teste JS: flush_ComBackupFalhandoTresVezes_EnviaNaQuartaEMostraBanner (hoje retorna 'backup-failed' para sempre).
- **Risco da correção:** Contraria o #2184: venda enviada sem backup local pode se perder se o servidor gravar errado e o aparelho for limpo; precisa de GO de produto.

#### pwa-aparelho-6 · P3 · 401 no pull marca o pareamento invalido sem avisar a tela, e o flush passa a sair em silencio

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Api/wwwroot/pwa/sync.js:1262,1008,1061-1069`
- **Cenário:** A chave do aparelho e revogada no console. O primeiro pedido a receber 401 e o pull, que so faz _pairingInvalid = true e retorna. O flush seguinte sai em 1008 com 'auth' antes de fazer fetch, entao o callback cdbApp.onPairingInvalid (so chamado em 1066) nunca roda. A operadora segue vendendo, as vendas ficam na fila e ninguem avisa para re-parear. O mesmo vale para os 401 em 1900, 2295, 2422 e 2603.
- **Evidência:** sync.js:1262: if (resp.status === 401) { _pairingInvalid = true; return; } contra sync.js:1008: if (_pairingInvalid) return 'auth'; e o onPairingInvalid so em 1066.
- **Correção sugerida:** Centralizar o 401 numa funcao _marcarPareamentoInvalido() que seta a flag e chama onPairingInvalid uma vez, e usar essa funcao em todos os pontos. Confirmar antes se a UI mostra o estado 'auth' por outro caminho (o heartbeat, por exemplo).
- **Verificação:** confirmado por verificador. sync.js:1262 `if (resp.status === 401) { _pairingInvalid = true; return; }` no pull, e 1008 `if (_pairingInvalid) return 'auth';` faz o flush sair antes do fetch, entao onPairingInvalid (so em 1066-1067) nao roda e o toast de app-nucleo.js:15279-15280 nunca aparece. Mesmo padrao em 1900, 2295, 2422, 2603. Atenuante que reduz a gravidade: no APK o chip de status le isPairingInvalid e mostra 'Neste aparelho · nao conectado' (app-nucleo.js:1878-1880), e o Diagnostico tambem (7921); no PWA de navegador nao ha esse aviso.
- **Correção mínima (verificador):** Criar `_marcarPareamentoInvalido()` em sync.js que seta a flag e chama cdbApp.onPairingInvalid uma unica vez (guarda por flag), e usar nos 6 pontos. Arquivo: sync.js.
- **Teste que prova:** Teste JS: pull_Com401_ChamaOnPairingInvalidUmaVez (mock fetch 401 no pull e depois flush; hoje onPairingInvalid tem 0 chamadas).
- **Risco da correção:** Baixo; risco de toast repetido se a guarda de uma vez falhar, e o ponto 410 (falha ao salvar pareamento) nao deve virar o mesmo aviso de revogacao.

#### pwa-aparelho-7 · P3 · parseMoneyInput trata '1.500' como 1,50

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Api/wwwroot/pwa/js/app-nucleo.js:14628-14642; EasyStock.Api/wwwroot/pwa/index.html:755,762`
- **Cenário:** A operadora cadastra um produto digitando o preco como '1.500' (ponto de milhar pt-BR) no campo newProdPrice, que e type=text sem mascara (so oninput=updateMarginPreview). Sem virgula, a funcao nao remove o ponto e parseFloat('1.500') devolve 1.5. O produto fica a R$ 1,50 sem aviso. Com '12.50' o ponto e decimal, entao a regra e ambigua.
- **Evidência:** if (s.indexOf(',') >= 0 && s.indexOf('.') >= 0) {...} else if (s.indexOf(',') >= 0) { s = s.replace(',', '.'); } const n = parseFloat(s);
- **Correção sugerida:** Aplicar maskMoneyInput nos campos de preco e custo (como o cashAmount ja tem) e, no parse, tratar ponto seguido de exatamente 3 digitos e sem virgula como milhar. Teste com '1.500', '12.50', '1.234,56' e '0,5'. Nao verifiquei o contexto das chamadas em 14226-14272.
- **Verificação:** confirmado por verificador. app-nucleo.js:14635-14641: so remove pontos quando ha virgula e ponto juntos; com '1.500' cai em parseFloat('1.500') = 1.5. saveNewProduct le newProdPrice/newProdCost por parseMoneyInput (14268-14273) sem mascara; index.html:755 e 762 sao type=text com oninput=updateMarginPreview, sem maskMoneyInput. formatMoneyInput (14501-14503) grava '1500,00' sem milhar, entao o problema e so a digitacao manual com ponto de milhar. A previa de margem pode deixar o erro visivel, mas nao bloqueia.
- **Correção mínima (verificador):** Em parseMoneyInput, sem virgula e com ponto seguido de exatamente 3 digitos no fim (/^\d{1,3}(\.\d{3})+$/), tratar como milhar e remover os pontos. Arquivo: app-nucleo.js. Mascara nos campos e opcional.
- **Teste que prova:** Teste JS: parseMoneyInput_MilharSemVirgula ('1.500' -> 1500, '12.50' -> 12.5, '1.234,56' -> 1234.56, '0,5' -> 0.5, '1.234.567' -> 1234567); hoje '1.500' devolve 1.5.
- **Risco da correção:** Quem digita preco com ponto decimal e 3 casas ('1.250' querendo 1,25) passaria a gravar 1250; parseMoneyInput e usado tambem no caixa (cashAmount), entao o teste precisa cobrir esses chamadores.

#### pwa-aparelho-8 · P3 · saveQueue regrava a fila inteira a cada mutacao, no localStorage e no IDB

- **Tipo:** Desempenho. **Tier:** baixo. **Esforço:** meio dia. **Status:** aberto. **Issue:** #400 (generica sobre hardening da fila, nao cobre este ponto).
- **Onde:** `EasyStock.Api/wwwroot/pwa/sync.js:574-596; EasyStock.Api/wwwroot/pwa/queue-store.js:211-222`
- **Cenário:** Aparelho offline acumula centenas de mutacoes. Cada enqueue ou remocao faz JSON.stringify da fila toda no localStorage (sincrono) e dispara saveAll no IDB com clear() mais put() de todos os itens. O custo por mutacao cresce com o tamanho da fila (O(N) por operacao, O(N^2) no total), e a copia no localStorage empurra o limite de 5 MB.
- **Evidência:** localStorage.setItem(QUEUE_KEY, JSON.stringify(q)); ... window.cdbQueueStore.saveAll(q) // store.clear(); for (...) store.put(items[i]);
- **Correção sugerida:** No modo IDB, gravar so o delta (addOne e removeMany ja existem) e deixar a copia no localStorage como contingencia reduzida ou so durante a janela de migracao.
- **Verificação:** não verificado (lido no código).

#### pwa-aparelho-9 · P3 · Conflito de sync em modo degradado nunca sai da fila e prende o pull da entidade

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** meio dia. **Status:** aberto.
- **Onde:** `EasyStock.Api/wwwroot/pwa/sync.js:1120-1127,1180-1188,1520`
- **Cenário:** IDB falhou no aparelho (modo degradado) e o servidor devolve 'conflict:' para uma mutacao. _guardarConflitos lanca porque qs.degraded, o catch geral devolve 'retry', e a mutacao continua na fila. Todo flush repete o conflito e a mesma excecao. Como a mutacao esta pendente, applyServerMutations adia o pull dessa entidade (pending.has) e o cursor nao avanca para o lote inteiro. Tambem fica sem processar o restante de result.rejected (migrate e recusadas).
- **Evidência:** if (!qs || !qs.ready || qs.degraded || typeof qs.addConflict !== 'function') throw new Error('Não foi possível preservar os conflitos. A fila original foi mantida.');
- **Correção sugerida:** No modo degradado, guardar o conflito no localStorage (chave propria) ou mover para uma lista em memoria com aviso persistente, em vez de lancar. Processar migrate e recusadas antes dos conflitos.
- **Verificação:** não verificado (lido no código).

#### pwa-aparelho-10 · P3 · Retidos do pull perdidos quando o localStorage esta cheio, e o cursor avanca mesmo assim

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Api/wwwroot/pwa/sync.js:1233-1236,1289-1296`
- **Cenário:** Aparelho com localStorage perto do limite recebe um pull com registros em conflito ou dead-letter, que ficam em 'retidos'. _gravarRetidos engole o erro de quota, e a linha seguinte grava o cursor do servidor. Os registros retidos so existem em memoria e somem no proximo reload; o cursor ja passou deles. Se a conferencia de ids do #3735 (conferir) nao os recuperar, o aparelho fica sem a versao do servidor desse registro.
- **Evidência:** function _gravarRetidos(v) { try { ...localStorage.setItem(PULL_RETIDOS_KEY, ...); } catch (_) {} } ... _gravarRetidos(Object.assign(retidos, retidosAgora)); localStorage.setItem(PULL_CURSOR_KEY, String(serverTime));
- **Correção sugerida:** Fazer _gravarRetidos devolver sucesso ou falha e, em falha, nao avancar o cursor (lancar como no resto do pull). Guardar retidos no IDB em vez do localStorage.
- **Verificação:** não verificado (hipótese).

#### pwa-aparelho-11 · P3 · Service worker: activate apaga o cache de render de etiquetas e o cache.put do SWR nao e esperado

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Api/wwwroot/pwa/sw.js:76-82,110-116,94-100`
- **Cenário:** (a) A cada deploy o activate apaga todos os caches diferentes de CACHE_VERSION, inclusive etq-render-v1, e a primeira impressao de etiqueta de cada versao refaz o render pela rede (offline, falha). (b) staleWhileRevalidate e networkFirstWithTimeout chamam caches.open().then(put) sem event.waitUntil, e o navegador pode matar o worker antes de gravar. O recurso fica sem atualizar no cache e a versao velha e servida de novo.
- **Evidência:** keys.filter(k => k !== CACHE_VERSION).map(k => caches.delete(k)) e const copy = resp.clone(); caches.open(CACHE_VERSION).then(c => c.put(req, copy));
- **Correção sugerida:** Manter ETQ_RENDER_CACHE no filtro do activate e passar o put para event.waitUntil (repassar o event para as funcoes auxiliares).
- **Verificação:** não verificado (lido no código).

#### pwa-aparelho-12 · P3 · IndexedDB da fila sem tratamento de onversionchange, onblocked e fechamento da conexao

- **Tipo:** Bug. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Api/wwwroot/pwa/queue-store.js:20,46-64`
- **Cenário:** DB_VERSION = 1 e o open nao tem onblocked nem onversionchange, e a conexao guardada em db nao tem onclose. No dia em que uma versao futura subir DB_VERSION, uma aba antiga do PWA aberta (ou o APK em segundo plano) segura a conexao velha e o upgrade fica bloqueado, sem aviso. Se o navegador fechar a conexao (limpeza de armazenamento), os writes seguintes lancam InvalidStateError e a fila so avisa por console.warn.
- **Evidência:** var req = indexedDB.open(DB_NAME, DB_VERSION); req.onupgradeneeded = ...; req.onsuccess = function (e) { resolve(e.target.result); }; (nenhum handler de versionchange, blocked ou close)
- **Correção sugerida:** No onsuccess, db.onversionchange = () => { db.close(); } e db.onclose reabrindo ou caindo para o modo degradado. No open, tratar req.onblocked com aviso. Teste com duas conexoes.
- **Verificação:** não verificado (lido no código).

#### pwa-aparelho-13 · P3 · Total do pedido soma floats sem arredondar e app-nucleo.js concentra 15 mil linhas

- **Tipo:** Manutenção. **Tier:** baixo. **Esforço:** meio dia. **Status:** aberto.
- **Onde:** `EasyStock.Api/wwwroot/pwa/js/app-nucleo.js:8801,570,1940 (totais); 7789 (openDiagnostics, 247 linhas); 11841 (drawProducaoEtiquetaCanvas, 204 linhas)`
- **Cenário:** o.total = sum(qty * unitPrice) sem Math.round(x*100)/100: 3 x 0,10 gera 0.30000000000000004, que vai no payload de order.upsert e na comparacao por JSON.stringify do diff. money() arredonda na exibicao, entao a tela nao mostra o erro, mas o valor bruto vai ao servidor. Separadamente, o arquivo unico de 15 mil linhas tem funcoes de 150 a 250 linhas (openDiagnostics, drawProducaoEtiquetaCanvas, drawOrderHorizCanvas, saveOrder, _buildAttentionItemsImpl), o que dificulta teste e revisao.
- **Evidência:** o.total = (o.items || []).reduce((s, i) => s + (Number(i.qty) || 0) * (Number(i.unitPrice) || 0), 0);
- **Correção sugerida:** Arredondar o total a centavos na origem (funcao unica calcTotal) e, quando valer a pena, dividir app-nucleo.js por tela (diagnostico, etiquetas, pedido). Nao prioritario.
- **Verificação:** não verificado (hipótese).

### Manutenção, arquitetura e testes

#### manutencao-testes-1 · P3 · ComandaClienteUseCase concentra 1072 linhas e métodos de 100+ linhas

- **Tipo:** Manutenção. **Tier:** alto. **Esforço:** mais de meio dia. **Status:** aberto. **Issue:** #2298.
- **Onde:** `EasyStock.Application/UseCases/Atendimento/Comanda/ComandaClienteUseCase.cs:369 (EnviarAsync, 127 linhas), :162 (EstadoAsync, 106 linhas)`
- **Cenário:** Quem mexe no envio da comanda (cobrança, compensação, aviso ao canal, frete combinado) precisa ler 1072 linhas e a classe tem dezenas de dependências. Uma alteração no desfazer do envio pode quebrar a cobrança pós-commit sem teste direto da peça.
- **Evidência:** wc -l = 1072 linhas e 74 KB. Métodos por tamanho: EnviarAsync (369) 127 linhas, EstadoAsync (162) 106 linhas, CobrarDepoisDoCommitAsync (539) 45, DesfazerEnvioAsync (641) 43, SalvarLinkAsync (313) 42.
- **Correção sugerida:** Seguir a issue #2298: extrair o desfazer/compensação, a cobrança pós-commit e o cálculo de estado em colaboradores com teste próprio, sem mudar o contrato do use case.
- **Verificação:** não verificado (lido no código).

#### manutencao-testes-2 · P3 · OrderLinker.ExecuteAsync (253 linhas) e SyncMutationDispatcher.ApplyOrder (154 linhas) misturam vínculo, estoque, caixa e status

- **Tipo:** Manutenção. **Tier:** alto. **Esforço:** mais de meio dia. **Status:** aberto.
- **Onde:** `EasyStock.Api/Mobile/Services/Linkers/OrderLinker.cs:65-318; EasyStock.Api/Mobile/Services/SyncMutationDispatcher.cs:354-508`
- **Cenário:** Corrigir um bug de sincronização do pedido do aparelho obriga a entender, no mesmo método, a criação do pedido do ERP, o vínculo de cliente e produto, a baixa de estoque, o cancelamento da venda e o status. Cada bloco engole a exceção com catch(Exception), loga e segue, então um erro novo vira warning silencioso em vez de falha visível.
- **Evidência:** OrderLinker.ExecuteAsync: 253 linhas num único método, com 3 SaveChangesAsync e try/catch aninhados (linhas 213-223, 297). OrderLinker tem 11 blocos catch(Exception) (linhas 215, 297, 403, 512, 555, 596, 621, 657, 692, 729, 775), quase todos com log e DescartarMudancasPendentes. ApplyOrder tem 154 linhas. Os dois arquivos somam 829+841 linhas e 100 KB.
- **Correção sugerida:** Fatiar ExecuteAsync em passos nomeados (resolver pedido, linkar FKs, levar status, baixar estoque), cada um com resultado tipado em vez de catch genérico, e ApplyOrder por responsabilidade (upsert do espelho, regra de estoque, eventos SSE). Fazer atrás dos testes de sync que já existem.
- **Verificação:** não verificado (lido no código).

#### manutencao-testes-3 · P3 · Regra "status que baixa estoque" duplicada como string mágica fora do domínio

- **Tipo:** Manutenção. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Api/Mobile/Services/SyncMutationDispatcher.cs:508-509 e OrderLinker.cs:294, comparando com EasyStock.Domain/Sales/PedidoStateMachine.cs:100`
- **Cenário:** Alguém adiciona um status que desconta estoque (ou muda a regra) em PedidoStateMachine.ComEstoqueDescontado. O caminho do aparelho continua baixando só em pronto, saiu_para_entrega e entregue, e o pedido do aparelho passa a divergir do pedido do ERP em baixa e devolução de estoque.
- **Evidência:** public static bool StatusDescontaEstoque(string status) => status is "pronto" or "saiu_para_entrega" or "entregue"; (o comentário diz "espelha StatusPedido.ComEstoqueDescontado"). O domínio tem HashSet {Pronto, SaiuParaEntrega, Entregue} em PedidoStateMachine.cs:100-101. O XML summary de ApplyStockRule está solto acima do método (linhas 500-507). Há "pronto"/"cancelado" literais em mais de 10 pontos do Api/Mobile (Dispatcher 128, 487, 509, 522; OrderLinker 312). Só um teste de unidade usa StatusDescontaEstoque, e não confirmei que ele prende as duas listas uma à outra.
- **Correção sugerida:** Mapear o texto do aparelho para StatusPedido num único ponto e chamar PedidoStateMachine.DescontaEstoque, ou adicionar teste de arquitetura que compare as duas listas. Trocar os literais por constantes.
- **Verificação:** não verificado (hipótese).

#### manutencao-testes-4 · P3 · Arredondamento de dinheiro repetido 32 vezes em vez de usar Dinheiro.Arredondar

- **Tipo:** Manutenção. **Tier:** baixo. **Esforço:** meio dia. **Status:** aberto. **Issue:** #2373.
- **Onde:** `EasyStock.Domain/ValueObjects/Dinheiro.cs:15; ocorrências em CheckoutCoreService, PlanoPagamentoEncomenda, GerarCobrancaPedidoUseCase, ValidacaoFinanceira, LegacySnapshotImportService e outros`
- **Cenário:** A regra "2 casas, longe do zero" vive em Dinheiro.Arredondar, mas o código reescreve Math.Round(x, 2, MidpointRounding.AwayFromZero) em cada lugar. Quem escrever um novo cálculo copia o Math.Round simples (ToEven) e passa a dar 1 centavo de diferença entre cobrança e conta.
- **Evidência:** git grep: 32 linhas com Round(..., 2, MidpointRounding.AwayFromZero) fora de testes e migrações, contra 1 uso de Dinheiro.Arredondar em Application/Api/Infra (5 no total do repositório, quase todos no Domain). 95 chamadas de Round no total, a maioria sem Midpoint, em relatórios e analytics.
- **Correção sugerida:** Trocar as 32 ocorrências por Dinheiro.Arredondar e criar um teste de arquitetura que proíba Math.Round de decimal em caminho de valor cobrado sem MidpointRounding.
- **Verificação:** não verificado (lido no código).

#### manutencao-testes-5 · P3 · Estorno de parcela a pagar e a receber é cópia, e o lado Pagar não usa transação nem trava

- **Tipo:** Manutenção. **Tier:** baixo. **Esforço:** meio dia. **Status:** aberto.
- **Onde:** `EasyStock.Application/UseCases/Financeiro/Pagamentos/EstornarPagamentoParcelaUseCase.cs:22-85 (Pagar) e :103-173 (Receber)`
- **Cenário:** Dois cliques simultâneos em "estornar" o mesmo pagamento de uma conta a pagar: os dois leem pag.Status != Estornado, os dois estornam, e a trilha de auditoria ganha dois eventos "PagamentoEstornado" com -R$ valor. O efeito no saldo é idempotente por ser a mesma linha, mas o histórico mostra o estorno em dobro. Outra consequência da cópia: a correção feita num lado (como a trava #3783 só no Receber) não chega ao outro.
- **Evidência:** O bloco de estorno do movimento de caixa é igual nos dois lados (linhas 48-55 e 132-139): CaixaFechadoGuard.RetratadoAsync + mov.Estornar + UpdateMovimentoAsync. O Pagar chama GetParcelaWithContaAsync, checa `if (pag.Status == StatusPagamentoParcela.Estornado) return true;` e faz uow.CommitAsync() sem ExecuteInTransactionSemRetryAsync nem TravarAsync. O Receber só trava quando `pedidos is not null`. Não verifiquei se a entidade tem controle de concorrência (xmin/rowversion) que cubra o caso.
- **Correção sugerida:** Extrair o bloco de caixa para um helper compartilhado e rodar o Pagar (e o Receber sem pedido) dentro de transação com a mesma trava de parcela. Escrever primeiro um teste de duas chamadas concorrentes.
- **Verificação:** não verificado (hipótese).

#### manutencao-testes-6 · P3 · 27 Thread.Sleep em testes, causados por entidades do Domain que chamam DateTime.UtcNow direto

- **Tipo:** Teste. **Tier:** baixo. **Esforço:** meio dia. **Status:** aberto. **Issue:** #829.
- **Onde:** `EasyStock.Domain.Tests/Entities/Storefront/CardapioItemTests.cs:351,365,380 (7 no arquivo); StorefrontTests.cs:217,231,244; EasyStock.Domain/Entities/Storefront/CardapioItem.cs:132,146,160`
- **Cenário:** O teste espera 10 ms de relógio real para ver AlteradoEm mudar. Em CI carregado ou com resolução baixa de relógio, AlteradoEm pode ficar igual a `antes` e o teste falha sem defeito, ou deixa de provar a mudança. O custo da suíte também sobe a cada Sleep.
- **Evidência:** `var antes = item.AlteradoEm; Thread.Sleep(10); item.TornarVisivel(); ... AlteradoEm > antes`. git grep conta 27 Thread.Sleep em arquivos de teste, com ocorrências em Domain.Tests (CardapioItemTests 7, StorefrontTests 7, JanelaEntregaTests 3, CredencialIntegracaoTests 3). O Domain usa DateTime.UtcNow direto: CardapioItem 23, Storefront 15, Usuario 14, Pedido 13. O Api.UnitTests ainda tem Task.Delay(1500) em ChatSiteControllerTests.cs:90 e :149.
- **Correção sugerida:** Passar o instante como parâmetro nos métodos de domínio (padrão Mensagem.Saida(..., agora, ...) que o próprio repositório já usa) e trocar os Sleep por instantes fixos. Priorizar as entidades que os testes dormem para esperar. Registrar em docs/dev/flaky-tests.md os Delay(1500) que ficarem.
- **Verificação:** não verificado (lido no código).

#### manutencao-testes-7 · P3 · Classes com TimeProvider injetado ainda chamam DateTime.UtcNow direto

- **Tipo:** Manutenção. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Application/Services/Storefront/CheckoutCoreService.cs:283,647,672; EasyStock.Application/UseCases/Atendimento/Webhook/ProcessarEventoWhatsAppUseCase.cs:446,468,538,586; EasyStock.Application/UseCases/Storefront/Checkout/IniciarCheckoutGuestUseCase.cs:200`
- **Cenário:** O teste fixa o relógio com FakeTimeProvider para a janela de entrega e o prazo mínimo, mas AlteradoEm e CriadoEm do pedido saem do relógio real. Um teste que compare esses carimbos com o instante "agora" do fake dá resultado errado ou instável. Também há duas fontes de horário no mesmo fluxo de checkout.
- **Evidência:** CheckoutCoreService recebe `TimeProvider timeProvider` (linha 110) e o usa em 182, 194, 227, 371, 447, 521, 539, mas linha 283 faz `pedido.AlteradoEm = DateTime.UtcNow;` e 647 e 672 `CriadoEm = DateTime.UtcNow`. ProcessarEventoWhatsAppUseCase tem 5 DateTime.UtcNow e IniciarCheckoutGuestUseCase 1, com TimeProvider no mesmo arquivo.
- **Correção sugerida:** Trocar os 9 pontos por timeProvider.GetUtcNow().UtcDateTime, sem mudar a regra de fuso (os valores já são UTC).
- **Verificação:** não verificado (lido no código).

#### manutencao-testes-8 · P3 · Compensação do envio da comanda engole qualquer falha e só registra log

- **Tipo:** Operação. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Application/UseCases/Atendimento/Comanda/ComandaClienteUseCase.cs:641-678 (catch em 674)`
- **Cenário:** O Mercado Pago cria a cobrança, a gravação da confirmação falha (queda curta do banco) e DesfazerEnvioAsync também falha. O cliente recebe erro, mas o pedido fica em AguardandoPagamento com estoque reservado e cobrança viva, e o operador não vê aviso nenhum, só uma linha de log. O cliente pode tentar de novo e gerar um segundo pedido.
- **Evidência:** `catch (Exception ex) { logger.LogError(ex, "Comanda: envio nao desfeito pedidoId={PedidoId} linkId={LinkId}", ...); }` dentro de DesfazerEnvioAsync, chamado em 562 e 574 antes do `throw;` original. O método não recebe CancellationToken e usa CancellationToken.None na transação. Há job de pedidos expirados no repositório (PedidoStorefrontRepositoryExpirados) que pode recolher o pedido, mas não confirmei que ele cobre esse estado. Mitigado, daí P3 e hipótese.
- **Correção sugerida:** Publicar um evento de operação ou aviso ao operador quando a compensação falha, para a atendente conferir o pedido, e cobrir com teste em que o segundo commit também lança.
- **Verificação:** não verificado (hipótese).

#### manutencao-testes-9 · P3 · Total do pedido atribuído direto no serviço de checkout, contornando o domínio

- **Tipo:** Manutenção. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Application/Services/Storefront/CheckoutCoreService.cs:276-283`
- **Cenário:** A regra de total líquido (itens + frete - desconto) é recalculada fora da entidade Pedido porque os itens entram por AddItemAsync e não por pedido.Itens. Uma mudança em Pedido.RecalcularTotal ou no arredondamento não chega a esse caminho, e o total gravado do pedido do site pode divergir do total de pedidos criados por outros caminhos.
- **Evidência:** Comentário no código: "RecalcularTotal() computaria 0 (coleção vazia); por isso atribuímos o Total diretamente". Código: `pedido.Total = Pedido.TotalLiquidoDe(itens.Sum(i => i.Subtotal), itemFrete.Subtotal, pedido.Desconto); ... pedido.AlteradoEm = DateTime.UtcNow;`. A regra usa o helper estático do domínio (TotalLiquidoDe), então o risco é pequeno; é dívida de estrutura.
- **Correção sugerida:** Adicionar um método de domínio Pedido.DefinirTotalDosItens(subtotalItens, frete) usado por este caminho, para que atribuição de Total e AlteradoEm fiquem numa só peça com teste de unidade.
- **Verificação:** não verificado (hipótese).

#### manutencao-testes-10 · P3 · Casos de uso de estorno com cobertura rasa ou só indireta

- **Tipo:** Teste. **Tier:** baixo. **Esforço:** meio dia. **Status:** aberto.
- **Onde:** `EasyStock.Application.Tests/UseCases/Financeiro/BancaContasFinanceiras2095Tests.cs:158,183; EasyStock.Application.Tests/UseCases/Financeiro/ContaReceberDoPedidoComBaixaTests.cs:48; EasyStock.Application/UseCases/EstornarSaida/EstornarSaidaUseCase.cs`
- **Cenário:** O estorno de parcela a pagar e a receber é construído em poucos testes (um por lado em BancaContasFinanceiras2095Tests, mais um de conta de pedido). Faltam os ramos que mexem em dinheiro: dia de caixa fechado (movimento retratado não pode ser tocado), estorno repetido, pagamento sem movimento de caixa. Uma regressão no guard de dia fechado não seria pega. EstornarSaidaUseCase é construído em 1 teste.
- **Evidência:** git grep em testes: `new EstornarPagamentoParcelaReceberUseCase(` aparece em BancaContasFinanceiras2095Tests:183 e ContaReceberDoPedidoComBaixaTests:48, `new EstornarPagamentoParcelaPagarUseCase(` em :158 e em ContasAPagarControllerTests:46 (esse com repositório fake de controller). `new EstornarSaidaUseCase(`: 1 construção em testes. CancelarPedidoUseCase está bem coberto (21 arquivos). Só medi por contagem de arquivos e construções, não por cobertura de linha.
- **Correção sugerida:** Escrever testes de unidade diretos de EstornarPagamentoParcela{Pagar,Receber}UseCase com FakeTimeProvider cobrindo dia fechado, repetição e ausência de movimento, antes de extrair o bloco duplicado do achado 5.
- **Verificação:** não verificado (hipótese).

### Resiliência e operação

#### operacao-1 · P2 · /health/notificacoes esta 503 Degraded em producao e a resposta nao diz por que

- **Tipo:** Operação. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** em correção. **Issue:** #3906.
- **Onde:** `EasyStock.Api/Hosting/HealthCheckResponseWriter.cs:29; scripts/deploy/producao/compose.yaml:101-105; EasyStock.Infra.Notifications/Hosting/NotificacoesBacklogHealthCheck.cs:88-89`
- **Cenário:** O vigia externo (UptimeRobot) so olha o status HTTP e ve 503 permanente em /health/notificacoes. Quem abre a URL recebe description null, porque o escritor so preenche a descricao quando 'detalhar' e verdadeiro, entao nao da para saber se e backlog, falha por hora, Indeterminado ou Simulado. O worker em producao loga que o SMTP nao esta configurado e que usa o console (nenhum e-mail sai), e o compose entrega Smtp__Host vazio por padrao. O check marca Degraded para Simulado em Production, entao e a causa mais provavel. O alarme fica ligado e ninguem consegue agir sobre ele.
- **Evidência:** Medido em 20/12: /health/notificacoes status 503, check NotificacoesBacklog Degraded, description null; /health, /health/disco e /health/dispatcher 200. Log do worker: 'E-mail: SMTP nao configurado (Smtp:Host ausente): usando o console, nenhum e-mail sera enviado'. HealthCheckResponseWriter.cs:29 'description = detalhar ? e.Value.Description : null'. compose.yaml:101 'Smtp__Host: "${EZ_SMTP_HOST:-}"'. NotificacoesBacklogHealthCheck.cs:88 'if (producao && medida.SimuladoNaUltimaHora > 0)'. A causa exata e hipotese: nao li os dados do check.
- **Correção sugerida:** 1) Configurar SMTP real no .env da VPS ou declarar Email:Provider=console de proposito e tirar Simulado do criterio de Degraded para esse caso. 2) Expor 'detalhar' para o caminho autenticado ou para o IP do vigia, para a causa aparecer na resposta.
- **Verificação:** confirmado por verificador. HealthCheckResponseWriter.cs:20 'var detalhar = ...IsDevelopment() == true' e :29 'description = detalhar ? e.Value.Description : null': em producao a descricao sempre sai nula. PipelineExtensions.cs:302-311 mapeia Degraded para 503. NotificacoesBacklogHealthCheck.cs:88-89 (Simulado em Production) e :92-93 ProvidersDeTeste() (WhatsApp stub e e-mail console sem Desligado) geram Degraded; compose.yaml:101 'Smtp__Host: "${EZ_SMTP_HOST:-}"' vazio por padrao. Causa exata segue hipotese. Na minha verificacao (20/12) mcp__baba-diag__saude retornou 502 em /health/notificacoes E em /health (raiz), corpo vazio: API fora ou em troca no momento; nao consegui remedir o 503, e o 502 geral merece checagem a parte.
- **Correção mínima (verificador):** 1) Expor a descricao do check de notificacoes em producao (o texto do NotificacoesBacklogHealthCheck so tem contagens e nomes de canal, sem segredo): passar um flag ao writer so para /health/notificacoes. 2) Decidir o canal: configurar EZ_SMTP_* no .env da VPS ou marcar Notifications:Email:Desligado=true (e WhatsApp se for o caso), que ProvidersDeTeste ja respeita.
- **Teste que prova:** EasyStock.Api.IntegrationTests: HealthNotificacoes_em_Production_degradado_traz_descricao: ambiente Production com provider de e-mail console; hoje checks[0].description == null; com a correcao contem 'console' ou 'Simulado'.
- **Risco da correção:** Expor descricao em endpoint publico revela canais configurados; limitar ao check de notificacoes. Marcar canal como Desligado silencia alarme real se alguem esperar e-mail.

#### operacao-2 · P3 · Alerta de aparelho offline so vai para o log, repete a cada 30 min e nunca silencia

- **Tipo:** Operação. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto.
- **Onde:** `EasyStock.Infra.Postgre/Hosting/MobileAlertService.cs:78-109`
- **Cenário:** Tres aparelhos nao revogados da mesma empresa estao sem sinal ha 525h, 367h e 28h. O servico regrava 'ALERTA CRITICO' no log a cada rodada, 48 vezes por dia, sem dedupe e sem notificar ninguem. O log enche de ruido e um alerta critico real, com aparelho recem caido, se perde no meio. O unico efeito e uma linha de WRN que ninguem le.
- **Evidência:** Medido nos logs do worker (12h): 'ALERTA CRITICO: empresa ec86796d-... tem 3 devices offline ha mais de 529h. Dispositivos: dev-l4j8njgqt-mxai5xw2 (28h), dev-2smbh6dn3-mvpn5v9j (529h), dev-f6hvud4p5-mvqax9ip (371h)', repetido a cada 30 min. Codigo: Where(d => !d.Revoked && d.LastSeenAt < staleAfter) e LogWarning nas linhas 99-108, sem estado entre rodadas.
- **Correção sugerida:** Alertar so na transicao (primeira vez que cruza 24h) e mandar pela notificacao interna da dona. Revogar ou ignorar automaticamente aparelho offline ha mais de N dias.
- **Verificação:** não verificado (medido).

#### operacao-3 · P3 · Varios jobs que enviam mensagem ou escrevem estado nao usam trava de advisory lock

- **Tipo:** Operação. **Tier:** baixo. **Esforço:** meio dia. **Status:** aberto.
- **Onde:** `EasyStock.Api/BackgroundServices/ (MensagensProgramadasBackgroundService, ReenvioMensagensBackgroundService, AtendimentoCaixaEmailBackgroundService, PedidoAtrasoJob, ImpressaoPendenteAlertaJob, VigiaOperacaoJob, RelatorioMensalJob, ProcessarRecebimentoJob, PodaIdCliqueAnuncioJob)`
- **Cenário:** 11 dos cerca de 26 arquivos de BackgroundServices referenciam PostgresAdvisoryLock; os acima nao. Com uma unica API isso nao aparece. Se o deploy sobrepuser duas instancias da API ou se ligarem uma segunda replica, MensagensProgramadas e Reenvio podem mandar a mesma mensagem de WhatsApp duas vezes ao cliente.
- **Evidência:** Grep de PostgresAdvisoryLock|TryAcquire|AdvisoryLock em BackgroundServices: 11 arquivos com ocorrencia, nenhum dos listados. A API roda como container unico (compose.yaml, servico api sem replicas). Nao li cada job para ver se ha outra protecao (status da linha, UPDATE condicional), por isso e hipotese. O doc de pendentes ja cita CobrancaPedidoJob como o ultimo job a migrar para a trava.
- **Correção sugerida:** Auditar cada job: onde nao ha claim atomico na linha, envolver a rodada em PostgresAdvisoryLock.TentarExecutarEmEscopoProprioAsync com chave nova em LockKeys, como o MobileAlertService.
- **Verificação:** não verificado (hipótese).

#### operacao-4 · P3 · otel, openobserve e whisper rodam sem healthcheck e o deploy nao os verifica

- **Tipo:** Operação. **Tier:** baixo. **Esforço:** até 1 hora. **Status:** aberto. **Issue:** 2107.
- **Onde:** `scripts/deploy/observabilidade/ e scripts/deploy/whisper/ (compose); scripts/deploy/vps-deploy.sh:200-211`
- **Cenário:** Se o faster-whisper travar, a transcricao de audio do atendimento falha sem sinal e o container continua 'Up'. O deploy so confere api, web e worker. Se o OpenObserve ou o collector parar, os logs que as ferramentas de diagnostico usam somem sem alarme.
- **Evidência:** Medido via containers: 'ez-otel|Up 5 weeks', 'ez-openobserve|Up 5 weeks', 'ez-whisper|Up 5 weeks' sem '(healthy)', ao contrario de ez-api, ez-web, ez-worker, ez-redis, ez-gotenberg e ez-mcp, todos '(healthy)'. Nao li os compose dessas stacks, entao a causa exata (healthcheck ausente ou imagem sem ferramenta para ele) nao esta confirmada.
- **Correção sugerida:** Adicionar healthcheck nos tres (TCP ou endpoint de saude de cada imagem) e incluir o whisper no vigia de integracoes.
- **Verificação:** não verificado (medido).

## 4. Refutados na verificação

| ID | O que dizia | Por que caiu |
|---|---|---|
| `reg-dinheiro-1` | Conta a receber do pedido nao acompanha item adicionado ou removido depois de gerada | A conta so nasce quando o status novo bate com config.StatusPedidoQueGeraContaReceber (AtualizarStatusPedidoUseCase.cs:218-225), cujo valor padrao e 'entregue' (ConfiguracaoLoja.cs:33 e :114). Entregue e status final (PedidoStateMachine.cs:92-93 Finais = {Entregue, Cancelado}), e os dois casos de uso barram pedido finalizado: AdicionarItemPedidoUseCase.cs:58-60 e RemoverItemPedidoUseCase.cs:54-55… |
| `reg-atendimento-2` | Migração RemoverAtendimentoAutomatico faz UPDATE em tabela multi-tenant sem fixar o bypass de RLS nem lock_timeout | As duas formas de migrar em producao ligam o bypass de RLS na conexao: Program.cs:166-171 ('using var _ = migrateDb.UseRowLevelSecurityBypass();' antes de MigrateAsync no --migrate-only) e StartupMigrationsAndSeed.cs:101-102 e :126-128 (UseRowLevelSecurityBypass antes de MigrateAsync/IMigrator.MigrateAsync). O interceptor SetTenantOnConnectionInterceptor.cs:183 emite 'SET app.bypass_rls = true' e… |

## 5. Cobertura e limites

O que cada revisor leu e o que ficou sem ler, nas palavras dele. Área sem achado não é área sem defeito: é área sem defeito encontrado nesta leitura.

- **Regressão: caixa, financeiro, cobrança e relatórios.** Cobri 20 das 25 chamadas de ferramenta uteis, todas a leitura (git show, git grep, gh issue list). Escopo: commits fix e feat de caixa, financeiro, cobranca, relatorios e banco entre 3e880c4c0 e ce8e57cbf, 17 no total. Li o diff de producao (sem docs e changelog) de: 32cafbd57 (iFood fora da gaveta), dcd3ba3be, df7a22906, c3a5e1a62 (conta a receber com baixa), c66fabb3f, 4e033daaf, 9c0b2e4ef, ba18f6b0a, 1440f4e7c, 22412450f, 2b8bd9e1b, 318cf6d29 (webhook Pix Efi), d2bec4360, db24a0cbf (indices unicos, FK e RLS da vaga), 00f5627cd e 8bec4b00b. Nao li por inteiro: a0a00399e (trilha do horario de agendamento), 3e a maior parte dos testes novos; por isso nao afirmo nada sobre assercao frouxa. Sem defeito encontrado em: reentrega e Venda.VendaOrigemId (a origem gravada e a Venda raiz que Pedido.VendaId aponta, entao a segunda reentrega fecha); cancelamento da corrida e expiracao do link depois do commit (a lista aposCommit so roda se a transacao externa confirma, sem retry); regra FaturamentoQueries (pedido entregue mais venda avulsa sem pedido, sem dupla contagem, com filtro EmpresaId); teto do estorno de saida com iFood (cap coerente com o caminho da venda cancelada); remocao do Pix pos-commit; job de cobranca vencida com o advisory lock compartilhado; migracoes de indice (aditivas) e RLS de vaga_ocupada pelo pedido pai. Ja tratado e nao repetido: #3802 (saldo do pedido nao enxerga o que entrou pela conta), #3809 (relatorios que leem so vendas, inclusive VendasPorPeriodoHandler que nao descarta venda estornada so na saida), #3828 e #3784 (webhook Pix da Efi nao provado, e o IP via RemoteIpAddress depende do ForwardedHeaders do proxy, nao verificado), #3824 (venda do backfill sem ligacao ao pedido). Hipotese nao confirmada e descartada por parecer benigna: no EstornarPagamentoParcelaReceberUseCase a conta e carregada (linha 112) antes da trava do pedido (linha 156), podendo ler estado velho sob disputa com pagamento do pedido; o estado final calculado parece correto, mas nao rodei teste para provar. Sem numero de producao novo medido (nao usei baba-db nem diag, somente leitura do repositorio). Mais achados provavelmente existem em ProcessarCobrancaVencida e no console, fora da leitura que fiz.

- **Regressão: aparelho, estoque e entregas.** Li o diff de produção de 83aec2678, 4d306b059, 05f01fbb6, ce8e57cbf, ce6e8989c, 8d6f377cd, ee720c275, 955107b5f, 0c18199fb, 154530fe8, e282810aa, df0128cfc, edf543f33 (sync.js e app-nucleo.js) e 5b6439343. Do 0296f01c9 li só o MobileDiagTraceController e o app-nucleo.js. Conferi que não restam referências a forcePairNow, forcedProvisioningSecret e reports/quick no PWA, no console e na API. O be9860ec9 eu só confirmei nessa busca, sem ler o diff. Os 63 commits do período são mais que a lista de escopo; não li os testes novos em detalhe. Sem defeito achado em: - Caixa (CaixaRepository.AbatimentosDoCaixaAsync): a regra de abatimento é consistente (estorno < CanceladaEm conta no estorno, >= conta na venda, EmpresaId presente). - CAS de agenda do OrderLinker: bem guardada, com EmpresaId e comparação em ms. - Migração StatusLevadoAoErp3798: aditiva, com RLS tratado. - EfeitosCancelamentoPedido: o #3800 já está resolvido no código base. - Retry do cancelamento de corrida Lalamove: o cancelamento é feito sob trava e relido dentro dela, sem corrida evidente. Mais frágil: no PWA, os "retidos" do pull (#3757 pwa-mobile-8) guardam a mutation velha do servidor e a reaplicam quando o conflito sai da fila. Li esse trecho só em parte; desconfio que possa sobrescrever estado local mais novo, mas não confirmei e por isso não reportei. Vale um teste.

- **Regressão: atendimento, acesso, site e console.** Lidos com diff de produção e rastreados até o master: a424512a0, 7fa3b6a0b e d99e17aee (SaidaComEcoDoCelular, CanhotoPedidoCliente, AvisoCobrancaConversa, CobrancaPixConversa, OptOutPorPalavra, EnviarReciboClienteUseCase; todos os chamadores de GravarSaidasAposEnvioAsync conferidos, o canhoto passa CancellationToken.None no chamador, então sem sobra do bug da #3883); c70fa7a8d e 0604a6fba (iFood: use cases, entidade, controller e migração com RLS; sem defeito achado, Reconectar, troca de loja com pedido aberto e conflito de xmin tratados); 0557a7eec (SessaoClienteDoSite, RenovarUsoAsync, ClienteELojaAtivosAsync com slug; sem defeito); 088e33ce7 (ReservarTentativaDeSenhaAsync e DevolverTentativaDeSenhaAsync: percorri as intercalações de requisições paralelas e não achei bloqueio perdido); 2238a5e35 (IncrementAsync com janela); 8612a0998 e 53a2428ee (LembretesPedidoAgendadoTick e KdsPedidoQueries); 190792451 (Web fracionado); 33cdfa92e (migração RemoverAtendimentoAutomatico, só a migração); 47401c087 (trecho de financeiro.js e formato.js). Não li em profundidade: fix(auth) 7e1362f07 e 3990dae40, fix(storefront) 37e9b9727 e e44434e23, a9bec579b e 717d23d7a do console, a1bb89176 (refactor backend de jobs e push), cb3ef9570, f015e7fd1, 2238a5e35 no lado Redis e c62ecf708. Nenhum achado em dinheiro ou status de pedido nos commits lidos. Não rodei teste nem build, por regra. Os 6 achados do inventário de 14/12 que dependem da #3752 não foram repetidos.

- **Desempenho do backend.** LIDO: PedidoRepository (lista, detalhe, pulso, demanda), PedidosResumoQuery, PedidoFiltroDaLista (so as linhas de busca), ConversaRepository (inbox, aguardando, polls do worker), DeckMensagemRepository, SyncController.Pull e helpers, AReceberDoPedidoMobile, trechos de DashboardAnalyticsQueries (linhas 185-215, 515-620) e a lista de ToListAsync/Take de Dashboard, Estoque e Faturamento. BANCO: pg_stat_user_tables (seq_scan, tuplas lidas, idx_scan) e pg_indexes de pedidos, pedido_*, usuarios, empresas, clientes, deck_mensagens, mobile_orders, atendimento_*, lembretes, outbox. Sem pg_stat_statements (so plpgsql e pgcrypto), sem como medir latencia por consulta. O papel de leitura nega pg_size_pretty, to_jsonb e current_database. SEM DEFEITO ACHADO: async bloqueado (.Result, .Wait, GetAwaiter().GetResult) nao ocorre em Repositories, UseCases nem Controllers (os 4 acertos de .Result em Controllers sao context.Result de filtro); AsNoTracking esta presente na maioria dos repositorios de leitura; lista de pedidos, inbox e listagens de conversa/mensagem tem Skip/Take e limite (Math.Clamp); Count de pedidos nao repete a busca; os indices de filtro e ordenacao de pedidos, conversas, mensagens, clientes, lembretes e outbox existem. As seq_scan altas em pedidos (6,1 milhoes), usuarios (1,2 milhao) e empresas (145 mil) sao escolha do planner em tabelas de 9 a 112 linhas, nao falta de indice. NAO LIDO: Caixa e fechamentos, estoque (ItemEstoqueRepository, lista de produtos), relatorios (Reporting, FluxoCaixa, Faturamento alem do topo), ProdutoRepository, ClienteRepository, e o restante do DashboardAnalyticsQueries (linhas 1-185, 215-515 e 620 em diante). Nessas areas nao tenho conclusao, nem de defeito nem de ausencia dele. As issues abertas foram buscadas por termo, nao revisadas uma a uma, entao pode haver duplicata que a busca nao pegou.

- **Console React.** Li: package.json, vite.config.js, o inventário de pendências de 14/12, App.jsx (cabeçalho e funções), NovoPedidoJanela.jsx (trechos), infra/api/cliente.js, eventosOperacao.js, conversasApi.js, hubApi.js e usePulsoDoHall.js. Li também cerca de 15 hooks de aplicacao (polling, SSE, devoluções, sincronização, relógio, gravador de áudio, object URLs). Sem defeito encontrado: cliente HTTP (prazo, cancelamento, renovação de sessão), vazamento de object URL, gravador de áudio, relógio de 30 s, laço principal de sincronização (já diferencia aba oculta e SSE), listarInbox (só a página 1 por padrão), leitura do Hall (pausa com aba oculta e tem trava de leitura em voo), AbaCaixa/resumoCaixa (só demonstração, o modo API usa AbaCaixaApi e o servidor), key por índice (7 ocorrências, em listas estáticas), PainelViagem (simulação de demonstração) e dependência pesada (lucide e dnd-kit entram por import nomeado; xlsx e CSV já são carregados sob demanda). Não li a fundo: PainelFinanceiro, AbaProducaoDoDiaApi, AbaCaixaApi, PainelCadastros, Composer e PainelFicha (arquivos acima de 30 KB). Não medi o bundle atual (é proibido buildar); o número de 1,60 MB vem de docs/dev/anexos-usabilidade-atendimento-2026-11-25/r1-detector-e-ferramentas.md. Gastei cerca de 42 chamadas.

- **PWA e aparelho.** Li por trechos: queue-store.js (abertura do IDB, saveAll, addOne, removeMany, incrementAttempts), sw.js (quase inteiro), sync.js (saveQueue e init da fila 520-600, computeMutations 660-720, _flushInner 1005-1204, pull 1209-1316, applyServerMutations 1506-1649, pushAll 3190-3210, openTicketAuto e cooldown), app-arranque.js 474-507 e index.html (scripts e inputs de dinheiro). No app-nucleo.js (15 mil linhas) fiz so Grep: ouvintes globais (todos unicos, nenhum vazamento por render), setInterval e setTimeout, tamanho das funcoes (maior: openDiagnostics com 247 linhas), money e parseMoneyInput, totais de pedido e ajustarSaldoDoLote. No APK conferi so o OtaManager: tem assinatura e SHA-256 e esta bem. NAO li: photo-store.js e upload-photos.js, sync.js fora das faixas acima (heartbeat, realtime/SSE, triggerPwaUpdate, conferir, legacy-import), a maior parte do app-nucleo.js (telas, kanban, etiquetas), SessionVault, SessionHttpClient, MainActivity e os plugins de impressao do APK. Sem defeito achado em: relogio do aparelho (ha serverTimeOffset calibrado pelo header Date, sync.js:483-507), dinheiro formatado (money arredonda) e dedupe de tickets automaticos. Nao procurei duplicata de issue para todos os achados: so para fila, applyServerMutations, dead-letter, service worker e versao do IDB. Nesses, a unica correlata foi a #400 (generica sobre hardening da fila).

- **Manutenção, arquitetura e testes.** Li: o inventário de pendências de 14/12, os métodos de ComandaClienteUseCase (tamanho, relógio, catches, DesfazerEnvioAsync), o tamanho dos métodos de OrderLinker e SyncMutationDispatcher (inclusive ApplyStockRule), EstornarPagamentoParcelaUseCase inteiro, FecharCaixaUseCase e o ADR 0013. Contei por Grep DateTime.UtcNow, Thread.Sleep e Task.Delay, Math.Round, catches vazios, AddSingleton, Obsolete, TODO e Skip. Cruzei Fact com assertivas por arquivo de teste e a existência de teste dos casos de uso de cancelamento e estorno. Sem defeito nestas áreas: - Os testes por amostragem (FiltroPeriodoDataPura, ToggleDisponibilidade, NotificadorServicePush) têm assertiva real, em NSubstitute Received ou FluentAssertions. Nenhum teste vazio ou só "não lançou". - Há suíte de higiene em ArchitectureTests/TestHygieneTests.cs e só 2 Skip. - O isolamento por EmpresaId e o RLS têm cobertura ampla: cerca de 204 arquivos de teste citam isolamento ou outra empresa. - Os controllers estão finos: só AdminTenantsController e EntregasDemonstracaoController injetam o DbContext, e nenhum tem regra de dinheiro. - O único singleton que cria escopo (RegistroChamadaIaRepository) usa IServiceScopeFactory, sem DbContext capturado. - Os catches vazios que achei são benignos: Release de semáforo, JsonException em parser, limpeza de pasta. - A falta de CancellationToken nos casos de uso é decisão adiada no ADR 0013, então não reportei. - O arredondamento de relatórios e analytics com Math.Round padrão (ToEven) não toca em valor cobrado. Não li: ProcessarEventoWhatsAppUseCase, os repositórios do Infra.Postgre (regra de negócio em repositório), o console React e os testes de integração por dentro. A cobertura de testes dos caminhos críticos foi só por existência de arquivo, sem medir.

- **Resiliência e operação.** Lido: compose.yaml e override de producao, Dockerfile, Caddyfile, deploy/vps-deploy.sh (so os pontos de rollback e verificacao), controllers de Webhooks (assinatura Meta, WAHA, WPPConnect, Lalamove, MercadoPago via grep), registro de HttpClients em Infra.Integrations, BackgroundJobServiceCollectionExtensions e uso de advisory lock por job, AtendimentoFilaMidiaBackgroundService, BackgroundQueueService, MobileAlertService, ArquivoDeVidaService, NotificacoesBacklogHealthCheck e rotas de health em PipelineExtensions. Medido em producao: saude, erros_recentes (api e worker, 24h), disco_e_fila, containers, logs_worker (avisos 12h) e logs_api. Sem defeito achado em: validacao de assinatura de webhook (Meta, WAHA, WPPConnect usam HMAC com FixedTimeEquals), timeout de HttpClient (tudo com prazo; WhatsApp Cloud usa Polly com timeout), laco sem espera ou sem CancellationToken nos servicos lidos, fila em memoria (restart coberto pela varredura de pendentes), migracao na subida (advisory lock, fail-fast e dump antes do deploy), rollback de deploy, ForwardedHeaders, limites de memoria no compose. Nao lidos a fundo por limite de chamadas: Lalamove, TomTom, CEP e IA alem do registro de HttpClient; Program.cs da Api so por grep; Worker/Program.cs; idempotencia interna de ProcessarWebhookLalamoveUseCase e do webhook MercadoPago; retentativa em operacao nao idempotente dentro de cada cliente. Um erro de HttpClient.Timeout apareceu uma vez na api (20/12 21:27:41) e nao consegui identificar o cliente: a busca por texto nos logs da api devolveu vazio.

Fora desta leitura: `EasyStock.Web` (Razor legado, sem tela nova pela ADR-0059), `EasyStock.Admin`, as 490 migrações uma a uma e a integração iFood além do que os commits de regressão tocaram. Nenhum achado foi reproduzido em execução: a revisão é de leitura, e a prova por teste acontece na correção.

## 6. Inventário anterior: destino dos 126 achados de 13/12

Fonte: tabela final da issue #3753, fechada em 14/12/2026. 89 corrigido, 22 decidido, 6 superado, 5 refutado, 4 corrigido em parte. Em produção no fechamento: 120 de 126. Seguimentos ainda abertos em 20/12: #3802, #3809, #3812, #3824 e #3830.

O que não foi corrigido por inteiro (o corrigido com teste está na tabela da issue):

| Achado | PR | Destino | Registro |
|---|---|---|---|
| `pwa-mobile-3` | #3791 | corrigido em parte | corrigido em parte: hora do aparelho no futuro não entra mais na data de entrega nem na de cancelamento, e a gravação tem guarda contra escrita concorrente; a ordenação das mudanças de status segue na #3798 |
| `estoque-3` | #3770 | decidido | decidido (mantido: nao bloqueia a loja; `RequerEstoqueExistente` segue como chave opt-in) |
| `seguranca-sessao-4` | #3772 | decidido | inalcancavel hoje: o handler ClienteSession nao roda em producao (issue de seguimento #3773); mudanca mantida por ser inofensiva e coberta por teste |
| `seguranca-sessao-10` | #3772 | decidido | decidido manter o 401 `OTP_INVALIDO`: o 410 `OTP_EXPIRADO` é inalcançável, mas nenhum front lê esse código e trocar exigiria mudar contrato sem ganho |
| `pwa-mobile-11` | #3782 | decidido | decidido, sem codigo: o `?v=` e o hash do conteudo (#2892) e o cache casa a URL com a query; arquivo mudado = URL nova = vai a rede |
| `morto-front-3` | #3782 | decidido | decidido, nao ligar agora: nada no PWA nem no APK inscreve push; ligar e funcionalidade nova (VAPID, permissao, UX) |
| `morto-front-5` | #3782 | decidido | decidido, sem codigo: rejeitar 10 digitos e intencional (comentario em `app-nucleo.js:1955-1956`, desde #137/ac205e576); celular antigo nao recebe botao WhatsApp |
| `relatorios-5` | #3790 | decidido | decidido manter, sem mudança de código: em produção nenhum pedido entregue tem Venda vinculada, então a fonte do resumo do dia é a única com dado real; a unificação segue na #3792 |
| `dinheiro-5` | #3769 | decidido | decidido (07702d9a9), desconto fixo mantido: nunca cobra mais do que o cliente viu |
| `dinheiro-3` | #3769 | decidido | decidido: o contrato confirma o achado (a doc oficial da Efi nao tem X-Efi-*), sem efeito em producao (Pix da Efi inerte, medido em 14/12/2026 02h25: 0 parcelas com txid, 0 contas a receber); ver #3784 (texto completo n… |
| `mobile-sync-10` | #3786 | corrigido em parte | corrigido em parte: o Stock do pull deixa de somar lote bloqueado e descartado (regra unica EstoqueVendavel.Consumivel, a mesma da baixa de venda) (texto completo na PR) |
| `seguranca-2` | #3774 | refutado | refutado: novo pedido apaga os tokens anteriores (TrocaDeContatoService) |
| `atend-operacao-5` | #3774 | decidido | decidido: rota segue para qualquer papel (login do Web e sync do PWA dependem dela); so o Summary foi corrigido |
| `seguranca-sessao-14` | #3774 | refutado | refutado como defeito: omitir o cabecalho e o desenho (APK oficial, Console, Web e PWA nao o enviam); tornar obrigatorio quebraria todos |
| `seguranca-sessao-5` | #3796 | decidido | decidido manter: segredo >= 32 caracteres, comparacao em tempo constante, rotacao limitada a 10 min, aviso no sino; aprovacao por aparelho e rotacao do segredo seguem na #3797 |
| `seguranca-sessao-15` | #3796 | refutado | refutado: dedup por id e nonce (PushReceiptsController.cs:105-110), register idempotente (:58-60), recibo deterministico (:132-134) |
| `pwa-mobile-12` | #3796 | decidido | decidido manter a rota (remover e quebra de contrato): exige aparelho pareado e usa a empresa do aparelho (MobileVendasController.cs:30-31,36) |
| `entregas-2` | #3785 | decidido | decidido (sem mudanca de codigo): a entrega do provedor e fato; o saldo segue a receber, pois e calculado por total e pagamentos, nao pelo status |
| `atend-operacao-1` | #3775 | decidido | decidido: fica como está (caixa abre sozinho no primeiro pagamento; exigir no servidor quebraria PWA e aparelho) |
| `assistente-2` | #3778 | superado | superado: o código some com a PR #3752; a conferência depois do merge dela está na #3778 |
| `assistente-3` | #3778 | superado | superado: o código some com a PR #3752; a conferência depois do merge dela está na #3778 |
| `assistente-4` | #3778 | superado | superado: o código some com a PR #3752; a conferência depois do merge dela está na #3778 |
| `atend-conversa-1` | #3778 | superado | superado: o código some com a PR #3752; a conferência depois do merge dela está na #3778 |
| `assistente-5` | #3778 | superado | superado: o código some com a PR #3752; a conferência depois do merge dela está na #3778 |
| `console-atendimento-5` | #3788 | refutado | refutado no modo API: marcarEstorno nao esta ligado (aplicacao/api/naoLigadas.js:82), so a demonstracao usa o limite |
| `atend-operacao-6` | #3788 | refutado | refutado: o Sininho consulta a API a cada 15 s e ao voltar a aba (useLembretesApi.js:30), sem depender do SSE |
| `navegacao-1` | #3780 | superado | superado pela #3752 (apaga o item `automaticas` do menu Mais; conferencia na #3778) |
| `navegacao-2` | #3780 | decidido | decidido: a diferenca e registrada, nao e defeito. Cozinha em janela avulsa vem da #1616 (`prova-1616-janela-avulsa-pix.mjs` trava o `window.open`, comentario "Mantem o atendimento aberto" em `Moldura.jsx`), o item do M… |
| `assincrono-2` | #3787 | corrigido em parte | corrigido em parte: o 500 foi refutado (GlobalExceptionHandler já mapeia 23505 para 409); a mensagem era genérica ("SKU, email..."), agora explica |
| `assincrono-3` | #3787 | decidido | decidido manter: o publicador so loga, ponto de extensao sem ouvintes. Registro em AddEasyStockPostgreInfrastructure (API, Worker/Program.cs:71, testes); Program.cs nao tocado |
| `contratos-1` | #3787 | decidido | decidido manter: sem chamador conhecido, sem prova de desuso em producao |
| `contratos-2` | #3787 | decidido | decidido manter: sem chamador conhecido, sem prova de desuso em producao |
| `contratos-3` | #3787 | decidido | decidido manter: sem chamador conhecido, sem prova de desuso em producao |
| `contratos-4` | #3787 | decidido | decidido manter: sem chamador conhecido, sem prova de desuso em producao |
| `morto-back-1` | #3787 | decidido | decidido manter: sem chamador conhecido, sem prova de desuso em producao |
| `morto-back-4` | #3787 | decidido | decidido manter: sem chamador conhecido, sem prova de desuso em producao |
| `assincrono-4` | #3787 | corrigido em parte | corrigido em parte: 3 dos 4 jobs trocaram a cópia da trava pelo `PostgresAdvisoryLock` (ContaFinanceiraVencimento, ContaReceberPix e CorridasLalamove); ver #3752, #3778 (texto completo na PR) |

## 7. Como manter

Cada correção cita o ID do achado na issue e na PR. Ao mergear, a coluna Status passa a *corrigido* e a coluna PR recebe o número. Achado sem verificação é hipótese com endereço: confirme no código antes de abrir a correção.
