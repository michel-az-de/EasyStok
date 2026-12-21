# Inventário: quem grava `Pedido` (#3712)

Fase 1 do sincronismo único (ADR-0073, spec `README.md` seções 2, 9 e 10, issue-mãe #3706). Medido em 2026-12-10 sobre o
master `e8c5a87df`. A lista que o teste vigia é a mesma da tabela da seção 2:
`EasyStock.ArchitectureTests/GravacaoDePedidoInventariadaIlTests.cs` (lê o IL com Mono.Cecil, lista que só encolhe).

## 1. O que o teste chama de "gravar Pedido"

Chamada, vinda de tipo fora de `Pedido`, a:

- setter público ou método mutador de `Pedido` (`Criar`, `MudarStatus`, `Cancelar`, `RecalcularTotal`, `DefinirNumeroDoDia`,
  `DefinirInicioPrevisto`, `MarcarRequerAprovacao`, `ConfirmarPeloCliente`, `VoltarParaAguardandoPagamento` e os demais);
- `DbSet<Pedido>` e `DbContext` genérico com `Pedido`: `Add`, `AddRange`, `Update`, `UpdateRange`, `Remove`, `RemoveRange`,
  `Attach` e as versões `Async`;
- escrita dos dois repositórios (`IPedidoRepository`, `IPedidoStorefrontRepository`): `AddAsync`, `UpdateAsync`,
  `AddItemAsync`, `AddEventoAsync`, `AddPagamentoAsync`;
- `ExecuteUpdate`/`ExecuteDelete` sobre `Pedido`, `PedidoItem`, `PedidoPagamento` e `PedidoEvento`.

Por isso a lista tem também quem só acrescenta evento, item ou pagamento: o feed da fase 2 precisa enxergá-los.
Controllers não aparecem: chamam caso de uso, e o caso de uso está na lista.

## 2. Tabela por origem (40 tipos)

"Por onde": **dom+SC** = método de domínio e `SaveChanges` pelo repositório (`UpdateAsync` marca a entidade, o
`SaveChanges` vem do UoW do caso de uso); **repo** = só `Add*` de repositório; **massa** = `ExecuteUpdate`;
**set** = atribuição direta de propriedade. Linhas são do master medido.

### Console e operação (12 tipos)

Entradas: `PedidosController.cs` 86 (criar), 101 (balcão), 118 (status), 136 (cancelar), 154 (agendamento), 172/190 (itens),
213/256 (pagamento); `KdsController.cs:48`; `PedidoJanelaController.cs:25`.

| Tipo | Arquivo:linha | Grava | Por onde |
|---|---|---|---|
| `CriarPedidoUseCase` | `Application/UseCases/CriarPedido/CriarPedidoUseCase.cs:108-177` | criação, itens, agenda (`AgendadoParaEm`), total | set + `RecalcularTotal` + `AddAsync` |
| `AtualizarStatusPedidoUseCase` | `.../AtualizarStatusPedido/AtualizarStatusPedidoUseCase.cs:138,145,178` | status, evento | dom (`MudarStatus`) + `UpdateAsync` |
| `CancelarPedidoUseCase` | `.../CancelarPedido/CancelarPedidoUseCase.cs:75,85,99` | cancelamento, evento, cobrança | dom (`Cancelar`) + `UpdateAsync` |
| `AdicionarItemPedidoUseCase` | `.../AdicionarItemPedido/AdicionarItemPedidoUseCase.cs:77,86,108` | itens, total, evento | repo (`AddItemAsync`) + `RecalcularTotal` |
| `RemoverItemPedidoUseCase` | `.../RemoverItemPedido/RemoverItemPedidoUseCase.cs:60,74` | itens, total | dom + `UpdateAsync` |
| `AlterarAgendamentoPedidoUseCase` | `.../AlterarAgendamentoPedido/AlterarAgendamentoPedidoUseCase.cs:55,76` | agenda | set + `UpdateAsync` |
| `TrocarJanelaPedidoUseCase` | `.../AlterarAgendamentoPedido/TrocarJanelaPedidoUseCase.cs:83,100` | agenda (janela) | set + `UpdateAsync` |
| `CalculadoraInicioPrevistoPedido` | `Application/Services/Pedidos/CalculadoraInicioPrevistoPedido.cs:29,41` | início previsto | dom (`DefinirInicioPrevisto`) |
| `CanhotoClienteDoApp` | `.../Services/Pedidos/CanhotoClienteDoApp.cs:46` | evento | repo (`AddEventoAsync`) |
| `CancelarCorridaDoPedidoUseCase` | `.../Atendimento/Entregas/CancelarCorridaDoPedidoUseCase.cs:29` | evento (corrida cancelada ou a conferir) | repo (`AddEventoAsync`) |
| `ReconciliarCorridaDePedidoCanceladoUseCase` | `.../Atendimento/Entregas/ReconciliarCorridaDePedidoCanceladoUseCase.cs` | evento (corrida cancelada, nova tentativa do job, #3789) | repo (`AddEventoAsync`) |
| `EnderecoEntregaPedido` | `.../Services/Pedidos/EnderecoEntregaPedido.cs:31-40` | endereço, lat/lng | set |
| `NumeradorPedidoDoDia` | `.../Services/Pedidos/NumeradorPedidoDoDia.cs:35` | número do dia | dom (`DefinirNumeroDoDia`) |
| `QuitacaoPedido` | `.../Services/Pedidos/QuitacaoPedido.cs:52,94,140,164` | status (volta e quitação), evento | dom + repo |

### Cobrança, Pix e Mercado Pago (8 tipos)

Entradas: `PedidosCobrancaController.cs` 76/100/109; webhook em `WebhookGatewayController.cs` →
`MercadoPagoWebhookProcessor` (`Infra.Async/Pagamentos/Webhooks/MercadoPagoWebhookProcessor.cs:117`, chama
`ConfirmarPagamentoPedidoUseCase`); jobs na seção 4.

| Tipo | Arquivo:linha | Grava | Por onde |
|---|---|---|---|
| `ConfirmarPagamentoPedidoUseCase` | `Application/UseCases/Pedidos/Cobranca/ConfirmarPagamentoPedidoUseCase.cs:262,283-284,373,403,540` | pagamento, status, evento | dom (`MudarStatus`) + `UpdateAsync` + repo |
| `AtualizarCobrancaPorPagamentoUseCase` | `.../Cobranca/AtualizarCobrancaPorPagamentoUseCase.cs:187` | evento | repo |
| `TrocarFormaPagamentoPedidoUseCase` | `.../Cobranca/TrocarFormaPagamentoPedidoUseCase.cs:240,289-292` | status, evento | dom + `UpdateAsync` |
| `DesfazerPagamentoManualUseCase` | `.../Cobranca/DesfazerPagamentoManualUseCase.cs:101,106` | status (volta), evento | dom (`VoltarParaAguardandoPagamento`) |
| `RegistrarEstornoManualUseCase` | `.../Cobranca/RegistrarEstornoManualUseCase.cs:92` | evento | repo |
| `EstornosOnlineService` | `.../Cobranca/EstornosOnlineService.cs:119,328` | evento | repo |
| `RegistrarPagamentoPedidoUseCase` | `Application/UseCases/RegistrarPagamentoPedido/RegistrarPagamentoPedidoUseCase.cs:145,147` | pagamento, evento | repo (`AddPagamentoAsync`) |
| `RemoverPagamentoPedidoUseCase` | `.../RemoverPagamentoPedido/RemoverPagamentoPedidoUseCase.cs:71` | pagamento (remoção), evento | repo |

### Storefront e checkout (4 tipos)

Entradas: `Controllers/Storefront/AprovacaoPedidoController.cs` 76/136 e o checkout público.

| Tipo | Arquivo:linha | Grava | Por onde |
|---|---|---|---|
| `CheckoutCoreService` | `Application/Services/Storefront/CheckoutCoreService.cs:244-282,308,327,357-359,633,658` | criação, itens, total, status, cancelamento, evento | dom (`Criar`, `Cancelar`, `MudarStatus`) + `AddAsync`/`UpdateAsync`/`AddItemAsync` |
| `IniciarCheckoutGuestUseCase` | `.../UseCases/Storefront/Checkout/IniciarCheckoutGuestUseCase.cs:135,183-201` | criação, total | dom + `AddAsync`/`UpdateAsync` |
| `AprovarPedidoStorefrontUseCase` | `.../Storefront/Aprovacao/AprovarPedidoStorefrontUseCase.cs:93-104,165` | status, aprovação, evento | dom + `UpdateAsync` |
| `RecusarPedidoStorefrontUseCase` | `.../Storefront/Aprovacao/RecusarPedidoStorefrontUseCase.cs:152-159,267,295` | cancelamento, recusa, evento | dom + `UpdateAsync` |

### Atendimento: conversa, comanda e avisos (6 tipos)

| Tipo | Arquivo:linha | Grava | Por onde |
|---|---|---|---|
| `CriarPedidoAtendimentoUseCase` | `Application/UseCases/Atendimento/CriarPedidoAtendimentoUseCase.cs:222-228` | cliente do pedido, exigência de aprovação (sobre pedido reservado por outro caminho) | set + dom (`MarcarRequerAprovacao`) |
| `ComandaClienteUseCase` | `.../Atendimento/Comanda/ComandaClienteUseCase.cs:461-463,854` | status, evento | dom + `UpdateAsync` |
| `ConfirmarAlteracaoComandaUseCase` | `.../Atendimento/Comanda/ConfirmarAlteracaoComandaUseCase.cs:147-166` | status, observações, total, evento | dom + `UpdateAsync` |
| `ConfirmarEncomendaPeloClienteUseCase` | `.../Atendimento/Avisos/ConfirmarEncomendaPeloClienteUseCase.cs:40-50` | confirmação do cliente | dom + `UpdateAsync` |
| `EnviarReciboClienteUseCase` | `.../Atendimento/Avisos/EnviarReciboClienteUseCase.cs:125` | evento | repo |
| `CanhotoPedidoCliente` | `Application/Services/Atendimento/CanhotoPedidoCliente.cs:183` | evento | repo |

### Entregas (2 tipos)

Entradas: `AtendimentoEntregasController.cs` 132 a 155 e o job de corridas.

| Tipo | Arquivo:linha | Grava | Por onde |
|---|---|---|---|
| `TransicaoPedidoViagem` | `Application/UseCases/Atendimento/Entregas/ViagensUseCases.cs:215,239` | status (saiu, entregue) | dom (`MudarStatus`) + `UpdateAsync` |
| `RetornoViagem` | `.../Entregas/CorridasPelaApiUseCases.cs:378,385` | retorno da entrega | dom (`RegistrarRetornoEntrega`) + `UpdateAsync` |

### Mobile (2 tipos)

Entradas: `Mobile/Controllers/MobileOrdersController.cs:113` (chama `CriarPedidoUseCase`), `SyncController.cs` →
`SyncMutationDispatcher.cs` (lê `Pedido`, só escreve em `mobile_orders` e chama `OrderLinker`); desde a #3930 o ajuste de
quantidade do aparelho grava itens, total e cobrança pendente por `OrderLinker.LevarAjusteAoPedidoAsync`, no mesmo `SaveChanges`).

| Tipo | Arquivo:linha | Grava | Por onde |
|---|---|---|---|
| `OrderLinker` | `Api/Mobile/Services/Linkers/OrderLinker.cs:116` (update), `151` (criação por `CriarPedidoUseCase`), `354` (status por `AtualizarStatusPedidoUseCase`), `182`, `433`, `535-537`, `566-568` | cliente, venda, status, texto | `UpdateAsync` e **massa** (`ExecuteUpdateAsync` em `Set<Pedido>().IgnoreQueryFilters()`) |
| `LegacySnapshotImportService` | `Api/Mobile/Services/LegacySnapshotImportService.cs:468-490` | criação, status cru, quitação histórica, datas | dom (`Criar`, `MarcarQuitadoHistorico`) + set de `Status` (allowlist do `StatusPedidoSoNoDominioIlTests`) |

### Jobs (2 tipos na lista, mais os indiretos)

| Tipo | Arquivo:linha | Grava | Por onde | Hospedagem |
|---|---|---|---|---|
| `CancelarPedidosAbandonadosBackgroundService` | `Infra.Postgre/Hosting/CancelarPedidosAbandonadosBackgroundService.cs:107,117,129` | cancelamento, evento | dom (`Cancelar`) + `UpdateAsync` | `Infra.Postgre/DependencyInjection/ServiceCollectionExtensions.cs:350`, dentro de `AddEasyStockPostgreInfrastructure`, que o Worker chama (`Worker/Program.cs:71`) |
| `NotificarAtrasoPedidoUseCase` | `Application/UseCases/Operacao/Atraso/NotificarAtrasoPedidoUseCase.cs:52,54` | marca de atraso notificado | dom (`MarcarAtrasoNotificado`) + `UpdateAsync` | chamado por `Api/BackgroundServices/PedidoAtrasoJob.cs:67`, registrado em `BackgroundJobServiceCollectionExtensions.cs:76` (Api) |

Indiretos, fora da lista porque chamam os casos de uso acima: `CobrancaPedidoJob` (`Api/BackgroundServices/CobrancaPedidoJob.cs`,
registrado em `BackgroundJobServiceCollectionExtensions.cs:61`, Api) → `ProcessarCobrancaVencidaUseCase.cs:209` →
`CancelarPedidoUseCase`; `CorridasLalamoveJob` (`...Extensions.cs:66`, Api) → `RetornoViagem`.
O Worker (`Worker/Program.cs`) hospeda `AgendamentoNotificacaoService` (→ `LembretesPedidoAgendadoTick`), `IntegrationOutboxBackgroundService`,
`LimpezaTokensAcessoService`, relatórios e monitor de endpoints; nenhum referencia `Pedido` diretamente
(`git grep Pedido EasyStock.Worker` só acha comentário e o registro do tick).

### Repositórios e seeder (4 tipos, caminho comum de todos os acima)

| Tipo | Arquivo:linha | Grava | Por onde |
|---|---|---|---|
| `PedidoRepository` | `Infra.Postgre/Repositories/PedidoRepository.cs:100-117` | `Add`/`Update` de `Pedido`, item, evento, pagamento | `DbSet` (o `SaveChanges` é do UoW) |
| `PedidoStorefrontRepository` | `.../Repositories/Storefront/PedidoStorefrontRepository.cs:59-79` | idem | `DbSet` |
| `OrigemAnuncioRepository` | `.../Repositories/Atendimento/OrigemAnuncioRepository.cs:14-20` | anula `IdClique` e `TipoIdClique` de pedidos antigos | **massa** (`ExecuteUpdateAsync` sobre `Pedidos`, sem filtro de empresa); chamado por `Api/BackgroundServices/PodaIdCliqueAnuncioJob.cs:45` |
| `LogisticaDemoSeeder` | `Api/Data/DemoStore/LogisticaDemoSeeder.cs:69-87` | pedidos de demonstração | dom + set + `db.Pedidos.Add` (também na allowlist do teste de status) |

## 3. O que o teste NÃO pega

- **Worker.** `EasyStock.Worker.dll` não está no diretório de saída do projeto de testes, e o `EasyStock.ArchitectureTests.csproj`
  não referencia o Worker. Incluí-lo exige mudar `*.csproj`, o que esta issue não faz. Cobertura do Worker: leitura manual (seção 2,
  Jobs): hoje não grava `Pedido` por código próprio; grava pelos tipos da lista que ele herda ao chamar `AddEasyStockApplication()`
  e `AddEasyStockPostgreInfrastructure()`. Lacuna declarada.
- **SQL cru e gravação em massa sobre `pedidos`** (busca em `Api`, `Application`, `Infra.*` e `Worker`, sem testes nem migrações):
  - `ExecuteUpdateAsync` sobre `Pedido`: `OrderLinker.cs:182,433,537,568` e `OrigemAnuncioRepository.cs:18`. O teste vê as duas
    classes pelo IL; o inventário registra o que cada uma faz.
  - `PedidoRepository.cs:27`: `SELECT 1 FROM pedidos ... FOR UPDATE` (trava, não grava). Nenhum `UPDATE`, `INSERT` ou `DELETE`
    textual em `pedidos` fora de migrações.
  - `SequenciaDiariaPedidoRepository.cs:40`: `INSERT ... ON CONFLICT` em `sequencias_pedido_dia` (número do dia, outra tabela).
  - `ExecuteSql*` sobre `pedidos` em testes de integração (preparam cenário) não contam.
  - `LembretesPedidoAgendadoTick.cs:119` usa `ExecuteUpdateAsync` em `Order` (`mobile_orders`, não `pedidos`). Fora do escopo do
    teste, mas relevante para a fase 4 (tipos do celular).
- **Coleções de navegação.** `pedido.Itens.Add(...)` e `pedido.Pagamentos.Add(...)` são chamadas a `ICollection`, não a `DbSet<Pedido>`.
- **Gravação sem tipo no IL.** `db.Add(object)` e `db.Attach(object)` com argumento tipado como `object`, `db.Entry(p).State = Modified` e `Entry(p).Property(..).CurrentValue` não carregam `Pedido` na assinatura.
- **Setters de `PedidoItem` e `PedidoPagamento`.** O teste vigia os setters de `Pedido`; mudar um item já carregado só aparece pelo `SaveChanges` do chamador.
- **`IPedidoRepository.AdicionarEstornoManualAsync`.** Fica fora do conjunto de escrita de repositório do teste.
- **`AuditTimestampsInterceptor`.** Grava `AlteradoEm` de `Pedido` pelo ChangeTracker em todo `SaveChanges`; conta para o feed da fase 2 e não é um "chamador".
- **`new Pedido()` sem inicializador.** O construtor não entra no conjunto; a criação é vista pelos setters ou pela fábrica.
  O teste só vê o caminho por repositório. Gravação por navegação num tipo que já está na lista passa; num tipo novo que só usa
  navegação e `SaveChanges` não é detectada (o `SaveChanges` em si não é filtrável por tipo).
- **Reflexão e EF.** Materialização do EF e `SetValues` não passam por IL.
- **Setter de propriedade por inicializador** (`new Pedido { X = ... }`) é visto (chama o setter), mas a atribuição dentro de `Pedido`
  não é (o próprio tipo é excluído de propósito).
- **Domain.** Tipos do Domain que não são `Pedido` entram na varredura; nenhum chama hoje.

## 4. Leitura de `OperacaoEventBroker` e `PostgresOutboxSignaler`

`OperacaoEventBroker` (`EasyStock.Api/Services/Operacao/OperacaoEventBroker.cs:29`; singleton em `ApiServicesExtensions.cs:56`):
- Assinantes em `ConcurrentDictionary<string, ListenerSlot>` (linha 35), fila `ConcurrentQueue` e `SemaphoreSlim` por assinante (79-80).
  Só memória do processo: reiniciar a API ou ter duas réplicas perde o evento.
- `Subscribe` (94) e `SubscribeOperacao` (104) abrem o assinante, `PublicarOperacao` (114) enfileira, `NotifyMutationsAppliedAsync` (125)
  avisa o aparelho depois de o `SyncController.cs:333` aplicar o lote, `NotifyOrderReadyAsync` (156) avisa pedido pronto.
- Consumidores: `OperacaoEventosController`, `ComandaClienteController`, `OperationController`, `SyncController`,
  `SyncMutationDispatcher`, `OperacaoEventPublisher`, `TransmissaoSse`.
- **Serve ao feed da ADR-0073 só para acordar o pull.** Não tem número, não persiste e não reentrega: não pode ser o feed.

`PostgresOutboxSignaler` (`EasyStock.Infra.Postgre/Notifications/PostgresOutboxSignaler.cs:15`):
- Hospeda uma conexão `LISTEN notif_outbox` (linha 85) e, a cada `NOTIFY`, libera um semáforo de contagem máxima 1 (17, 33-35);
  reconecta em 5 s se cair (99). Implementa `IOutboxSignaler`, que acorda os laços do outbox de notificações
  (`Infra.Notifications/Hosting/DispatcherLoopHostedService.cs`).
- Registrado pelo `AddPostgresOutboxSignaler` (`ServiceCollectionExtensions.Notifications.cs:87-107`), usado na Api
  (`NotificationsModuleExtensions.cs:42`) e no Worker (`Worker/Program.cs:95`). Existe `PollingOutboxSignaler` de reserva
  (`Application/Services/Notifications/PollingOutboxSignaler.cs`).
- **Serve ao feed só como sinal de despertar**, e só para o canal `notif_outbox`, que é do outbox de notificações, não do feed.
  Muitos NOTIFY viram um acordar (anti-flood), então não conta nem ordena nada. O feed da fase 2 precisa de canal próprio (ou reuso
  deliberado do mesmo) e de leitura por número, nunca pelo sinal.
