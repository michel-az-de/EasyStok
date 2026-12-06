# Assistente vendedor: mapa, falhas e estratégia (06/12/2026)

- Base: `master` 89e046cf9, produção 653fc3b3 (deploy 05/12 23:15). Leitura de produção 06/12 09:40 a 09:55 (baba-db, só leitura, dados redigidos).
- Continua `diagnostico-harness-atendimento-2026-11-28.md` e `modelo-ideal-atendimento-2026-11-28.md` (pacote #3449). Não repete o que está lá.
- Nomes de cliente trocados pelo prefixo da conversa.

## 1. Veredito

O Assistente não vende porque, quando a venda chega perto de fechar, uma trava o tira da conversa e ninguém volta: a guarda barra a resposta certa, o frete fora da área escala, ou o cancelamento escala (o estouro de teto de 24/11 já foi corrigido). Além disso ele não oferece nada (`NivelSugestao` Discreto) e não puxa conversa. Na saída ele promete ao cliente que alguém vai confirmar ("Só um instante, já te confirmo isso por aqui"), e isso não acontece.

| Medida | Número | Janela |
|---|---|---|
| Conversas | 29 (19 WhatsApp, 10 site) | 30 dias |
| Pedidos fechados pelo Assistente | **0** | 45 dias |
| Carrinhos montados no site que chegaram ao chat | 9, com 0 pedidos | 30 dias |
| Conversas do site sem nenhuma resposta da IA | **9 de 10** | 30 dias |
| Saídas do Assistente para a equipe | 43 (terceiros 17, retomada 11, guarda 5, cancelar 5, teto 3, fora da área 2) | 45 dias |
| Testes de Atendimento (.NET, mock de IA) | 2.522 verdes | rodados 06/12 |
| Rodadas do eval com IA real | 0 (sem chave de modelo nesta máquina) | desde 01/10 |

Os testes verdes não dizem nada sobre venda: nenhum chama o modelo real e o eval de 9 casos não confere valor, total, pedido gravado nem oferta.

## 2. Mapa do harness

```
WhatsApp (WPPConnect) --webhook--> ProcessarEventoWhatsApp --+
Site (Alpine, REST+SSE) --POST /api/public/chat--> ChatSiteUseCases --+--> fila TurnoAgente
                                                                       |
  PortoesDoAssistente (11 portões: ativo, expediente, cota, conversa assumida/escalada/em conferência, opt-out, travada...)
      | barra -> site: "Recebemos sua mensagem. A equipe da loja responde por aqui." / WhatsApp: silêncio
      v
  PromptAtendimento (tom, NivelSugestao, NomeDona, Observações, roteiro, dicionário, dossiê, cardápio)
      v
  GeracaoAgenteAtendimento (DeepSeek via Fireworks; max_tokens -> 1 nova tentativa com 16.384; senão escala)
      v  23 ferramentas (consultar cardápio/pedido/janelas, criar pedido, enviar link, escalar_para_dona, encaminhar_para_responsavel...)
  GuardaRespostaAgente (regex: valor sem origem, link, frete combinado, promessa em nome da dona)
      | barra -> escala + MoldeEscalada "Só um instante, já te confirmo isso por aqui."
      v
  envio -> RetomadaDoAssistente (equipe parada 5 min -> Assistente volta)
```

Fora do turno, por código: saudação de primeiro contato, lembretes de link (2), recibo, avisos de status, avaliação, encerramento às 24 h.

Site: `casa-da-baba` (Vite + Alpine), `src/components/site-chat/site-chat.js`, `src/api/chat.js`. O front é só reativo: cria a sessão com `{}` (sem página, produto nem carrinho), não abre sozinho, não tem saudação da IA, e fechar o painel aborta o SSE (`site-chat.js:59`). Textos fixos prometem "a equipe responde" (`site-chat.js:100,128,130`).

`casa-da-baba-atendimento` não é o chat do site: é o protótipo do painel da dona. Aproveitável: 30 conversas com resultado esperado (`dados/massa-conversas.json`) e `ferramentas/avaliar-agente.mjs`.

## 3. Inventário de falhas (evidência na conversa real)

Prioridade: P0 perde venda, P1 irrita ou confunde, P2 polimento.

| # | P | Falha | Evidência | Causa no código |
|---|---|---|---|---|
| F1 | P1 (era P0) | Guarda barrou total certo | 8b2dd300 26/11 18:34: 2 kg de ravioli p/ 23/12 + 2 lasanhas; "valor R$ 168 sem origem em ferramenta" 2x; cliente sumiu (venda de Natal perdida) | Múltiplo inteiro já aceito desde #3379 (26/11 21:09, depois do caso; `GuardaRespostaAgente.cs:65`, `:18`). Continua barrada a **soma de itens diferentes**: confirmar por teste Red antes de mexer |
| F2 | P0 | Guarda barra "frete combinado" verdadeiro | 3fa6ac33 21/11, 6bb73f77 24/11 | `GuardaRespostaAgente.cs:57`; ligado à #3129 |
| F3 | P2 (era P0) | Modelo estourou teto e cliente ficou sem resposta | 3 escaladas `max_tokens`, todas em 24/11 | Nova tentativa com teto maior entrou em #3274, #3312, #3326 (24-25/11); 0 ocorrências depois. Só vigiar |
| F4 | P0 | Promessa sem dono na escalada | "Só um instante, já te confirmo isso por aqui." 3x seguidas sem resposta (3fa6ac33 26/11). O "Vou encaminhar para Thatiane" saiu na #3379 | Molde atual `ConfiguracaoAtendimento.cs:47,57` segue prometendo; contradiz `PromptAtendimento.cs:43` |
| F5 | P0 | Fora da área sempre escala; não oferece retirada nem frete por zona | 6bb73f77: cliente de SP capital tentou 3 vezes desde 06/10, nunca fechou | O prompt manda escalar (`PromptAtendimento.cs:51`); `FreteZona` e `ModalidadeDoPedido.Retirada` existem no domínio, mas nenhuma ferramenta oferece retirada; 17 zonas aprovadas em 03/12 sem cadastro |
| F6 | P0 | Site: IA calada | 4 conversas antes de o Assistente atender o site (#2876, 19/11 18:54); das 6 depois, 5 caladas por "telefone já tem cadastro" e 1 respondida; alergia (29/11, 2x) sem resposta | Portão em `ChatSiteUseCases.cs:189-190`, frase fixa em `:196`. #3652 no ar desde 05/12 23:15, sem conversa nova que prove. A #3495 (29/11) pode cobrir a alergia |
| F7 | P0 | Cancelar sempre escala; lembrete de link continua depois de "não quero mais" | 3fa6ac33 20/11 17:59 a 18:21 (3 lembretes) | #2993 aberta; lembrete não ouve o detector de desistência |
| F8 | P1 | Resumo financeiro interno enviado ao cliente | "Comanda #5. Situação registrada: Cancelado... Cobertura atual... Falta pagar" em resposta a "Eu quero uma lasanha" (96ca9f9e 27/10 e 13/11) | ferramenta de pedido devolve texto cru e o modelo repassa; comanda velha cancelada reaproveitada |
| F9 | P1 | Insiste em link quando o cliente pede para fazer pela conversa | 96ca9f9e 13/11: "não sei usar essas coisas, faz por aqui" | roteiro empurra comanda |
| F10 | P1 | Cardápio contraditório | 6bb73f77 24/11: "não temos bechamel" e depois "tem sim, R$ 15" | busca por nome e tamanho (250/500 ml) |
| F11 | P1 | Resposta dada pelo celular não entra no sistema; IA fica cega e a conversa parece abandonada | 539aa57d 03/11 e 14/11: 13 mensagens de compra, 0 respostas registradas, cliente pagou por Pix | #2915 aberta |
| F12 | P1 | Saudação dupla ou tripla, identidade instável ("Baba", "Thatiane", "assistente da loja da Thatiane", "atendimento automático") | 306454c1 19/11 | 3 fontes de saudação (código, IA, molde) |
| F13 | P1 | Saudação enviada dias depois | 8357c1d3: mensagem 29/11, "Oi! Aqui é a Casa da Baba." 03/12 | fila de saudação sem validade |
| F14 | P1 | Placeholder da sugestão enviado ao cliente | 6bb73f77 19/11: "[definir valor e prazo do frete...]" | sugestão do Console sem trava de colchete |
| F15 | P1 | Pix e cartão com horário vencido reenviados | 3fa6ac33 21/11 10:42 "Entrega 21/11 às 09:00" | reenvio sem revalidar janela |
| F16 | P1 | Alergia sem base: 25 de 26 itens sem alérgeno | lactose 26/11 escalou | dado da dona |
| F17 | P0 | Não vende: `NivelSugestao=0` em produção | zero oferta de molho com massa, tamanho família, encomenda de Natal; zero retomada de carrinho | `PromptAtendimento.cs:22-24` ("Só sugira quando o cliente perguntar") |
| F18 | P0 | Nada proativo no site | sessão sem contexto, sem saudação, sem retomada de carrinho com telefone | front `chat.js:50` manda `{}` |
| F19 | P1 | Site: fechar o painel perde a resposta; textos dizem "a equipe responde" | `site-chat.js:59,100,128,130` | front |
| F20 | P2 | Loop com robô de terceiro custa 10 turnos | 78403f7e 05/11 | sem detector de bot |
| F21 | P0 | Sem régua: eval nunca rodou com IA real desde 01/10 | sem chave de modelo; fora do CI | #3449 fatia 0 bloqueada |

O que funciona e fica: recusa de operadora e vendedor, encerramento às 24 h, avisos de pagamento e status, recibo, travas de dinheiro no banco.

## 4. Estratégia

Regra: **nenhuma mudança de prompt, guarda ou turno entra sem régua antes e depois.** São duas réguas: (a) sem chave de modelo, o replay offline das conversas reais na guarda, na finalização e nos portões, que são código determinístico (cobre F1, F2, F4, F6, F7, F8); (b) com chave, o eval da bancada que já existe (`scripts/homologacao/eval_agente.py`). Usar a chave de produção exige GO (D12).

Os episódios de 45 dias atravessam várias correções (retomada 60 s até a #3414 de 28/11; frase da Thatiane até a #3379 de 26/11). Desde 26/11 houve pouquíssima conversa real: o que foi corrigido depois não está provado nem refutado. Cada item da Onda 1 começa por um Red com a conversa real; sem Red, o item sai.

Rastreio: a nova ordem entra como comentário na #3449 (e nas #3129, #2993, #2915, #3067, #2215), sem pacote paralelo.

### Onda 0. Régua de venda (antes de tudo)

1. Chave do modelo no CI e na bancada (decisão do Felipe, P1 abaixo).
2. Eval de venda com 30 casos sintéticos inspirados nestas conversas (nome e telefone conferidos por grep antes do commit), k=3: Natal com multiplicação (F1), "faz por aqui" (F9), cancelar (F7), fora da área com retirada (F5), alergia (F16), carrinho do site, terceiro e robô (F20), cliente recorrente, cliente que desiste após link.
3. O eval confere: pedido gravado com total certo, link enviado, número de saídas para a equipe, frase proibida ao cliente de compra ("vou avisar", "encaminhar", "já te confirmo"), e se houve oferta (par massa e molho, tamanho, data).
4. Medida de produção semanal: conversas, pedidos do Assistente, saídas por motivo, tempo até o link.

Aceite: linha de base medida (espera-se perto de 0% de fechamento) e o eval no CI das mudanças do Assistente.

### Onda 1. Destravar o fechamento (P0, cada item uma PR pequena, com caso Red no eval)

| Item | Falhas | Mudança |
|---|---|---|
| 1a | F1 | Só se der Red: guarda aceita a soma dos preços devolvidos pelas ferramentas no turno (o múltiplo já passa) |
| 1b | F2 | Guarda de frete lê o frete combinado gravado na comanda (#3129) |
| 1c | F3 | Fora da Onda 1: só vigiar (0 ocorrências desde 25/11) |
| 1d | F4 | Fim da promessa vazia: o Assistente diz o que vai fazer ele mesmo; a equipe é avisada em silêncio, com prazo real; sem resposta humana, ele volta com alternativa |
| 1e | F5 | Prompt deixa de mandar escalar fora da área; ferramenta de retirada (se P2 = sim); 17 zonas no `FreteZona` (conferir se cabem) |
| 1f | F7 | Ferramenta de cancelar pedido não pago (#2993); desistência para os lembretes |
| 1g | F6 | Prova da #3652 numa conversa do site; textos do site sem "a equipe responde" |
| 1h | F8 | Ferramenta devolve fato estruturado, nunca o texto financeiro; comanda cancelada não é reaproveitada |

Aceite (em 30 casos, pass^3): fechamento com total certo em 24 ou mais; 0 casos com frase proibida ao cliente de compra; saídas para a equipe por guarda ou teto em no máximo 1. Produção fica como observação (volume baixo demais para aceite).

### Onda 2. Vendedor

1. `NivelSugestao` de Discreto (0, padrão) para Ativo: é configuração, não código; trocar assim que houver régua e medir. Roteiro de venda no prompt: entender a ocasião (almoço, visita, Natal), sugerir o par (massa com molho), tamanho pela quantidade de pessoas, fechar com pergunta de duas opções, nunca empurrar link a quem pediu para fazer pela conversa.
2. Munição definida pela dona (P4): o que pode oferecer (combo, frete grátis acima de um valor, encomenda de Natal com data limite).
3. Mensagens padrão do #3449 (resumo, foto, cardápio) disparadas pelo código na etapa certa.
4. Alérgenos e ingredientes cadastrados (dona) para responder alergia com segurança.

Aceite: eval com oferta em 70% ou mais dos casos de compra, sem frase proibida; ticket médio medido.

### Onda 3. Proativo

1. Site: o front manda página, produto e carrinho na sessão; a IA abre com saudação ligada ao contexto; retomada do carrinho com telefone e aceite.
2. WhatsApp: um único lembrete útil quando o link vence (no lugar de 3) e retomada de carrinho, só dentro da janela de 24 h, com teto de mensagens proativas por contato e por dia e opt-out. Recompra fica fora até haver modelo aprovado pela Meta (#3449 fatia 7): pela ponte WPPConnect o risco é bloqueio do número (P5).
3. Registrar a resposta dada pelo celular (#2915) para a IA não ficar cega.

Aceite: conversões do site e recompra medidas em produção 2 semanas após o deploy.

### Onda 4. Arquitetura (pacote #3449 fatias 4 a 6)

O modelo escolhe a ação; o código escreve fato (preço, frete, prazo, link). Troca de modelo só pelo eval.

## 5. Decisões do Felipe

| # | Pergunta | Assumido se não houver resposta |
|---|---|---|
| P1 | Libera a chave do modelo para o eval no CI (custo estimado abaixo de US$ 1 por rodada)? | Sem chave a Onda 0 não mede; Onda 1 segue só com teste de unidade |
| P2 | Retirada no endereço da Casa é permitida? Em que horários? | Não oferecer retirada |
| P3 | Cadastrar as 17 zonas de frete aprovadas em 03/12? | Sim, pelo Console, sem pedido real |
| P4 | O que o Assistente pode oferecer para fechar (combo, frete grátis acima de X, Natal)? | Só sugestão de par e tamanho, sem desconto |
| P5 | Mensagem proativa no WhatsApp só a quem conversou nas últimas 24 h? | Sim (risco de bloqueio da ponte) |

## 6. Limites

- Mapa do backend montado por busca pontual; o agente de mapa estourou o teto sem entregar. Ordem exata dos 11 portões e lista completa das 23 ferramentas vêm do estudo de 28/11, não foram relidas hoje.
- Volume baixo (139 mensagens de cliente em 30 dias): percentuais de produção são indicativos.
- Nenhum teste com IA real foi rodado hoje (sem chave).
