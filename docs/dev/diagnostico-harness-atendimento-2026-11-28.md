# Diagnóstico do harness do agente de atendimento (28/11/2026)

- Base medida: `master` `b4b86786f`, 28/11/2026, 21:43 a 21:58 de Brasília. Produção: janela de 7 dias até 28/11.
- Método: cinco frentes independentes (bateria de testes, revisão adversarial do código, números de produção, pesquisa externa, cobertura de prova). Os 12 achados principais passaram por uma banca que tentou refutá-los no código: 7 confirmados, 5 corrigidos em parte, nenhum refutado. Os regex da guarda foram rodados de verdade contra as frases de teste.
- Ponto de partida: `revisao-harness-agente-2026-11-24.md` (#3271). Este documento não repete o que lá está tratado.
- Anexos com consultas, comandos e fontes: `anexos-diagnostico-harness-2026-11-28/` (F1 a F5).

## 1. Veredito

O código que protege o dinheiro está firme. O que não existe é a medição: hoje ninguém, nem pessoa nem máquina, consegue dizer com número se o Assistente atende bem.

1. **A prova do Assistente nunca rodou.** O eval tem 6 casos, não confere texto, valor nem banco, não roda no CI e não roda nesta máquina porque a chave do modelo (`FW_KEY`) não existe nela. A última medida formal é de 01/10 (61% de aderência), anterior a todas as mudanças de prompt e guarda.
2. **A produção da IA é invisível.** O papel de leitura não enxerga `atendimento_turnos_agente`, `chamada_ia` e `uso_ia`. Latência, tokens, custo, acerto de cache e a prova dos consertos de 25/11 ficaram sem número.
3. **A guarda de saída fura.** É a única barreira entre o modelo e a promessa escrita ao cliente. Cinco de cinco frases de promessa passaram, e há um caminho em que texto do cliente vira "veio de ferramenta".
4. **O modelo roda sem ajuste de raciocínio nem de cache.** O conserto do texto vazio foi subir o teto de saída, que é o item mais caro da tabela de preço, em vez de baixar o esforço.

A causa da sensação de muito trabalho e pouco resultado é esta: as mudanças entram julgadas por leitura, não por medida. Sem régua, o mesmo tipo de defeito volta. No período medido o sistema inteiro recebeu cerca de 38 deploys e o Assistente recebeu 37 mensagens de cliente.

## 2. Números medidos

| O que | Número | Fonte |
|---|---|---|
| Testes do harness (.NET) | 4.076 passam, 0 falham, 0 pulados; duas rodadas iguais | F1 |
| Teste do próprio eval | passa | F1 |
| Rodadas reais do eval | 0 (bloqueio: `FW_KEY` ausente) | F1 |
| Mensagens de cliente em 7 dias | 37, em no máximo 4 conversas com mensagem nova | F3 |
| Saídas em 7 dias | 32 do Assistente, 30 automáticas do Sistema, 11 da dona | F3 |
| Entradas sem resposta | 0; 6 respondidas depois de 10 minutos | F3 |
| Tempo até a primeira resposta do Assistente (mediana) | 11,8 s até 25/11 (N=27); 64,7 s em 26/11 (N=5); 64,0 s depois (N=5) | F3 |
| Escaladas registradas | 1 em 25 conversas com atividade | F3 |
| Pedidos pelo WhatsApp | 2 em 7 dias | F3 |
| Erros do Worker em 72 h | 0 | F3 |
| Portões, ferramentas, regras da guarda | 11; 23 (16 com efeito); 13 | F5 |
| Portões com teste no turno | 10 de 11 (falta o de Canal) | F5 |
| Ferramentas com efeito e teste próprio | 10 de 16 | F5 |
| Motivos de guarda com prova de ponta a ponta | 3 de 10 | F5 |
| Casos do eval contra a bancada antiga | 6 de 45 cenários (13%); 0 de 9 checagens de segurança | F5 |
| Frases de promessa que passam pela guarda | 5 de 5 | F2, banca |
| PRs que mudaram prompt ou guarda desde 25/11 sem eval | 1 de 1 (#3380) | F2, banca |

O salto de 11,8 s para 64 s tem N=5 em cada fatia. É sinal a investigar, não conclusão. Hipótese: resposta saindo pela retomada de 60 s.

## 3. Achados, do mais grave ao menos grave

Veredito da banca entre parênteses.

**G1. Não há régua (parcial, corrigido).** O eval tem 6 casos e nenhum usa os campos de texto proibido nem de ferramenta chamada, embora `eval/nucleo.py:52` já saiba conferir texto. Nada confere valor cobrado nem estado do banco. Ele pega quatro coisas: não escalar, chamar ferramenta proibida, falha técnica e o desfecho de um caso. Nenhum fluxo do GitHub roda o eval nem a bancada Python; `preview.yml:51-69` só confere disponibilidade e versão.

**G2. Texto do cliente vira "origem em ferramenta" (confirmado).** `CriarPedidoFerramenta.cs:151` lê a observação que o modelo manda e a linha 123 a devolve no resultado. `GeracaoAgenteAtendimento.cs:415` guarda o resultado bruto, que vira a fonte da guarda em `FinalizacaoDoTurno.cs:80`. Um valor ou link ditado pelo cliente na observação passa a ser aceito na resposta. O valor cobrado continua vindo do banco; o prejuízo é a loja ter escrito uma promessa ou um link que não é dela.

**G3. A regra do múltiplo aceita conta errada (confirmado, com regex rodado).** `GuardaRespostaAgente.cs:65` aceita qualquer valor que seja 2 a 50 vezes um preço de ferramenta a partir de R$ 5, sem olhar quantidade. Com um item a R$ 10, "o frete fica R$ 20,00" passa. Entrou na #3380.

**G4. Promessas que passam sem conferência (confirmado, com regex rodado).** "Fica 45,00 no Pix" e "fica vinte reais" (o regex só reconhece R$ ou "reais" com número); "Entrego amanhã até as 10h" (não existe regra de prazo); "Não cobro a entrega"; "Seu pedido está garantido pra sábado". O teste `GuardaRespostaAgenteTests.cs:22` aceita de propósito "A entrega está definida para amanhã, das 14h às 16h.".

**G5. O modelo roda sem controle (confirmado).** O corpo da requisição (`AnthropicMessagesClient.cs:88-151`) não leva esforço de raciocínio, afinidade de cache, `temperature` nem `tool_choice`. A documentação da Fireworks mapeia `output_config.effort` para o esforço do modelo e recomenda uma chave fixa por conversa para acertar o cache.

**G6. Resposta paga e perdida (confirmado).** `AnthropicMessagesClient.cs:208` lança exceção quando um `tool_use` vem sem `input` (e a linha 204 faz o mesmo com `text`). `RegistroChamadaIaLlmClient.cs:49,78` grava a chamada com zero tokens e `GeracaoAgenteAtendimento.cs:298,320` repete. A cota conta menos do que foi gasto.

**G7. Ordens contraditórias na retomada (confirmado).** `RetomadaDoAssistente.cs:111` manda dizer que a equipe já foi avisada. `PromptAtendimento.cs:43,74` manda não dizer. A guarda só barra "avisei" e "avisamos".

**G8. Alergia depende só do prompt (parcial, corrigido).** O dado vem de ferramenta (`ConsultarCardapioFerramenta.cs:53`) e existe `registrar_restricao`. Mas a regra de nunca garantir "não contém" está só em `PromptAtendimento.cs:67`, sem guarda e sem caso no eval. É o único achado com risco à saúde.

**G9. Contexto e ferramentas sem orçamento (parcial, corrigido).** Vão as últimas 20 mensagens (`AgenteAtendimentoService.cs:56,73`) e todas as 23 ferramentas ligadas, em toda chamada (`GeracaoAgenteAtendimento.cs:152`). A seleção existente é por loja, não por etapa da conversa.

**G10. Regra de processo sem força (parcial, corrigido).** A #3380 mudou prompt e guarda sem citar eval. O `scripts/homologacao/README.md:21` diz que rodar antes é recomendação até uma ADR virar regra, e a PR se declarou hotfix. Não houve descumprimento de gate: o gate não existe.

## 4. O que as fontes dizem contra a configuração

| Tema | O que a fonte diz | Onde estamos | Confiança |
|---|---|---|---|
| Tamanho do eval | 20 a 50 tarefas tiradas de falhas reais, com casos em que o comportamento deve e não deve ocorrer (Anthropic, guia de evals para agentes, lido) | 6 casos, nenhum de conversa real | Alta |
| Métrica | Para agente que fala com cliente, usar pass^k (todas as k rodadas certas), não uma rodada | Mínimo de 0,8 sem dizer de quê | Alta |
| Quando roda | Suíte de regressão perto de 100%, a cada mudança de agente ou modelo | Nunca rodou | Alta |
| O que é "bom" | No varejo do tau-bench, o melhor de 2024 caía de 0,692 em uma rodada para 0,462 em quatro. No tau2-bench aéreo de 20/11/2026 os líderes ficam perto de 80% em rodada única | Sem número próprio | Média |
| Raciocínio | `effort` baixo ou desligado encurta a resposta e evita o teto de saída (Fireworks, endpoint compatível, lido) | Não enviado | Alta |
| Preço | US$ 0,30 entrada, US$ 0,006 em cache, US$ 1,20 saída por milhão (Fireworks, lido). Cache vale 98% de desconto; saída custa 4 vezes a entrada | Subir o teto de saída ataca pelo lado caro | Alta |
| Cache | Chave fixa por conversa e prefixo estável (Fireworks, lido) | Prefixo estável sim, chave não | Alta |
| Meta | Assistente de loja é permitido; a proibição é para IA como produto principal (Termos, 23/09/2026, lido). Dado de conversa não pode treinar modelo de terceiro | Conforme. Cuidado ao usar conversa real como caso de eval | Alta no texto |
| Custo de mensagem | 1.000 mensagens de serviço grátis por número por mês desde 01/10/2026 (Meta, lido) | 73 saídas em 7 dias, cerca de 310 por mês na projeção linear: folga | Alta na regra, estimativa na projeção |
| Promessa do bot | Caso Air Canada (2024): a empresa respondeu pela promessa do chatbot | G2 a G4 são exatamente isso | Média; não vale como lei no Brasil |
| Ferramentas | Mais ferramentas expostas reduzem a precisão; o tamanho do efeito varia por modelo (arXiv) | 23 sempre expostas; efeito não medido aqui | Média |
| Mercado | Gartner: 40% dos projetos de agente cancelados até 2027 (jun/2025) | O risco citado é custo sem valor medido | Média |

Não verificado: pass^k de 2026, qualquer número do DeepSeek V4.1 Flash em chamada de ferramenta, texto oficial da OWASP 2025, CDC e LGPD aplicados a bot.

## 5. O que não foi medido e como destravar

| Lacuna | Destrava com | De quem depende |
|---|---|---|
| Eval real (aprovadas por caso, tokens, custo) | `FW_KEY` na sessão e `eval_agente.py --k 5` na bancada do `compose.homologacao.yml` | Felipe (segredo) |
| Turnos por desfecho, latência, voltas, tokens, cache, custo | SELECT em `atendimento_turnos_agente`, `chamada_ia` e `uso_ia` para o papel de leitura, só colunas sem texto | Felipe (mudança em produção) |
| Prova dos consertos de 25/11 (`teto_saida`, `falha_llm`, chamadas sem turno) | a mesma leitura | Felipe |
| Suspeitas não medidas | job repetido reenviando link; cota estourando com dois turnos juntos; histórico sem corte por tokens | sessão futura |

## 6. Ordem de ataque

Tamanho é estimativa, não medida.

| # | Fatia | Achados | Tamanho | Ganho |
|---|---|---|---|---|
| 1 | Enxergar: chave do modelo, leitura das 3 tabelas e a primeira rodada real | G1, lacunas | Pequeno | Linha de base. Sem ela nenhuma fatia seguinte se prova |
| 2 | Fechar a guarda: texto livre fora da fonte, múltiplo com quantidade, prazo, cortesia, "garantido", valor sem R$; alergia na guarda | G2, G3, G4, G8 | Médio, tier alto | Fecha as promessas escritas indevidas |
| 3 | Prova de verdade: 20 a 50 casos de conversa real anonimizada, com asserção de texto, valor e banco, e portão no CI para PR que toca prompt, guarda ou modelo | G1, G10 | Médio | Toda mudança passa a ter número |
| 4 | Ajuste do modelo: esforço por tipo de turno e chave de cache, medido antes e depois no eval | G5 | Pequeno | Menos latência e custo; ataca a causa do texto vazio |
| 5 | Ler o uso antes do conteúdo; alinhar o texto da retomada | G6, G7 | Pequeno | Cota correta e uma ordem só |
| 6 | Orçamento de contexto e ferramentas por etapa | G9 | Médio | Só depois da fatia 3, senão não há como provar o ganho |

O que não fazer agora: dar ferramenta nova ao Assistente (há pelo menos 30 issues abertas de Assistente e atendimento), trocar de modelo ou generalizar o harness. Qualquer uma delas, sem a fatia 1, repete o ciclo.

## 7. Limites

- Volume baixo: 37 mensagens não sustentam taxa. Os números de produção são contagem, não tendência.
- Cobertura foi medida por nome citado em teste, não por execução nem por mutação.
- Três fontes da pesquisa vieram de resumo de busca, não de leitura integral; estão marcadas no anexo F4.
- A bateria rodou os testes de unidade e de arquitetura. Os de integração com Postgres não entraram.
