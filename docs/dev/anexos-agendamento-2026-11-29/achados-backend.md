# Revisão do backend de agendamento de pedidos (2026-11-29)

Base: origin/master e2378bef9. Método: só leitura de código. Nada foi compilado, testado ou consultado em banco.

Contagem: P0 = 0, P1 = 0, P2 = 4 (B-01, B-02, B-04, B-05), P3 = 5 (B-03, B-06, B-07, B-08, B-09). Melhorias = 12. Casos negativos = 46.

Caminhos abreviados: `App/` = `EasyStock.Application/`, `Pg/` = `EasyStock.Infra.Postgre/`, `Api/` = `EasyStock.Api/`, `Dom/` = `EasyStock.Domain/`.

## (a) Bugs

### B-01 (P2) Cancelamento vindo do celular não libera a vaga

- Onde: `Api/Mobile/Services/Linkers/OrderLinker.cs:248` e `:408-424`; contagem em `Pg/Repositories/Storefront/VagaOcupadaRepository.cs:30-34`.
- Cenário: pedido nascido no PWA (`Origem = "mobile"`) ganha vaga pelo Console (`PATCH /api/pedidos/{id}/janela`, que não filtra origem). O aparelho envia `status = cancelado`. Como o pedido não nasceu no ERP, o status é gravado por `ExecuteUpdate`, sem `EfeitosCancelamentoPedido`.
- Saída errada: pedido `cancelado` com `LiberadoEm` nulo. A vaga segue contando (só `entregue` é excluído), a janela aparece lotada antes da hora e o cancelado continua na agenda de entregas (`Pg/Repositories/Atendimento/AgendaPedidosQuery.cs:16`, sem filtro de status no `where`).
- Sem saída pelo produto: `App/UseCases/CancelarPedido/CancelarPedidoUseCase.cs:64` retorna cedo para pedido já cancelado e `TrocarJanelaPedidoUseCase.cs:64` recusa. Contorno só aumentando a capacidade da janela (vale para todas as semanas).
- Como refutaria: trigger no banco ou job que libere vaga de pedido cancelado (não achei menção a `vaga_ocupada` fora do mapeamento e de duas migrations), ou regra que impeça pedido mobile de receber janela.
- Prova: só leitura de código.

### B-02 (P2) Confirmação do cliente sobrevive ao reagendamento

- Onde: `App/UseCases/AlterarAgendamentoPedido/AlterarAgendamentoPedidoUseCase.cs:55`, `TrocarJanelaPedidoUseCase.cs:83`; `Dom/Entities/Pedido.cs:254-276`; `App/UseCases/Atendimento/Avisos/VigiarOperacaoUseCase.cs:121-125`.
- Cenário: cliente confirma a encomenda de 05/12. A equipe muda para 08/12 por qualquer um dos dois caminhos.
- Saída errada: `ConfirmadoPeloClienteEm` continua preenchido. O vigia diz "O cliente já confirmou" para 08/12 e não gera "Encomenda sem confirmação". O KDS recebe o mesmo campo.
- Contorno: alguém desmarcar a confirmação à mão.
- Como refutaria: interceptor ou trigger que zere o campo quando `AgendadoParaEm` muda. Na busca, só `ConfirmarEncomendaPeloClienteUseCase` chama os métodos de confirmar e desfazer. Não li se algum teste fixa a permanência.
- Prova: só leitura de código.

### B-03 (P3) Regra do sinal manual muda com a data atual do pedido

- Onde: `App/Services/Pedidos/QuitacaoPedido.cs:40` e `:157`; `App/Services/Pedidos/PlanoPagamentoEncomenda.cs` (`TemSinal(AgendadoParaEm atual, CriadoEm)`).
- Condição: a nova data cai antes de `CriadoEm + 2 dias`.
- Cenário 1: total 100, criado hoje para D+5, `aguardando_pagamento` com cobrança manual. Reagenda para amanhã e registra 50. Saída: fica em `aguardando_pagamento` e fora da fila, apesar de o cliente ter pago o sinal combinado.
- Cenário 2: mesmo pedido, sinal 50 registrado (foi para a fila). Reagenda para amanhã e remove o pagamento. Saída: `ReverterSinalManualAsync` devolve nulo e o pedido segue na fila com 0 pago.
- Contorno: mudar o status à mão.
- Como refutaria: `RegistrarPagamento` ou `RemoverPagamento` terem outro caminho de transição quando o método devolve nulo.
- Prova: só leitura de código.

### B-04 (P2) Push de pedido agendado usa a agenda velha do celular

- Onde: `Pg/Notifications/Agendamento/LembretesPedidoAgendadoTick.cs:68-93` e `:117-125`; `Api/Mobile/Services/SyncMutationDispatcher.cs:454`.
- Cenário: pedido do PWA marcado para 05/12 14:00, reagendado no Console para 08/12.
- Saída errada: o Worker lê `mobile_orders.ScheduledDeliveryAt`, que o reagendamento do ERP não grava. Avisa em 24 h, 1 h e 10 min da data antiga e nada para a nova. Os campos `AgendamentoNotificado*Em` nunca são zerados: mesmo que o aparelho reenvie a data nova, os marcos já enviados não repetem. Também não olha o status do Pedido do ERP, só o do mobile.
- Contorno parcial: os lembretes de véspera e de início (`AvaliarLembretesUseCase`) usam o Pedido do ERP.
- Como refutaria: código do servidor que atualize `mobile_orders` a partir do Pedido, ou que zere os marcos. A busca por escrita em `ScheduledDeliveryAt` achou só o dispatcher.
- Prova: só leitura de código.

### B-05 (P2) `vaga_ocupada` sem política de RLS

- Onde: `Pg/Data/Configurations/Storefront/VagaOcupadaConfiguration.cs:9`; `Pg/Migrations/20261114213146_RlsTabelasFilhasBabaRo.cs:28` (inclui `janela_entrega`, não `vaga_ocupada`); `Pg/Migrations/20260524160651_AddStorefront.cs:570-625` (lista por `EmpresaId`, coluna que a tabela não tem).
- Cenário: conexão RLS com `app.empresa_id` da empresa B faz `SELECT`, `UPDATE LiberadoEm` ou `INSERT` em vaga da empresa A.
- Saída errada esperada: o banco permite. O repositório usa `IgnoreQueryFilters` em todas as leituras.
- Alcance: não achei exploração pela API (os chamadores conferem a posse do pedido antes). É falta de defesa em profundidade.
- Como refutaria: `pg_policies` listar política para `vaga_ocupada` (conferir também `bloqueio_entrega`, não verificado).
- Prova: só leitura de código.

### B-06 (P3) Histórico do reagendamento mostra hora em UTC

- Onde: `AlterarAgendamentoPedidoUseCase.cs:60-61`; origem em `EasyStock.Web/Controllers/PedidosController.cs:245-246`.
- Cenário: operador escolhe 05/12 14:00. O Web envia `17:00Z`.
- Saída errada: evento `agendamento_alterado` com "Agendado para 05/12/2026 17:00". A tela principal mostra 14:00.
- Como refutaria: a tela converter o texto de `Detalhes` (é texto livre) ou o serializador entregar o valor já em Brasília.
- Prova: só leitura de código.

### B-07 (P3) Lembrete de agenda não renasce ou fica com texto velho

- Onde: `App/UseCases/Atendimento/Lembretes/AvaliarLembretesUseCase.cs:77`, `:92`, `:181`.
- Cenário 1: lembrete de véspera já criado para a data A. Muda para B (o de A é concluído) e volta para A. Saída: a referência `{pedido}:vespera:{A}` já existe e nada renasce, ao contrário do comentário "permite lembrar a nova data".
- Cenário 2: no dia da véspera troca 14:00 por 18:00 na mesma data. Saída: o lembrete aberto continua dizendo 14:00.
- Como refutaria: `ListarAutomaticosExistentesAsync` ignorar concluídos (cenário 1) ou haver atualização do texto (cenário 2).
- Prova: só leitura de código.

### B-08 (P3) Mudança de agenda no sync não chega ao Pedido do ERP

- Onde: `Api/Mobile/Services/SyncMutationDispatcher.cs:454`; `OrderLinker.cs:141` (agenda só na criação do Pedido); `Api/Mobile/Services/SyncReversePullService.cs:339`.
- Cenário: reenvio de pedido já vinculado com `scheduledDeliveryAt` diferente.
- Saída errada: `mobile_orders` muda, `Pedido.AgendadoParaEm` não. Na próxima alteração do ERP, o pull devolve a data antiga e sobrescreve o aparelho.
- Alcance: o contrato aceita, mas não achei tela no PWA que edite a agenda de pedido existente. Confirmar no APK.
- Como refutaria: o aparelho nunca mudar a agenda depois da criação, ou outro linker propagar.
- Prova: só leitura de código.

### B-09 (P3, hipótese) Falha na troca pela comanda pode gravar data nova sem vaga nova

- Onde: `TrocarJanelaPedidoUseCase.cs:83-101`; `App/UseCases/Atendimento/Comanda/ConfirmarAlteracaoComandaUseCase.cs:323-338`; `Pg/Data/EasyStockDbContext.cs:428-456` (rollback não limpa o ChangeTracker; limpar é a chamada à parte da linha 359).
- Cenário: falha transitória depois da linha 83 (aviso ou commit final). A transação volta, mas o `Pedido` segue `Modified`. O `catch` grava o aviso à equipe com `CommitAsync` no mesmo contexto.
- Saída errada possível: `AgendadoParaEm` novo com a vaga antiga (e evento ou aviso pendentes gravados), enquanto a equipe lê "a data não pôde ser aplicada". Se o erro for permanente, o segundo commit falha e o aviso se perde.
- Como refutaria: teste com falha injetada mostrando que nada do pedido é persistido no segundo commit.
- Prova: só leitura de código.

## (b) Melhorias

| ID | Arquivo:linha | Mudança e ganho |
|---|---|---|
| M-01 | `AlterarAgendamentoPedidoUseCase.cs:11` e `:55`; `Api/Controllers/PedidosController.cs:151` | Corpo `{}` ou campo com nome errado vale como remover a agenda. Exigir intenção explícita evita apagar data por engano. |
| M-02 | `AlterarAgendamentoPedidoUseCase.cs:77` | Não publica `PedidoReagendado` nem oferece aviso ao cliente, ao contrário de `TrocarJanelaPedidoUseCase.cs:106`. Igualar os dois caminhos atualiza as outras telas. |
| M-03 | `CriarPedidoUseCase.cs:67`; `AlterarAgendamentoPedidoUseCase.cs:38` | Sem teto de data (aceita ano 2099) e com `DateTime.UtcNow` direto. Teto e `TimeProvider` pegam erro de digitação e tornam a borda testável. |
| M-04 | `App/UseCases/Common/DataUtc.cs:27` | Data sem fuso vale UTC na agenda e Brasília nos filtros de período. `2026-12-05` vira 04/12 21:00 na loja. Recusar sem fuso ou ler como Brasília. Há teste que fixa o contrato atual. |
| M-05 | `TrocarJanelaPedidoUseCase.cs:114` | Pedido com vaga só muda para janela dos próximos 14 dias, com loja ativa, e não há como soltar a vaga sem cancelar. Uma saída de gerente evita cancelar pedido pago. |
| M-06 | `TrocarJanelaPedidoUseCase.cs:118` | Prazo de preparo vale também para pedido `pronto` ou em entrega. Ignorar nesses status libera a janela próxima. |
| M-07 | `TrocarJanelaPedidoUseCase.cs:106` | Publicação depois do commit: se falhar, a API erra com a troca gravada e o reenvio (`Alterado = false`) não publica. Usar outbox. |
| M-08 | `ConfirmarAlteracaoComandaUseCase.cs:214` | Data pedida é aplicada depois do commit, só em memória. Queda nesse intervalo perde a data sem aviso. Persistir a pendência. |
| M-09 | `Dom/Sales/RegraDeAtraso.cs:13` e `:18` | Janela 14:00 às 18:00 aparece "atrasado" às 14:01. Regra documentada: confirmar se atraso deveria usar o fim da janela. |
| M-10 | `AvaliarLembretesUseCase.cs:76` | Loja fechada na véspera: não nasce lembrete. Usar o último dia aberto. |
| M-11 | `Pg/Hosting/CancelarPedidosAbandonadosBackgroundService.cs:102-107` | Cancela sem travar o pedido nem reconferir a falta de cobrança. Cobrança criada entre a lista e o cancelamento não muda o `xmin` do pedido. |
| M-12 | `Api/Mobile/Services/LegacySnapshotImportService.cs:482` | Histórico ativo entra com agenda vencida e sem início previsto. Marcar para revisão evita enxurrada de "atrasado". |

## (c) Casos negativos (resultado esperado escrito antes de rodar)

"Hoje falha" marca previsão de que o código atual não cumpre o esperado. D = hoje em America/Sao_Paulo. Invariante I1: com vaga ativa, `AgendadoParaEm` = instante UTC de (data da vaga, início da janela). Invariante I2: pedido cancelado não tem vaga ativa.

| ID | Camada | Entrada | Resultado esperado | Achado |
|---|---|---|---|---|
| N-01 | domínio | `MotivoDeTempoEm` com agora exatamente em `HoraFim` | `JaPassou` | |
| N-02 | domínio | início = agora + prazo; depois 1 min antes disso | 1º `Atende`; 2º `AbaixoDoPrazo` | |
| N-03 | domínio | agora 02:30Z (23:30 do dia anterior em SP), janela de D 08:00 | avalia pelo dia de SP, não pelo UTC | |
| N-04 | aplicação | `TemSinal` com agenda em D+1 23:59 SP e D+2 00:00 SP | falso; verdadeiro | B-03 |
| N-05 | aplicação | criar pedido com agenda agora menos 1 min, e igual a agora | erro "precisa ser no futuro", nada gravado | |
| N-06 | aplicação | alterar agendamento para o passado | mesmo erro, data anterior intacta | |
| N-07 | aplicação | alterar com `Kind=Unspecified` 14:00 | contrato atual: grava 14:00Z (decidir) | M-04 |
| N-08 | aplicação | criar ou alterar para 2099-01-01 | recusado. Hoje falha | M-03 |
| N-09 | aplicação | trocar janela com data D-1; D+15; D+14 válida | duas recusas de horizonte; D+14 aceita | |
| N-10 | aplicação | trocar para janela de D já encerrada, e para janela abaixo do prazo | "Janela indisponível", nada muda | |
| N-11 | aplicação | trocar para dia da semana errado, dia bloqueado, janela inativa | "Janela indisponível" | |
| N-12 | aplicação | checkout com D-1, D+15 e janela já encerrada | recusa, sem pedido com vaga | |
| N-13 | aplicação | listar janelas com fim < início; período de 61 dias | erro de validação | |
| N-14 | aplicação | trocar para janela lotada | `JanelaSemVagas`; vaga, horário e eventos anteriores intactos | |
| N-15 | aplicação | checkout em janela lotada | `JanelaSemVagas` com alternativas; nenhuma vaga ativa; pedido cancelado ou inexistente | |
| N-16 | Postgres | 20 `OcuparAsync` em paralelo, capacidade 1 | 1 sucesso, 19 `JanelaSemVagas` | |
| N-17 | Postgres | checkout e troca de janela disputando a última vaga | só 1 ocupa; perdedor mantém estado anterior | |
| N-18 | Postgres | dois pedidos trocando entre duas janelas cheias, ao mesmo tempo | ambos recusados, sem deadlock | |
| N-19 | Postgres | mesmo pedido: duas trocas para janelas diferentes em paralelo | 1 vaga ativa; I1 | |
| N-20 | Postgres | pedido com vaga: `/agendamento` e `/janela` ao mesmo tempo | `/agendamento` recusa; I1 | |
| N-21 | Postgres | pedido sem vaga: os dois caminhos ao mesmo tempo, nas duas ordens | termina com I1; nunca vaga com data divergente | |
| N-22 | Postgres | cancelar e trocar janela em paralelo | I2 em qualquer ordem | |
| N-23 | Postgres | job de abandonados contra criação de cobrança ou pagamento | pago não é cancelado; se cancelado, estorno e I2 | M-11 |
| N-24 | aplicação | trocar ou alterar pedido `entregue` e `cancelado` | recusa nos dois caminhos | |
| N-25 | aplicação | trocar pedido `pronto` para janela dentro do prazo de preparo | aceito. Hoje falha | M-06 |
| N-26 | API | `PATCH /status` com `banana` | erro de validação, status intacto | |
| N-27 | API | `PATCH /agendamento` com corpo válido | 200 (o record usa `[property: Required]` ligado direto no `[FromBody]`: conferir que não dá 500) | |
| N-28 | API | `PATCH /agendamento` com `{}` ou `agendadoPara` | 400, agenda preservada. Hoje falha | M-01 |
| N-29 | API | `PATCH /janela` sem `data`, `janelaId` vazio, data `29/11/2026` | 400, nada gravado | |
| N-30 | aplicação | reenviar a mesma troca | `Alterado = false`, sem evento, aviso ou nova vaga | |
| N-31 | aplicação | reagendar pedido pago integralmente | aceito; total, pago, status e cobranças intactos | |
| N-32 | aplicação | sinal manual: reagendar para D+1 e registrar 50 de 100 | pedido vai à fila. Hoje falha | B-03 |
| N-33 | aplicação | sinal manual pago, reagendar para D+1 e remover pagamento | volta a `aguardando_pagamento`. Hoje falha | B-03 |
| N-34 | aplicação | confirmar pelo cliente e reagendar (dois caminhos) | confirmação zerada e alerta volta. Hoje falha | B-02 |
| N-35 | aplicação | cancelar, recusar, abandono e cobrança vencida sem conversa; repetir | vaga liberada uma vez; `LiberadoEm` e motivo não mudam na repetição | |
| N-36 | Postgres | entregar pedido com vaga em janela cheia; novo pedido; desfazer a entrega se permitido | entrega libera capacidade; desfazer nunca estoura a capacidade | |
| N-37 | API | pedido mobile com vaga, sync `cancelado` | vaga liberada, fora da agenda. Hoje falha | B-01 |
| N-38 | API | sync de pedido com agenda passada; reenviar 2 vezes | 1 pedido, sem agenda no ERP, sem duplicar | |
| N-39 | API | sync com agenda futura; reenvio sem o campo; reenvio com outra data | sem campo preserva; outra data atualiza o ERP. Hoje falha na outra data | B-08 |
| N-40 | Postgres | pedido mobile reagendado no ERP; rodar o tick na data velha e na nova | nada na velha, avisos na nova. Hoje falha | B-04 |
| N-41 | aplicação | lembrete criado em A, muda para B e volta para A; troca de hora no mesmo dia | renasce em A; texto com a hora nova. Hoje falha | B-07 |
| N-42 | aplicação | alterar para 14:00 de SP e ler o evento | texto com 14:00. Hoje falha | B-06 |
| N-43 | Postgres | falha injetada no commit da troca feita pela comanda | só o aviso à equipe é gravado; I1 | B-09 |
| N-44 | Postgres | via `RlsClientConnectionString` (não superusuário), tenant B: `SELECT`, `UPDATE`, `INSERT` em vaga de A | 0 linhas, 0 afetadas, insert negado. Hoje falha | B-05 |
| N-45 | Postgres | mesma conexão, tenant B lê `janela_entrega` e `pedidos` de A | 0 linhas | |
| N-46 | API | token de B: `GET /janelas`, `PATCH /janela`, `PATCH /agendamento` em pedido de A; `empresaId` de A no corpo; janela de A em pedido de B | 404 ou 403 e "Janela indisponível"; nada gravado em A | |

## Hipóteses refutadas na leitura

- Corrida de capacidade: advisory lock por janela, contagem dentro da transação e índice único de vaga ativa por pedido.
- Dois caminhos de reagendar em paralelo: ambos travam o pedido com `FOR UPDATE` e `/agendamento` recusa pedido com vaga ativa.
- Fuso no Web: a criação usa `toISOString()` e o reagendamento converte Brasília para UTC.
- Data passada na troca de janela: barrada pelo horizonte da listagem.
- Data de referência do dashboard financeiro: usa `HorarioBrasil.HojeInstanteUtc()` por padrão.
- Cobrança vencida sem conversa e sem pagamento a menor: cancela pelo `CancelarPedidoUseCase`, que libera a vaga. Com conversa, segurar a vaga para a equipe é intencional.

## Não coberto

Frete e logística (além da liberação de parada), numeração do dia no reagendamento, canhoto em PDF e as ferramentas da IA além do caminho comum (`CheckoutCoreService`) não foram revisados a fundo.
