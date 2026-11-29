# Modelo ideal do Assistente e pacote único de melhoria (28/11/2026)

- Base: `master` `b4b86786f`; produção medida em 28/11, 22:35 de Brasília. Continua o `diagnostico-harness-atendimento-2026-11-28.md` (achados G1 a G10).
- Anexos: `anexos-diagnostico-harness-2026-11-28/P1-padroes-cliente.md` (inventário no código) e `P2-pesquisa-modelo-ideal.md` (fontes externas).
- Estudo, sem código. O que é hipótese está marcado.

## 1. Resposta curta

O Assistente não é ruim por causa do modelo de LLM. É ruim porque o desenho deixa o LLM **escrever** o que o cliente lê e **decidir** quando o padrão sai, e só depois um regex tenta conferir. O modelo ideal inverte isso: **o LLM entende e escolhe; o código escreve, envia e confere**.

Quase tudo que a cliente pediu já existe no código. Não chega até ela porque está desligado, incompleto ou esperando o LLM lembrar de usar.

## 2. O que a cliente pediu, medido

| Padrão | Estado | O que trava |
|---|---|---|
| Comanda de cozinha em etiqueta ou cupom | Entregue (S52) | #1632 aberta. Ver pergunta da seção 8 |
| Resumo do pedido na conversa | Entregue; imagem e legenda são do código | O link de pagamento já é recusado sem resumo (`EnviarLinkPagamentoFerramenta.cs:47-54`), mas quem envia o resumo é o LLM, e qualquer mensagem do cliente depois dele conta como "ok" |
| Foto de produto | Parcial; legenda é do código | Só sai se o LLM oferecer e o cliente aceitar. **Os 26 itens visíveis do cardápio têm foto (26 de 26, produção)** (consulta no anexo F3, seção Cardápio): o dado existe, o gatilho é que falha |
| Cardápio em imagem | Parcial | Depende do LLM; some se a imagem não estiver cadastrada |
| Recibo | Falta para a cliente | Plano 22 mediu em 22/11 que nenhum chegou a cliente real; pós-merge da #3190 pendente |
| Avisos | Parcial; já são do código, por evento | Faltam "pronto para retirada" e atraso para a cliente (#2217) |
| Mensagens cordiais com modelo | Parcial | Saudação e fora de horário existem. S75 nasce desligada. Agradecimento (S76) e cardápio por palavra (S77) faltam. Modelos locais: 0 enviados até 22/11 (plano 23) |

Dado novo de produção: só **1 de 26** itens tem alérgeno cadastrado e 10 de 26 têm ingredientes. O Assistente não tem de onde tirar resposta segura sobre alergia para 25 itens (agrava o G8).

Restrição que muda o pacote: a loja roda numa **ponte provisória (WPPConnect)** enquanto a Meta não aprova o provedor (ADR-0062, emenda de 26/10). Botões já saem como opções numeradas. Lista, mensagem de pedido com Pix e modelo aprovado esperam a Meta. Aviso automático fora da janela de 24 h é recusado pela ponte (emenda de 22/11). O pacote abaixo funciona com texto e imagem dentro da janela.

## 3. Como ele checa, confere e se comporta: veredito por prática

| Prática de hoje | Veredito | Base |
|---|---|---|
| 11 portões em código antes do modelo | Fica | "Seja dono do fluxo" (12-factor agents); 10 de 11 com teste |
| Laço próprio, sem framework | Fica | Anthropic recomenda a solução mais simples; Agent Framework 1.0 existe (abr/2026) mas não há ganho para agente único (confiança média) |
| Valor cobrado sai do banco; travas fora do modelo | Fica | Conferido no código (F2) |
| Escalar para a equipe e retomar | Fica, com ajuste | G7: duas ordens contraditórias na retomada |
| LLM redige fato (preço, frete, prazo, link) e regex confere depois | **Sai** | G2, G3, G4: 5 de 5 promessas passaram. Esquema estrito garante a forma, não a verdade (doc da Anthropic). Casos Chevrolet 2023, DPD 2024 e Air Canada 2024 |
| Padrão (resumo, foto, cardápio) só sai se o LLM decidir | **Muda** | P1: em 3 tipos de mensagem o código tem o texto pronto e depende do LLM para enviar |
| 23 ferramentas expostas em toda chamada | Muda | Ferramentas por etapa; efeito do excesso varia por modelo e não foi medido aqui |
| Modelo sem controle de esforço nem chave de afinidade por conversa (o `cache_control` já é enviado) | Muda | G5; documentação da Fireworks |
| Eval de 6 casos, fora do CI, nunca rodado | Muda | G1; Anthropic: 20 a 50 casos, pass^k, a cada mudança |
| Prompt e guarda mudam por hotfix sem medida | **Sai** | G10 |
| Produção da IA sem leitura | Muda | 3 tabelas invisíveis ao papel de leitura |
| Últimas 20 mensagens sem orçamento | Muda depois | G9; baixo impacto no volume atual (hipótese) |

Quatro práticas ficam, seis mudam (uma delas depois), duas saem. O núcleo está certo; o erro está na fronteira entre o modelo e o cliente.

## 4. O modelo ideal, se fosse do zero

| Camada | Quem faz | O que faz | Hoje |
|---|---|---|---|
| 1. Porta | Código | Fila por conversa, portões, janela, cota | Existe |
| 2. Resposta sem IA | Código | Saudação, agradecimento, cardápio, fora de horário, por regra | Parcial |
| 3. Entender | LLM pequeno | Lê a conversa e devolve **uma ação com campos** (esquema estrito): mostrar cardápio, mostrar foto do item X, montar pedido, pedir endereço, confirmar, cobrar, tirar dúvida, escalar | Hoje devolve texto livre mais ferramentas |
| 4. Etapa do pedido | Código | Máquina de estados: conversa, montagem, endereço, resumo, pagamento, acompanhamento e pós-venda. Cada etapa expõe 5 a 8 ações, não 23. Montar pedido leva campos de observação e de troca, validados contra a ficha. Reclamação, troca e estorno escalam por regra do código | Há etapas em texto no prompt (`RoteiroAtendimento.cs:7-17`), ferramentas desligáveis por loja (`FerramentasDaLoja.cs:5-17`) e um detector de reclamação; nenhuma máquina de estados filtra as ações por etapa |
| 5. Executar | Código | Grava pedido, calcula total e frete, gera link | Existe |
| 6. Escrever | Código | **Catálogo de mensagens padrão** com campos: resumo, cobrança, recibo, avisos, cordiais. Todo fato sai daqui | Parcial e espalhado |
| 7. Conversa livre | LLM | Só para gentileza e dúvida sem fato. **Dúvida com fato (preço, horário, prazo, frete) é ação com campos, respondida por mensagem padrão preenchida pelo banco.** O texto livre não pode inventar fato: se trouxer valor, link ou prazo, o código troca pelo padrão ou escala | Hoje o texto livre pode tudo e o regex tenta barrar |
| 8. Prova | Código | 20 a 50 casos de conversa real, pass^k, portão no CI; rastro de cada turno legível | 6 casos, sem CI |
| 9. Pessoa | Equipe | Saída humana sempre à mão | Existe |

A diferença central está nas camadas 6 e 7. Hoje a guarda é uma lista do que não pode (e sempre falta um caso). No ideal é uma lista do que pode: texto livre não carrega fato. Os furos G2, G3 e G4 deixam de existir por construção, em vez de serem remendados um a um.

Quando a Meta aprovar a API oficial, a camada 6 ganha os recursos nativos: botões (3 por mensagem), lista (10 linhas), mensagem de pedido em que a própria Meta valida o total contra os itens, status de pagamento e modelos aprovados para aviso fora da janela de 24 h.

## 5. Que modelo de LLM

Com o desenho acima o LLM só classifica e extrai campos. Isso pede modelo pequeno e obediente a esquema, não modelo grande.

| Candidato | Preço por milhão (entrada, saída, cache) | Esquema estrito | Observação |
|---|---|---|---|
| DeepSeek V4.1 Flash (atual) | 0,30 / 1,20 / 0,006 | Só em beta | Falta ajustar esforço (G5) antes de julgar |
| Claude Haiku 5.5 | 0,10 / 0,50 / 0,01 | Sim | O harness já fala o formato da Anthropic e o host está na lista permitida (`AnthropicMessagesClient.cs:13-45`, `ClienteProvedorIa.cs:33-49`). Trocar é configuração mais eval verde (lista aprovada da ADR-0066), preço e chave. O esquema estrito pede mudança pequena no corpo, que hoje não envia `strict` nem `tool_choice` |
| Claude Sonnet 5.5 | 2 / 10 / 0,10 | Sim | Reserva se o pequeno não passar no eval |
| OpenAI e Google (pequenos) | só por site de terceiro | Não verificado nesta sessão | Exigem adaptador novo |

- O custo não decide: no volume medido (37 mensagens de cliente em 7 dias) uma conversa de 6 voltas custa cerca de US$ 0,01 no modelo pequeno e US$ 0,24 no médio (estimativa da pesquisa, sem cache).
- **A escolha é hipótese até o eval rodar.** Critério: mesmos 20 a 50 casos, pass^3, fica o mais barato que passar. Nenhum número público de atendimento com ferramenta foi verificado para os modelos atuais.
- Não trocar de modelo antes de existir a régua: seria repetir o ciclo que o diagnóstico apontou.

## 6. O que quem constrói com LLM está dizendo

- Comece pelo fluxo determinístico; use agente autônomo só onde o caminho não é previsível (Anthropic, Building effective agents).
- Ferramenta é saída estruturada que o código executa; o código é dono do fluxo; falar com humano é uma ação como outra (12-factor agents).
- Esquema estrito garante formato, não verdade: valor continua sendo do sistema.
- Os fracassos públicos têm a mesma causa: o modelo prometeu condição por texto livre (Chevrolet 2023, DPD 2024) ou a empresa tirou a saída humana e voltou atrás (Klarna 2025). Fonte: imprensa, por resumo de busca.
- Avaliar a cada mudança e olhar o rastro de produção é o que separa quem melhora de quem só muda.

## 7. O pacote único

| # | Fatia | Entrega para a cliente | Tier | Bloqueio |
|---|---|---|---|---|
| 0 | Enxergar: chave do modelo, leitura das 3 tabelas, primeira rodada do eval | Nada visível; é a régua | Infra | Felipe |
| 1 | Catálogo único de mensagens padrão, com a mesma voz e campos; ligar S75, completar S76 e S77; a dona edita no console | Mensagens cordiais profissionais | Alto (mensagem ao cliente, ADR-0062) | Nenhum |
| 2 | O código dispara o padrão pela etapa (já com a etapa mínima da camada 4): envia o resumo sozinho ao fechar o pedido e exige um ok de verdade; foto quando o cliente pergunta de um item; cardápio na primeira vez | Resumo, foto e cardápio saem sempre iguais | Alto (fluxo do turno) | Casos de regressão da fatia 5 |
| 3 | Recibo com campos (número, itens, total, forma, data) depois do pagamento; fechar o pós-merge da #3190; aviso de pronto para retirada e de atraso (#2217), dentro da janela de 24 h | Recibo e avisos | Baixo a alto conforme a peça | 1 pedido real para a #3190; fora da janela depende de pessoa ou da Meta |
| 4 | Guarda por construção: texto livre sem número, link nem prazo; observação fora da fonte (G2); múltiplo com quantidade (G3); pergunta de alergia sem dado cadastrado escala | Fim das promessas indevidas | Alto (guarda) | Nenhum |
| 5 | Prova: 20 a 50 casos que conferem texto, valor, banco e se cada padrão saiu na hora certa; portão no CI | Nada visível; impede a volta do defeito | Alto (workflow) | Fatia 0 para calibrar |
| 6 | Ações por etapa e esforço do modelo; decisão de modelo pelo eval | Resposta mais rápida | Alto | Fatia 5 |
| 7 | Recursos nativos do WhatsApp (botões, lista, pedido com Pix, modelos aprovados) | Aparência de aplicativo | Alto | Aprovação da Meta (ADR-0062) |

Fora do código, com a dona: cadastrar alérgenos (25 itens sem) e ingredientes (16 sem). Sem isso a resposta sobre alergia continua sem base.

Ordem corrigida pela banca: 0; depois a parte mínima da 5 (casos de regressão, para não mexer em turno e guarda sem régua, que é o que o G10 condena); depois 1, 2, 3 e 4; o resto da 5 fecha o pacote; 6 e 7 depois. As fatias 1 a 4 cobrem os 7 padrões da seção 2 sem trocar de modelo. O recibo depende de 1 pedido real (#3190) e o aviso fora da janela de 24 h depende de pessoa ou da Meta.

## 8. Pergunta aberta

"Etiqueta com a comanda resumida" tem três leituras no repositório e o pedido da cliente não está registrado em issue: (a) etiqueta ou cupom impresso para a cozinha (já existe, S52); (b) resumo do pedido enviado ao cliente na conversa (existe, depende do LLM); (c) etiqueta colada na embalagem com o resumo do pedido, para a entrega. O estudo cobre (a) e (b); (c) não foi localizada no código.

## 9. Limites

- A contagem de quem escreve cada mensagem é parcial (11 tipos; despedida e encaminhamento não conferidos).
- Preços de OpenAI e Google vêm de site de terceiro. Latência e benchmark de atendimento dos modelos atuais não foram verificados.
- O que a ponte WPPConnect aceita além de texto e imagem não foi testado nesta sessão.
- Tamanho de cada fatia não foi estimado: depende do plano de cada uma.
