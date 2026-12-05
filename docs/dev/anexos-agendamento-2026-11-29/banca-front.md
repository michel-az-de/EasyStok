# Banca do front-end do agendamento (29/11/2026)

Base: origin/master e2378bef9. Revisor sem o contexto da sessão autora. Provas rodadas de novo no PowerShell com TZ America/Sao_Paulo e UTC (reagendar, comanda, fuso, web-pwa): mesmos resultados de `saida-provas.txt`. As provas importam o código real (`useReagendamentoPedido.js`, `comanda.js`, `comandaApi.js`, `cliente.js`) ou avaliam trechos lidos de `Index.cshtml` e `app-nucleo.js`; nenhuma falha vem de montagem do harness.

## Placar

| Veredito | Quantos |
|---|---|
| CONFIRMADO | 13 |
| REBAIXADO | 4 |
| REFUTADO | 1 |
| ELEVADO / DUPLICADO | 0 / 0 |

Severidade final: P0 0, P1 0, P2 3 (F-01, F-02, F-03), P3 14, refutado 1.

## Vereditos

| Id | Veredito | Sev. final | Prova | Motivo |
|---|---|---|---|---|
| F-01 | CONFIRMADO | P2 | teste W01 | `Index.cshtml:1484` ignora `agendarAtivo`; `:1730-1732` manda `agendadoParaEm=null` e o pedido sai imediato |
| F-02 | CONFIRMADO | P2 | teste W02 | `Index.cshtml:1731` usa o fuso do aparelho; `PedidosController.cs:245` e `Index.cshtml:1003` usam Brasília. Afeta também operadora em Manaus, Cuiabá ou Acre |
| F-03 | CONFIRMADO | P2 | teste C03 | `CheckoutCoreService.cs:387,395` lança `RegraDeDominioVioladaException` sem código; `AtendimentoComandaController.cs:147-156` não mapeia e cai em `DataConflict`; `comanda.js:207` trata como incerto |
| F-04 | REBAIXADO | P3 | testes R03, R05 | O servidor recusa: `TrocarJanelaPedidoUseCase.cs:73-76` (indisponível 400, esgotada 409). Não grava janela errada; só a escolha fica presa |
| F-05 | REBAIXADO | P3 | testes R04, C02 | Reenvio da mesma troca é idempotente (`TrocarJanelaPedidoUseCase.cs:69`); "Atualizar vagas" relê o atual (`useReagendamentoPedido.js:54`) |
| F-06 | CONFIRMADO | P3 | teste F16 | `useAgendaEncomendasApi.js:13` chama `somarDiasIso` no render; cai no `LimiteDeErro.jsx`, recarregar resolve |
| F-07 | REBAIXADO | P3 | só leitura | `PedidosController.cs:242-245` não confere ModelState, mas exige ano acima de 9999, só vale para pedido sem vaga (`AlterarAgendamentoPedidoUseCase.cs:48`) e o toast "Agendamento removido" (`:251`) mostra o efeito |
| F-08 | REBAIXADO | P3 | só leitura | `AlterarAgendamentoPedidoUseCase.cs:48-49` recusa com mensagem que diz o caminho; nada errado é gravado, é botão inútil em `Detail.cshtml:143-156` |
| F-09 | CONFIRMADO | P3 | teste C09 | `comandaApi.js:227` passa `sinal`; `prazo.js:18` zera o prazo; `cliente.js:155` responde SEM_CONEXAO |
| F-10 | CONFIRMADO | P3 | teste C01 | `comanda.js:83` devolve a promessa em voo pelo nome da ação, sem comparar a janela; o recarregamento mostra B depois |
| F-11 | CONFIRMADO | P3 | testes R07, R08 | `comandaApi.js:218-221` e `useReagendamentoPedido.js:36` leem campo de `null`; gatilho só com proxy |
| F-12 | CONFIRMADO | P3 | teste R06 | `useReagendamentoPedido.js:52` `mudarData` não limpa `aviso` |
| F-13 | CONFIRMADO | P3 | testes R13, F17 | `hoje` em `useState` no `useReagendamentoPedido.js:7`, `useAgendaEncomendasApi.js:7`, `SeletorJanelaApi.jsx:35` |
| F-14 | CONFIRMADO | P3 | só leitura | `SeletorJanelaApi.jsx:44` zera as janelas lidas e não a escolhida; servidor recusa (cai no F-03) |
| F-15 | CONFIRMADO | P3 | teste W03 | `Index.cshtml:1731` lança `RangeError` depois das etapas de cliente e produto; mesma raiz do ano de 5 dígitos do F-06, tela diferente |
| F-16 | CONFIRMADO | P3 | testes P01, P07 | `app-nucleo.js:1993` usa `getHours` do aparelho; coerente no próprio aparelho, diverge da loja fora de Brasília |
| F-17 | CONFIRMADO | P3 | teste P02 | `app-nucleo.js:1999` mostra só dia e semana; o mês está no `title` (`:2004`) |
| F-18 | REFUTADO | N/A | só leitura | Decisão #3328: `MobileOrdersController.cs:126` e `OrderLinker.cs:141-145`, fixada em `AgendaDoPedidoDoAparelhoTests.cs:26-35`. Aviso ao aparelho é melhoria, não bug |

## Duplicados e relações

- Nenhum duplicado estrito. F-04 e F-14 terminam na recusa do servidor descrita no F-03. F-06, F-07 e F-15 têm a mesma raiz (ano de 5 dígitos sem validação), em telas diferentes. F-02 e F-16 são a mesma classe (fuso do aparelho) em Web e PWA.
- F-05 e F-09 tocam o mesmo PATCH incerto: um não relê, o outro rotula errado.

## Fora do relatório

- Nada novo de severidade P2 ou maior achado nas leituras desta banca. Limite: não rodei dotnet nem tela; F-07 e F-08 seguem só por leitura.
