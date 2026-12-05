# Agendamento de pedidos: revisão do front-end e bateria negativa (29/11/2026)

Base: origin/master e2378bef9. Nenhum código de produto alterado, sem dotnet, sem servidor, sem API real.

## Placar

| Item | Número |
|---|---|
| Bugs P0 / P1 / P2 / P3 | 0 / 0 / 8 / 10 |
| Reproduzidos por teste / só leitura de código | 14 / 4 |
| Casos negativos | 52 |
| Passaram nos 3 fusos / falharam em ao menos 1 | 32 / 20 |
| Falhas em America/Sao_Paulo | 17 |
| Falhas só fora de America/Sao_Paulo | 3 (W02, P01, P07) |

## Como rodar

Na pasta `EasyStock.Console`, pelo PowerShell:

```
$env:TZ = "America/Sao_Paulo"
node --import ./ferramentas/ambienteDoVite.mjs ferramentas/neg-agendamento-reagendar.mjs
```

Arquivos: `neg-agendamento-{reagendar,comanda,fuso,web-pwa}.mjs` e a base `neg-agendamento-base.mjs`. As cópias nesta pasta são para consulta; os imports relativos só resolvem em `EasyStock.Console/ferramentas`. Saída completa em `saida-provas.txt`. C09 rodou só em America/Sao_Paulo.

Atenção: o Git Bash descarta a variável `TZ` com barra ao chamar o Node. A primeira rodada saiu no fuso da máquina e foi refeita no PowerShell.

Limites das provas:
- Hooks reais do console rodam sobre um React mínimo (estado, ref e efeito), sem navegador e sem DOM.
- Web e PWA: trechos reais lidos dos arquivos em tempo de execução e avaliados no Node. A tela não foi aberta.
- C# só foi lido. As respostas da API nos testes são simuladas.

## Bugs

### F-01 P2. Web: "Agendar para depois" sem data cria pedido imediato, sem aviso
- Onde: `EasyStock.Web/Views/Pedidos/Index.cshtml:1484` (`podeEnviar` ignora o agendamento) e `:1730-1732` (data vazia vira `null`).
- Cenário: operadora marca a caixa, não preenche a data e cria. O pedido sai "para agora" e movimenta estoque.
- Prova: W01 vermelho. `podeEnviar()=true e o corpo sairia com agendadoParaEm=null`.
- Contorno: abrir o detalhe e usar "Agendar", se alguém notar. É o P2 mais perto de P1.

### F-02 P2. Web: criar e reagendar leem a mesma hora em fusos diferentes
- Onde: `Index.cshtml:1731` (`new Date(valor).toISOString()`, fuso do aparelho) contra `EasyStock.Web/Controllers/PedidosController.cs:244-245` (hora de Brasília).
- Cenário: navegador fora de America/Sao_Paulo grava a entrega no horário errado (em UTC, 3 h antes; em Tóquio, 12 h antes). O `min` do campo já usa a hora da loja (`Index.cshtml:1000`).
- Prova: W02 passa em São Paulo e falha em UTC e Asia/Tokyo.
- Contorno: reagendar pelo detalhe.

### F-03 P2. Comanda: janela que deixou de valer vira "não sei se o pedido foi criado"
- Onde: `EasyStock.Console/src/aplicacao/api/comanda.js:207-215`. A API só dá código próprio a algumas recusas (`EasyStock.Api/Controllers/AtendimentoComandaController.cs:149-155`); "janela não está mais disponível" (`EasyStock.Application/Services/Storefront/CheckoutCoreService.cs:387,395,406`) cai no 409 genérico.
- Cenário: 409 `CONFLICT`, o console relê, não acha pedido e manda aguardar. O motivo real some.
- Prova: C03 vermelho. Obtido: `Não foi possível confirmar se o pedido foi criado. Aguarde a atualização...`.
- Ressalva: o caminho do use case até a exceção foi lido por mapeamento, não executado.
- Contorno: trocar a janela por tentativa.

### F-04 P2. Reagendamento: janela lotada ou sumida continua escolhida e o botão ligado
- Onde: `aplicacao/useReagendamentoPedido.js:35,44-45,54`; `componentes/EscolhaJanelaPedido.jsx:28`.
- Cenário A: 409 "ficou sem vagas". A lista não é relida e a mesma janela segue selecionada.
- Cenário B: "Atualizar vagas" remove a janela escolhida. O estado guarda o id antigo e "Confirmar" ainda envia essa janela. Pela leitura, o seletor mostraria "Escolha uma janela" com o botão ligado (não visto em navegador).
- Prova: R03 (`GETs=1, escolhida="B|2030-01-10"`) e R05 (`ofertadas=C ... saiu PATCH de janelaId B`) vermelhos.
- Mitigação: o servidor recusa a lotada, então não há vaga dupla.

### F-05 P2. Falha ou resultado incerto no reagendamento não relê o servidor
- Onde: `useReagendamentoPedido.js:44-45`; `aplicacao/api/comanda.js:359-364` (`recarregar` só no sucesso).
- Cenário: rede cai depois do PATCH, ou vem 409. "Agendamento atual", Ficha e lista seguem com o valor antigo.
- Prova: R04 (`releituras=0, lista avisada=0`) e C02 (`nenhum GET depois da recusa`) vermelhos.
- Contorno: "Atualizar vagas" no modal; a recarga ao vivo, quando chega.

### F-06 P2. Agenda de encomendas quebra com ano de 5 dígitos
- Onde: `aplicacao/useAgendaEncomendasApi.js:13,35`; `features/entregas/AgendaEncomendasApi.jsx:26` (campo sem `max` e sem validação); `dominio/formato.js:98-99`.
- Cenário: um dígito a mais no ano de "Primeiro dia". `somarDiasIso` lança durante o desenho.
- Prova: F16 vermelho nos 3 fusos. `RangeError: Invalid time value`.
- Não visto em navegador: se o campo do navegador entrega o ano com 5 dígitos e o que o limite de erro mostra.
- Contorno: recarregar a página.

### F-07 P2. Web: data inválida no reagendar apaga o agendamento existente
- Onde: `EasyStock.Web/Controllers/PedidosController.cs:242-251`; `Views/Pedidos/Detail.cshtml:162` (sem `min`/`max`).
- Cenário: valor que o .NET não converte (ex.: ano acima de 9999) chega como `null`. A action não confere `ModelState`, chama a API com `null` e mostra "Agendamento removido.".
- Prova: só leitura de código. Não achei `ModelState` no controller nem no `Program.cs` do Web.

### F-08 P2. Web: não reagenda pedido com vaga de entrega
- Onde: `Views/Pedidos/Detail.cshtml:142-170` (oferece "Reagendar" e "Remover agendamento"); `AlterarAgendamentoPedidoUseCase.cs:48-49` (recusa pedido com vaga).
- Cenário: todo pedido com janela dá erro ("Use a troca de janela") e o Web não tem seletor de janela.
- Prova: só leitura de código.
- Contorno: fazer a troca no Console.

### F-09 P3. Prazo de 15 s do PATCH aparece como "Sem conexão"
- Onde: `infra/api/comandaApi.js:225-228` passa `sinal` próprio; `infra/api/prazo.js:18` então zera o prazo e `cliente.js` (`chamarApi`) classifica o estouro como `SEM_CONEXAO`.
- Efeito: perde o aviso "confira antes de repetir"; a troca pode ter sido gravada.
- Prova: C09 vermelho. Obtido: `Sem conexão com o EasyStok.`.

### F-10 P3. Segunda janela escolhida durante o envio devolve o sucesso da primeira
- Onde: `aplicacao/api/comanda.js:81-91,359` (`umaPorConversa` reaproveita a promessa pelo nome da ação, sem olhar a janela).
- Cenário: seletor remontado (troca de conversa e volta) em rede lenta. Escolhe C, só B é enviada, a tela diz "alterado".
- Prova: C01 vermelho. `PATCHs=B; pedido da C resolveu com alterado=true, janela=B`.

### F-11 P3. Resposta 200 sem corpo mostra erro interno em inglês
- Onde: `useReagendamentoPedido.js:34-36`; `infra/api/comandaApi.js:218-221`.
- Prova: R07 e R08 vermelhos. `Cannot read properties of null (reading 'alterado')`.
- Gatilho esperado só com proxy ou portal de rede no meio.

### F-12 P3. Aviso de sucesso antigo continua depois de trocar o dia
- Onde: `useReagendamentoPedido.js:52` (`mudarData` não limpa `aviso`).
- Prova: R06 vermelho.

### F-13 P3. Tela aberta na virada do dia continua em "ontem"
- Onde: `useReagendamentoPedido.js:7`; `useAgendaEncomendasApi.js:7`; `features/ficha-cliente/SeletorJanelaApi.jsx:35` (`hoje` congelado na montagem).
- Efeito: `min` e `max` aceitam ontem e escondem o 14º dia; a agenda marca o dia errado como hoje.
- Prova: R13 e F17 vermelhos. O roteiro do dia já trata isso (`useEntregasApi.js:85-90`).

### F-14 P3. Rascunho mantém janela que saiu da lista
- Onde: `SeletorJanelaApi.jsx:39-54` relê as vagas quando os itens mudam e não limpa `pedido.janela`; `app/NovoPedidoJanela.jsx:70` ignora lista vazia e pode manter o rótulo antigo na revisão.
- Efeito: dá para gerar com janela não ofertada; a recusa cai no F-03.
- Prova: só leitura de código.

### F-15 P3. Web: ano com 5 dígitos na criação lança "Invalid time value"
- Onde: `Index.cshtml:1731`, calculado depois das etapas de cliente e produtos.
- Prova: W03 vermelho. Efeito de cadastros já gravados antes do erro: só leitura.

### F-16 P3. PWA grava e mostra a hora no fuso do aparelho
- Onde: `EasyStock.Api/wwwroot/pwa/js/app-nucleo.js:1987-2003` (selo) e `:13935-13941` (gravação).
- Prova: P01 e P07 passam em São Paulo e falham em UTC e Asia/Tokyo.

### F-17 P3. PWA: selo do agendamento não mostra o mês
- Onde: `app-nucleo.js:1996-2000`.
- Prova: P02 vermelho. Texto visível `30 qua 12:00` para 30/12.

### F-18 P3. PWA offline: sincronizar depois do horário cria o pedido sem agendamento
- Onde: `EasyStock.Api/Mobile/Services/Linkers/OrderLinker.cs:141-146`.
- É decisão do servidor (só registra log), mas pela leitura o aparelho não é avisado.
- Prova: só leitura de código.

## Melhorias

- MF-01. Limitar o futuro: P06 mostra a PWA aceitando 2099 sem aviso. Pôr `max` em PWA, Web e agenda (o reagendamento do Console já usa 14 dias).
- MF-02. Em `useReagendamentoPedido`, em qualquer falha: limpar a escolha, reler vagas e avisar a lista.
- MF-03. Validar `AAAA-MM-DD` antes de `somarDiasIso`, `mudarInicio` e `mudarData`.
- MF-04. No 409 genérico da criação, depois de reler sem achar pedido, anexar o motivo da API; ou dar código próprio a "janela indisponível".
- MF-05. Web: mandar a hora digitada e converter no servidor (`BrazilTime`), como no reagendar; checar `ModelState`.
- MF-06. Web: esconder "Reagendar" em pedido com vaga e apontar para o Console.
- MF-07. Acessibilidade de `EscolhaJanelaPedido`: dizer por que "Confirmar agendamento" está desligado e manter as regiões de aviso montadas antes do texto. O `Modal` usa `<dialog>` nativo.

## Contrato front e API

| Chamada | Conferência |
|---|---|
| `GET api/pedidos/{id}/janelas?dataInicio&dataFim` | Bate com `PedidoJanelaController`; API remove esgotadas |
| `PATCH api/pedidos/{id}/janela {janelaId,data,avisarCliente}` | Bate (R02); 400, 404 e 409 vêm do use case |
| `GET api/atendimento/comanda/janelas?...&itens` | Rota bate; esgotadas filtradas em `ListarJanelasAtendimentoUseCase.cs:50` |
| Horizonte de 14 dias | Console igual a `HorizonteAgendamento.Dias` |
| `GET api/atendimento/agenda?de&ate` | Lado da API não conferido |
| Web `PATCH pedidos/{id}/agendamento` | Servidor recusa passado, vaga ativa e pedido encerrado |
| PWA `scheduledDeliveryAt` (ms) | Bate com `Mobile/DTOs/EntityDtos.cs:85` |

## Não coberto

- Não achei neste repositório front de cardápio ou storefront que escolha janela na API real (`git grep` por `janelaId`, `dataEntrega` e `/janelas` fora do Console). `features/cardapio-link` não chama a API de janelas.
- Cozinha e produção que usam a data, e `sync.js`: não revisados a fundo.
- Roteiro do dia: testadas só as funções de data.
- Nada foi visto em navegador.

## Casos negativos

| Caso | Esperado | Obtido | SP | UTC | Tóquio |
|---|---|---|---|---|---|
| R01 duplo clique em Confirmar | 1 único PATCH | como esperado | passou | passou | passou |
| R02 contrato do PATCH | corpo {janelaId,data,avisarCliente} na rota /janela | como esperado | passou | passou | passou |
| R03 409 janela lotou depois de listada | relê as vagas e solta a escolha lotada | GETs=1, escolhida="B\|2030-01-10" continua selecionada e o botão ligado | FALHOU | FALHOU | FALHOU |
| R04 queda de rede no PATCH (resultado incerto) | relê o pedido para mostrar o agendamento real | erro="Não foi possível confirmar a troca: Sem conexão com o EasyStok.", releituras=0, lista avisada=0 | FALHOU | FALHOU | FALHOU |
| R05 Atualizar vagas e a escolhida sumiu | a escolha é limpa e Confirmar desliga | ofertadas=C\|2030-01-10 e mesmo assim saiu PATCH de {"janelaId":"B","data":"2030-01-10","avisarCliente":false} | FALHOU | FALHOU | FALHOU |
| R06 troca de dia depois de um sucesso | mensagem de sucesso antiga some | Expected values to be strictly equal: + actual - expected + 'Agendamento alterado. Avise o cliente se necessário.' - null | FALHOU | FALHOU | FALHOU |
| R07 PATCH 200 sem corpo (proxy/204) | mensagem em português, sem erro interno do JavaScript | The input was expected to not match the regular expression /Cannot read\|undefined\|null/. Input: "Não foi possível confirmar a troca: Cannot read pro... | FALHOU | FALHOU | FALHOU |
| R08 GET 200 com data nula | mensagem em português, sem erro interno do JavaScript | The input was expected to not match the regular expression /Cannot read\|undefined\|null/. Input: "Janelas não carregaram: Cannot read properties of n... | FALHOU | FALHOU | FALHOU |
| R09 resposta velha chega depois da nova | vale a leitura do dia atual | como esperado | passou | passou | passou |
| R10 lista externa falha após salvar | avisa que salvou e não desfaz o sucesso | como esperado | passou | passou | passou |
| R11 data passada digitada (fura o min) | 400 do servidor aparece e nada fica selecionável | como esperado | passou | passou | passou |
| R12 falha ao listar e depois Atualizar vagas | erro some quando a leitura volta | como esperado | passou | passou | passou |
| R13 modal aberto vira a meia-noite da loja | o mínimo do campo vira o dia novo ao redesenhar | Expected values to be strictly equal: + actual - expected + '2026-11-29' - '2026-11-30' ^ | FALHOU | FALHOU | FALHOU |
| R14 confirmar sem escolher | nenhum PATCH | como esperado | passou | passou | passou |
| C01 segunda janela escolhida com a primeira em voo | a 2a é enviada ou recusada; nunca devolve sucesso de janela que não saiu | PATCHs=B; pedido da C resolveu com alterado=true, janela=B | FALHOU | FALHOU | FALHOU |
| C02 Ficha: 409 ao reagendar | a Ficha relê o pedido (estado do servidor) | chamadas=PATCH (nenhum GET depois da recusa) | FALHOU | FALHOU | FALHOU |
| C03 gerar pedido: janela deixou de estar disponível (409 CONFLICT) | depois de reler e não achar pedido, mostra o motivo da API | The input did not match the regular expression /janela/i. Input: 'Não foi possível confirmar se o pedido foi criado. Aguarde a atualização da conversa... | FALHOU | FALHOU | FALHOU |
| C04 gerar pedido: janela esgotada (409 JANELA_ESGOTADA) | diz "Pedido não criado" com o motivo | como esperado | passou | passou | passou |
| C05 gerar pedido sem janela | não chama a API | como esperado | passou | passou | passou |
| C06 gerar pedido: janela malformada sem data | não chama a API | como esperado | passou | passou | passou |
| C07 duplo clique em gerar pedido | 1 único POST | como esperado | passou | passou | passou |
| C08 rede cai ao gerar pedido | avisa resultado incerto e não reenvia sozinho | como esperado | passou | passou | passou |
| F01 dia da loja à noite | 2026-11-29 | como esperado | passou | passou | passou |
| F02 soma de dias na virada de mês e ano | 2026-12-01 e 2027-01-01 | como esperado | passou | passou | passou |
| F03 rótulo da janela | dom 29/11 em qualquer fuso | como esperado | passou | passou | passou |
| F04 id de janela malformado | nulo para vazio, sem data e sem id | como esperado | passou | passou | passou |
| F05 janela encerrada à noite | hoje 22:00 encerrada, 23:00 aberta, amanhã aberta | como esperado | passou | passou | passou |
| F06 nome repetido e nome nulo | nulo nos dois | como esperado | passou | passou | passou |
| F07 quando entregar (instante com Z) | Hoje, 22h30 | como esperado | passou | passou | passou |
| F08 quando entregar com data inválida | Na hora, sem quebrar | como esperado | passou | passou | passou |
| F09 dia do pedido no roteiro | 2026-11-29 | como esperado | passou | passou | passou |
| F10 cabeçalho do roteiro | domingo 29/11/2026 | como esperado | passou | passou | passou |
| F11 filtro Entrega hoje à noite | entregaDesde=entregaAte=2026-11-29 | como esperado | passou | passou | passou |
| F12 sinal da encomenda à noite | amanhã sem sinal, depois de amanhã com sinal | como esperado | passou | passou | passou |
| F13 limites do campo de data do reagendamento à noite | min 2026-11-29, max 2026-12-13 | como esperado | passou | passou | passou |
| F14 agenda abre no dia da loja | de=2026-11-29&ate=2026-12-05 | como esperado | passou | passou | passou |
| F15 Semana anterior nunca antes de hoje | para em 2026-11-29 | como esperado | passou | passou | passou |
| F16 ano com 5 dígitos no campo Primeiro dia | a agenda ignora ou avisa, sem derrubar a tela | Got unwanted exception. Actual message: "Invalid time value" | FALHOU | FALHOU | FALHOU |
| F17 agenda aberta vira a meia-noite | ao atualizar, hoje passa a 2026-11-30 | Expected values to be strictly equal: + actual - expected + '2026-11-29' - '2026-11-30' ^ | FALHOU | FALHOU | FALHOU |
| F18 recarga ao vivo falha | mantém a agenda anterior e mostra o erro | como esperado | passou | passou | passou |
| W01 "Agendar para depois" marcado sem data | o envio é bloqueado (ou não vira pedido imediato) | podeEnviar()=true e o corpo sairia com agendadoParaEm=null true !== false | FALHOU | FALHOU | FALHOU |
| W02 hora digitada vale na hora da loja | 10:00 de 05/12 = 2026-12-05T13:00:00.000Z | Expected values to be strictly equal: + actual - expected + '2026-12-05T10:00:00.000Z' - '2026-12-05T13:00:00.000Z' ^ | passou | FALHOU | FALHOU |
| W03 ano com 5 dígitos | recusa tratada, sem exceção "Invalid time value" | Got unwanted exception. Actual message: "Invalid time value" | FALHOU | FALHOU | FALHOU |
| W04 min do campo na hora da loja | 2026-11-29T22:31 | como esperado | passou | passou | passou |
| P01 selo da PWA usa a hora da loja | 15:00Z aparece como 12:00 | The input did not match the regular expression /> ?📅 [^<]*12:00</u. Input: '<span class="scheduled-badge" title="Agendado: 29/11/2026, 15:00:00">📅 h... | passou | FALHOU | FALHOU |
| P02 selo distingue o mês | pedido de 30/12 mostra o mês 12 | texto visível="📅 30 qua 12:00" | FALHOU | FALHOU | FALHOU |
| P03 selo sem agendamento | vazio | como esperado | passou | passou | passou |
| P04 PWA: data passada | recusa com aviso | como esperado | passou | passou | passou |
| P05 PWA: data vazia | recusa com aviso | como esperado | passou | passou | passou |
| P06 PWA: data a anos de distância (2099) | recusa ou pede confirmação | aceito sem aviso: scheduledAtMs=4070955600000 | FALHOU | FALHOU | FALHOU |
| P07 PWA: hora digitada vale na hora da loja | 10:00 de 05/12/2030 = 13:00Z | Expected values to be strictly equal: + actual - expected + '2030-12-05T10:00:00.000Z' - '2030-12-05T13:00:00.000Z' ^ | passou | FALHOU | FALHOU |
| C09 PATCH de reagendamento sem resposta no prazo de 15 s | avisa que ficou sem resposta e manda conferir; não afirma falta de conexão | The input was expected to not match the regular expression /Sem conex/. Input: 'Sem conexão com o EasyStok.' | FALHOU | não rodou | não rodou |
