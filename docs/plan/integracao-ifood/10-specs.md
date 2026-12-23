# 10. Specs da integração

**Em execução desde 2026-12-16.** Épico #3854. O Felipe decidiu que o iFood entra agora (D01) e respondeu D05, D10 e D20; a arquitetura está na [ADR-0075](../../adr/0075-ifood-como-canal-de-pedido.md). Medido em `origin/master` `088e33ce7`: reconferir na abertura de cada fatia. Vale o tier de cada spec.
Ids RF, RNF, UC, L, D e N: [05](05-requisitos.md), [06](06-casos-de-uso.md), [04](04-mapeamento.md), [08](08-duvidas.md). Ids novos na [seção 10.6](#106-requisitos-e-dúvidas-novos).

## 10.1 O que mudou no código desde o estudo (16/11)

| Tema | Hoje | Efeito |
|---|---|---|
| L01, L02 | `Pedido.Canal` existe (#409), texto livre de 20. Continua sem id externo único | Usar `Canal = "ifood"`; criar a chave única |
| L03 | `Pedido.Desconto` existe (#3545), só pelo método do primeiro pedido | Método próprio para desconto do canal |
| L06 | `ModalidadeDoPedido` tem Entrega e Retirada (#3466) | Faltam consumo no local e quem entrega |
| L14 | `conexao_integracao` segue só no papel (ADR-0061, I5.1) | F1.1 cria |
| L19 | Cancelamento por sistema existe, com nível Operador: falha em pedido com pagamento | F1.8 trata |
| Demais L | Continuam. L07, L17, L20, L21 e L24 só por busca de ausência | Reconferir na fatia dona |

Cinco achados que o estudo não tinha e que mudam o desenho:

| # | Achado | Onde | Decisão da spec |
|---|---|---|---|
| A1 | O fechamento do caixa soma todo `PedidoPagamento`, sem olhar o método. Pagamento online do iFood entraria como dinheiro da loja | `CaixaRepository.GetTotalPagamentosPedidosNoIntervaloAsync` | F1.6 exclui |
| A2 | Item sem `CardapioItemId`, `ProdutoId` ou `LinhaSnapshot` não sai na comanda, no canhoto nem na contagem de volumes. O KDS mostra | `MontarComandaUseCase.cs:43`, `MontarCanhotoUseCase.cs:53`, `MontarPedidoImpressoUseCase.cs:60` | F1.4 corrige |
| A3 | O outbox tenta 5 vezes com espera de 30 s × 2^(n-1): 7,5 min no nominal, de 6 a 11,5 min com variação e varredura. Pode passar dos 8 min do aceite | `IntegrationEventDispatcher` | Aceite nunca vai pelo outbox (F1.7) |
| A4 | `CriarPedidoUseCase` não tem idempotência, recusa preço zero e não avisa a tela | `CriarPedidoUseCase` | Caso de uso próprio de importação (F1.5) |
| A5 | `Origem` em `pedido.mudou_status` é quem mudou o status, não a origem do pedido | `PedidoMudouStatusEvent` | Serve ao anti-eco; para saber se é iFood, carregar o pedido e olhar `Canal` |

## 10.2 Fase 0: base

### F0.1 · Spike na loja de teste

**Problema.** A doc se contradiz em 11 pontos ([02 §2.8](02-api.md#28-divergências-na-própria-documentação)); codificar por ela é chute.
**Abordagem.** Script descartável em `scripts/homologacao/`, credencial por variável de ambiente. Pedir token, fazer polling, ack, detalhe, aceite, pronto, despacho, cancelamento e listar catálogo. Gravar respostas sem dado pessoal como fixtures.
**Aceite.**
- [ ] N02, N03, N04, N06, N14, N17, N21, N24 a N29 respondidas em 08, ou marcadas sem resposta com o motivo
- [ ] Fixtures de pedido imediato, agendado, retirada, com complemento, com cupom e cancelado
- [ ] Chamada feita a partir do VPS não recebe 403 (P09)
- [ ] Nenhum segredo ou dado pessoal no commit
**Depende de.** Credenciais de teste. **Tier.** baixo. **Rollback.** Revert.

### F0.2 · ADR-0075: iFood como canal

**Problema.** O app centralizado tem credencial da plataforma, e a ADR-0061 só prevê isso para mapas. Também falta decidir o host.
**Abordagem.** Registrar: credencial de plataforma em segredo do servidor; `merchantId` na conexão da loja; polling e ações de status no Worker, onde o outbox já roda; a API também recebe o segredo, porque aceite, motivos e disputa são chamadas na hora do clique; token em cache por host.
**Aceite.**
- [x] ADR aceita, emenda a ADR-0061, com número conferido no dia
**Feita na #3856.** N29 não trava: a ADR traz a saída se dois tokens não convivem. **Tier.** ALTO (ADR). **Rollback.** ADR substituta.

## 10.3 Fase 1: pedidos

### F1.1 · Conexão da loja com o iFood

**Problema.** Não há onde guardar qual loja é qual `merchantId`, nem o estado da conexão. **Cobre.** RF01; UC01, UC02; L14.
**Abordagem.** Implementar a tabela da I5.1 (`docs/plan/integracoes/01-plug-and-play.md`) com modo e saúde, mais `IdentificadorExterno`. Índice único global por provedor e identificador: um merchant nunca pertence a duas empresas. Merchant de outra empresa é detectado pela violação do índice, porque o RLS forçado esconde a linha alheia. Conectar confere o merchant em `GET /merchants` quando a F1.2 existir; antes disso a conexão fica sem teste e não entra no polling. Desconectar com pedido aberto vira `SomenteConsulta` até zerar: enquanto houver pedido aberto a conexão fica em `SomenteConsulta` e no polling (`EntraNoPolling`); a conclusão automática ao zerar fica com a F1.5, e até lá um novo DELETE conclui. Não migrar os outros provedores.
**Aceite.**
- [ ] RLS ligado e forçado; `CoberturaRlsTests` verde
- [ ] Merchant de outra empresa é recusado sem dizer de quem é
- [ ] Conectar e desconectar geram auditoria; testar entra com a F1.2
**Testes (Red).** `Merchant_ja_vinculado_a_outra_empresa_e_recusado`, `Desconectar_com_pedido_aberto_vira_somente_consulta`.
**Leitura mínima.** `IntegracoesController.cs`, `CredencialIntegracao.cs`, `ModulosConvention.cs`, migração `AddDeckMensagens`.
**Depende de.** F0.2; fila de migração. **Tier.** ALTO (migração). **Rollback.** Tabela inerte.

### F1.2 · Cliente HTTP do iFood

**Problema.** Não há adaptador. **Cobre.** RF02; RNF06, RNF08, RNF10; UC03.
**Abordagem.** `EasyStock.Infra.Integrations/Marketplace/Ifood/`: options com `Ifood:ClientId`, `Ifood:ClientSecret`, `Ifood:BaseUrl`, `HttpClient` tipado e portas pequenas por módulo, cada uma nascendo na fatia que a usa. `EfiPixService` e `IntegrationCategories` não existem com esses nomes em `.cs`: não são molde. Antes de codar, achar por grep o cliente HTTP e o cache de token reais e copiar o desenho deles (a confirmar). O token fica na memória de cada host (`IfoodTokenArmazem`, Infra, singleton; ADR-0075 D3), não em `ICacheService`: Api e Worker pedem cada um o seu, e a falha de token fica guardada 10 s para não martelar o auth. 401 renova e repete uma vez. **Pendente do spike F0.1 (#3855, N29):** se API e Worker não puderem conviver com dois tokens do mesmo app, só o Worker fala com o iFood: liga-se `Ifood__ModoSoWorker=true` na Api (entra o `IfoodDesligado`, sem mudar código) e, se o token tiver de ser compartilhado, ele volta para o `ICacheService`. Formato do pedido de token e campos da resposta também seguem sem prova contra o iFood real até a F0.1. Duas categorias: leitura com retry e escrita sem retry automático. Enum desconhecido não quebra a leitura.
**Estado da implementação (revisão de 22/12/2026).** O token fica em memória de cada host, não em `ICacheService` (ADR-0075 D3, `IfoodTokenArmazem`); falha ao obter o token fica guardada por 10 s (erro de API, de rede ou timeout), sem POST por chamada na fila. Leitura repete com espera de 1, 2 e 4 s (3 repetições, sem tentativa imediata); escrita não repete; o polling tem pipeline próprio sem disjuntor (`ifood-eventos`). Sem prova contra o iFood real: o formato do pedido de token, os campos da resposta, o caminho do polling e a convivência de dois tokens do mesmo app (N29: API e Worker pedem cada um o seu) esperam o spike F0.1 (#3855). Se o N29 falhar, o fallback liga por `Ifood__ModoSoWorker=true` no host da Api (entra o `IfoodDesligado`); o 401 em cadeia entre hosts segue sem teste contra loja real até o spike #3855. `Ifood:BaseUrl` inválida (sem https absoluto) desliga a integração com erro no log, sem derrubar o host.
**Conexão da loja.** A linha de `conexao_integracao` tem token `xmin` (#3876); o Worker que grava a saúde trata `DbUpdateConcurrencyException` relendo a linha e tentando de novo, porque fora da API não há `GlobalExceptionHandler`.
**Aceite.**
- [ ] Segredo ausente desliga a integração com aviso, sem derrubar o host
- [ ] Segredo e token fora de log, span e exceção
- [ ] 4xx não repete, salvo 429
**Testes (Red).** `Token_e_reusado_ate_expirar`, `Resposta_401_renova_e_repete_uma_vez`, `Enum_desconhecido_nao_quebra`.
**Leitura mínima.** `ArchitectureTests.cs:156-171`, `ICacheService` (Infra.Async) e o grep do cliente HTTP existente.
**Depende de.** F0.1, que responde N29. **Tier.** ALTO (composição dos hosts). **Rollback.** Sem segredo, fica desligado.

### F1.3 · Eventos: polling, gravação e ack

**Problema.** Sem polling a loja sai do ar no iFood. **Cobre.** RF03, RF27; RNF01, RNF03 a RNF05, RNF09, RNF11; UC10, UC26.
**Abordagem.** Hosted service no `EasyStock.Worker`, copiando o esqueleto de `IntegrationOutboxBackgroundService` (espera inicial, intervalo com piso de 30 s, heartbeat) e o lock de `AgendamentoNotificacaoService.cs:60` (`PostgresAdvisoryLock`, já registrado em `Worker/Program.cs:87`) com chave nova em `LockKeys`. Ordem fixa: buscar, gravar em `ifood_eventos` (único por id do evento), commit, ack, processar um evento por escopo, com `SetCurrentTenant`, por `createdAt`. O outbox não serve de fila de entrada. Só a leitura das conexões usa bypass: a allowlist recebe só o arquivo que lê as conexões. Merchant sem vínculo vai a uma tabela de plataforma sem corpo do pedido, isenta de RLS por desenho e declarada no teste, e gera alerta. Só lojas conectadas entram em `x-polling-merchants`.
**Aceite.**
- [ ] Falha ao gravar não dá ack; evento repetido recebe ack e não reprocessa
- [ ] Evento com erro não trava os demais e fica visível após o limite de tentativas
- [ ] Duas instâncias fazem um polling só; nunca abaixo de 30 s
**Testes (Red).** `Falha_ao_gravar_nao_da_ack`, `Evento_repetido_processa_uma_vez`, `Evento_de_uma_loja_nao_grava_em_outra`, `Evento_fora_de_ordem_e_reordenado`.
**Leitura mínima.** `IntegrationOutboxBackgroundService`, `AgendamentoNotificacaoService.cs`, `IntegrationEventDispatcher.cs`, `LacoDosJobsSoSaiNoDesligamentoTests.cs`, `RlsBypassAllowlistTests.cs`.
**Depende de.** F1.1, F1.2; fila de migração. **Tier.** ALTO (migração, RLS). **Rollback.** Flag do job; a casa volta ao Gestor de Pedidos.

### F1.4 · Modelo do pedido de canal

**Problema.** O pedido não guarda id externo, valores do canal, complementos nem quem entrega. **Cobre.** RF06, RF07; L01, L03, L05, L06, L22; A2.
**Abordagem.** Tabela 1:1 `pedido_canal` (não alargar `pedidos`): canal, id externo, `displayId`, teste, quem entrega, prazo e data do aceite, subsídio, taxas, troco, código de coleta, documento para nota, JSON bruto sem segmentação. Único por empresa, canal e id externo. Filhas `pedido_item_complementos` (com `EmpresaId` próprio: sem a coluna, `CoberturaRlsTests` não a vê) e `pedido_canal_acoes` (cada tentativa de ação, F1.7), todas com RLS `tenant_isolation`. Coluna bool `EhDeCanal` (default false) em `pedido_itens`, que `EhProduto` incorpora com OR em `Pedido.cs:549`; a linha de frete segue em `Pedido.cs:543`. `Canal` é string livre com limite de 20 (`Pedido.cs:107`, `PedidoConfiguration.cs:44`): `ifood` cabe. `ModalidadeDoPedido` ganha `ConsumoNoLocal`. Desconto do canal por método novo no domínio. Não tocar nos três use cases de impressão. Migração em PR própria (tier alto). Esta forma substitui "colunas no pedido" de D09 e D16.
**Aceite.**
- [ ] Item do iFood não mapeado aparece na comanda, no canhoto e na contagem de volumes
- [ ] Pedidos existentes não mudam de total nem de comanda
- [ ] RLS nas tabelas novas; documento e JSON bruto apagados depois de 1 ano por rotina com teste (D20)
**Testes (Red).** `Expurgo_apaga_documento_e_bruto_apos_um_ano_e_mantem_valores`, `Item_de_canal_sem_produto_sai_na_comanda`, `Pedido_externo_repetido_viola_indice`, `Desconto_do_canal_nao_passa_do_subtotal`, golden `Comanda_e_canhoto_de_pedido_comum_nao_mudam`.
**Depende de.** F0.1; fila de migração. **Tier.** ALTO (migração). **Rollback.** Tabelas aditivas, sem uso.

### F1.5 · Importar o pedido

**Problema.** Nenhum caminho atual cria pedido externo já pago, com complemento e sem duplicar (A4). **Cobre.** RF04, RF05, RF28; RNF02, RNF15; UC11, UC27; L07.
**Abordagem.** `ImportarPedidoIfoodUseCase`, com tradutor puro testado contra as fixtures. Não reusar `AguardandoAprovacaoBaba` nem nascer em `Aguardando`: criar status novo no fim do enum `StatusPedido` (ex.: `AguardandoAceiteCanal`), pré-operacional, com transição `AguardandoAceiteCanal -> {Aguardando, Cancelado}` em `PedidoStateMachine.Transicoes` e entrada em `Entradas`. `Pedido` e `pedido_canal` gravados na mesma transação, com idempotência pelo índice (empresa, canal, id externo). O aceite leva a `Aguardando`, que já é a fila da cozinha. `Canal = "ifood"`. Tabela `ifood_itens_mapeados`: id e código externo do item ou opção para `CardapioItemId` e variação; o relink #1619 acha o produto. 404 do detalhe repete por até 10 min. Publica evento de operação novo, para tocar o som: o atual só toca em `pedido.pago`. Contrato com a F1.6: o pagamento `ifood` mais o que for cobrado na entrega somam o `Pedido.Total`, ao centavo (a F1.5 rejeita ou alerta a divergência, nunca arredonda). **Condição do aceite (3ª revisão da F1.6):** `ConfirmarAlteracaoComandaUseCase.cs:111` calcula `devolucao = Alocado - novoTotal` com o pagamento `ifood` dentro; a F1.5 bloqueia a alteração do pedido do iFood pelo link da comanda ou a conta passa a excluir `RecebidoPeloIfood`, para a loja não gerar cupom nem devolução sobre dinheiro que está com o iFood.

**Decisão de status (refutação do reuso).** Hipótese testada: reusar `AguardandoAprovacaoBaba`. Critério de refutação: o reuso cai se tocar guardas com efeito no fluxo atual (site, caixa, mobile, console); um status novo vale se só acrescentar pontos aditivos. Medido no master `ee720c275`, por leitura de grep (estimativa, não execução): reuso toca cerca de 18 arquivos com efeito; status novo, cerca de 10 pontos aditivos. Refutado. A ADR-0075 D5 (`0075:45`) diz só "aceite manual, com som e contagem do prazo" e não nomeia status. Nascer em `Aguardando` também cai: `PedidoStateMachine.cs:41` permite `Aguardando -> Preparando`, e a cozinha começaria antes do aceite de 8 min. `04-mapeamento.md:13` e `07-analise.md:61` diziam "aceite é registro, não estado": passam a dizer que o aceite é transição.

| Consumidor | Classe | Efeito |
|---|---|---|
| `PedidoStateMachine.Transicoes`, `Entradas`, `PreOperacionais` (`:115`) | Entra | `AguardandoAceiteCanal -> {Aguardando, Cancelado}` |
| `StatusPedidoMapper`, vocabulário e `StatusPedidoVocabularioTests` | Entra | Rótulo e teste de vocabulário |
| `VigiaOperacaoQuery.cs:16` | Entra | Fora da operação, como desejado |
| `SyncReversePullService.cs:333` (alimenta `saemDaFila`, `:338`) | Entra | Senão o pedido desce ao PWA; `StatusNaRaiaDoPwa` (`:96-101`) devolve status desconhecido como está |
| `OrderLinker.cs:359` | Conferir | Só se o status for enviado ao mobile |
| Console `pedidosCadastro`, `roteiroDoDia` | Entra | Rótulo e filtro por status novo e Canal ifood |
| `CandidatosLembreteQuery.cs:17` | Decidir | Fora de `StatusAgendados`: iFood agendado não gera lembrete |
| `PedidosResumoQuery.cs:71` | Não alcança | Não conta o status novo, então não mistura no filtro do storefront |
| `AprovarPedidoStorefrontUseCase.cs:76-77`, `RecusarPedidoStorefrontUseCase.cs:127-128` | Não alcança | Guard de status devolve 409 |
| `IniciarCheckoutGuestUseCase.cs:185`, `QuitacaoPedido.cs:57` | Não alcança | Usam `AguardandoAprovacaoBaba` com outro sentido (não cobrou online; sinal manual) |
| `ListarPedidosClienteUseCase.cs:243-245` | Não alcança | Só com `ClienteId`; o cliente do iFood não cria cadastro (D10) |

**Aceite.**
- [ ] PLC repetido, ou dois eventos ao mesmo tempo, criam um pedido
- [ ] Item grátis entra; item não mapeado entra com alerta
- [ ] Soma diferente de `orderAmount` gera alerta e não perde o pedido
- [ ] Pedido na tela em menos de 60 s após o PLC
- [ ] Condição para o primeiro pagamento `ifood` em produção: o aviso de `FluxoCaixaQueries` (`:97-108`) avisa que o pedido do iFood conta como quitado e que o repasse não entra na projeção, e `CanalVenda.IFood` existe
**Testes (Red).** `Plc_repetido_cria_um_pedido`, `Item_gratis_e_importado`, `Agendado_preenche_AgendadoParaEm`, `Pedido_de_canal_nasce_em_status_proprio_e_nao_desce_ao_pwa`, `Soma_divergente_alerta`.
**Depende de.** F1.3, F1.4. Fecha a decisão de status que F1.7, F1.8 e F1.10 usam. **Tier.** ALTO (migração). **Rollback.** Flag.

### F1.6 · Dinheiro do iFood fora da gaveta

**Problema.** A1. **Cobre.** RF07, RF18; L17, L18.
**Abordagem.** Pago online vira `PedidoPagamento` pelo `RegistrarPagamentoPedidoUseCase`, com método novo `ifood`, `ConfirmadoPeloProvedor = true` (pula o lock em `:79` e `AceitaPagamento` em `:105-107`, então passa com o pedido em `AguardandoAceiteCanal`) e `Referencia` igual ao id externo, obrigatória: o índice único de `:189-201` só deduplica com ela, então `ifood` sem `Referencia` responde 400, e `ifood` digitado à mão também (400). A constante mora no Domain (`MetodosPagamentoCaixa.Ifood`) e fica FORA de `MetodosPagamentoCaixa.Todos`: não é forma de caixa manual, não ganha toggle em Cadastros e `CadastrosFinanceirosUseCase.cs:86` sai do escopo. A premissa de que o pagamento online ficava fora da gaveta por outro caminho está refutada: `CaixaRepository.PagamentosQueContam` (`:327-339`) exclui só pagamento estornado, sem filtro de `Metodo`, e a soma (`:309-322`) conta tudo que não é `RepresentadoPelaVenda`; o pago do site já entra na gaveta. **Premissa corrigida na implementação:** excluir o método em `PagamentosQueContam` não serve, porque o abatimento por venda (`RecebidoForaDaVendaPorVendaAsync`, `:403`) usa o mesmo filtro e a Venda ligada ao pedido entraria cheia. O filtro novo (`EntradasNoCaixa` = `PagamentosQueContam` + `Metodo != ifood`) vale só no total (`:313`) e na lista (`:449`); o abatimento por venda mantém o `ifood`, e `RepresentadoPelaVenda` nunca o trata como representado (nem com a Venda sem forma). O estorno de saída de estoque (`AbatimentosDoCaixaAsync`) abate no máximo o `ValorNoCaixa` da venda, como o cancelamento (`:297`), para não tirar da gaveta dinheiro que nunca entrou. Devolução: o pagamento `ifood` não é estornável à mão (`ConsultarEstornosManuaisUseCase.EhManual` falso; `RegistrarEstornoManualUseCase` responde 409 `estorno_ifood`, "o estorno é feito pelo iFood"); o cancelamento não o lança em "a devolver". O valor aparece em linha própria, "Pago no iFood" (`PagoNoIfood` no fim de `CaixaDiaResult`, calculado ao vivo, na mesma janela do total, com `EmpresaId` e `LojaId`, sem pedido cancelado nem pagamento estornado; o console tolera API antiga com `d.pagoNoIfood ?? 0`). Troco estruturado da comanda vai para a F1.4 (`pedido_canal`) e a F1.11; aqui só vale que o dinheiro entra uma vez. O aviso de `FluxoCaixaQueries` (`:97-108`, que vê o pedido como quitado e não projeta o repasse) é condição do aceite da F1.5, antes do primeiro pagamento `ifood` em produção. Cobrado na entrega segue o método real e entra uma vez; o contrato com a F1.5 é que `ifood` mais cobrado na entrega some ao `Pedido.Total`, ao centavo. `CanalVenda` ganha `IFood`, no fim do enum, com a F1.5, que cria o pedido (não entra na F1.6). Risco aberto: a única atribuição de `VendaId` achada em Application é `RegistrarSaidaEstoqueUseCase.cs:304`; a via Venda é coberta por integração com Postgres (venda sem forma, no mesmo dia).
**Aceite.**
- [ ] Fechamento com um pedido online do iFood não muda o esperado na gaveta
- [ ] Lista de movimentos e total excluem o método; a soma por venda o mantém, para abater a Venda ligada ao pedido; pedido cancelado sai da linha do iFood
- [ ] Pedido pago online não aparece com saldo a receber do cliente
- [ ] Pedido em dinheiro na entrega entra no caixa uma vez (o troco estruturado na comanda é aceite da F1.11)
- [ ] Pagamento `ifood` sem `Referencia` ou digitado à mão responde 400; devolução manual dele responde 409
- [ ] Desfazer ou remover à mão um pagamento ifood é recusado (409 `pagamento_ifood` ao desfazer, 400 ao remover); sem `pagamentoId`, o desfazer pula o ifood e o console esconde o botão quando só há ifood
**Testes (Red).** `Pagamento_ifood_nao_soma_na_gaveta`, `Dinheiro_na_entrega_soma_uma_vez` (caracterização do resto que `OrderLinker.cs:744-757` cria no método do aparelho), e, antes de codar, integração com Postgres real `Pedido_entregue_com_VendaId_nao_soma_ifood_duas_vezes` (`RepresentadoPelaVenda`, `CaixaRepository.cs:353-356`), com a Venda sem forma e com dia fechado (`MobileSaleSyncService.cs:140`, `:275-288`: pedido agendado pago em D, D fechado, entregue em D+1), com delta zero no `SaldoEsperado`, na gaveta e na soma das linhas.
**Leitura mínima.** `CaixaRepository.cs`, `FecharCaixaUseCase.cs`, `CaixaSaldoCalculator.cs`, `RegistrarPagamentoPedidoUseCase.cs`.
**Depende de.** F1.4. **Tier.** ALTO (dinheiro). **Rollback.** Revert antes do primeiro pedido real.

### F1.7 · Aceitar, recusar e avisar o iFood

**Problema.** O aceite tem 8 min e o outbox pode gastar esse tempo todo (A3). **Cobre.** RF08 a RF11, RF29; RNF19; UC12 a UC16, UC22.
**Abordagem.** Aceite e recusa do iFood são `AceitarPedidoIfoodUseCase` e `RecusarPedidoIfoodUseCase`, com endpoints próprios: chamada direta no clique, com a tentativa gravada antes em `pedido_canal_acoes` (F1.4). Timeout é "indeterminado" e se resolve por CFM ou nova tentativa. Aceite automático tenta a cada ciclo do job. O aceite leva o pedido de `AguardandoAceiteCanal` a `Aguardando` (F1.5), com `pedido.mudou_status` só depois do commit. A recusa só cancela no EasyStok quando chega o CAN, sem o estorno de `RecusarPedidoStorefrontUseCase.cs:144`. Aprovar e Recusar do storefront ficam sem mudança, porque o guard de status (`AprovarPedidoStorefrontUseCase.cs:76-77`, `RecusarPedidoStorefrontUseCase.cs:127-128`) já devolve 409 para o status novo; sem o outbox `storefront.pedido.aprovado` (publicado em `:117` sem handler registrado). Preparo, pronto e despacho: handler de `pedido.mudou_status`, que carrega o pedido, ignora outros canais e ignora mudança de `Origem = "ifood"`. Despacho só com entrega própria. Preparo exige aceite.

**Decisão de status.** Vale a da F1.5 (status novo, critério de refutação lá). Consumidores desta spec: `AprovarPedidoStorefrontUseCase` e `RecusarPedidoStorefrontUseCase` não alcançam o status novo (409); o Razor (`Views/Pedidos/Detail.cshtml:84-110`, `PedidosController.cs:284-288`, `PedidosService.cs:164`) posta para o Aprovar do storefront, destino exato não lido, e não recebe o iFood; `AprovacaoPedidoController` não tem ocorrência de Canal; `entregasApi.js:70-72,84` filtra só por status e não alcança o novo. `pedido.mudou_status` do iFood dispara `AvisarEquipeEtapaDoPedidoHandler` e `CanhotoPedidoEmPreparoHandler` (`ServiceCollectionExtensions.cs:213-224`), cujo conteúdo não foi lido: ler antes de codar.
**Aceite.**
- [ ] Dois cliques em aceitar geram um aceite
- [ ] Recusa só cancela no EasyStok quando chega o CAN
- [ ] Falha do iFood não trava o KDS; mudança vinda do iFood não volta para ele
**Testes (Red).** `Aceite_nao_passa_pelo_outbox`, `Mudanca_vinda_do_ifood_nao_ecoa`, `Entrega_do_ifood_nao_chama_dispatch`, `Preparo_sem_aceite_e_recusado`, `Aprovar_storefront_recusa_status_de_canal`.
**Depende de.** F1.5. **Tier.** ALTO. **Rollback.** Flag; aceite pelo Gestor de Pedidos.

### F1.8 · Aplicar o que vem do iFood

**Problema.** Conclusão, coleta e cancelamento chegam de fora; o cancelamento atual barra pedido pago e cria "devolução a fazer". **Cobre.** RF12, RF13, RF17, RF30; UC17, UC18, UC21, UC23, UC52; L19.
**Abordagem.** CAN pelo `CancelarPedidoUseCase.ExecuteAsync` (`:21`) com `NivelSolicitante` "SistemaDoCanal" (ou flag), que dispensa `ExigirPermissao` só para pagamento `Metodo = "ifood"` (`TemPagamento`, `:68-69`) e suprime `devolucao_a_fazer` (`:38`, `:137`) só nesse caso. Nenhum comando paralelo: perderia cobrança pendente, corrida, viagem, cupom, conta a receber, vaga, estoque e outbox. Não passar `Gerente` por fora: mentiria na auditoria. O domínio já permite o CAN (`PedidoStateMachine.cs:48,57-64`); o status novo precisa de transição para `Cancelado` em `Transicoes`. Transição que a máquina recusa vira alerta, nunca é forçada. CON antes de `Pronto` espera o operador.
**Aceite.**
- [ ] CAN de pedido pago cancela, devolve estoque uma vez, libera vaga e viagem e não cria devolução
- [ ] Cancelamento pela tela continua igual ao de hoje
- [ ] Pedido pago em dinheiro à loja mantém a devolução a fazer
- [ ] Aceite feito no Gestor de Pedidos aparece no EasyStok
**Testes (Red).** `Can_de_pedido_pago_nao_cria_devolucao`, `Can_repetido_devolve_estoque_uma_vez`, `Con_antes_de_pronto_nao_forca`, todos de integração com Postgres real.
**Depende de.** F1.6, F1.7. **Tier.** ALTO (dinheiro, estoque). **Rollback.** Flag.

### F1.9 · Disputa, item alterado e endereço

**Problema.** Disputa sem resposta até `expiresAt` executa a ação automática do iFood. **Cobre.** RF14, RF15, RF26; UC19, UC20, UC25; L20, L21.
**Abordagem.** Não codar antes de ler `PedidoEstoqueIntegrationService` e provar, com teste de integração, o ajuste só da diferença de item alterado (item sem `ProdutoId` não baixa estoque: hipótese a provar). Tabela `ifood_disputas` com prazo, desfecho e uma resposta por disputa (índice único disputa e resposta), com RLS. Aceitar, rejeitar ou propor, no clique; 422 de resposta repetida vira sucesso idempotente. OPA recalcula itens e ajusta só a diferença do estoque já baixado. DAR atualiza o endereço e reimprime (leitura da reimpressão e do endereço pendente).
**Aceite.**
- [ ] Disputa mostra prazo e some ao chegar o HSS
- [ ] Segunda resposta (422) não vira erro na tela
- [ ] OPA depois de `Pronto` ajusta estoque uma vez
**Testes (Red).** `Disputa_respondida_duas_vezes_mantem_a_primeira`, `Opa_ajusta_so_a_diferenca`.
**Depende de.** F1.8 (e, por ela, F1.5); N08, N24, N25, N28. **Tier.** ALTO (migração). **Rollback.** Flag; responder no Portal.

### F1.10 · Telas

**Problema.** Sem tela, nada opera. **Cobre.** RF05, RF08, RF10, RF14, RF19, RF31; UC01, UC12, UC13, UC19, UC30, UC40, UC53.
**Abordagem.** Protótipo aprovado pelo Felipe em 16/12/2026, como referência de comportamento. Sem reuso do status `aguardando_aprovacao_baba`: com o status novo (F1.5), as 8 listas do console que o citam (`cobranca.js:439`, `entregasApi.js:9,14,84`, `pedidoDoLink.js:16`, `pedidosCadastro.js:19,32,258`, `roteiroDoDia.js:36`, `turnoDeHoje.js:9`, `FaixaDePedidos.jsx:77`, `comandaApi.js:67`) não recebem o iFood e não precisam de guarda; com `aprovado_baba` entram também `pulsoDoHall.js` e `kds.js:18`, 10 arquivos, não 11. Gaveta e coluna filtram por status novo e Canal ifood. Cartão único em `TelaCozinhaApi`, fora de `COLUNAS_KDS` (`kds.js:9-14`). Faixa montada em `AvisosDoDispositivo.jsx:37-38`. Relógio do servidor novo (`useRelogio.js:8,11,14,16` usa `Date.now()`). Ícones novos em `Icone.jsx` e `--c-ifood` em `tokens.css` (hoje só `--c-whatsapp`, `:79`), com prova do selo nos 3 tamanhos. Cartão iFood em `AbaIntegracoesApi.jsx`; tela de vínculo entre itens; pedido com selo do canal, número do iFood, contagem do prazo e som; recusa com motivo; disputa com prazo; alerta de fila. Nada que funciona hoje muda de lugar.

**Contrato de comportamento (aprovado pelo Felipe em 16/12/2026).** O protótipo é referência de comportamento, não de código: a produção reusa o que o console já tem.
- Prazo primeiro, com relógio; despertador (`AlarmClock`) quando urgente.
- O foco nunca salta para o Aceitar de outro pedido. Enter duas vezes não aceita dois pedidos.
- Aceite sem confirmação do iFood nunca aparece como cancelado.
- Prazo vencido: "Prazo passou. O iFood cancela pedido não aceito; confira no Portal." Aceite sem confirmação: "Prazo passou sem confirmação. Confira no Portal se foi aceito."
- Aviso de som único, não um por pedido.
- Alvos de 48 px no toque.
- Esc e voltar do Android fecham a fila e devolvem o foco.
- Contador em bolha no trilho. Nada empurra o layout.

**Ícones por sentido** (lucide-react; chave da fachada `componentes/Icone.jsx`, tamanhos 16, 20, 24 e 32 já aceitos em `:152`). "Novo" = acrescentar à fachada.

| Sentido | Lucide (chave) | Console |
|---|---|---|
| Aceitar | Check ('check'), CircleCheck ('circle-check') | sim |
| Recusar, cancelado | CircleX ('circle-x') | sim |
| Fechar; voltar | X ('fechar'); ArrowLeft ('arrow-left') | sim |
| Abrir, recolher | ChevronDown, ChevronUp | sim |
| Prazo; urgente | Clock ('relogio'); AlarmClock | sim; novo |
| Atenção; erro; informação | TriangleAlert ('alerta'); CircleAlert; Info | sim; novo; novo |
| Sem internet; iFood sem resposta | WifiOff; CloudOff | novo; novo |
| Tentar de novo | RefreshCw ('refresh-cw') | sim |
| Enviando | spinner CSS `.girando` (não LoaderCircle) | sim |
| Som bloqueado; ligado | VolumeX ('volume-x'); Volume2 | sim; novo |
| Pedido novo | ShoppingBag + `Pilula` de contagem | novo; bolha sim |
| Pago no iFood | CreditCard ('credit-card') | sim |
| Cobrar em dinheiro; troco | Banknote; Coins (vale o `DollarSign` do console se o sentido for o mesmo) | novo |
| Entregador; retirada | Bike ('moto'); Store | sim; novo |
| Endereço; cliente | MapPin ('map-pin'); UserRound ('ficha') | sim |
| Código de coleta; pedido pronto | KeyRound; PackageCheck | novo; novo |
| Cozinha | CookingPot ('panela') | sim |
| Item sem vínculo; vincular | Unlink; Link2 (vale o `Link` do console) | novo |
| Reembolso | Undo2 ('undo-2') | sim |
| Disputa | MessageSquareWarning ('message-square-warning'), não MessageCircleWarning | sim (anotar no PROGRESSO) |
| Outro site; ajustes; mais | ExternalLink; Settings; EllipsisVertical ('ellipsis') | sim |

Fora do que foi lido: `nomeDoPedido` (`dominio/pedido.js`), `ComandaKds.jsx` e `CartaoKds.jsx` para o código de coleta, montagem e CSS do `GavetaEntregasApi`, e se a SSE já é compartilhada fora da Cozinha.

**Aceite.**
- [ ] Uso completo em três larguras, no modo API, com master ao lado
- [ ] Contagem usa a hora do servidor
**Testes (Red).** `prova-ifood-pedidos.mjs`.
**Depende de.** F1.1, F1.5, F1.7, F1.9. Fatiar em três PRs: conexão e vínculo; aceite e recusa; disputa e fila. **Tier.** baixo com spec aprovada. **Rollback.** Revert.

### F1.11 · Comanda

**Problema.** A homologação cobra campos que a comanda não tem. **Cobre.** RF06, RF07, RF16; UC24; L22.
**Abordagem.** Backend: `ComandaDto` ganha bloco opcional `ComandaCanalDto` (null no pedido comum), preenchido por `PedidoImpressoQueries` a partir de `pedido_canal`, e `comanda.sbn` imprime o bloco só quando presente: número do iFood, complementos, observações, pagamento, bandeira, troco, cupom e quem paga, código de coleta, documento. Teste golden `Comanda_comum_nao_muda` antes de tocar o template. Documento do entregador sem CPF. Console: sem montagem própria; conferir a prova de impressão com e sem bloco nos papéis que o console oferece (hipótese: o console só pede HTML pronto; consumidores `MontarComandaUseCase.cs:43`, `MontarCanhotoUseCase.cs:53`, `MontarPedidoImpressoUseCase.cs:60` e `impressos.js` não lidos).
**Aceite.**
- [ ] Comanda de pedido comum fica idêntica à de hoje
- [ ] Documento do entregador sai sem CPF
- [ ] Troco do pedido em dinheiro na entrega sai estruturado na comanda (campo `troco` de `pedido_canal`, F1.4)
**Testes (Red).** `Comanda_comum_nao_muda`, `Comanda_do_ifood_tem_complemento_e_coleta`.
**Depende de.** F1.5. **Tier.** baixo com spec aprovada. **Rollback.** Revert.

### F1.12 · Vigia e contingência

**Problema.** Polling parado tira a loja do ar sem ninguém saber. **Cobre.** RF19, RF30; RNF16; UC50, UC52.
**Abordagem.** Estender o `VigiarIntegracoesUseCase` existente (registrado em `BackgroundJobServiceCollectionExtensions.cs:113`, ao lado do `VigiaOperacaoJob`, `:84`) com a checagem da conexão iFood: último ciclo ok e falhas seguidas, lidas de `conexao_integracao`. O Worker só grava a saúde; alerta após 3 falhas seguidas, pela API. Ao voltar, reconferir cada pedido aberto. Confirmar antes se o use case usa bypass de RLS, para a allowlist. Roteiro de contingência em `docs/operacao/`.
**Aceite.**
- [ ] Worker parado por 3 min gera alerta
- [ ] Retomada não duplica pedido nem aceite
**Testes (Red).** `Polling_parado_alerta`, `Retomada_nao_duplica`, ambos com relógio injetado.
**Depende de.** F1.3, F1.8. **Tier.** ALTO. **Rollback.** Flag.

### F1.13 · Homologar e ligar a loja

**Problema.** Sem homologação o iFood não libera a loja real. **Cobre.** RF32; UC51.
**Abordagem.** Sem mudança de código. Primeiro item: prova de N29 na F0.1 (ADR-0075 D3: se os dois tokens não convivem, só o Worker fala com o iFood). Depois, lista de verificação das cinco etapas da loja de teste, com evidência anexada à issue, homologar, criar as credenciais de produção e pedir permissão da loja. As duas variáveis entram em `api` e `worker` do compose de produção, com o valor preenchido pelo Felipe. Antes do deploy, testar o caminho sem segredo (integração desligada, o host sobe). Flag ligada só após CI verde no master, num horário de pouco movimento com o Gestor de Pedidos aberto, e um pedido real do PLC ao CON conferindo caixa (F1.6) e estoque.
**Aceite.**
- [ ] Cinco etapas com evidência; aprovação do iFood
- [ ] Um pedido real do PLC ao CON, com caixa e estoque conferidos
**Depende de.** F1.1 a F1.12. **Tier.** ALTO. **Rollback.** Flag e Gestor de Pedidos.

## 10.4 Fases 2 e 3: cardápio e loja

| Spec | Problema e abordagem | Aceite | Depende de | Tier e rollback |
|---|---|---|---|---|
| **F2.1 · Ler categorias e produtos** (RF33) | Vínculo manual item a item é lento. Importar catálogo, categorias, itens, complementos e preços para leitura e sugerir o par por código e nome; a pessoa confirma | Nada é gravado no cardápio do EasyStok sem confirmação; item removido no iFood fica marcado | F1.5 | ALTO (migração); flag |
| **F2.2 · Disponibilidade** (RF20) | Item esgotado segue vendendo. Evento de mudança envia `PATCH /items/{id}` | Pausar no EasyStok pausa no iFood; item sem vínculo não gera erro; rajada vira um envio | F2.1, D12 | ALTO; flag |
| **F2.3 · Pausa e horário** (RF21, RF22) | `ForcarFechada` cria interrupção e voltar remove; expediente vira turnos | `reopenable=false` avisa e não insiste; dia sem turno pede confirmação | F1.1, D13 | ALTO; flag |
| **F3.1 · Preço em lote** (RF23) | Preço diverge entre canais. Preço próprio do iFood por item, envio em lote e conferência do `batchId` | Falha parcial aparece por item; preço do site não muda | F2.1, D11 | ALTO (migração); flag |
| **F3.2 · Cardápio completo** (RF24) | Só se D11=B. Exige modelar complementos no cardápio. Spec própria antes do código | Homologação do Catalog | F3.1 | ALTO |

Testes Red: `Vinculo_sugerido_exige_confirmacao`, `Rajada_de_disponibilidade_envia_uma_vez`, `Penalidade_nao_e_reaberta`, `Lote_com_falha_parcial_reporta_por_item`.

## 10.5 Fase 4: o que entrou no pedido de 16/12

`[NÃO CONFIRMADO]` em bloco: os contratos desta fase vêm de trechos achados por busca no domínio oficial em 16/12, sem abrir as páginas (o portal pede verificação anti-robô). Páginas a ler antes do código: `pt-BR/docs/guides/modules/review/details`, `pt-BR/docs/guides/modules/financial/api-reconciliation`, `api-settlement` e `en-US/docs/changelog`, em https://developer.ifood.com.br. Cada fatia começa pelo próprio spike.

| Spec | Problema e abordagem | Aceite | Depende de | Tier e rollback |
|---|---|---|---|---|
| **F4.1 · Avaliações** (RF34, RF35) | Ler `review/v2.0` uma vez por hora, mostrar nota, comentário e pedido, responder pela tela. Resposta de 10 a 300 caracteres, só em `NOT_REPLIED` | Resposta só sai por clique humano; avaliação fora da regra mostra o motivo | F1.13; homologação por chamado | ALTO (migração); flag |
| **F4.2 · Desempenho** (RF36) | Trazer os indicadores do módulo Analytics por dia e loja, ao lado dos números do EasyStok | Cada número diz a fonte e a hora; divergência com o EasyStok aparece | F1.13, N30 | ALTO (migração); flag |
| **F4.3 · Repasse e conciliação** (RF37, RF38) | Ler vendas, lançamentos e repasses do Financial v3 e casar por pedido. Só soma o que tem impacto no repasse. Repasse previsto vira recebível, recebido dá baixa | O valor "Pago no iFood" do caixa é o bruto que o cliente pagou, e a conciliação o compara com o repasse, que chega líquido de taxas, sem tratar a diferença como erro. Soma do título bate com o repasse; pedido sem lançamento e lançamento sem pedido viram pendência; nenhum pagamento é feito | F1.6, D18, D19; homologação própria | ALTO (dinheiro); flag |

Testes Red: `Resposta_curta_e_recusada_antes_do_envio`, `Indicador_tem_fonte_e_hora`, `Lancamento_sem_impacto_nao_soma`, `Repasse_repetido_nao_duplica_recebivel`.

### Cobertura do pedido

| Pedido do Felipe | Spec | Limite |
|---|---|---|
| Pedidos | F1.1 a F1.13 | |
| Produtos e categorias | F2.1, F2.2, F3.1, F3.2 | Escrita completa depende de D11 |
| Clientes | F1.4, F1.5 | Fora do cadastro (D10). Nome, telefone com localizador e endereço ficam no pedido. Não achei endpoint de lista de clientes |
| Dados bancários | F4.3 | Vendas e repasses. Conta bancária fica fora: não há rota entre as listadas em [fontes §6](fontes/api-ifood-catalogo-merchant.md) e o EasyStok não precisa guardá-la |
| Desempenho | F4.2 | Contrato a confirmar |
| Avaliações | F4.1 | |
| Promoções | Fora | Módulo de uso exclusivo de mercados. O desconto chega no pedido (F1.4). Se o iFood abrir para restaurante, nova spec |
| Insumos e embalagens | F1.5 | Sem API. A baixa já sai da ficha técnica do prato vinculado. Embalagem baixa se estiver na ficha |

## 10.6 Requisitos e dúvidas novos

| Id | Conteúdo | Spec |
|---|---|---|
| RF33 | Ler categorias, itens, complementos e preços do iFood para vínculo | F2.1 |
| RF34 | Listar avaliações com nota, comentário e pedido | F4.1 |
| RF35 | Responder avaliação por ação humana | F4.1 |
| RF36 | Mostrar indicadores de pedido e logística por loja e dia | F4.2 |
| RF37 | Ler vendas, lançamentos e repasses | F4.3 |
| RF38 | Conciliar repasse com pedido e apontar divergência | F4.3 |
| RNF20 | Dado pessoal do iFood com prazo de retenção e fora de log | F1.4 |
| UC54 | Dona lê e responde avaliação | F4.1 |
| UC55 | Dona compara desempenho do iFood com a casa | F4.2 |
| UC56 | Dona confere o repasse e trata a divergência | F4.3 |
| D19 | Financeiro no mesmo app ou em app da categoria Finanças? ✅ App próprio: a lista de categorias não traz Financial em PDV; confirmar com o iFood | F4.3 |
| D20 | Por quanto tempo guardar documento e JSON bruto? **Decidido em 16/12: 1 ano**, depois apagar os dois e manter os valores | F1.4 |
| N28 | Caminho da contraproposta: `/alternative` ou `/alternatives/{alternativeId}` | F1.9 |
| N29 | Taxa de entrega é da loja ou do iFood quando `deliveredBy=IFOOD`; dois tokens do mesmo app convivem (API e Worker) | F1.2, F1.6 |
| N30 | Contrato do Analytics: caminho, corpo, filtros e atraso dos dados | F4.2 |
| N31 | Mudança tributária de 01/01/2027 citada na home do portal: quais campos muda | F1.4, F4.3 |

### Onde caem os demais ids

| Id | Destino |
|---|---|
| RF25, UC34 | Fora enquanto D12=A |
| RNF07 | Fora enquanto D04 for polling |
| RNF12, RNF13, RNF14 | F1.4 (JSON e dado pessoal), F1.5 (enum e fuso) |
| RNF17, UC31, UC32 | F3.1 e F3.2 |
| RNF18 | F0.1 |
| UC33 | F2.2 |
| UC41, UC42 | F2.3 |

Respostas `[NÃO CONFIRMADO]`, por trecho de busca no portal em 16/12: N01, API gratuita para CNPJ com CNAE de tecnologia (confirmar no cadastro). N07 e N27, agendado conta os 8 min de `preparationStartDateTime` e retirada exige `readyToPickup`.
