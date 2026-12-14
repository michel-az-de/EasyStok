# Handoff: força-tarefa do inventário de bugs

14/12/2026, 16h (São Paulo). `master` e produção em `db24a0cbf`.

## Onde paramos

- Dos 126 achados do inventário de 13/12/2026, 120 têm destino e 6 esperam a PR #3752.
- Os 120: 93 corrigidos com teste, 22 decididos e 5 refutados. Três dos decididos deixaram a correção para uma issue.
- Entraram 16 PRs: #3769, #3770, #3771, #3772, #3774, #3775, #3780, #3782, #3785, #3786, #3787, #3788, #3790, #3791, #3795 e #3796.
- API e console estão no mesmo sha, com as três migrações da força-tarefa: `20261214014055`, `20261214073322` e `20261214085022`.
- O que falta corrigir: [bugs que ainda faltam corrigir](../inventario-bugs-pendentes-2026-12-14.md).
- Destino de cada achado: [tabela final da #3753](https://github.com/michel-az-de/EasyStok/issues/3753#issuecomment-7693764878).

## Em andamento

| Trabalho | Onde | Estado às 16h |
|---|---|---|
| Remoção do atendimento automático (6 achados) | PR #3752, worktree `remover-auto-3745` | enviada às 15h46, sem conflito, CI rodando |
| 7 issues P2 | sessão própria, um worktree por issue | iniciada às 15h47 |

## Para retomar

1. Meça antes: `gh pr view 3752`, `gh issue view 3778` e `gh issue view 3753`.
2. Se a #3752 entrou, confira os 6 achados no `master`, troque a trava do `CobrancaPedidoJob` pelo `PostgresAdvisoryLock` e feche a #3778 e a #3753.
3. Se ela foi fechada sem merge, cada um dos 6 vira correção própria, com teste.
4. Depois, siga a ordem sugerida no catálogo.

## O que vale saber antes de mexer

- **Venda cancelada:** quem marca é `Venda.CanceladaEm`. Consulta nova de relatório sobre movimentação usa `MovimentacaoAnalyticsFiltros.NaoEstornadaNemDeVendaCancelada`, sem repetir o filtro.
- **Saldo que pode ser vendido:** a regra é `EstoqueVendavel.Consumivel`, a mesma na baixa da venda e no saldo que desce ao aparelho. Lote vencido conta de propósito nesse saldo, porque a venda do aparelho baixa lote vencido.
- **Status que vem do aparelho:** validar a transição pela esteira do ERP foi tentado na #3791 e quebrou três fluxos de `PedidoDoPwaNoConsoleIntegrationTests`. A #3798 precisa de uma ordem confiável entre aparelho e servidor.
- **Migração:** uma branch por vez. A #3752 traz uma, então a #3794 e a #3798, que pedem coluna nova, esperam o merge dela.
- **Arquivo disputado:** a #3779 (`EasyStock.Worker/Program.cs`) e a #3784 (`RegistrarPagamentoPedidoUseCase.cs`) também esperam a #3752.
- **Repositório público:** nada de segredo, dado de cliente ou passo a passo de exploração em issue, PR ou documento.
- **Tempo:** as duas maiores suítes de integração levam cerca de 40 minutos na máquina local.
