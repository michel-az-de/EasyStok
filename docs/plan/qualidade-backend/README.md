# Qualidade do backend: levantamento e guardas de risco

- Data: 2026-11-01
- Base medida: `origin/master` `e26cb4025`
- Épico: #2171. Plano: #2172.
- Status: aprovado pelo Felipe em 2026-11-01. Executar primeiro as guardas de risco (S1 a S4). Achados de severidade média e baixa ficam registrados aqui, sem execução agora.

## 1. O que falta para a jornada mínima

A jornada mínima (#1889) não está parada por código que falta. Está parada por itens de produção.

| Frente | Estado em 01/11 | Dono |
|---|---|---|
| Produção | master 20+ commits à frente do último deploy (`4f9304242`, 27/10), com 2 migrações | Agente |
| Pagamento real de R$ 1 com estorno; webhook de teste do Mercado Pago (#2101) | Pendente | Felipe |
| `/health/notificacoes` em 503 | Falta a chave de canal desligado no compose | Agente |
| WhatsApp perde mensagem de cliente com LID (#2118); #2075 com gitleaks vermelho | p1 | Agente |
| Caixa: #1630, #950, #640 | p1 da jornada | Agente |
| Meta App Review | Rascunho; faltam vídeos e ícone 1024 | Felipe |
| Backlog | 249 issues abertas (6 p0, 80 p1); 174 paradas desde antes de 01/10; F4 da #1889 pela metade | Triagem |

No backend: zero `NotImplementedException`, zero FIXME/HACK, um TODO real (S27, abrir Ocorrência na avaliação negativa, em `AvaliacaoAcaoBotao.cs` e `RegistrarAvaliacaoFerramenta.cs`).

## 2. Achados do code review

Números de `git grep` sobre o `origin/master`; os que dependem de regex são aproximados. O que o `EasyStock.ArchitectureTests` já garante não entra como achado: direção das camadas, Application sem EF/AspNetCore, proibição de `DateTime.Now`/`Today`, cobertura de RLS por tabela, allowlist de quem desliga RLS, higiene de testes e dono único de fuso, CEP e senha.

### Alta

| ID | Achado | Evidência | Frente |
|---|---|---|---|
| A1 | Módulo Mobile sem filtro global de tenant e sem RLS | `EasyStockDbContext.cs` (`SkipTenantFilter`) isenta `Entities.Mobile`; `CoberturaRlsTests.cs` isenta `mobile_`; ~32 tabelas por SQL cru em `EasyStock.Api/Mobile/Schema`; isolamento por `Where` manual em 12 controllers; `OrderLinker.cs` com 22 `IgnoreQueryFilters`; vazamento já registrado no #1509 | S4 |
| A2 | `Api.IntegrationTests` (227 testes) fica verde se o Postgres não subir | `PostgresApiIntegrationTests.cs` marca `_isAvailable=false` na falha; 47 arquivos com `Skip.If(!_isAvailable)`; não há canário como `HarnessCanaryTests` | S1 |
| A3 | Pagamento, frete e IA sem pipeline de resiliência | `MercadoPagoClient`, `GoogleRotasClient`, `TomTom*`, `AnthropicMessagesClient` não usam `ResiliencePipelineProvider`; categorias `Payments`, `Fiscal`, `Marketplace` registradas sem uso | S2 |
| A4 | Máquina de estados do Pedido contornável | `Pedido.cs:61` `public string Status { get; set; }`; atribuição direta em `CheckoutCoreService.cs` (3), `AprovarPedidoStorefrontUseCase.cs`, `RecusarPedidoStorefrontUseCase.cs`, `IniciarCheckoutGuestUseCase.cs`, `CancelarPedidosAbandonadosBackgroundService.cs` e 2 seeders/importadores da Api | S3 |
| A5 | Total e subtotal recalculados fora do agregado | `CheckoutCoreService.cs` (total e `Subtotal = Qtd * preço` sem arredondar), `GerarCobrancaPedidoUseCase.cs`, `ComandaClienteUseCase.cs` (2), `ConfirmarAlteracaoComandaUseCase.cs` | Próxima rodada |
| A6 | Classes gigantes e use case injetando use case | `ComandaClienteUseCase.cs` 930 linhas, 27 dependências, 13 tipos; `ProcessarEventoWhatsAppUseCase.cs` 623 linhas, 23 dependências; 126 injeções de `*UseCase` concreto em 79 arquivos; 58 dependências opcionais `= null` | Próxima rodada |
| A7 | CancellationToken pela metade, contra o ADR-0013 | 197 de 412 `ExecuteAsync` recebem CT; 489 de 953 métodos async das Ports; 164 `SaveChangesAsync()`/`ToListAsync()` sem token na Infra | Próxima rodada (ADR novo) |

### Média

| ID | Achado | Evidência |
|---|---|---|
| M1 | Domínio anêmico no núcleo antigo | 1.864 setters públicos contra 640 privados; Cliente 80, Pedido 79, Lote 49, ItemEstoque 40 sem `private set`. `Conversa.cs` é o modelo a seguir |
| M2 | Contrato de use case fragmentado | 38 de 458 `*UseCase` implementam `IUseCase`; 762 `throw new UseCaseValidationException` contra 13 `AbstractValidator`; 75 arquivos com 5+ tipos de topo |
| M3 | Relógio direto | `DateTime.UtcNow`: 349 no Domain, 192 na Application, 129 na Api, 71 na Infra.Postgre; a guarda não cobre `UtcNow` |
| M4 | Pastas por verbo misturadas com feature | 13 pastas de Pedido em `UseCases`; `UseCases/Pedido` guarda PedidoFornecedor; dois `IClienteRepository` |
| M5 | Status em string e modelo Mobile paralelo | 47 propriedades string de status/tipo; `Entities/Mobile` duplica Pedido, Produto, Lote e Cliente em inglês; o Mobile soma 8.613 linhas da Api, com schema fora das migrações do EF |
| M6 | Mensagem de exceção e corpo de provedor expostos | `IaAutoPreenchimentoController.cs` manda `ex.Message` por SSE; `EfiPixService.cs` loga corpo cru (o Mercado Pago já usa `CorpoDeProvedor.ParaRegistro`) |
| M7 | Réplica única não declarada | 24 BackgroundServices no host da Api; fila de mídia e SSE em memória; outbox sem `SKIP LOCKED` |
| M8 | Cinco formatos de erro e catch repetido | 223 `DataBadRequest`, 38 `Problem`, 17 `{error}`, 2 `{erro}`, 4 `{message}`; 97 `catch (UseCaseValidationException)` que o `GlobalExceptionHandler` já mapeia |
| M9 | Dívida de arquitetura fora do gate | `ci.yml` filtra `Category!=ArchitectureDebt`; `Program.cs` com 244 linhas para limite de 200; 14 controllers com DbContext |

### Baixa

- ~~Advisory lock copiado em `CobrancaPedidoJob`, `ContaFinanceiraVencimentoJob` e `ContaReceberPixReconciliacaoJob` em vez de `PostgresAdvisoryLock`.~~ Resolvido em 14/12/2026 (#3768 e #3778).
- Verificação de assinatura de webhook repetida em 5 controllers; token do WPPConnect na query.
- Worker sem projeto de teste; `ReportRunnerBackgroundService` com 502 linhas e 8 `catch (Exception)`.
- Cobertura só no job noturno, piso global de 38% e nenhum piso para Postgre, Integrations e Worker.
- Exceções de infra no Domain (`MercadoPagoIndisponivelException`, `OtpProviderException`); `Microsoft.Extensions.Caching.Memory` referenciado na Application.

### Pontos fortes a preservar

1. Guardas executáveis com allowlist que só diminui (`AmbientClockBanTests`, `RegraUnicaNoBackendTests`, `HarnessCanaryTests`, `TestHygieneTests`). As specs abaixo seguem esse mecanismo.
2. Multi-tenant em duas camadas no núcleo: filtro do EF mais RLS via `SetTenantOnConnectionInterceptor`; nenhum SQL cru interpolado.
3. `ModulosConvention` derruba a subida com controller sem classificação; 127 controllers com `[Authorize]` ou `[AllowAnonymous]` explícito; webhooks com HMAC em tempo constante.
4. Zero `async void`, zero `#pragma warning disable`, zero log interpolado; namespaces 100% alinhados com as pastas.

## 3. Specs das guardas de risco

Cada spec vira uma issue filha do #2171, worktree próprio, Red antes do Green, gate local e build Release.

### S1. Canário do Api.IntegrationTests (A2, `test`, tier baixo)

- Teste em `EasyStock.Api.IntegrationTests` que falha quando `GITHUB_ACTIONS=true` e o Postgres do Testcontainers não subiu, no desenho de `EasyStock.Infra.Postgre.IntegrationTests/HarnessCanaryTests.cs`.
- Reaproveita o ponto de disponibilidade de `PostgresApiIntegrationTests.cs`; não duplica a subida do container.
- Aceite: canário vermelho com container indisponível e `GITHUB_ACTIONS=true`; verde no job `api-integration`.

### S2. Resiliência em pagamento, frete e IA (A3, `fix`, tier baixo)

- Usa o registro existente em `Infra.Integrations/DependencyInjection/IntegrationsServiceCollectionExtensions.cs` e o padrão de `MetaMensageriaHttpTransporte.cs`.
- Leitura (GET) com retry; escrita (POST/PUT de cobrança, estorno, mensagem de IA) só com disjuntor e timeout, porque não é idempotente.
- Fora: Lalamove e `Logistica/**`, que têm sessão própria. Sem pacote novo em `*.csproj`.
- Aceite: teste com handler falso (503, 503, 200) em que o GET recupera e o POST não repete.

### S3. Trava de `Pedido.Status` fora do Domain (A4, refactor, tier baixo por esta spec)

- Teste de arquitetura no estilo `AmbientClockBanTests`: proíbe atribuir `Pedido.Status` fora de `EasyStock.Domain`, com allowlist dos pontos atuais que só diminui.
- Os pontos do checkout e da aprovação passam a chamar métodos do agregado que validam a transição pela `PedidoStateMachine`. O job de abandonados usa o cancelamento do Domain.
- `PedidoFornecedor` é outra entidade e fica fora. Seeders e importador legado do Mobile ficam na allowlist.
- Sem mudança de comportamento: os testes de Application do checkout, da aprovação e da recusa continuam verdes sem edição de asserção.
- Aceite: allowlist com no máximo os seeders e o importador; teste de arquitetura verde.

### S4. RLS nas tabelas `mobile_*` (A1, migração e RLS, tier alto)

- Antes de codar: medir quais `mobile_*` têm `empresa_id`, se todos os caminhos do Mobile emitem `app.empresa_id` e quais fluxos leem entre empresas de propósito.
- Red: teste com duas empresas lendo `mobile_*` sem bypass, que hoje vaza.
- Green: migração com `ENABLE ROW LEVEL SECURITY` e policy `tenant_isolation` igual às do núcleo; `mobile_` sai da isenção de `CoberturaRlsTests`. O `Down` desliga as policies.
- Risco: quebrar o sync do APK. Validação no laboratório com o APK no emulador antes do merge.
- Aceite: label `aprovado`, testes de RLS e do Mobile verdes.

## 4. Segunda rodada (29/12/2026)

Pedido do Felipe em 29/12: diagnóstico, banca de devs, clean code, idempotência e SOLID, com o inventário antes. O inventário medido, os achados da banca e o destino de cada um estão em `docs/dev/inventario-backend-2026-12-29.md` (#4140). Estas specs seguem as mesmas regras da seção 3: uma issue por spec, Red antes do Green, guarda executável com lista que só diminui e nenhum teste atual com asserção alterada.

### S5. Dinheiro arredondado e status que baixa estoque, cada um com um dono só (#2373, `manutencao-testes-3` e `-4`, refactor, tier baixo por esta spec)

- `Math.Round(valor, 2, MidpointRounding.AwayFromZero)` sobre dinheiro passa a `Dinheiro.Arredondar`. `Math.Round(valor, 2)`, sem o modo, também: hoje ele arredonda o meio centavo para o par, então o ticket médio do relatório pode sair um centavo abaixo do da tela de pedidos.
- `SyncMutationDispatcher.StatusDescontaEstoque` pergunta a `PedidoStateMachine.ComEstoqueDescontado` em vez de repetir os três textos de status.
- Guarda: teste de arquitetura que reprova arredondamento de 2 casas fora de `Dinheiro`, com lista por arquivo do que não é dinheiro (medida, taxa, percentual).
- Fora: quantidade (3 casas), custo de insumo (6 casas), percentual (1 casa), centavos inteiros e os arquivos das PRs abertas.
- Aceite: teste com meio centavo dando o mesmo ticket médio nos dois lugares; guarda verde.

### S6. Relógio injetado onde ele já chega (#4141, M3, `manutencao-testes-7`, refactor, tier baixo por esta spec)

- Nove arquivos do núcleo recebem `TimeProvider` e ainda leem `DateTime.UtcNow` (35 leituras): checkout, webhook do WhatsApp, middleware de idempotência, sync do aparelho e análises de estoque, entre outros. A leitura direta passa ao relógio que já está na classe.
- Guarda: arquivo que recebe `TimeProvider` não lê `UtcNow`. É a primeira parte da M3; o resto (cerca de 700 leituras, metade no Domain) fica para depois.
- Fora: criar injeção onde ela não existe.
- Aceite: teste com relógio falso em pelo menos um ponto de cada classe da Application; guarda verde.

### S7. Dependência que muda a conta não é opcional (#4142, A6, refactor, tier baixo por esta spec)

- `SaldoFinanceiroPedido? saldos = null` aparece em 18 classes. Sem ela, a classe usa `pedido.TotalPago` e ignora estorno, cupom e baixa da conta a receber: são duas regras de "quanto já foi pago" no mesmo método, e só o teste usa a segunda. A dependência vira obrigatória e o ramo de reserva sai.
- Guarda: por reflexão, `SaldoFinanceiroPedido` nunca é parâmetro opcional, e o número de dependências opcionais por classe da Application só diminui.
- Fora: log, cache, métrica e aviso em tempo real opcionais, que não mudam resultado.
- Aceite: nenhum `saldos is null` na Application; testes atuais montados com o saldo real sobre repositórios falsos, sem mudar asserção.

### S8. Editar produto sem recriar as variações (#4143, `limpo-2` e `limpo-3` da banca, fix com divisão de método, tier baixo)

- `AtualizarProdutoUseCase.ExecuteAsync` tem 307 linhas e complexidade 69. O PATCH com variações apaga e recria todas: com variação em uso, a chave estrangeira derruba a edição inteira, e o `catch` genérico devolve 409 com o texto do banco; sem uso, os Ids mudam e somem ficha e dimensões que a tela não manda.
- A lista enviada passa a ser reconciliada com a atual (mesmo Id; sem Id, mesmo SKU ou mesmo nome, cor e tamanho): atualiza, inclui e inativa a que saiu, com a recusa que a rota avulsa já dá para variação com estoque. O `catch` genérico sai.
- O método se divide em validação, aplicação dos campos, variações e auditoria, na própria pasta de `Comandos`.
- Guarda: o teto de linhas por método da Application só diminui.
- Aceite: teste no Postgres com variação ligada a lote, que hoje falha.

### S9. Toda escrita de dinheiro e de estoque declara como resiste à repetição (#917, fix com guarda, tier baixo)

- O `IdempotencyMiddleware` só age nos prefixos de `ConfigurarRotasIdempotentes`, e só quando o cliente manda `Idempotency-Key`. As rotas de conta a pagar, conta a receber, reposição, estorno e lote ficaram fora.
- Entram na lista as rotas cuja repetição refaz o efeito. O console passa a mandar a chave onde ela falta, pelo `chaveDeEnvio.js` que já existe.
- Guarda: teste de arquitetura que percorre os POST dos controllers de dinheiro e de estoque e exige uma das duas coisas: prefixo coberto, ou entrada numa lista declarada com o motivo (estado atrás de trava, índice único).
- Fora: índice único novo sem contar antes as duplicatas em produção, e as tabelas do espelho do aparelho.
- Aceite: dois POST iguais com a mesma chave gravam uma conta só e devolvem a mesma resposta, com teste.

## 5. Depois desta rodada

A5 (total dentro do agregado), A7 (ADR que substitui o 0013 e guarda de CancellationToken), o resto da M3 (`UtcNow` no Domain), M8 (um formato de erro e remoção dos catches repetidos), A6 (dividir a Comanda por grupo de operação, #2298).
