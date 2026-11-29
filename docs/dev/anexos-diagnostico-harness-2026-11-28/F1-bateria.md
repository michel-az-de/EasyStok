# F1 bateria (master b4b86786f, worktree destacado diag-harness-2811)
## Testes .NET (dotnet test, filtros do pedido; logs/trx em diag\*.log e diag\trx)
| Projeto | Total | Passou | Falhou | Pulado | Duracao teste | Parede (incl. build) |
|---|---|---|---|---|---|---|
| Application.Tests (rodada 1) | 2470 | 2470 | 0 | 0 | 8 s | 42 s |
| Application.Tests (rodada 2, --no-build) | 2470 | 2470 | 0 | 0 | 9 s | 13 s |
| ArchitectureTests ControleDeCustoDoAssistente | 3 | 3 | 0 | 0 | 456 ms | 59 s |
| Api.UnitTests | 236 | 236 | 0 | 0 | 1 s | 27 s |
| Domain.Tests | 1367 | 1367 | 0 | 0 | 2 s | 12 s |
Rodadas 1 e 2 identicas: nenhum teste mudou de resultado (contagem igual; nao comparei nome a nome).
Skip = nos 4 projetos: 0 atributos. Unico match, TestHygieneTests.cs:29, e o nome de um Regex (NoOpAvailabilitySkip), nao um teste pulado.
## Eval
- teste_eval_agente.py: "#3275 nucleo do eval: ok".
- Args eval_agente.py: --k (3), --casos, --minimo, --saida. Casos em eval/casos.json.
- Portas 18510/18610/18620 livres. docker ps: so erp_lumina_db (5433) e atlas-postgres (5442), nenhuma bancada EasyStok.
- ~/.easystok/meta-appsecret-teste-local: existe.
- FW_KEY: AUSENTE (nem processo nem variavel de usuario). README pede em "Pre-requisitos" (compose usa Anthropic__ApiKeyAgente: "${FW_KEY}").
- BLOQUEIO: eval real NAO rodado. Nao subi bancada. Sem aprovadas/k, taxa, entrada mediana, tokens, custo.
