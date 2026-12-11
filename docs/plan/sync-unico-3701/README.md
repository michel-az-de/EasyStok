# Sincronismo único do APK (#3701)

Especificação da decisão registrada na ADR-0073. Fonte: levantamento de 10/12/2026 sobre o master `028d68d4`,
produção medida no mesmo dia e banca do plano (comentário na #3701).

## 1. Objetivo

O aparelho e o sistema mostram os mesmos dados, com o aparelho trabalhando offline. Um modelo, uma fila de
subida, um feed de descida, e uma conferência que mede a igualdade o tempo todo.

## 2. O que existe e será reaproveitado

| Peça | Onde | Uso no alvo |
|---|---|---|
| Fila de mutações do aparelho e dedup por `MutationId` | `sync.js`; `SyncController.cs:108-131` | Mantida. Passa a carregar comandos |
| Outbox na mesma transação | `EasyStock.Domain/Integration/OutboxEventoIntegracao.cs`; `IPublicadorEventoIntegracao` | Padrão de gravação atômica do feed |
| Evento de status do pedido | `EasyStock.Application/Events/Pedidos/PedidoMudouStatusEvent.cs` | Fonte de mudança de status para o feed |
| Interceptadores de SaveChanges | `EntityChangeInterceptor`, `AuditTimestampsInterceptor` | Ponto central de captura do feed |
| Sinalizador do outbox | `PostgresOutboxSignaler` | Acordar leitores do feed |
| SSE da operação | `OperacaoEventBroker.NotifyMutationsAppliedAsync` | Só acorda o pull; nunca substitui o feed |
| Liberação e reativação de vaga no cancelamento | `OrderLinker.cs:43,263,456-466` | Regra migra para o comando `pedido.cancelar` |

Conferido na revisão da PR #3705: `OperacaoEventBroker` é só em memória (`ConcurrentDictionary`), então serve
apenas para acordar o pull; `PostgresOutboxSignaler` usa LISTEN/NOTIFY no canal `notif_outbox`.

## 3. Modelo

- A única verdade é o ERP: `Pedido`, `VagaOcupada`, cliente, produto, lote, caixa, estoque.
- O aparelho guarda uma cópia local e uma fila de comandos pendentes.
- `mobile_*` vira legado e é removido na fase 5.

## 4. Subida: comandos

Cada comando tem `id` (UUID, chave de idempotência), `tipo`, `alvo` (id do registro), `dados` e `versaoBase`
(a última versão do registro que o aparelho viu).

Comandos de pedido:

| Comando | Dados | Regra no servidor |
|---|---|---|
| `pedido.criar` | itens, cliente, canal, `agendadoDia`, `agendadoHora`, `janelaId` opcional | `CriarPedidoUseCase`; ocupa vaga se a hora cair em janela |
| `pedido.reagendar` | `agendadoDia`, `agendadoHora` ou `null` para remover | Mesmo caso de uso do Console; troca a vaga |
| `pedido.mudarStatus` | status novo | Caso de uso de status; grava evento no histórico |
| `pedido.cancelar` | motivo | Libera a vaga |
| `pedido.registrarPagamento` | método, valor | Casos de uso de pagamento; respeita caixa fechado |

Regras:

- O servidor aplica cada comando em uma transação: dedup, regra, gravação, linha no feed.
- Comando já visto devolve o resultado gravado da primeira vez.
- Comando recusado (regra de negócio, caixa fechado, loja errada) volta com código e motivo e vira pendência
  visível no aparelho. Nunca fica só no armazenamento local.
- Estoque sobe como movimento, nunca como saldo (ADR-0060 D1).
- Toda chamada leva a versão de protocolo. Versão abaixo da mínima recebe `426` com a mensagem "atualize o
  aplicativo", e a fila do aparelho é preservada. O aplicativo antigo trata qualquer resposta fora de 2xx como
  nova tentativa e abre chamado automático após 5 falhas (`sync.js:1053-1063`); o servidor de chamados agrupa o
  426 por aparelho para não gerar um chamado por tentativa.
- **Agenda já vencida.** `pedido.criar` ou `pedido.reagendar` que chega com data passada é aceito, mantém a data
  e recebe a marca "agenda vencida". O servidor deixa de apagar a data (`OrderLinker.cs:145-146` hoje apaga).

## 5. Descida: feed

Tabela `sync_feed`: `seq` (bigint crescente por empresa), `empresa_id`, `loja_id`, `tipo`, `registro_id`,
`operacao` (`upsert` ou `remover`), `versao`, `criado_em`. Sem cópia do dado: o leitor monta o estado atual do
registro ao responder.

- **Captura central.** Um interceptador de SaveChanges grava a linha do feed para toda entidade marcada como
  sincronizada, na mesma transação. Nenhum caso de uso chama o feed à mão.
- **Escrita fora do interceptador é proibida** em entidade sincronizada: `ExecuteUpdate`, `ExecuteDelete` e SQL
  cru. Um teste procura essas chamadas e falha. As que existem hoje (`LoteRepository.cs:109,120`,
  `CaixaRepository.cs:120`) são convertidas na fase em que o tipo entra no feed. Migração de dado em tabela
  sincronizada grava a linha do feed no mesmo script.
- **Numeração.** `seq` vem de uma linha contadora por empresa. A linha do feed é gravada sem número durante a
  transação; o número é tirado no último passo antes do commit, quando a transação já travou tudo o que ia
  travar. Assim a trava do contador nunca é segurada enquanto outro registro é disputado (sem deadlock com
  caso de uso de vários SaveChanges) nem durante chamada externa. A ordem de confirmação é a ordem dos números,
  então não existe número confirmado fora de ordem. O custo é gravação serializada por
  empresa, aceitável no volume da loja. Alternativa descartada: sequência global com filtro por transação mais
  antiga aberta (`xid8` e `pg_snapshot_xmin`), em que qualquer transação longa no banco congela o feed de todos.
- **Leitura.** `GET /api/mobile/sync/feed?depois=N&limite=L` devolve as mudanças com `seq > N`, o estado atual
  de cada registro e o maior `seq` entregue. O aparelho só grava o cursor depois de aplicar o lote.
- **Eco.** O feed inclui as mudanças causadas pelo próprio aparelho.
- **Loja.** O feed é filtrado pela loja do aparelho (#2342). Registro sem loja desce para todos os aparelhos da
  empresa, como hoje (`SyncController.cs:507`).
- **Troca de loja.** Gera duas linhas: `remover` com a loja antiga e `upsert` com a nova. O aparelho da loja
  antiga recebe a remoção.
- **Cancelado.** Desce como `upsert` com o status cancelado, como hoje; o operador vê o cancelamento. Só fica
  fora da primeira carga.
- **Entregue que envelhece.** Passar dos 30 dias não é uma escrita e não gera linha. O aparelho aplica a mesma
  janela localmente, com a data de referência que o servidor devolve em cada leitura.
- **Conferência.** Aparelho e servidor calculam o resumo sobre o mesmo conjunto: registros não cancelados,
  dentro da janela pela data de referência do servidor.
- **RLS.** `sync_feed` nasce com `tenant_isolation`; a dedup global de comandos é a única leitura sob bypass
  (#2180, #3115).
- **Primeira carga.** Aparelho novo recebe um retrato e o `seq` a partir do qual seguir, lidos no mesmo
  snapshot (REPEATABLE READ). O retrato segue a regra de hoje (`SyncReversePullService.cs:309-317`): sem
  cancelados; entregue só se estiver dentro dos últimos 30 dias ou tiver saldo a receber, de qualquer idade.
- **Retenção.** Linhas com mais de 30 dias e abaixo do menor cursor entre os aparelhos ativos são apagadas.
  Ativo é o aparelho pareado com contato nos últimos 30 dias. Aparelho com cursor abaixo do mínimo guardado
  refaz a primeira carga.
- **Histórico legado.** `LegacySnapshotImportService` passa a gravar pelos casos de uso do ERP e, por isso, sai
  no feed como qualquer escrita.

## 6. Offline e agenda

- O aparelho guarda janelas e ocupação da última sincronização e permite agendar sem rede.
- A data sobe como dia e hora da loja. O servidor converte com `HorarioBrasil`. O fuso do aparelho não entra.
- Hora dentro de janela ocupa vaga. Hora fora de janela é aceita e marcada "fora de janela".
- Janela que lotou enquanto o aparelho estava offline: o pedido entra, com a marca "janela lotada, confirmar com
  o cliente", visível no aparelho e no Console.
- A Agenda do Console passa a listar por data do pedido, com vaga, fora de janela ou em janela lotada.
- O aparelho passa a conhecer todos os status do ERP; status sem coluna própria aparece em "outros", nunca some.

## 7. Conflito

Último a chegar por campo, com histórico. O comando carrega `versaoBase`. Se a versão do servidor for maior e o
mesmo campo tiver mudado, o comando é aplicado e o valor anterior fica em `pedido_eventos` com as duas origens.

## 8. Conferência e painel

- `GET /api/mobile/sync/resumo` devolve, por tipo, contagem e resumo (hash) dos registros visíveis ao aparelho.
  Na fase 1 a conferência compara o conjunto de ids por tipo (SHA-256 dos ids em ordem ordinal, um por linha); a
  comparação de conteúdo entra com o feed numerado da fase 2. A resposta traz `inicioDaJanela` (UTC) dos pedidos, e o
  `POST conferencia` pode devolvê-lo para os dois lados contarem sobre o mesmo corte; ele vai em UTC com `Z` ou com
  offset, o servidor só aceita desvio de até 1 dia da janela padrão (a janela conferida tem de 29 a 31 dias) e a janela
  usada fica gravada com o resultado.
- O aparelho compara após cada lote aplicado com a fila vazia. Diferença recarrega o tipo e registra o caso.
- Cada chamada do aparelho informa versão do aplicativo, versão do pacote, tamanho da fila e cursor.
- O Console ganha a tela "Aparelhos": último contato, versão, fila, cursor e resultado da última conferência.
- O Worker roda a conferência do lado do servidor uma vez por dia e abre aviso interno quando houver diferença.

## 9. Testes

- **Convergência.** Simulador com dois aparelhos, Console e quedas de rede gera sequências aleatórias de
  comandos e exige que todos terminem iguais ao servidor. Semente registrada para reproduzir a falha.
- **Ordem do feed.** Gravações simultâneas na mesma empresa: os números saem na ordem de confirmação e o leitor
  não pula nenhuma (classe do #2477). Inclui o caso de uso com vários SaveChanges na mesma transação, cruzado
  com outro que disputa o mesmo pedido: nenhum deadlock.
- **Contrato.** Os mesmos arquivos de exemplo validam o JavaScript do aparelho e o .NET.
- **Idempotência.** Todo comando reenviado devolve o mesmo resultado, sem segundo efeito.
- **Captura.** Teste de arquitetura falha se uma entidade sincronizada for gravada sem linha no feed.
- **Aparelho real.** Cada fase só fecha com a tela "Aparelhos" mostrando o aparelho da loja na versão certa e a
  conferência igual.

## 10. Fases

Cada fase é uma issue-filha com PR própria. As fases 2 a 4 convivem com o caminho atual atrás de chave.

| Fase | Entrega | Critério de corte |
|---|---|---|
| F1 Medir | Tela "Aparelhos", conferência por tipo, leitura de `mobile_*` e `vaga_ocupada` pelo papel de leitura, inventário de todo caminho que grava `Pedido` (Console, cobrança, Pix, site, entregas, Worker, Mobile) | Divergência atual medida por número |
| F2 Feed de pedidos | `sync_feed`, captura central, numeração por empresa, aparelho lendo os dois caminhos e comparando | Sete dias sem diferença entre feed e pull atual |
| F3 Pedido por comando | Comandos da seção 4, vaga, data da loja, Agenda por data, status completos | Conferência de pedidos igual no aparelho da loja |
| F4 Demais tipos | Produto, cliente, caixa, fechamento, lote, estoque, janelas e vagas, pagamento, perfil de impressora (#3638) | Conferência igual em todos os tipos |
| F5 Remoção | Migrar `MobileSaleSyncService`, `SyncAutoLinker`, linkers (Order, Batch, CashEntry, Product) e `LegacySnapshotImportService`; remover pull reverso, espelho e chave | Nenhuma leitura de `mobile_*` no código |

## 11. Fora de escopo

- Visual do APK.
- Correção dos dados de produção de 10/12 (dois pedidos de teste do Pix, pedido `pronto` desde 05/12).
- Causa do atraso de envio de outubro e novembro (#3338): a fase 1 entrega a medição que a responde.

## 12. Pontos cegos na data desta especificação

- O espelho e as vagas não foram lidos em produção (papel de leitura sem acesso).
- Nenhuma tela do aparelho ou do Console foi vista.
- A versão instalada nos aparelhos da loja é desconhecida.
