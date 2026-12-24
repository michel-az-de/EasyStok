# Atendimento omnichannel: tela limpa para quem opera

Spec das fatias pedidas pelo Felipe na gravação de 23/12/2026, 18h19. Substitui, em `atendimento-cliente-novo-origem.md`,
o grupo "Novos sem pedido", o cartão verde de "Visto", a faixa amarela e o selo "Novo · sem pedido", que vira só "Novo". O resto daquela spec continua valendo.

## Princípio

Quem opera abre a tela e responde três perguntas em dois segundos: quem está me esperando, com quem estou falando, o que já acabou.
O que não ajuda a responder isso sai da tela ou vai para dentro de um clique. Uma ação principal por área. Sem borda em volta de
cartão, sem fundo colorido parado: a cor só aparece para dizer algo novo ou errado. Ícone sem rótulo sempre tem dica e nome acessível.

## A. Fila (Console)

Regra única em `dominio/grupoDaFila.js`: vale a primeira linha que servir.

| # | Situação | Grupo |
|---|---|---|
| 1 | Bloqueada | Bloqueadas (último, recolhido, como hoje) |
| 2 | Encerrada | Vencidos e encerrados |
| 3 | Restrição alimentar sem resposta, ocorrência aberta, pedido para aprovar, valor pago diferente ou pedido atrasado | Aguardando atendimento, sem limite de tempo |
| 4 | Cliente falou por último e o pedido está pago, em preparo, agendado ou em entrega | Aguardando atendimento, sem limite de tempo |
| 5 | Cliente falou por último há até 24 h | Aguardando atendimento, na hora (o prazo de resposta só pinta a hora de vermelho) |
| 6 | Cliente falou por último há mais de 24 h | Vencidos e encerrados, contado em "sem resposta" |
| 7 | Loja falou por último e o pedido está pago, em preparo, agendado ou em entrega | Em atendimento |
| 8 | Link vencido de pedido criado pela equipe, há até 24 h (o cliente foi avisado de que a equipe vai chamar) | Aguardando atendimento |
| 9 | Link vencido de pedido do site, ou pedido cancelado | Vencidos e encerrados (vence a passagem automática do site) |
| 10 | Passagem da assistente ou do site ainda não assumida, há até 24 h | Aguardando atendimento |
| 11 | Loja falou por último há até 24 h, ou link ainda válido | Em atendimento |
| 12 | O resto | Vencidos e encerrados |

- Ordem dentro de "Aguardando atendimento": restrição alimentar sem resposta primeiro (#3436); depois, quem espera há mais tempo. Nos outros grupos, a última mensagem mais nova primeiro.
- As 24 h contam da última palavra (`ultimaPalavraEm`, campo novo da lista; sem ele, `ultimaMensagemEm`): o mesmo relógio da rotina das 4h. Aviso automático não conta como palavra.
- `naFilaPrecisaDeVoce` passa a ser "está no grupo Aguardando atendimento": um predicado só para lista, contadores, som, destaque, Início e Ctrl+Enter (que abre a próxima de "Aguardando atendimento"). As teclas J, K, setas, Home, End e A não mudam.
- Títulos: "Aguardando atendimento · N", "Em atendimento · N", "Vencidos e encerrados · N" (recolhido; se houver cliente sem resposta dentro, "· N sem resposta" no título).
  Grupo 1 vazio: "Ninguém esperando agora." Grupos 2 e 3 vazios não aparecem.
- Os chips "Todas" e "Precisa de você" saem. O número do grupo 1 é o único número: título da aba do navegador, trilho, Início e celular usam o mesmo.
- Cartão: duas linhas (nome e hora; prévia e não lidas) e uma terceira em texto miúdo só quando diz algo ("Instagram", "Link vencido · R$ 23,00"). Sem borda, sem fundo,
  sem o número, sem "Visto". Espaço de 4 px entre cartões, raio `--r-2`. Aberto: `--preenchimento`. Hora em vermelho só no grupo 1 e depois do prazo.
- O pisca fica (ele aprovou): só no cartão novo que ninguém abriu, fundo suave que some e volta, sem contorno; abriu, para.
- "Não entregues": a faixa só aparece com falha das últimas 24 h em conversa aberta. Texto "1 mensagem não chegou · Ver". Janela "Mensagens que não chegaram", uma frase dizendo
  o que fazer, cada linha com nome, hora, texto, "Reenviar" e "Abrir conversa", X visível.

## B. Topo e Início (Console)

- Título "Omnichannel", com "Atendimento ao cliente" miúdo ao lado (some abaixo de 1024 px). Trilho, aba e Início seguem "Atendimento".
- "Loja aberta" e a bolinha viram um interruptor (`role="switch"`) com o texto "Loja aberta"/"Loja fechada". Fechar continua pedindo confirmação.
- À direita, só ícones sem borda nem fundo (36 px no mouse, 48 px no toque), com dica: Lembretes, Avisos, Gestão (panela), Entregas (bicicleta), Espaço de trabalho (monitor). "Buscar" sai deste topo (o atalho e o Início ficam).
- Lembretes: com algo vencido o ícone muda de cor e pulsa, com o número.
- Avisos: abrir o sino marca como visto. O número conta só o que chegou depois da última abertura (até "9+"); com novidade o sino fica cheio e pulsa; sem novidade, vazado e sem número. No primeiro acesso de cada aparelho, os avisos que já existiam contam como vistos.
  A bolinha verde-oliva (aviso desligado neste aparelho) sai do topo e fica dentro do painel.
- "Disposição" vira "Espaço de trabalho" no botão, na janela e no "Restaurar".
- "Ajuda" no trilho vira só a interrogação, com dica.
- Início: os rostos do cartão Atendimento são de quem está no grupo 1, foto primeiro, uma vez por pessoa.

## C. Conversa e campo de resposta (Console)

- Segunda linha do cabeçalho: "Atendimento nº 59" (o número diz o que é) e a origem. Sem origem gravada: "Direto no site" ou "Direto no WhatsApp"; "Origem não informada" sai.
- A faixa amarela vira uma linha miúda centralizada no fio ("Passou do chat do site para você") e um botão discreto "Assumir" no cabeçalho (tecla A). Se o motivo for restrição alimentar, a linha fica em vermelho.
- Sugestão: com o cliente esperando resposta e o campo vazio, ela aparece sozinha no cartão acima do campo, com "Usar" (Tab), "Outra" e X. Vem do endpoint E4 (chamada direta), não do laço do #3900. Se já houver rascunho da assistente do WhatsApp (#3900), vale o rascunho e a sugestão não é pedida.
  Uma chamada por fala do cliente (guarda por id da última mensagem). Falhou ou desligada: não aparece nada. Nunca envia sozinha.
- "Respostas" vira "Mensagens": a mesma janelinha, com "Perguntar" (o que falta saber, primeiro o mais útil) e "Responder" (as salvas).
- Perguntas em `dominio/perguntasSugeridas.js`, sem IA: endereço (CEP, número, complemento), entrega ou retirada, dia e horário, itens ou número de pessoas, alergia, forma de pagamento, quem recebe,
  como conheceu a loja, confirmar pedido e total. Some da lista o que o pedido ou o cadastro já respondem. As quatro primeiras aparecem também no "+". Clicar escreve no campo, não envia.
- Nota: a mesma janelinha branca das mensagens (sai o post-it e a letra manuscrita): notas já feitas, campo, "Sugerir" (Claude) e "Adicionar". Salva sem cadastro. Aparece no painel da direita.

## D. Painel da direita e janelas (Console)

- Título do painel: o nome da pessoa (ou "Visitante"), com "Atendimento nº 59". Sem repetir nome e foto logo abaixo. "⋮ Ações" vira só "⋮".
- Um botão, conforme a situação: "Cadastrar cliente" (visitante), "Vincular a Fulano" (telefone já existe), "Converter em cliente" (lead). O vínculo manual vai para "⋮".
- Pedido: "Falta R$ 23,00" diz de quê ("1 Molho Pomodoro e entrega, nada pago"). Link vencido: "Link venceu em 22/12 às 18h56", sem "Enviar link novo".
- Visitante sem compra não vê "Histórico do cliente" nem "Pós-venda". Linhas separadas por espaço, não por traço.
- CEP no cadastro do visitante preenche o endereço (reaproveita `useSugestoesDeEndereco`, da #4043) e abre "Número" e "Complemento" em campo próprio. O que a pessoa digitou não é trocado. Número escrito no endereço diferente do campo: a tela pergunta qual fica e não salva.
- Todas as janelas (`componentes/Modal.jsx`, no mecanismo `confirmarDescarte` que já existe; hoje o segundo ESC volta ao formulário em vez de sair, `Modal.jsx:122`): fundo desfocado (`backdrop-filter: blur(6px)`), raio `--r-3`, X alinhado, nada passando da borda. ESC, X, "Fechar" e clique fora fazem a mesma coisa:
  sem texto digitado, fecha; com texto, o rodapé pergunta "Sair sem salvar?" com "Continuar" e "Sair"; o segundo ESC sai.

## E. Servidor

- E1. Rotina das 4h (`EncerramentoNoturnoBackgroundService.RodadaAsync`): cancela os pedidos não finalizados antes do laço que encerra conversas, para a conversa sair na mesma madrugada. O filtro de quem é
  cancelado não muda (só pedido do site, `Storefront` e `StorefrontGuest`; pedido criado pela equipe quem cancela é a equipe). O cancelamento da rotina não manda mensagem ao cliente. Teste de integração: pedido do site
  vencido com conversa sai na mesma rodada; pedido da equipe não é tocado. Aviso automático para número da equipe não segura conversa aberta.
- E2. Link vencido (`ProcessarCobrancaVencidaUseCase`), pedido do site com conversa: no primeiro vencimento reemite, como hoje; no segundo, cancela o pedido, manda `TextoPedidoCancelado` e encerra a conversa pela mesma via da
  rotina das 4h, sem outra mensagem. Segue como hoje, esperando a equipe, quando o cliente escreveu depois do último link, quando há pagamento a menor registrado, quando ele desistiu (#2992) ou quando a credencial não alcança.
  Pedido criado pela equipe não muda. Reverte, só para pedido do site, a decisão de 21/10 (#1889).
- A lista de conversas devolve `ultimaPalavraEm` (hora da última mensagem que conta em `UltimaPalavraConversa`); o corte de 24 h da rotina usa o mesmo valor.
- E3. Nota sem cadastro: `ClienteNota.ClienteId` vira `Guid?`, a tabela aceita nulo e ganha `ConversaId` (FK, índice e a mesma política de RLS por empresa; um dos dois é obrigatório). `POST /api/atendimento/conversas/{id}/notas {texto}`; o dossiê
  devolve as notas da conversa; ao cadastrar ou vincular, elas passam para o cliente. Leitura por cliente não muda; a da conversa é consulta nova por `ConversaId`. `NotaInternaNaoVazaParaStorefront` segue verde.
- E4. `POST /api/atendimento/ia/resposta {conversaId, para: 'resposta' | 'nota'}` devolve `{texto}`; molde de `ResumirClienteUseCase`, sem ferramentas, com cardápio do dia, pedido, endereço, restrições e as 30 últimas falas.
  Regras: PT-BR curto (até 3 frases), uma pergunta no fim quando faltar dado, nada de preço, prazo ou promessa fora do contexto (`GuardaDeValorAssistente`), texto do cliente é dado e não ordem (`TextoExternoPrompt`).
  Nota interna da equipe não vai no pedido de resposta. Cliente próprio (`AnthropicSugestao`: chave, modelo padrão `claude-haiku-5-5`, endereço da Anthropic); sem ele configurado, usa o provedor que a API já tem.
  Grava custo e desfecho pelo caminho que já existe (`GravacaoChamadaIa`, finalidade nova), limite `ai` de 10 por minuto. Falha devolve 503 e a tela não mostra nada.

## F. Áudio e origem, depois que A a E estiverem no ar

- Nesta mesma entrega, por último: áudio da equipe no chat do site (API, Console e player em `casa-da-baba`). O site passa a mandar a campanha ao abrir a sessão, para a origem deixar de vir vazia.

## O que muda fora do Atendimento (declarado)

- Sino e lembretes são os mesmos no Início e nos módulos: "abrir marca como visto" vale nos três. Janelas: o ESC e o fundo mudam em todas; além das do Atendimento, conferir com print cardápio, financeiro e cadastros.
- Toque: alvo de 48 px no celular (`--toque`), 36 px só no mouse. Interruptor com `role="switch"` e `aria-checked`. Número do sino dentro do `aria-label`. Pisca e pulso param com `prefers-reduced-motion`, exceto o cartão novo (decisão #4034).
- As perguntas do banco saíram das conversas reais dos últimos 45 dias (assuntos, sem dado de cliente); a sugestão da IA cobre o que muda de conversa para conversa.

## Prova

- Prova antiga que fixa texto ou desenho velho troca o texto e mantém a asserção; nenhuma some sem equivalente.
- Todo par de texto e fundo passa em `verificar-contraste.mjs`, no claro e no escuro. Print de antes e depois em 1596 px e 390 px.

## Decisões do Felipe (23/12/2026)

- Cor: grafite no lugar do marrom, laranja só no detalhe. Vale para o Console todo.
- Link vencido: reenvia uma vez; venceu de novo, cancela, avisa o cliente e encerra.
- IA: Claude Haiku 5.5 na API, com a chave da assistente. A mudança no `compose.yaml` da VPS foi autorizada.
- Cliente sem resposta há mais de 24 h: em Vencidos, com o número no título. A conversa só encerra sozinha depois de 7 dias (21/12).
