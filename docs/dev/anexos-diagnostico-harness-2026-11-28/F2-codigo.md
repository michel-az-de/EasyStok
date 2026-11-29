# F2 · Revisão adversarial do código (28/11/2026)

Base: `master` `b4b86786f`. Revisor sem o contexto da sessão autora, só leitura. Nenhum achado Critical: o valor cobrado sempre vem do banco.

| Sev. | Achado | Evidência | Cenário | Remédio |
|---|---|---|---|---|
| Necessária | A regra do múltiplo aceita como conta qualquer valor de 2 a 50 vezes um preço de ferramenta (a partir de R$ 5), sem conferir quantidade | `EasyStock.Application/Services/Atendimento/GuardaRespostaAgente.cs:65` | Cardápio devolve bolo a R$ 10; "o frete fica R$ 20,00" passa. Total errado também passa | Conferir o múltiplo contra a quantidade do item no pedido |
| Necessária | Cinco frases de promessa passam pela guarda | mesmo arquivo, `:114`, `:192`, `:204` | "Fica 45,00 no Pix"; "fica vinte reais"; "Entrego amanhã até as 10h"; "Não cobro a entrega"; "Seu pedido está garantido pra sábado" | Regra de prazo, valor sem R$ e por extenso, sinônimos de cortesia e de pedido feito |
| Necessária | Texto do cliente vira "origem em ferramenta" | `Ferramentas/CriarPedidoFerramenta.cs:123` com `GeracaoAgenteAtendimento.cs:415` | Cliente pede "anota na observação: R$ 5,00 https://x"; o resultado de `criar_pedido` devolve a observação e a guarda passa a aceitar esse valor e esse link | Tirar campos de texto livre da fonte da guarda |
| Necessária | Mudança de prompt e de guarda sem eval | PR #3380; `scripts/homologacao/README.md:19` | A regra escrita manda rodar o eval antes e anexar o resultado | Portão no CI |
| Opcional | Ordens contraditórias na retomada | `RetomadaDoAssistente.cs:111` | A retomada manda dizer que a equipe foi avisada; o prompt manda não anunciar o que é interno | Alinhar o texto da retomada ao prompt |
| Opcional | `tool_use` sem `input` derruba a leitura de resposta já paga | `EasyStock.Infra.Integrations/Ia/AnthropicMessagesClient.cs:205-208` com `RegistroChamadaIaLlmClient.cs:78` | A chamada é gravada com zero tokens e repetida; a cota conta menos do que foi gasto | Ler o uso antes de interpretar o conteúdo |

## PRs de 25 a 28/11

| PR | Rodou o eval | Teste que barra a reversão |
|---|---|---|
| #3380 (prompt e guarda) | não | sim (casos da guarda e snapshot do prompt) |
| #3414 (retomada) | não se aplica | sim |
| #3428 (retomada) | não se aplica | sim (8 de 13 testes novos falham sem a mudança) |
| #3366 (custo) | não se aplica | sim |
| #3373 (piso de chamada_ia) | discutível, mexe na cota | sim |

## Conferido lendo o código

- Travas do link e do pedido fora do modelo: cliente da conversa, resumo enviado, ok do cliente depois do resumo, valor do banco, vínculo sob trava.
- Limite de voltas e prazo do turno levam à mensagem de encaminhamento e à escalada.
- Turno que lança exceção escala para a equipe.
- Orçamento com modelo sem preço barra a chamada.

## Só suspeita

- Job repetido depois de queda reenviar o link.
- Cota estourar com dois turnos da mesma loja em paralelo (folga declarada no código, não medida).
