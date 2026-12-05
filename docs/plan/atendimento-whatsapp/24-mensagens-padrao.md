# 24. Mensagens padrão do Assistente: o código escreve, envia e confere (#3454)

Spec curta, 29/11/2026. Parte da #3449. Status: **Aprovado pelo dono em 29/11/2026 00:39 (BRT)**, com a opção a nas decisões P1 a P5 (marcadas na tabela de decisões). A emenda de 29/11 (banca) vale sobre o texto das fatias. O código entra só pelas fatias, cada uma na sua PR.
Origem: pedido da dona por padrão profissional e o estudo de 28/11 (`docs/dev/modelo-ideal-atendimento-2026-11-28.md`,
seções 2, 4 e 7; `docs/dev/anexos-diagnostico-harness-2026-11-28/P1-padroes-cliente.md`). Em 29/11 o dono confirmou que
"etiqueta com a comanda resumida" é o **resumo do pedido enviado ao cliente no WhatsApp**.

## Problema e objetivo

Quase tudo o que a dona pediu já existe no código. O que falha é o gatilho: a mensagem só sai quando o LLM decide chamar a
ferramenta. Medido no estudo de 28/11:

| Medida | Valor |
|---|---|
| Padrões pedidos que dependem do LLM para sair (resumo, foto, cardápio) | 3 dos 11 tipos de mensagem mapeados |
| Itens do cardápio visível com foto | 26 de 26 (o dado existe, o gatilho falha) |
| Ferramentas oferecidas ao modelo | 23 |
| Resumo no fluxo hoje | o link de pagamento só exige que alguma mensagem do cliente venha depois do resumo |
| Mensagens padrão locais enviadas até 22/11 (plano 23) | 0 |
| Recibo que chegou a cliente real até 22/11 (plano 22) | 0 |

**Objetivo:** um catálogo único de mensagens padrão, com a mesma voz e os mesmos campos, em que o LLM entende e escolhe e o
código escreve, envia e confere. Texto livre do modelo fica para gentileza e dúvida sem fato.

## Catálogo único

Quem escreve: **F** código fixo, **C** código com campos, **L** LLM. Campos entre chaves vêm do banco, nunca do modelo.
Toda saída vale só dentro da janela de 24 h (ponte WPPConnect, ver Limites). `arq` abaixo é relativo a `EasyStock.Application/Services/Atendimento/`
salvo indicação.

| # | Mensagem | Gatilho | Quem | Texto modelo | Envia se | Hoje | Falta | Teste |
|---|---|---|---|---|---|---|---|---|
| 1 | Saudação | primeira entrada da conversa; entrada só de "oi" em conversa parada | F/C | "Oi! Aqui é a Casa. Conta o que você procura que a Casa já responde por aqui." (S87, sem chave, desligado) | loja aberta; portões liberam | `SaudacaoAtendimento.cs:38` (Montar), `UseCases/Atendimento/Automacoes/DispararAutomacaoUseCase.cs:81`; solta nasce desligada em `Domain/Entities/Atendimento/RegraAutomatica.cs:83-97` | decisão de ligar a solta (D3 de 19/11 do plano 21) | snapshot do texto; "oi" em conversa parada gera 1 saída e 0 turno |
| 2 | Fora de horário | primeira entrada com loja fechada | C | "Oi! A Casa não está atendendo agora. Pode deixar seu pedido por aqui, e a Casa responde quando abrir." (S87, sem chave, desligado) | loja fechada | `Domain/Enums/Atendimento/GatilhoAutomacao.cs:10` (ForaDoHorario), `RegraAutomatica.cs:96` com o texto padrão em `:80-81` | `{proximo_horario}` não existe no código: fora da S87 (emenda, ponto 10) | ~~caso de loja fechada com horário preenchido~~ (sem `{proximo_horario}`, ponto 10) |
| 3 | Cardápio em imagem | pedido de cardápio dito pelo cliente | C | legenda: o link do cardápio | imagem cadastrada; senão texto com link | `Ferramentas/EnviarCardapioImagemFerramenta.cs:11`; recusa repetir em `:54,62` | gatilho pelo código; some sem `CardapioImagemUrl` | cliente pede cardápio: 1 imagem; sem imagem: texto com link |
| 4 | Cardápio por palavra | entrada só "cardápio" | C | "Aqui está nosso cardápio: {link}" | link configurado | o valor existe no enum, o classificador ainda não devolve (`ClassificadorDeMensagemCurta.cs:12-14`); o gatilho não existe (`Domain/Enums/Atendimento/GatilhoAutomacao.cs:25` termina em 8) | S77 do plano 21, adiada (D1 de 19/11) | ver S77 |
| 5 | Foto de produto | cliente pergunta de um item | C | legenda: "{item}, {preco}" | item com foto; até 3 por turno | `Ferramentas/EnviarFotoProdutoFerramenta.cs:25,55` | gatilho pelo código; hoje o modelo oferece e o cliente aceita | pergunta de item com foto gera a foto; item sem foto não gera |
| 6 | **Resumo do pedido** | pedido criado e conferido | C | imagem com itens, total, entrega e janela; legenda: "Pedido {pedido}. Está tudo certo? Responda 1 para confirmar ou 2 para alterar." | pedido do cliente da conversa; ainda sem resumo | `ResumoPedidoAtendimento.cs:34-35` (legenda), `Ferramentas/EnviarResumoPedidoFerramenta.cs:29`; quem chama é o LLM (`RoteiroAtendimento.cs:78`) | o código enviar na etapa (emenda à S73, abaixo) | pedido criado sem chamada do modelo: resumo sai 1 vez; reenvio não duplica |
| 7 | Pedido de confirmação | logo após o resumo | C | parte da legenda do resumo (linha 6) | resumo enviado | `Ferramentas/EnviarLinkPagamentoFerramenta.cs:52-54`: qualquer entrada depois do resumo conta como ok | resposta afirmativa de verdade (1, "sim", "pode") | "e o prazo?" depois do resumo não libera o link; "1" libera |
| 8 | Link de pagamento | ok do cliente | C | "Aqui está o link do pagamento do pedido {pedido}: {link}. Vale até {validade}." | ok afirmativo; pedido não pago nem finalizado | `Ferramentas/EnviarLinkPagamentoFerramenta.cs:52-54`; texto exato do link: não conferido | só depende da linha 7 | link vencido gera novo; pago não gera |
| 9 | Pagamento confirmado e recibo | pagamento confirmado | C | "Oi, {nome}! Pagamento recebido do pedido {pedido}: {itens}, total {total}, {forma_pagamento} em {data}. Pronto para {faixa}." | evento de pagamento | `Domain/Entities/Atendimento/RegraAutomatica.cs:55-56`, `Events/Atendimento/AutomacoesAtendimentoHandlers.cs:114`; imagem do canhoto pelo app: plano 22, `CanhotoPedidoCliente.cs` (linha não conferida) | itens, total, forma e data no texto; pós-merge da #3190 | texto traz os 5 campos; pago duas vezes envia 1 |
| 10 | Em preparo | status Preparando | C | "Seu pedido nº {{ numero }} entrou em preparo." | aviso ligado pelo cliente | `Events/Pedidos/Handlers/NotificarClienteStatusPedidoHandler.cs:56` | template do seed (S95): texto novo na sintaxe do seed | status gera 1 aviso |
| 11 | Saiu para entrega | status SaiuParaEntrega | C | "Seu pedido nº {{ numero }} saiu para entrega. Previsão: {{ previsao }}." | idem | `...StatusPedidoHandler.cs:57` | template do seed (S95); `{{ previsao }}` não existe no modelo da Meta, ver aceite da S95 | idem |
| 12 | Pronto para retirada | status Pronto, pedido de retirada | C | "Seu pedido está pronto para retirar na loja." (S88, sem chave: `{pedido}` e `{loja}` não são preenchidos por `AvisoStatusPedidoCliente.cs:145-153`) | pedido de retirada | `...StatusPedidoHandler.cs:59,66` ("Seu pedido está pronto." para todos) | texto próprio para retirada, lido de `Pedido.Modalidade` (S88) | retirada e entrega geram textos diferentes |
| 13 | Atraso | prazo estourado | C | "Oi, {nome}. Seu pedido {pedido} vai atrasar. Nova previsão: {previsao}. Desculpe!" (a previsão só existe depois da S90) | dentro da janela de 24 h | issue #2217 aberta; `Services/Notifications/PrazoEstouradoEvento.cs` existe, uso não conferido | ligar o evento ao cliente | prazo estourado gera 1 aviso, sem repetir |
| 14 | Entregue | status Entregue | C | "Seu pedido nº {{ numero }} foi entregue. Bom proveito!" | sempre (sem checar preferência) | `...StatusPedidoHandler.cs:58,31`; pós-entrega `AutomacoesAtendimentoHandlers.cs:159` | template do seed (S95): texto novo na sintaxe do seed | 1 aviso por entrega |
| 15 | Cancelado | status Cancelado | F | "Seu pedido foi cancelado. Fale com a loja se precisar de ajuda." (como já está em `MensagemDaComanda`) | sempre | `...StatusPedidoHandler.cs:59,67` | texto no catálogo | 1 aviso |
| 16 | Agradecimento e despedida | "obrigada"; conversa encerrada | C | "Por nada, {nome}! Qualquer coisa é só chamar." | última saída não termina em "?" | o valor existe no enum, o classificador ainda não devolve (`ClassificadorDeMensagemCurta.cs:12-14`); encerramento em `AutomacoesAtendimentoHandlers.cs:71` | gatilho de agradecimento (S76, adiada) | ver S76 |
| 17 | Encaminhamento para a equipe | escalada | C | "{nome}, vou passar você para a equipe. Já te respondem por aqui." (a promessa só vale depois da S91) | escalada feita | `UseCases/Atendimento/EscalarConversaUseCase.cs:63-65` grava a mensagem como saída com autor Sistema; se chega ao cliente: não conferido | mensagem ao cliente, uma por escalada | escalar gera 1 aviso ao cliente |

Os textos 10, 11, 14 e 15 já existem como modelos S13 e como a linha única de `MensagemDaComanda` (`...StatusPedidoHandler.cs:64-68`);
o texto dos modelos S13 no banco não foi medido (P1). A tabela acima propõe o texto padrão; a regra de quem vence é a do ponto 4 da emenda (a dona edita `RegraAutomatica` na tela Respostas automáticas; o template do seed é protegido por `AtualizadoPor`; `MensagemDaComanda` é texto fixo no código, sem edição pela dona).

## Emenda à S73 do plano 20: quem dispara o resumo

**Hoje (S73):** `criar_pedido` cria o pedido e a ferramenta `enviar_resumo_pedido` é chamada pelo LLM (`20-processo-de-atendimento.md:74-79`).
**Proposta:** depois de `criar_pedido` com sucesso, o **código** envia o resumo (imagem, D2 = a, sem mudança) e a ferramenta fica como
reenvio ("manda de novo"). O LLM continua entendendo o pedido e escolhendo `criar_pedido`; o código escreve, envia e confere.
A emenda **não toca** em D1 (saudação sem link), D2 (imagem) nem D3 (comanda só se pedir) do plano 20. A S74 passa a exigir
resposta afirmativa, não qualquer mensagem (linha 7). A troca fica nas decisões P1 e P2; sem ela, vale a S73 como está.

## O que reaproveita e o que acrescenta

| Vem de | O que reaproveita | O que o 24 acrescenta |
|---|---|---|
| Plano 15 e 16 (avisos, automações) | `RegraAutomatica` por gatilho, tela Respostas automáticas, `NotificarClienteStatusPedidoHandler` | Um catálogo único com os textos padrão e campos, em vez de espalhados |
| Plano 21 (S75, S78) | Saudação solta, `ClassificadorDeMensagemCurta`, medidor | Nada novo; S76 e S77 seguem adiadas |
| Plano 22 (canhoto) | Imagem do canhoto pelo celular da dona | Recibo em texto com campos dentro da janela (linha 9) |
| Plano 23 (S79 a S86) | Mensagem padrão local, lista no botão Respostas, edição em Gestão | Mensagem **automática** por evento; o 23 é só ação humana, 7 dias (`23-atendimento-coerente.md:37`) |
| Plano 20 (S73, S74) | Resumo em imagem, link só depois do resumo | Código envia o resumo; ok afirmativo; foto e cardápio disparados por código |

Não duplica: tabela `modelos_mensagem` e modelo local ficam no plano 23; aqui o catálogo é em código, salvo os textos 10, 11 e 14 (seed, S95), e as regras já existentes.

## Fatias (a partir de S87)

Tier pela regra do CLAUDE.md: baixo só para spec S ou P de plano aprovado; migração, prompt, guarda e fluxo do turno são alto.
Fatia que mexe em prompt ou guarda só entra depois de o eval rodar de verdade (fatia 0 da #3449, depende da chave do modelo).

| Fatia | Escopo | Aceite (teste) | Tier | Ordem |
|---|---|---|---|---|
| S87 | Catálogo em código das linhas 1, 2 e 15: chaves, texto padrão e campos, lidos pelos avisos de `RegraAutomatica` e pela `MensagemDaComanda` (`EasyStock.Application/Events/Pedidos/Handlers/NotificarClienteStatusPedidoHandler.cs:64-68`). Os textos 10, 11 e 14 saem daqui e viram a S95. ~~Amplia as chaves aceitas (`ModeloTextoAtendimento.Variaveis`) POR GATILHO: `{loja}`, `{proximo_horario}` etc.~~ Emenda, ponto 10: a S87 ficou SEM chave nova. O padrão de PrimeiroContato e ForaDoHorario, que antes da S87 era nulo (`RegraAutomatica.cs:72` em `e2378bef9`, o `_ => null`), nasce DESLIGADO, com texto sugerido. | snapshot de cada texto (feito como asserção do texto literal); padrão novo de PrimeiroContato e ForaDoHorario desligado, provado por teste de `RegraAutomatica.Padrao`; ~~chave fora do gatilho recusada; chave nova renderiza~~ (sem chave nova, ponto 10: o teste prova que os dois textos não têm chave e renderizam com dicionário vazio); as respostas prontas seguem com as 3 chaves atuais; a edição da dona vence pelo mecanismo da regra: a regra salva substitui o padrão, que não é gravado (`RegraAutomatica.cs:83-97` e `AutomacoesUseCases.cs:28`); ~~texto de `MensagemDaComanda` em uma linha~~ já é uma linha (`NotificarClienteStatusPedidoHandler.cs:67`) e não muda | baixo | 1 |
| S88 | Pronto para retirada com texto próprio (linha 12), lido pela `MensagemDaComanda`. O evento não traz a modalidade (`EasyStock.Application/Events/Pedidos/PedidoMudouStatusEvent.cs:24-33`): a fatia lê a modalidade do pedido, sem mudar o contrato do outbox | retirada e entrega geram textos diferentes; texto de uma linha; contrato do evento intacto; molde em `EasyStock.Application.Tests/Events/Pedidos/NotificarClienteStatusPedidoHandlerTests.cs` | ALTO (migração `20261129115746_AddModalidadeDoPedido`, #3466, PR #3469; absorve o E2-01 da #2944) | 2 |
| S89 | Recibo em texto com itens, total, forma e data (linha 9), no aviso de pagamento. Amplia as chaves aceitas no gatilho PagamentoConfirmado: `{itens}`, `{total}`, `{forma_pagamento}`, `{data}` | texto traz os 5 campos; pago duas vezes envia 1; chave fora do gatilho é recusada ao salvar; chave nova renderiza com valor; "Pagamento confirmado" nasce ligado para a loja que nunca gravou a regra (`RegraAutomatica.cs:83-97`), então: Red com campo vazio provando que o aviso ainda sai (ou cai no texto atual), e teste de que a regra gravada pela loja mantém o texto dela (a regra salva vence, `RegraAutomatica.cs:83-97` e `AutomacoesUseCases.cs:28`). Item de pós-merge, exige GO do dono (pagamento real e mensagem a cliente real): fechar o pós-merge da #3190 com 1 pedido real | baixo | 3 |
| S90 | Aviso de atraso ao cliente, dentro da janela (#2217, linha 13) | prazo estourado gera 1 aviso, sem repetir; fora da janela não envia | alto (aviso automático novo, ADR-0062) | 4 |
| S91 | Mensagem ao cliente ao encaminhar para a equipe (linha 17) | escalar gera 1 aviso ao cliente | alto (aviso novo) | 5 |
| S92 | Resumo enviado pelo código depois de `criar_pedido` (emenda à S73) | pedido sem chamada do modelo gera 1 resumo; reenvio não duplica | alto (fluxo do turno), só depois do eval | 6 |
| S93 | Ok afirmativo no link de pagamento (linhas 7 e 8) | "e o prazo?" não libera; "1" e "sim" liberam | alto (guarda), só depois do eval | 7 |
| S94 | Foto do item e cardápio disparados pelo código quando o cliente pergunta (linhas 3 e 5) | pergunta de item com foto gera a foto; sem foto, não | alto (fluxo do turno), só depois do eval | 8 |
| S95 | Textos 10, 11 e 14 (em preparo, saiu para entrega, entregue): templates globais gravados no banco pelo seed (`EasyStock.Api/Data/NotificacoesGlobaisSeed.cs`: em preparo 717-724, saiu para entrega 751-758, entregue 760-767; sintaxe `{{ numero }}`). Sobe a versão do seed, que roda no startup (`EasyStock.Api/Startup/StartupMigrationsAndSeed.cs:288`) | snapshot dos 3 textos na PR; coerência com o modelo da Meta: o `pedido_saiu` só tem os parâmetros `{{ nome }}` e `{{ numero }}` (`NotificacoesGlobaisSeed.cs:758`), então `{{ previsao }}` no texto livre não pode ser exigido no modelo, ou a fatia ajusta o modelo, e o teste prova que o corpo e os parâmetros combinam; template editado pela dona não é sobrescrito (`AtualizadoPor != AutorSistema`, `NotificacoesGlobaisSeed.cs:100`); só troca se a versão subir (`NotificacoesGlobaisSeed.cs:108`); depois do deploy, saúde do serviço, erros recentes e log do seed | alto (subida de versão do seed, escrita em banco no deploy), fora deste incremento | 9 |

S87 a S89 não dependem do eval e vão primeiro. S95 é tier alto e fica fora deste incremento: só entra depois da aprovação do tier alto. S92 a S94 formam um pacote de turno e só entram juntos com casos de regressão no eval.

## Emenda de 29/11 (banca)

A banca de 29/11 conferiu S87 a S89 contra o `origin/master` (`e2378bef9`). Cada `arquivo:linha` abaixo foi lido nesse commit. As citações de `RegraAutomatica.cs` foram remedidas em `9a77e823b`.

1. **Os textos 10, 11 e 14 não são código.** São templates globais gravados no banco pelo seed (`EasyStock.Api/Data/NotificacoesGlobaisSeed.cs`: 717-724, 751-758 e 760-767; sintaxe `{{ numero }}`), que roda no startup (`EasyStock.Api/Startup/StartupMigrationsAndSeed.cs:288`) e só troca o template se a versão subir (`NotificacoesGlobaisSeed.cs:108`; as linhas `StartupMigrationsAndSeed.cs:108-111` citadas no pedido são o erro de migração fora de ordem, outro assunto). Saem da S87 e viram a **S95**, tier alto (subida de versão do seed, escrita em banco no deploy). A S87 fica com os textos de `RegraAutomatica` e de `MensagemDaComanda`.
2. **Padrão desligado.** Antes da S87, `RegraAutomatica.Padrao` devolvia nulo para PrimeiroContato e ForaDoHorario (o `_ => null`, `RegraAutomatica.cs:72` em `e2378bef9`). O padrão novo dessas duas nasce DESLIGADO, com teste, para nenhuma loja passar a enviar mensagem só por causa do deploy.
3. **Chaves por gatilho.** Chave conhecida sem valor faz `Renderizar` lançar `VariavelSemValorException` (`ModeloTextoAtendimento.cs:25`). As chaves novas são aceitas POR GATILHO, na S87 e na S89. Testes: chave fora do gatilho é recusada ao salvar (ex.: `{itens}` em PrimeiroContato); chave nova renderiza com valor no gatilho certo. Quem chama `ChavesDesconhecidas` hoje: `RegraAutomatica.cs:36` e `RespostaPronta.cs:43`. Antes de mudar, rever os dois. As respostas prontas seguem com as 3 chaves atuais.
4. **A edição da dona vence, por dois mecanismos.** Em `RegraAutomatica`, o padrão não é gravado e a regra salva o substitui (`RegraAutomatica.cs:83-97` e `AutomacoesUseCases.cs:28`). Nos templates, a proteção é `AtualizadoPor != AutorSistema` (`NotificacoesGlobaisSeed.cs:100`). O aceite de S87 e S89 vale pelo primeiro; o da S95, pelo segundo.
5. **Uma linha só.** Todo texto de `MensagemDaComanda` (inclusive Cancelado e retirada) fica em UMA linha, porque passa como `{{ mensagem }}` do modelo `pedido_atualizado` (`NotificacoesGlobaisSeed.cs:734-737`).
6. **S88 e a retirada.** O evento não diz se o pedido é de retirada (`PedidoMudouStatusEvent.cs:24-33`). A fatia lê a modalidade sem mudar o contrato do outbox. Molde de teste: `EasyStock.Application.Tests/Events/Pedidos/NotificarClienteStatusPedidoHandlerTests.cs`.
7. **S88 virou tier alto (decisão do dono em 29/11: "S88 com a opção a, criar o campo").** A fatia criou a coluna `Modalidade` em `pedidos` (int não nulo, default 0 no banco; migração `20261129115746_AddModalidadeDoPedido`) e absorveu o E2-01 da #2944 (issue #3466, PR #3469). O texto entregue é "Seu pedido está pronto para retirar na loja.", sem chave: a linha 12 prevê `{pedido}` e `{loja}`, que `AvisoStatusPedidoCliente.cs:145-153` não preenche. Nenhum produtor grava Retirada ainda; o texto só chega ao cliente quando a E2 entregar a opção.
8. **S89 e o pagamento confirmado.** O aviso nasce ligado para a loja que nunca gravou a regra (`RegraAutomatica.cs:83-97`). Aceite: Red com campo vazio provando que o aviso ainda sai (ou cai no texto atual), e teste de que a regra gravada pela loja mantém o texto dela. Fechar o pós-merge da #3190 com 1 pedido real vira item de pós-merge que pede GO do dono (pagamento real e mensagem a cliente real).
9. **Validação.** Snapshot do texto na PR; depois do deploy, saúde do serviço, erros recentes e log do seed. Ver o texto novo sem escrever não prova nada.
10. **Decisão do dono, 29/11 (variante A).** O dono respondeu "Só com {nome}" e isso foi tratado como teto. O levantamento refutou a premissa: `{loja}`, `{proximo_horario}` e o `{pedido}` do Cancelado só existiam neste catálogo, nada no código os preenche, e usar o nome do perfil para desconhecido contraria `DispararAutomacaoUseCase.cs:114` (só cliente com pedido tem primeiro nome). Por isso a S87 ficou SEM chave: PrimeiroContato e ForaDoHorario ganham padrão desligado e sem chave; o Cancelado segue como está. Ficam riscados no aceite: chave fora do gatilho recusada, chave nova renderizando e snapshot de chave. Chaves novas por gatilho ficam fora da S87.

Não conferido: quais gatilhos cada chave nova atende (o catálogo manda; a validação por gatilho ainda não existe).

## Medida de resultado (fim)

Em 14 dias, por loja: resumos enviados pelo código sobre pedidos criados (meta: todos), links liberados sem ok afirmativo (meta: 0),
recibos enviados sobre pagamentos confirmados e avisos de atraso enviados. Parada: duas semanas sem nenhum resumo enviado pelo
código reabrem a decisão P1.

## Fora do escopo e limites

- **S76 e S77** seguem adiadas pela D1 de 19/11 do plano 21 (decididas com o número da aba Uso). Aqui só aparecem como decisão pendente (P3).
- **Aviso fora da janela de 24 h** e **recursos nativos da Meta** (botões, lista, pedido com Pix, modelos aprovados) ficam fora
  enquanto a loja usa a ponte WPPConnect (ADR-0062, emendas de 26/10 e 22/11). Confirmação por "1 ou 2" usa opções numeradas.
- Criar ou submeter modelo na Meta, disparo em massa, alérgenos e ingredientes (cadastro da dona; só 1 de 26 itens tem alérgeno).
- Etiqueta colada na embalagem (leitura "c" do estudo, não localizada no código).

## Decisões do dono (a = recomendada)

| # | Pergunta | Opções | Escolha (29/11, 00:39) |
|---|---|---|---|
| P1 | Quem dispara o resumo do pedido | a) o código envia depois de `criar_pedido` (emenda à S73) · b) segue o LLM, como hoje · c) o LLM envia e o código reenvia se faltar em 1 min | **a** |
| P2 | O que vale como ok depois do resumo | a) resposta afirmativa ("1", "sim", "pode"), com "2" para alterar · b) qualquer mensagem, como hoje · c) o LLM decide | **a** |
| P3 | S76 (agradecimento) e S77 (cardápio por palavra) | a) seguem adiadas até a aba Uso medir · b) entram agora | **a** |
| P4 | Atraso e pronto para retirada | a) entram agora, dentro da janela de 24 h · b) só retirada | **a** |
| P5 | Recibo | a) texto com campos no aviso de pagamento · b) só a imagem do canhoto do plano 22 | **a** |

**Decidido pelo dono em 29/11/2026 às 00:39 (BRT): opção a nas cinco.**

| # | Vale |
|---|---|
| P1 | O código envia o resumo depois de `criar_pedido` com sucesso (S92); o LLM segue só para a gentileza e a dúvida |
| P2 | Só resposta afirmativa ("1", "sim", "pode") libera o link; "2" altera (S93) |
| P3 | S76 e S77 seguem adiadas até a aba Uso medir |
| P4 | Atraso (S90) e pronto para retirada (S88) entram, dentro da janela de 24 h |
| P5 | Recibo em texto com campos no aviso de pagamento (S89) |

## Prova

Para cada fatia: Red que falha pelo motivo esperado, Green, gate do commit. As fatias S92 a S94 também precisam de caso novo no eval
com a chave real. Depois do deploy: um pedido de teste e um `SELECT` em `atendimento_mensagens` mostrando resumo, ok, link e recibo na ordem.
