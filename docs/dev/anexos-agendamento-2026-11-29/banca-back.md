# Banca do back-end do agendamento (29/11/2026)

Base: origin/master e2378bef9. Revisor sem o contexto da sessão autora. Leitura dos arquivos citados e dos testes `NegAgendamento*.cs`. Rodada nova de testes nesta banca (Testcontainers, filtro `FullyQualifiedName~NegAgendamento&FullyQualifiedName!~N43`): aplicação 11 testes, 4 falhas; Postgres 47 testes, 15 falhas. Mesmos casos e mesmos motivos da rodada original (o N-43 fica fora do filtro e soma a 16ª).

## Placar

| Veredito | Quantos | Ids |
|---|---|---|
| CONFIRMADO | 7 | B-01, B-03, B-05x, B-06, B-07, B-08, B-09 |
| REBAIXADO | 3 | B-02, B-04, B-05 |
| REFUTADO / ELEVADO / DUPLICADO / INCONCLUSIVO | 0 / 0 / 0 / 0 | |

Severidade final: P0 0, P1 0, P2 1 (B-01), P3 9 (os demais). B-05x é o extra de `bloqueio_entrega` sem RLS.

## Vereditos

| Id | Veredito | Sev. final | Prova | Motivo |
|---|---|---|---|---|
| B-01 | CONFIRMADO | P2 | teste N-37 | `OrderLinker.cs:248` manda pedido nascido no aparelho para `EnsureStatusSyncAsync`, que grava `cancelado` por `ExecuteUpdate` (`:415-424`) sem `EfeitosCancelamentoPedido`; `TrocarJanelaPedidoUseCase.cs:59-105` não filtra origem, então o pedido mobile ganha vaga pelo Console. Caminho real no teste (dispatcher, `OrderLinker` e use case reais). Vaga presa sem saída pelo produto, contorno só aumentando a capacidade |
| B-02 | REBAIXADO | P3 | teste N-34 (2) | Reproduz (`Pedido.cs:254-276` só muda por `ConfirmarEncomendaPeloClienteUseCase`), mas nada no produto promete zerar: `ConfirmarEncomendaPeloClienteUseCase.cs:9-10` fala da encomenda, não da data, e reagendar costuma ser a pedido do próprio cliente. Efeito é aviso da vigia que falta (`VigiarOperacaoUseCase.cs:121-125`), com "Desfazer" manual |
| B-03 | CONFIRMADO | P3 | testes N-32, N-33 | `QuitacaoPedido.cs:39` e `:157` avaliam `TemSinal(AgendadoParaEm atual, CriadoEm)`. N-33 contraria a decisão #2578 escrita em `QuitacaoPedido.cs:148-151` (sem nada pago volta a aguardar). N-32 tem sintoma diferente do relatado: o registro é recusado com "ainda não foi confirmado/aprovado" (`RegistrarPagamentoPedidoUseCase.cs:110`), mensagem enganosa. Contorno: status à mão |
| B-04 | REBAIXADO | P3 | testes N-40 (2) | Reproduz (`LembretesPedidoAgendadoTick.cs:68-82` lê `mobile_orders.ScheduledDeliveryAt`), mas os três avisos são in-app da equipe (`NotificacoesGlobaisSeed.cs:539-545`, `RemetentePorTipoEvento.cs:60`), não do cliente, e véspera e início seguem pelo Pedido do ERP (`AvaliarLembretesUseCase.cs:70-87`) |
| B-05 | REBAIXADO | P3 | teste N-44 (5) e N-45 | Falta de policy real: `RlsTabelasFilhasBabaRo.cs:14-31` cobre `janela_entrega` e não `vaga_ocupada`; nenhuma outra migration ou script cria policy; a guarda `CoberturaRlsTests.cs:35` só enxerga tabela com coluna de empresa, por isso não pega. Sem caminho de vazamento: ver seção B-05 |
| B-05x (`bloqueio_entrega`) | CONFIRMADO | P3 | teste N-44 política | Mesmo buraco: fora de `RlsTabelasFilhasBabaRo.cs:14-31`; `AddStorefront.cs:569-574` diz que fica protegida por Global Query Filter, que não existe (`BloqueioEntregaConfiguration.cs` sem `HasQueryFilter`). Uso confere a loja antes: `CadastroEntregaUseCases.cs:238-278` |
| B-06 | CONFIRMADO | P3 | teste N-42 | `AlterarAgendamentoPedidoUseCase.cs:60-61` formata `cmd.AgendadoParaEm` (UTC) sem `HorarioBrasil.ConverterParaBrasilia`; o outro caminho já grava a faixa em Brasília (`TrocarJanelaPedidoUseCase.cs:90`) |
| B-07 | CONFIRMADO | P3 | testes N-41 (2) | `AvaliarLembretesUseCase.cs:77` usa só a data no marco (`vespera:yyyyMMdd`) e `:92` pula referência existente, contra o comentário de `:181`. N-41 grava a data direto no banco, mas é a mesma escrita de `AlterarAgendamentoPedidoUseCase.cs:55` |
| B-08 | CONFIRMADO | P3 | teste N-39 | `OrderLinker.cs:141` leva a agenda só na criação. Alcance baixo: o PWA só escreve `scheduledDeliveryAt` ao criar pedido novo (`app-nucleo.js:13961`, id novo); só um APK ou cliente do contrato chega aqui |
| B-09 | CONFIRMADO | P3 | só leitura | Ver seção B-09. Real por leitura: o `catch` de `ConfirmarAlteracaoComandaUseCase.cs:331-338` grava no mesmo contexto o `Pedido` ainda `Modified` |

## B-05: alcance medido

- Policy: busca em todo o repo (migrations, `scripts/`, `docs/`) não acha `CREATE POLICY` para `vaga_ocupada` nem `bloqueio_entrega`. `AddStorefront.cs:569-574` deixou as duas de fora de propósito, "protegidas via Global Query Filter EF + FK"; a premissa é falsa: nenhuma das duas tem `HasQueryFilter`, e `VagaOcupadaRepository.cs:32,37,81,122,167,179` usa `IgnoreQueryFilters`.
- Papel de produção: sujeito a RLS. `docs/dev/incidentes/2026-05-22-rls-prod-role-status.md:10,112-119` mede `easystok_user` sem SUPERUSER e sem BYPASSRLS, dono das tabelas com FORCE; `scripts/deploy/producao/compose.yaml:7-9` mantém NOBYPASSRLS. Ou seja, se houvesse policy, valeria em produção; hoje não há o que valer.
- Quem lê ou grava `vaga_ocupada`: só `VagaOcupadaRepository`, chamado por checkout, troca e alteração de agenda, cancelamento (`EfeitosCancelamentoPedido`, `LiberarVagaOnPedidoCanceladoHandler`), listagens de janelas e de pedidos do cliente, agenda de entregas, comanda e o job de abandonados. Todos chegam com `pedidoId` já carregado por repositório com filtro de empresa (ex.: `TrocarJanelaPedidoUseCase.cs:61-63`, `AlterarAgendamentoPedidoUseCase.cs:44-45`) ou com `janelaId` lido de `janela_entrega`, que tem RLS e devolve 0 linhas de outro tenant (N-45). `OcuparAsync` lê a capacidade da janela sob RLS (`VagaOcupadaRepository.cs:80-87`) e falha com janela de outra empresa.
- Quem lê ou grava `bloqueio_entrega`: `CadastroBloqueiosEntregaUseCase` resolve a loja do tenant e confere `StorefrontId` (`CadastroEntregaUseCases.cs:238,277-278`); a listagem de janelas filtra por storefront.
- Conclusão: buraco real na segunda camada (ADR-0010 promete RLS em toda tabela tenant-aware, `docs/adr/0010-rls-postgres-defesa-em-profundidade.md:8`), sem exploração pela API achada. Dado exposto seria `PedidoId`, janela e data, sem dado pessoal. P3, não P2. Correção barata: incluir as duas em uma migration no molde de `RlsTabelasFilhasBabaRo` (pai `pedidos` ou `storefront`) e estender a guarda de cobertura às filhas.

## B-09: leitura

- Bug real. `TrocarJanelaPedidoUseCase.cs:78-80` grava a liberação da vaga antiga e `:82` (via `VagaOcupadaRepository.cs:103-104`) grava a vaga nova com `SaveChanges` dentro da transação; essas entidades ficam `Unchanged` no ChangeTracker. Em seguida `:83-87` muda `AgendadoParaEm` do `Pedido` só em memória. Uma falha em `:91-93` (aviso) ou `:100-101` faz o rollback (`EasyStockDbContext.cs:449-455`, `await using tx`), que não limpa o tracker; `DescartarAlteracoesPendentes` (`:359`) não é chamado. O `catch` da comanda abre outra transação no mesmo escopo e chama `CommitAsync` (`EasyStockDbContext.cs:369-373`, `SaveChanges` puro): grava o `Pedido` com a data nova, enquanto a vaga antiga continua ativa no banco (o rollback a restaurou e o tracker acha que ela já está salva). Resultado: viola I1, e a equipe lê "a data não pôde ser aplicada".
- Só o caminho da comanda sofre: no Console a requisição termina e o contexto morre. Gatilho exige falha transitória no meio da troca. Contorno: trocar a janela na Ficha. P3.
- Por que o N-43 trava (leitura, sem depurar): não é o produto. Os locks da troca são de transação (`pg_advisory_xact_lock` em `VagaOcupadaRepository.cs:76-78`, `TravarAsync` FOR UPDATE) e saem no rollback, e o segundo commit é `SaveChanges` puro. O que o N-43 faz de diferente dos outros testes de troca é `AvisarCliente: true` com o `IEventoNotificacaoRepository` trocado por um substituto que devolve `Task.FromException` (`NegAgendamentoPostgresTests.cs:700-705`). Esse caminho real passa por `AvisoStatusPedidoCliente.EnfileirarAsync`, que chama `tenantContext.SetCurrentTenant` e outras portas no meio da transação aberta, nunca exercitado por outro teste. Hipótese mais provável: espera dentro do harness ou de uma dessas portas, não no banco. Não verificado; o próximo passo segue o do resultado (`--blame-hang-dump-type full` ou `pg_stat_activity` durante a trava). Para provar o B-09 sem o aviso, basta injetar a falha em `pedidos.UpdateAsync` ou no `CommitAsync` final.

## Destino das 20 falhas

| Teste | Projeto | Destino |
|---|---|---|
| N-08 alterar | App | M-03 (melhoria, nenhum documento promete teto de data) |
| N-32 | App | B-03 (sintoma: recusa com mensagem enganosa) |
| N-33 | App | B-03 |
| N-42 | App | B-06 |
| N-08 criar | PG | M-03 |
| N-25 | PG | M-06 (melhoria, nenhuma regra escrita isenta pedido `pronto` do prazo) |
| N-34 agendamento | PG | B-02 |
| N-34 janela | PG | B-02 |
| N-37 | PG | B-01 |
| N-39 outra data | PG | B-08 |
| N-40 data antiga | PG | B-04 |
| N-40 data nova | PG | B-04 |
| N-41 volta para A | PG | B-07 |
| N-41 troca de hora | PG | B-07 |
| N-43 | PG | B-09 (trava do harness, não falha medida) |
| N-44 ler | PG | B-05 |
| N-44 alterar | PG | B-05 |
| N-44 inserir | PG | B-05 |
| N-44 política `vaga_ocupada` | PG | B-05 |
| N-44 política `bloqueio_entrega` | PG | B-05x |

Nenhuma falha ficou sem destino; nenhuma vem de montagem errada, fora a trava do N-43.

## Duplicados e relações com a banca do front

- Nenhum duplicado estrito.
- M-03 (N-08, sem teto de data) é a mesma classe de F-06, F-07 e F-15 (ano de 5 dígitos sem validação): um teto no servidor fecha as quatro.
- B-09 e F-03 tocam o mesmo fluxo da comanda (`ConfirmarAlteracaoComandaUseCase`), com causas diferentes: F-03 é código de erro sem mapa, B-09 é tracker sujo depois da falha.
- B-08 e F-18 (refutado) vivem em `OrderLinker.cs:141`; F-18 trata da agenda vencida (#3328), B-08 da agenda mudada depois da criação.
- B-06 não é F-02: F-02 é o Web enviando a hora no fuso do aparelho; B-06 é o servidor escrevendo o texto em UTC.

## N-28 (B-10)

- Veredito: CONFIRMADO o comportamento, REBAIXADO o impacto. Não é bug de contrato: a rota existe para "alterar ou remover" (`EasyStock.Api/Controllers/PedidosController.cs:148`) e `null` remove de propósito (`AlterarAgendamentoPedidoUseCase.cs:60-62` grava o evento "Agendamento removido (pedido imediato)"). O defeito é só que `{}` e campo com nome errado (`agendadoPara`) chegam iguais a `null` explícito, porque o DTO não exige a presença do campo.
- Severidade: P3 (melhoria M-01). Nenhum cliente real dispara o gatilho; o efeito fica no histórico do pedido e o contorno é reagendar. A data anterior só sobrevive no log (`:79-80`), não no evento.
- Onde: `EasyStock.Application/UseCases/AlterarAgendamentoPedido/AlterarAgendamentoPedidoUseCase.cs:11` (`DateTime? AgendadoParaEm` sem exigência), `:37` e `:55` (ausente vira `null` e sobrescreve); `EasyStock.Api/Controllers/PedidosController.cs:151` (`[FromBody]` aceita corpo sem o campo).
- Decisão que torne intencional: não achei ADR, CHANGELOG nem teste que fixe `{}` como remover. `AlterarAgendamentoPedidoUseCaseTests.cs` sempre monta o command com o campo; o openapi (`docs/api/openapi.json:35606`) não lista `agendadoParaEm` em `required`.
- Clientes: só o Web chama a rota (`EasyStock.Web/Services/PedidosService.cs:93-96`), sempre com `agendadoParaEm` nomeado; o `ApiClient` (`EasyStock.Web/Services/ApiClient.cs:10-14`) não usa `WhenWritingNull`, então o remover manda `null` explícito e continua funcionando com o conserto. Console e PWA não chamam `/agendamento` (reagendam por `/janela`). Expostos: integração, script ou Swagger com corpo mal formado. F-07 é outra porta para o mesmo efeito: o Web converte data inválida em `null` (`EasyStock.Web/Controllers/PedidosController.cs:242-251`) e manda remover com o campo presente, então o conserto abaixo NÃO fecha F-07; ele pede `ModelState.IsValid` na action do Web.
- Conserto sugerido: marcar `[property: JsonRequired]` em `AgendadoParaEm` (exige a chave, aceita `null`), o que faz o `[ApiController]` responder 400 para `{}` e `agendadoPara`, preservando a agenda; regenerar o openapi. Teste: N-28 vira verde e um caso com `{"agendadoParaEm": null}` segue removendo.
