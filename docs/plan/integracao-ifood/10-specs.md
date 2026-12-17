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
**Abordagem.** Implementar a tabela da I5.1 (`docs/plan/integracoes/01-plug-and-play.md`) com modo e saúde, mais `IdentificadorExterno`. Índice único global por provedor e identificador: um merchant nunca pertence a duas empresas. Merchant de outra empresa é detectado pela violação do índice, porque o RLS forçado esconde a linha alheia. Conectar confere o merchant em `GET /merchants` quando a F1.2 existir; antes disso a conexão fica sem teste e não entra no polling. Desconectar com pedido aberto vira `SomenteConsulta` até zerar. Não migrar os outros provedores.
**Aceite.**
- [ ] RLS ligado e forçado; `CoberturaRlsTests` verde
- [ ] Merchant de outra empresa é recusado sem dizer de quem é
- [ ] Conectar e desconectar geram auditoria; testar entra com a F1.2
**Testes (Red).** `Merchant_ja_vinculado_a_outra_empresa_e_recusado`, `Desconectar_com_pedido_aberto_vira_somente_consulta`.
**Leitura mínima.** `IntegracoesController.cs`, `CredencialIntegracao.cs`, `ModulosConvention.cs`, migração `AddDeckMensagens`.
**Depende de.** F0.2; fila de migração. **Tier.** ALTO (migração). **Rollback.** Tabela inerte.

### F1.2 · Cliente HTTP do iFood

**Problema.** Não há adaptador. **Cobre.** RF02; RNF06, RNF08, RNF10; UC03.
**Abordagem.** `EasyStock.Infra.Integrations/Marketplace/Ifood/`: options com `Ifood:ClientId`, `Ifood:ClientSecret`, `Ifood:BaseUrl`; token em `IMemoryCache` no molde do `EfiPixService` (401 renova e repete uma vez). Duas categorias em `IntegrationCategories`: leitura com retry e escrita sem retry automático. Portas pequenas por módulo, cada uma nascendo na fatia que a usa. Enum desconhecido não quebra a leitura.
**Aceite.**
- [ ] Segredo ausente desliga a integração com aviso, sem derrubar o host
- [ ] Segredo e token fora de log, span e exceção
- [ ] 4xx não repete, salvo 429
**Testes (Red).** `Token_e_reusado_ate_expirar`, `Resposta_401_renova_e_repete_uma_vez`, `Enum_desconhecido_nao_quebra`.
**Depende de.** F0.1, que responde N29. **Tier.** ALTO (composição dos hosts). **Rollback.** Sem segredo, fica desligado.

### F1.3 · Eventos: polling, gravação e ack

**Problema.** Sem polling a loja sai do ar no iFood. **Cobre.** RF03, RF27; RNF01, RNF03 a RNF05, RNF09, RNF11; UC10, UC26.
**Abordagem.** Job no Worker a cada 30 s com `PostgresAdvisoryLock` e chave em `LockKeys`. Ordem fixa: buscar, gravar em `ifood_eventos` (único por id do evento), dar ack, processar. Processar em escopo próprio por evento, com tenant fixado, por `createdAt`. Só a leitura das conexões usa bypass, pela allowlist. Merchant sem vínculo vai a uma tabela de plataforma sem corpo do pedido, isenta de RLS por desenho e declarada no teste, e gera alerta. Só lojas conectadas entram em `x-polling-merchants`.
**Aceite.**
- [ ] Falha ao gravar não dá ack; evento repetido recebe ack e não reprocessa
- [ ] Evento com erro não trava os demais e fica visível após o limite de tentativas
- [ ] Duas instâncias fazem um polling só; nunca abaixo de 30 s
**Testes (Red).** `Falha_ao_gravar_nao_da_ack`, `Evento_repetido_processa_uma_vez`, `Evento_de_uma_loja_nao_grava_em_outra`, `Evento_fora_de_ordem_e_reordenado`.
**Leitura mínima.** `CorridasLalamoveJob.cs`, `LacoDosJobsSoSaiNoDesligamentoTests.cs`, `RlsBypassAllowlistTests.cs`.
**Depende de.** F1.1, F1.2; fila de migração. **Tier.** ALTO (migração, RLS). **Rollback.** Flag do job; a casa volta ao Gestor de Pedidos.

### F1.4 · Modelo do pedido de canal

**Problema.** O pedido não guarda id externo, valores do canal, complementos nem quem entrega. **Cobre.** RF06, RF07; L01, L03, L05, L06, L22; A2.
**Abordagem.** Tabela 1:1 `pedido_canal` (não alargar `pedidos`): canal, id externo, `displayId`, teste, quem entrega, prazo e data do aceite, subsídio, taxas, troco, código de coleta, documento para nota, JSON bruto sem segmentação. Único por empresa, canal e id externo. Tabela filha `pedido_item_complementos`, com `EmpresaId` próprio: sem a coluna, `CoberturaRlsTests` não a vê. Tabela `pedido_canal_acoes` guarda cada tentativa de ação (F1.7). `PedidoItem` ganha marca de item de canal, que `EhProduto` reconhece. `ModalidadeDoPedido` ganha `ConsumoNoLocal`. Desconto do canal por método novo no domínio. Esta forma substitui "colunas no pedido" de D09 e D16.
**Aceite.**
- [ ] Item do iFood não mapeado aparece na comanda, no canhoto e na contagem de volumes
- [ ] Pedidos existentes não mudam de total nem de comanda
- [ ] RLS nas tabelas novas; documento e JSON bruto apagados depois de 1 ano por rotina com teste (D20)
**Testes (Red).** `Expurgo_apaga_documento_e_bruto_apos_um_ano_e_mantem_valores`, `Item_de_canal_sem_produto_sai_na_comanda`, `Pedido_externo_repetido_viola_indice`, `Desconto_do_canal_nao_passa_do_subtotal`.
**Depende de.** F0.1; fila de migração. **Tier.** ALTO (migração). **Rollback.** Tabelas aditivas, sem uso.

### F1.5 · Importar o pedido

**Problema.** Nenhum caminho atual cria pedido externo já pago, com complemento e sem duplicar (A4). **Cobre.** RF04, RF05, RF28; RNF02, RNF15; UC11, UC27; L07.
**Abordagem.** `ImportarPedidoIfoodUseCase`, com tradutor puro testado contra as fixtures. Nasce em `Aguardando`, `Canal = "ifood"`. Tabela `ifood_itens_mapeados`: id e código externo do item ou opção para `CardapioItemId` e variação; o relink #1619 acha o produto. 404 do detalhe repete por até 10 min. Publica evento de operação novo, para tocar o som: o atual só toca em `pedido.pago`.
**Aceite.**
- [ ] PLC repetido, ou dois eventos ao mesmo tempo, criam um pedido
- [ ] Item grátis entra; item não mapeado entra com alerta
- [ ] Soma diferente de `orderAmount` gera alerta e não perde o pedido
- [ ] Pedido na tela em menos de 60 s após o PLC
**Testes (Red).** `Plc_repetido_cria_um_pedido`, `Item_gratis_e_importado`, `Agendado_preenche_AgendadoParaEm`, `Soma_divergente_alerta`.
**Depende de.** F1.3, F1.4. **Tier.** ALTO (migração). **Rollback.** Flag.

### F1.6 · Dinheiro do iFood fora da gaveta

**Problema.** A1. **Cobre.** RF07, RF18; L17, L18.
**Abordagem.** Pago online vira `PedidoPagamento` com método novo `ifood`, `ConfirmadoPeloProvedor = true` e referência do pedido externo. A exclusão entra em `CaixaRepository.PagamentosQueContam`, o filtro comum ao total, à lista de movimentos e à soma por venda. O valor aparece em linha própria, "a receber do iFood", sem pedido cancelado. Até a F4.3, `FluxoCaixaQueries` vê o pedido como quitado e o repasse não entra na projeção: a tela avisa. Cobrado na entrega segue o método real. `CanalVenda` ganha `IFood`, no fim do enum.
**Aceite.**
- [ ] Fechamento com um pedido online do iFood não muda o esperado na gaveta
- [ ] Lista de movimentos e soma por venda também excluem o método; pedido cancelado sai da linha do iFood
- [ ] Pedido pago online não aparece com saldo a receber do cliente
- [ ] Pedido em dinheiro na entrega entra no caixa uma vez, com o troco na comanda
**Testes (Red).** `Pagamento_ifood_nao_soma_na_gaveta`, `Dinheiro_na_entrega_soma_uma_vez`.
**Leitura mínima.** `CaixaRepository.cs`, `FecharCaixaUseCase.cs`, `CaixaSaldoCalculator.cs`, `RegistrarPagamentoPedidoUseCase.cs`.
**Depende de.** F1.4. **Tier.** ALTO (dinheiro). **Rollback.** Revert antes do primeiro pedido real.

### F1.7 · Aceitar, recusar e avisar o iFood

**Problema.** O aceite tem 8 min e o outbox pode gastar esse tempo todo (A3). **Cobre.** RF08 a RF11, RF29; RNF19; UC12 a UC16, UC22.
**Abordagem.** Aceite, motivos, recusa e código de coleta: chamada direta no clique, com a tentativa gravada antes em `pedido_canal_acoes` (F1.4). Timeout é "indeterminado" e se resolve por CFM ou nova tentativa. Aceite automático tenta a cada ciclo do job. Preparo, pronto e despacho: handler de `pedido.mudou_status`, que carrega o pedido, ignora outros canais e ignora mudança de `Origem = "ifood"`. Despacho só com entrega própria. Preparo exige aceite.
**Aceite.**
- [ ] Dois cliques em aceitar geram um aceite
- [ ] Recusa só cancela no EasyStok quando chega o CAN
- [ ] Falha do iFood não trava o KDS; mudança vinda do iFood não volta para ele
**Testes (Red).** `Aceite_nao_passa_pelo_outbox`, `Mudanca_vinda_do_ifood_nao_ecoa`, `Entrega_do_ifood_nao_chama_dispatch`, `Preparo_sem_aceite_e_recusado`.
**Depende de.** F1.5. **Tier.** ALTO. **Rollback.** Flag; aceite pelo Gestor de Pedidos.

### F1.8 · Aplicar o que vem do iFood

**Problema.** Conclusão, coleta e cancelamento chegam de fora; o cancelamento atual barra pedido pago e cria "devolução a fazer". **Cobre.** RF12, RF13, RF17, RF30; UC17, UC18, UC21, UC23, UC52; L19.
**Abordagem.** CAN passa pelo `CancelarPedidoUseCase` atual, com um ator "sistema do canal" no comando: não exige nível e não cria devolução sobre pagamento `ifood`. Um comando paralelo perderia o que o atual faz: cobrança pendente, corrida, viagem, cupom, conta a receber, vaga, estoque e outbox. Não passar `Gerente` por fora: isso mentiria na auditoria. Transição que a máquina recusa é registrada e alertada, nunca forçada. CON antes de `Pronto` espera o operador.
**Aceite.**
- [ ] CAN de pedido pago cancela, devolve estoque uma vez, libera vaga e viagem e não cria devolução
- [ ] Cancelamento pela tela continua igual ao de hoje
- [ ] Pedido pago em dinheiro à loja mantém a devolução a fazer
- [ ] Aceite feito no Gestor de Pedidos aparece no EasyStok
**Testes (Red).** `Can_de_pedido_pago_nao_cria_devolucao`, `Can_repetido_devolve_estoque_uma_vez`, `Con_antes_de_pronto_nao_forca`.
**Depende de.** F1.6, F1.7. **Tier.** ALTO (dinheiro, estoque). **Rollback.** Flag.

### F1.9 · Disputa, item alterado e endereço

**Problema.** Disputa sem resposta até `expiresAt` executa a ação automática do iFood. **Cobre.** RF14, RF15, RF26; UC19, UC20, UC25; L20, L21.
**Abordagem.** Tabela `ifood_disputas` com prazo e desfecho. Aceitar, rejeitar ou propor, no clique, uma resposta por disputa. OPA recalcula itens e ajusta só a diferença do estoque já baixado. DAR atualiza o endereço e reimprime.
**Aceite.**
- [ ] Disputa mostra prazo e some ao chegar o HSS
- [ ] Segunda resposta (422) não vira erro na tela
- [ ] OPA depois de `Pronto` ajusta estoque uma vez
**Testes (Red).** `Disputa_respondida_duas_vezes_mantem_a_primeira`, `Opa_ajusta_so_a_diferenca`.
**Depende de.** F1.8; N08, N24, N25, N28. **Tier.** ALTO (migração). **Rollback.** Flag; responder no Portal.

### F1.10 · Telas

**Problema.** Sem tela, nada opera. **Cobre.** RF05, RF08, RF10, RF14, RF19, RF31; UC01, UC12, UC13, UC19, UC30, UC40, UC53.
**Abordagem.** Protótipo aprovado pelo Felipe antes do código. Cartão iFood em `AbaIntegracoesApi.jsx`; tela de vínculo entre itens; pedido com selo do canal, número do iFood, contagem do prazo e som; recusa com motivo; disputa com prazo; alerta de fila. Nada que funciona hoje muda de lugar.
**Aceite.**
- [ ] Uso completo em três larguras, no modo API, com master ao lado
- [ ] Contagem usa a hora do servidor
**Testes (Red).** `prova-ifood-pedidos.mjs`.
**Depende de.** F1.1, F1.5, F1.7, F1.9. Fatiar em três PRs: conexão e vínculo; aceite e recusa; disputa e fila. **Tier.** baixo com spec aprovada. **Rollback.** Revert.

### F1.11 · Comanda

**Problema.** A homologação cobra campos que a comanda não tem. **Cobre.** RF06, RF07, RF16; UC24; L22.
**Abordagem.** `ComandaDto` e `comanda.sbn` ganham bloco só para pedido de canal: número do iFood, complementos, observações, pagamento, bandeira, troco, cupom e quem paga, código de coleta, documento.
**Aceite.**
- [ ] Comanda de pedido comum fica idêntica à de hoje
- [ ] Documento do entregador sai sem CPF
**Testes (Red).** `Comanda_comum_nao_muda`, `Comanda_do_ifood_tem_complemento_e_coleta`.
**Depende de.** F1.5. **Tier.** baixo com spec aprovada. **Rollback.** Revert.

### F1.12 · Vigia e contingência

**Problema.** Polling parado tira a loja do ar sem ninguém saber. **Cobre.** RF19, RF30; RNF16; UC50, UC52.
**Abordagem.** Saúde da conexão gravada a cada ciclo. Alerta após 3 falhas seguidas, pela API, e não pelo Worker que falhou. Ao voltar, reconferir cada pedido aberto. Roteiro de contingência em `docs/operacao/`.
**Aceite.**
- [ ] Worker parado por 3 min gera alerta
- [ ] Retomada não duplica pedido nem aceite
**Testes (Red).** `Polling_parado_alerta`, `Retomada_nao_duplica`.
**Depende de.** F1.3, F1.8. **Tier.** ALTO. **Rollback.** Flag.

### F1.13 · Homologar e ligar a loja

**Problema.** Sem homologação o iFood não libera a loja real. **Cobre.** RF32; UC51.
**Abordagem.** Ensaiar as 5 etapas na loja de teste, homologar, criar as credenciais de produção, pedir permissão da loja, ligar a flag num horário de pouco movimento com o Gestor de Pedidos aberto.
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
| **F4.3 · Repasse e conciliação** (RF37, RF38) | Ler vendas, lançamentos e repasses do Financial v3 e casar por pedido. Só soma o que tem impacto no repasse. Repasse previsto vira recebível, recebido dá baixa | Soma do título bate com o repasse; pedido sem lançamento e lançamento sem pedido viram pendência; nenhum pagamento é feito | F1.6, D18, D19; homologação própria | ALTO (dinheiro); flag |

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
