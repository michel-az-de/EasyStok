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

A fase 1 confirma por leitura a implementação de `OperacaoEventBroker` (suspeita: só em memória) e de
`PostgresOutboxSignaler` antes de a fase 2 depender deles.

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
  aplicativo", e a fila do aparelho é preservada.

## 5. Descida: feed

Tabela `sync_feed`: `seq` (bigint crescente por empresa), `empresa_id`, `loja_id`, `tipo`, `registro_id`,
`operacao` (`upsert` ou `remover`), `versao`, `criado_em`. Sem cópia do dado: o leitor monta o estado atual do
registro ao responder.

- **Captura central.** Um interceptador de SaveChanges grava a linha do feed para toda entidade marcada como
  sincronizada, na mesma transação. Nenhum caso de uso chama o feed à mão.
- **Leitura.** `GET /api/mobile/sync/feed?depois=N&limite=L` devolve as mudanças com `seq > N`, o estado atual
  de cada registro e o maior `seq` entregue. O aparelho só grava o cursor depois de aplicar o lote.
- **Ordem segura.** O leitor só entrega `seq` abaixo da transação mais antiga ainda aberta naquela empresa.
- **Eco.** O feed inclui as mudanças causadas pelo próprio aparelho.
- **Loja.** O feed é filtrado pela loja do aparelho (#2342).
- **RLS.** `sync_feed` nasce com `tenant_isolation`; a dedup global de comandos é a única leitura sob bypass
  (#2180, #3115).
- **Primeira carga.** Aparelho novo recebe um retrato (pedidos abertos e os entregues dos últimos 30 dias com
  saldo a receber, regra de hoje em `SyncReversePullService.cs:309-317`) e o `seq` a partir do qual seguir.
- **Retenção.** Linhas abaixo do menor cursor entre os aparelhos ativos, com mais de 30 dias, são compactadas.
  Aparelho com cursor abaixo do mínimo guardado refaz a primeira carga.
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
- O aparelho compara após cada lote aplicado com a fila vazia. Diferença recarrega o tipo e registra o caso.
- Cada chamada do aparelho informa versão do aplicativo, versão do pacote, tamanho da fila e cursor.
- O Console ganha a tela "Aparelhos": último contato, versão, fila, cursor e resultado da última conferência.
- O Worker roda a conferência do lado do servidor uma vez por dia e abre aviso interno quando houver diferença.

## 9. Testes

- **Convergência.** Simulador com dois aparelhos, Console e quedas de rede gera sequências aleatórias de
  comandos e exige que todos terminem iguais ao servidor. Semente registrada para reproduzir a falha.
- **Ordem do feed.** Duas transações simultâneas com `seq` confirmados fora de ordem: o leitor não pula nenhuma.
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
| F2 Feed de pedidos | `sync_feed`, captura central, leitor com ordem segura, aparelho lendo os dois caminhos e comparando | Sete dias sem diferença entre feed e pull atual |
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
