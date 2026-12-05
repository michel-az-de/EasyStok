# Resultado da bateria negativa .NET do agendamento (2026-11-29)

Base: worktree `revisao-agendamento`, código de produto sem alteração. `DOTNET_CLI_UI_LANGUAGE=en`, `EASYSTOK_2184_TEST_POSTGRES` vazia, Postgres só por Testcontainers local. Filtro `FullyQualifiedName~NegAgendamento`. Vermelho com a asserção do comportamento correto significa bug reproduzido.

## Totais por projeto

| Projeto | Testes | Passaram | Falharam | Pulados |
|---|---|---|---|---|
| EasyStock.Application.Tests | 11 | 7 | 4 | 0 |
| EasyStock.Infra.Postgre.IntegrationTests | 48 | 32 | 16 | 0 |
| EasyStock.Api.IntegrationTests | PENDENTE | | | |

API: não compilada e não executada, porque o `resumo.txt` da outra execução ainda não tinha a linha FIM.

Das 16 falhas do Postgres, 15 são pelo motivo esperado e 1 (N-43) foi erro de montagem do teste nesta rodada (ver a seção N-43).

## Bugs

| Bug | Situação | Prova medida |
|---|---|---|
| B-01 (P2) | REPRODUZIDO | N-37: pedido cancelado pelo sync, `LiberadoEm` continua nulo |
| B-02 (P2) | REPRODUZIDO nos dois caminhos | N-34: `ConfirmadoPeloClienteEm` preenchido depois de reagendar, e a consulta do vigia vê confirmado |
| B-03 (P3) | REPRODUZIDO (2 cenários) | N-32: o registro do sinal é recusado ("o pedido ainda não foi confirmado/aprovado"), sintoma diferente do previsto. N-33: pedido fica `aguardando` com 0 pago |
| B-04 (P2) | REPRODUZIDO (2 sentidos) | N-40: sai o aviso de 1 h da data antiga e não sai nenhum para a data nova |
| B-05 (P2) | REPRODUZIDO | N-44 pela conexão RLS do tenant B: lê 1 vaga de A, altera 1 e insere sem erro. `vaga_ocupada` com 0 políticas e `rls=false`. Controle N-45: `pedidos` e `janela_entrega` devolvem 0 linhas |
| B-06 (P3) | REPRODUZIDO | N-42: evento diz 17:00 para a escolha de 14:00 |
| B-07 (P3) | REPRODUZIDO (2 cenários) | N-41: lembrete não renasce em A; texto continua 14:00 depois da troca para 18:00 |
| B-08 (P3) | REPRODUZIDO | N-39: espelho mobile vai para S2 e o Pedido do ERP fica em S1 |
| B-09 (P3) | ver seção N-43 | |

Achado novo: `bloqueio_entrega` também está com 0 políticas e `rls=false` (N-44, teoria por tabela).
Melhorias confirmadas por teste vermelho: M-03 (N-08, criar e alterar aceitam 2099) e M-06 (N-25, pedido `pronto` barrado pelo prazo de preparo). M-01 depende da API (pendente).

## Casos

| Caso | Projeto | Esperado | Obtido | Resultado |
|---|---|---|---|---|
| N-01 | App | agora no fim da janela: `JaPassou` | conforme | passou |
| N-02 | App | borda do prazo: `Atende`, depois `AbaixoDoPrazo` | conforme | passou |
| N-03 | App | avalia pelo dia de São Paulo | conforme | passou |
| N-04 | App | sinal falso em D+1 23:59, verdadeiro em D+2 00:00 | conforme | passou |
| N-05 (2) | PG | criar no passado ou agora: recusa, nada gravado | conforme | passou |
| N-06 (2) | App | alterar para o passado: recusa, data intacta | conforme | passou |
| N-07 | App | data sem fuso vale UTC (contrato atual) | conforme | passou |
| N-08 alterar | App | 2099 recusado | nenhuma exceção | falhou |
| N-08 criar | PG | 2099 recusado | nenhuma exceção | falhou |
| N-09 (3) | PG | D-1 e D+15 recusados, D+14 aceito | conforme | passou |
| N-10 (2) | PG | janela encerrada ou abaixo do prazo: indisponível | conforme | passou |
| N-11 (3) | PG | dia errado, bloqueada, inativa: indisponível | conforme | passou |
| N-12 | | checkout com data inválida | não implementado | não medido |
| N-13 (2) | PG | fim antes do início e 61 dias: erro | conforme | passou |
| N-14 e N-30 | PG | lotada preserva o perdedor; reenvio não duplica | conforme | passou |
| N-15 | | checkout em janela lotada | não implementado | não medido |
| N-16 | PG | 20 paralelos, capacidade 1: 1 sucesso, 19 recusas | conforme | passou |
| N-17 | PG | última vaga: só 1 ocupa | conforme (usa `OcuparAsync`, não o checkout inteiro) | passou |
| N-18 | PG | troca cruzada: ambos recusados, sem deadlock (5 rodadas) | conforme | passou |
| N-19 | PG | mesmo pedido, 2 trocas: 1 vaga e agenda coerente (5 rodadas) | conforme | passou |
| N-20 | PG | com vaga, `/agendamento` recusa em paralelo (5 rodadas) | conforme | passou |
| N-21 (2) | PG | sem vaga, duas ordens: agenda igual à vaga (8 rodadas cada) | conforme | passou |
| N-22 | PG | cancelar contra trocar: cancelado sem vaga (12 rodadas) | nenhuma violação observada | passou |
| N-23 | | job de abandonados contra pagamento | não implementado | não medido |
| N-24 (2) | PG | entregue e cancelado recusam nos dois caminhos | conforme | passou |
| N-25 | PG | `pronto` troca dentro do prazo | "Janela indisponível" | falhou |
| N-31 (2) | PG | pago reagenda sem mudar total, pago, status e cobranças | conforme | passou |
| N-32 | App | sinal pago leva à fila | registro recusado | falhou |
| N-33 | App | remover sinal volta a aguardar pagamento | continua `aguardando` | falhou |
| N-34 (2) | PG | reagendar zera a confirmação | confirmação mantida | falhou |
| N-35 | PG | cancelar libera uma vez | conforme (só o cancelamento; recusar, abandono e cobrança vencida não medidos) | passou |
| N-36 | PG | entrega libera; desfazer não estoura a capacidade | capacidade não estourou | passou |
| N-37 | PG | cancelamento pelo celular libera a vaga | `LiberadoEm` nulo | falhou |
| N-38 | PG | agenda passada reenviada: 1 pedido sem agenda | conforme | passou |
| N-39 sem campo | PG | reenvio sem o campo preserva | conforme | passou |
| N-39 outra data | PG | outra data atualiza o ERP | ERP ficou na data antiga | falhou |
| N-40 data antiga | PG | nada na data antiga | aviso de 1 h emitido | falhou |
| N-40 data nova | PG | aviso na data nova | nenhum evento | falhou |
| N-41 volta para A | PG | lembrete renasce | nenhum aberto | falhou |
| N-41 troca de hora | PG | texto com 18:00 | texto com 14:00 | falhou |
| N-42 | App | histórico com 14:00 | 17:00 | falhou |
| N-43 | PG | só o aviso à equipe é gravado | ver seção N-43 | ver seção N-43 |
| N-44 ler | PG | 0 linhas | 1 linha | falhou |
| N-44 alterar | PG | 0 afetadas | 1 afetada | falhou |
| N-44 inserir | PG | insert negado | insert aceito | falhou |
| N-44 política `pedidos` e `janela_entrega` (2) | PG | tem política | tem | passou |
| N-44 política `vaga_ocupada` | PG | tem política | 0, `rls=false` | falhou |
| N-44 política `bloqueio_entrega` | PG | tem política | 0, `rls=false` | falhou |
| N-45 | PG | tenant B não lê pedido nem janela de A | 0 linhas, controle positivo 1 | passou |
| N-26 a N-29 e N-46 | API | status inválido, payload inválido e outro tenant | não executado | pendente |
| N-37 a N-39 pela API | API | mesmos casos por HTTP sob RLS | não executado (já medidos no projeto PG com dispatcher e `OrderLinker` reais) | pendente |

## N-43 / B-09

Situação: INCONCLUSIVO. B-09 não foi reproduzido nem refutado.

| Rodada | Forma do teste | Resultado |
|---|---|---|
| 1 | `TrocarDataAsync` da comanda por reflexão | montagem: faltava `IRotaClient` |
| 2 | idem | montagem: faltava `IMercadoPagoClient` |
| 3 | idem, portas registradas | 3 min sem atividade, abortado por `--blame-hang-timeout` |
| 4 | mecanismo: troca com falha injetada e, no mesmo contexto, nova transação com `CommitAsync`, como no catch da comanda | 90 s sem atividade, abortado |

A causa da trava não foi diagnosticada: pode ser do teste ou do produto. Hipótese não verificada: o segundo commit fica preso. Próximo passo: rodar só o N-43 com dump (`--blame-hang-dump-type full`) ou olhar `pg_stat_activity` durante a trava.

Atenção: o N-43 que ficou no arquivo trava a rodada. Para rodar o restante use `--filter "FullyQualifiedName~NegAgendamento&FullyQualifiedName!~N43"`.

## Ajustes de montagem

Foram removidos 4 `using` sobrando (IDE0005) no teste de aplicação e acrescentados no provider de teste do Postgres substitutos de `ICepLookupClient`, `IGeocodingClient`, `IRotaClient` e `IMercadoPagoClient`. Fora o N-43, nenhum teste mudou depois de rodar. O N-43 passou da chamada por reflexão para a forma de mecanismo (mesma conferência final de data, vaga e eventos, sem a precondição do aviso gravado), que cobre menos que o caminho da comanda.

## Arquivos

Cópias em `testes-negativos-dotnet/` (extensão `.cs.txt`). Originais: `EasyStock.Application.Tests/UseCases/NegAgendamentoAplicacaoTests.cs`, `EasyStock.Infra.Postgre.IntegrationTests/Storefront/NegAgendamentoPostgresTests.cs` e `NegAgendamentoMobilePostgresTests.cs`, `EasyStock.Api.IntegrationTests/Mobile/NegAgendamentoApiE2ETests.cs` (este ainda não compilado).

## API (rodada de 29/11 01:54, depois deste relatório; substitui o "pendente" acima)

`dotnet test EasyStock.Api.IntegrationTests --filter FullyQualifiedName~NegAgendamento -o .build/neg-api`: 12 testes, 8 passaram, 4 falharam, 0 pulados.

| Caso | Esperado | Obtido | Estado |
|---|---|---|---|
| N-26 status inválido | erro de validação, status preservado | igual | passou |
| N-27 agendamento válido | 200 | igual | passou |
| N-28 corpo `{}` | 400, agenda preservada | 200, agenda apagada | falhou (B-10) |
| N-28 campo errado `agendadoPara` | 400, agenda preservada | 200, agenda apagada | falhou (B-10) |
| N-29 troca de janela: sem data, janela vazia, data em formato BR (3) | recusa | recusado | passou |
| N-37 cancelamento pelo celular libera a vaga | vaga liberada | `LiberadoEm` nulo | falhou (B-01) |
| N-38 sync com agenda passada reenviado | não duplica | igual | passou |
| N-39 reenvio com outra data | ERP acompanha | ERP fica na data antiga | falhou (B-08) |
| N-39 reenvio sem o campo | agenda preservada | igual | passou |
| N-46 outro tenant | não vê nem altera | igual | passou |
