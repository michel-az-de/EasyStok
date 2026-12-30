# Testes Flaky Conhecidos

Inventário de testes que falham de forma transiente (timing, ordem de execução, race condition aceito). Cada entrada precisa ter:
- **Por que é flaky** (causa raiz)
- **Como confirmar** (re-run, condição específica)
- **Por que não foi corrigido** (custo vs valor)
- **Quando promover a "corrigir"** (gatilho de cancelamento da tolerância)

Sem este inventário, próxima sessão tropeça no teste e perde 30 min investigando algo já conhecido.

---

## ⚠️ TOLERADO (#4159): testes da comanda falham quando a meia-noite cai no meio deles

Os dois caíram juntos no CI do master `b43f26ec7` (run 52666704821, 1ª tentativa), às 00:00:00 de 30/12/2026 em Brasília.
A mesma árvore tinha passado na PR #4157 às 23h55, e a 2ª tentativa passou.

| Teste | Falha |
|---|---|
| `ComandaAlteracaoCobrancaIntegrationTests.Alteracao_ConversaConcluidaDuranteACobrancaGravaOResultadoSemReabrir` | 410 "Este link do cardápio venceu ou já foi usado" |
| `ComandaAlteracaoPixDiretoIntegrationTests.AlteracaoPixDireto_AceiteQueParouDepoisDeGravarOPixAindaAnota` | o mesmo |

- **Por que é flaky:** a comanda só se edita no dia em que o link foi criado (`ComandaClienteUseCase`, `PodeEditar`). O
  teste cria o link e o usa nos segundos seguintes: se o dia vira no meio, o 410 é a resposta certa do produto. Vale para
  qualquer teste que crie um link de comanda e envie em seguida.
- **Como confirmar:** a falha é esse 410 e o horário do log é 03:00 UTC. A repetição passa.
- **Por que não foi corrigido:** são poucos segundos por dia, e fixar a hora pede um relógio falso na API de teste inteira.
- **Quando promover a "corrigir":** se cair de novo.

---

## ✅ CORRIGIDO (#4131): a prova-topo-das-telas dava só 30 s para abrir a página na máquina lenta

Caiu no job `qualidade` do master logo depois do merge da PR #4130, que tinha passado inteira com o mesmo código. O produto não mudou.

| Execução | Onde | Prova | Erro |
|---|---|---|---|
| run 52410648128, 1ª tentativa | master `14029aa0e`, 28/12/2026 | `prova-topo-das-telas-navegador.mjs`, `cadastros/clientes (toque)` | `page.goto: Timeout 30000ms exceeded` |

- **Causa:** a prova abre seis páginas ao mesmo tempo, cada uma carrega o Console inteiro do Vite, e a abertura usava o
  limite padrão do Playwright. Nessa rodada as provas levaram 2587 s, contra 1816 s na da PR.
- **Correção:** a abertura espera até 60 s. Os limites das medidas não mudaram.
- **Prova:** com a primeira abertura atrasada em 32 s, a prova antiga cai com o mesmo erro e a nova passa.

---

## ✅ CORRIGIDO (#4119): a prova-3470 voltava à conversa antes de a outra tela abrir, e a prova-4070 teclava antes de a nota solta pegar o foco

As duas caíram no job `qualidade` da PR #4120, em 28/12/2026. O produto não mudou.

| Execução | Commit | Prova | Erro |
|---|---|---|---|
| run 52263179278 | `a4d94d114` | `prova-4070-nota-navegador.mjs:90` | `Timeout 10000ms exceeded` esperando "Opções da nota" |
| run 52279605164 | `a49c1dbe5` | `prova-3470-sem-impressora-no-app-navegador.mjs`, passo do anexo | `Timeout 30000ms exceeded` esperando a fila |

- **Causa (3470):** a prova ia ao Cardápio e voltava ao Atendimento sem esperar nada no meio. Com o runner lento o Console só
  vê o endereço final, que é o mesmo: a conversa segue aberta e, no celular, a fila fica escondida atrás dela.
- **Causa (4070):** a nota destacada puxa o foco para si ao abrir. Se isso cai entre o foco no botão "Recolher nota à ficha" e
  o Enter, a tecla vai para a alça "Mover Nota" e a nota não recolhe.
- **Correção:** a 3470 espera a tela de Imagens aparecer antes de voltar, e a 4070 espera o foco chegar à nota solta.
- **Prova:** com a CPU reduzida 6 e 8 vezes, a 3470 antiga caiu 2 vezes em 9 voltas, e a nova nenhuma em 52. Com o foco da nota
  posto entre o botão e a tecla, a 4070 antiga cai sempre no mesmo ponto.

---

## ✅ CORRIGIDO (#3552): a prova-3470 apagava o cache do Vite que a prova-3487-moldura ia usar, e a prova-2495 lia a consulta antes de ela sair

As duas caíam no job `qualidade` em PR que não tocava a tela delas. O produto não mudou.

| Execução | Onde | Prova | Erro |
|---|---|---|---|
| run 46550794484, 1ª tentativa | PR #3550, 30/11/2026 | `prova-3487-moldura.mjs:30` | `Timeout 30000ms exceeded` esperando `#conteudo-principal` |
| run 51640587621, 1ª tentativa | PR #4110 (`1088ced34`), 24/12/2026 | a mesma | o mesmo |
| run 51642374314, 2ª tentativa | PR #4111 (`c1560fe13`), 24/12/2026 | a mesma | o mesmo |
| run 51642374314, 1ª tentativa | PR #4111 (`c1560fe13`), 24/12/2026 | `prova-2495-cadastros-ordem-navegador.mjs:63` | `Nome A a Z é a padrão de clientes: sem sort`, com `ordercount` |

- **Causa (3487):** a `prova-3470-sem-impressora-no-app-navegador.mjs` sobe um Vite só para montar três componentes, com
  `hmr: false`. Essa opção muda o hash de configuração (`6d7b102a` no lugar de `db78140d`), e o Vite que encontra o cache
  de outra configuração apaga `node_modules/.vite/deps` antes de refazer. A 3470 fecha logo depois, e a pasta fica sem
  ninguém. Se a moldura já subiu o Vite dela e ainda não abriu a página, os módulos respondem 504 e a tela nunca monta.
  Nas duas quedas de 24/12 com log lido, a moldura estourou os 30 s de 31 a 32 s depois do fim da 3470.
- **Causa (2495):** a prova clicava em "Nome", esperava o `aria-sort` (muda na hora, na tela) e lia a última consulta
  gravada, sem esperar o pedido sair.
- **Correção:** a 3470 usa `cacheDir` próprio (`.build/prova-3470/.cache-vite`). A 2495 cria a espera do pedido antes do
  clique e confere o próprio pedido. A `prova-3552-cache-do-vite.mjs` lê as chamadas de `createServer` das provas e
  reprova opção que muda o cache sem `cacheDir`: é a segunda vez que a mesma causa volta (a primeira foi a #4025). Ela
  não enxerga `root` de outra pasta.
- **Prova:** com a 3470 subindo entre o `listen` da moldura e a primeira página, no mesmo cache, a pasta `deps` some, os
  módulos `react` e `react-dom` respondem 504 e a tela não monta (2 em 2); com o cache próprio monta (2 em 2). Com cada
  pedido atrasado 400 ms, a 2495 antiga cai sempre no mesmo ponto e a nova passa. Tirar o `cacheDir` da 3470 derruba a
  prova nova.
- **Ainda sem causa (#4114):** na 2ª tentativa do run 51642374314 caiu também a `prova-3537-f12c-navegador.mjs`, caso (P): o
  clique em "Tirar um Lasanha Bolonhesa" não tirou o item em 8 s. Fora do CI não se repetiu em 6 rodadas, com a CPU
  reduzida até 20x.

---

## ✅ CORRIGIDO (#4025): a prova-3490-listas regravava o cache do Vite dividido com as outras provas e a prova-3537-f8a media a rolagem depois de 150 ms fixos

As duas caíam no job `qualidade` em PR e no master sem que a mudança tocasse a tela delas. O produto não mudou.

| Execução | Onde | Prova | Erro |
|---|---|---|---|
| run 51206921419, 2ª tentativa | PR #3999, 22/12/2026 | `prova-3490-listas.mjs`, primeira `abrir` (linha 103) | `locator.waitFor: Timeout 30000ms exceeded` esperando `#conteudo-principal` |
| run 51241979959 | PR #4013 (`b14b0bebf`), 23/12/2026 | a mesma | o mesmo |
| run 51263544454, 1ª tentativa | master `e11a1b8b2`, 23/12/2026 | a mesma | o mesmo |
| run 51275148371, 1ª e 2ª tentativas | master `737e07de3`, 23/12/2026 | a mesma | o mesmo |
| run 51276099253 | PR #4020 (`0eba99dbf`), 23/12/2026 | a mesma | o mesmo |
| run 51285856973 | PR #4024 (`17342d865`), já com 90 s de limite | a mesma | `Timeout 90000ms exceeded` |
| run 51265663088, 1ª tentativa | PR #4022 (`9fd2bc368`), 23/12/2026 | `prova-3537-f8a-navegador.mjs`, caso `390 P1-2 atalho até as linhas` | `título a 2097 px do topo da área` |

- **Causa (3490):** não é lentidão. A primeira leitura, de que os 30 s não tinham folga, caiu com a medição: fora do
  CI a primeira tela aparece em até 4,8 s com 8 cópias da prova e a CPU reduzida 6x, e no CI a prova caiu também
  depois de esperar 90 s. A prova sobe o próprio Vite e é a única das 37 provas com `createServer` que passa um plugin
  próprio (`faixaReal`). O Vite 8.3.0 põe os nomes dos plugins no hash de configuração do cache de dependências, então
  o Vite dela nunca tem o hash dos outros: ao subir, reotimiza e regrava o `node_modules/.vite` de todos, e o próximo
  Vite de configuração padrão regrava de volta. O `rodar-provas.mjs` roda até 4 provas ao mesmo tempo, em ordem
  alfabética, e a prova seguinte que sobe Vite é a `prova-3491-grades.mjs`: quando ela regrava o cache por baixo da
  primeira carga da 3490, a página pede dependências que já não estão lá (fora do CI, 404 e 504 `Outdated Optimize
  Dep`) e nunca monta. A regravação acontece uma vez, quando a 3491 sobe, por isso só a primeira carga cai. Em 29
  rodadas do `qualidade` (22 e 23/12/2026) a 3490 caiu 7 vezes, e nas 7 a 3491 começou de 4,7 a 7,0 s depois dela. Nas
  22 em que passou, a 3491 começou de 0,5 a 10,3 s depois, 4 delas dentro daquela faixa. A faixa saiu das próprias
  quedas: mostra que a queda pede a 3491 subindo poucos segundos depois, não que toda rodada na faixa cai. Nas quedas
  o início da 3490 é estimado pelo fim da prova anterior; nas 22 passagens essa estimativa errou no máximo 0,1 s.
- **Causa (3537 F8a):** depois do toque na faixa, a prova esperava 150 ms fixos e media o título. No executor lento a
  medida saía antes da rolagem. O caso do "Como recebeu" tinha a mesma espera fixa antes de checar foco e tela.
- **Correção:** a 3490 sobe o Vite com `cacheDir` próprio (`.build/prova-3490-listas/.cache-vite`): deixa de regravar
  o cache das outras e ninguém regrava o dela. Como esse cache começa frio, a primeira carga tem 120 s para a página e
  90 s para a tela; se a tela não montar, a prova imprime, antes do erro, as respostas com status 400 ou mais. A 3537
  F8a espera, com limite de 10 s, pela condição que a asserção mede (título dentro da área; campo focado e na tela). A
  espera só sincroniza: se estourar, quem acusa é a asserção, com a medida.
- **Prova:** quatro servidores seguidos no mesmo `cacheDir` (padrão, padrão com um plugin a mais, padrão, padrão): o
  segundo e o terceiro avisam `Re-optimizing dependencies because vite config has changed` e trocam o hash do cache
  (`2cea0547`, `b974a429`, `2cea0547`); o quarto não mexe. Com 3 processos regravando o cache padrão em laço, a versão
  antiga caiu 1 vez em 5 com o erro do CI e a nova passou 5 em 5 (amostra pequena). Falha forçada na 3490 (seletor que
  não existe, um 404 e um pedido de dependência com hash velho): a linha `respostas >= 400 (2)` sai antes do erro, com
  o 404 e o 504. Cada prova passa 3 vezes seguidas fora do CI. A rede da página travada dentro do CI nunca foi
  capturada: se a 3490 cair de novo, essa linha traz a prova. As 10 rodadas sem reexecução são aceite da #4014.
- **Lição:** Vite que a prova sobe com plugin ou configuração fora do padrão usa `cacheDir` próprio, porque o cache
  padrão é dividido e cada configuração diferente o regrava. Antes de dar mais tempo a uma espera que estoura, olhe a
  rede da página. Medida de posição ou de foco espera pela condição, nunca por tempo fixo.

---

## ✅ CORRIGIDO (#3625): `FotosCardapioPublicasControllerTests` dividia um `HttpContext` entre 8 threads

Falhou 1 vez em 2671 no job "Unidade, arquitetura e Inventario" da PR #3622, que só mexia no log de requisição:
`Largura320_ChamadasSimultaneasOtimizamUmaVez` deu `NullReferenceException` em `DefaultHttpResponse.get_Headers()`,
chamado por `GetTypedHeaders` em `FotosCardapioPublicasController.Obter`.

- **Por que era flaky:** as 8 chamadas concorrentes usavam o mesmo controller, com um único `DefaultHttpContext`. O
  `Response.Headers` nasce sob demanda e sem trava, e o `HttpContext` não é thread-safe; o servidor nunca o divide entre
  requisições. Como as 8 aguardam a mesma `Task` do cache de miniaturas, as continuações rodam em fila numa thread e só
  se sobrepõem quando uma chamada chega depois de o download terminar, o que só acontece com o pool carregado.
- **Como se confirmou:** o teste antigo passou 6000 de 6000 em 6 processos paralelos, porque os 100 ms de espera põem
  as 8 na fila. Sem a espera (chegada atrasada, a condição do CI), a forma antiga falhou 29 vezes em 2000, com a mesma
  pilha do CI. 8 threads gravando o cabeçalho de cache no mesmo `DefaultHttpContext` deram 145 NRE em 20000 rodadas.
- **Correção (#3625):** cada chamada recebe o próprio controller e o próprio `HttpContext`, partilhando storage,
  otimizador e cache de miniaturas. A asserção `Received(1).Optimize` ficou igual. A forma nova passou 2000 de 2000
  sem a espera e o teste real 1000 de 1000 seguidas.
- **Lição:** teste de concorrência simula N requisições com N contextos. Objeto por requisição (`HttpContext`,
  controller) não se divide entre threads; só se divide o que o servidor divide (singleton, cache).

---

## ✅ CORRIGIDO (#3054): a prova-1743 perdia o clique logo depois de arrastar um prato

A `prova-1743-tamanhos-navegador.mjs` caía no job `qualidade` esperando a linha de 1 kg. O produto não mudou.

- **Causa:** ao fim de um arrasto, o `@dnd-kit/core` mantém no `document`, por 50 ms, um ouvinte em captura que para a
  propagação de todo `click`. A prova clicava em "Somar 1 kg" dentro dessa janela quando o executor era rápido, o
  clique sumia e a linha nunca aparecia. É a causa da linha da 1743 na tabela do #3221, mais abaixo.
- **Correção:** depois de soltar, a prova espera um clique de sonda voltar a chegar antes de seguir.
- **Prova:** com a janela forçada para 800 ms, a prova antiga falha na mesma linha e mensagem, e a nova passa.
- **Lição:** depois de um arrasto com dnd-kit, o próximo clique da prova precisa esperar o ouvinte sair.

---

## ✅ CORRIGIDO (#3497): a medida da fila (B2) media antes da rolagem e a prova do Assistente móvel travava no `goto`

Os dois defeitos eram das provas. O produto não mudou.

### `prova-3381-medida.mjs`, B2: "cartão aberto inteiro na fila (topo 212, fundo -27)"

- **Runs:** 46328449240 (1440x640) e 46329556111 (1280x560, topo 132). A queda dos runs 46291520462 e 46237159708 não
  imprimiu o item; não dá para afirmar que era a mesma.
- **Causa:** a prova clicava no cartão e media 900 ms depois, contados do clique. A fila só pede a rolagem (`scrollBy`
  suave) depois de o React desenhar a conversa, e a rolagem anda quadros depois. `-27` com topo 132 ou 212 é a posição de
  antes do clique, medida na própria prova: nada tinha rolado ainda.
- **Medido:** entre o clique e o `scrollBy`, de 127 ms a 1,2 s (primeira abertura) com a máquina livre e de 1 a 9 s com a CPU da página 6 a 12
  vezes mais lenta. Em todas as medidas a rolagem aconteceu e o cartão ficou inteiro (`fundo 1`); a ordem e a altura do
  cartão não mudaram.
- **Não reproduzida só com lentidão:** a prova antiga passou 20 de 20 com a CPU 4 e 6 vezes mais lenta. Ela caiu com a
  mensagem exata do CI, nas duas telas, com o `scrollBy` da fila atrasado em 1,5 s (fora do commit). O atraso do CI não
  foi medido lá.
- **Correção:** espera o cartão clicado ficar aberto (até 30 s) e inteiro (até 5 s), deixa assentar 500 ms e só então
  mede. A exigência é a mesma (`topo >= 0` e `fundo >= 0`). Com o atraso em 1,5 s e 4 s passa; em 6 s ou sem rolagem
  nenhuma, reprova com a mensagem de antes.
- **O que a prova deixou de cobrar:** o prazo implícito de 900 ms para abrir e rolar. Abertura lenta não reprova mais;
  aparece em `abriuEm`.
- **Depois:** com a CPU 6 vezes mais lenta, 10 de 10 execuções passaram (20 medidas); a conversa abriu entre 1,7 e 12,3 s
  e o cartão já estava inteiro até 8 ms depois.
- **Quando reabrir:** se cair de novo, olhe `abriuEm` e `inteiroEm` na linha `B2`. `inteiroEm` perto de 5000 é cartão que
  não rolou: investigue a tela (`PainelConversas.jsx`), não o prazo.

### `prova-assistente-movel.mjs`: "page.goto: Timeout 10000ms exceeded"

- **Run:** 46331020196. Os `ECONNREFUSED 127.0.0.1:5245` do mesmo log aparecem também nas execuções verdes: é o proxy
  sem a API, não tem relação.
- **Causa:** a prova grava o `index.html` da cena em `.build/` e abre em seguida. O Vite compartilhado percebe a gravação
  e manda `full-reload` para a página que está carregando. Os pedidos de módulo da página anterior ficam sem resposta
  para o Playwright, o `networkidle` não chega e o `goto` estoura, com a tela já desenhada.
- **Medido:** o aviso chega entre 300 e 440 ms. Local, presa em 2 núcleos, a prova antiga caiu 6 em 30 voltas do
  `rodar-provas`; nas capturas, de 4 a 19 módulos pendentes, nenhum respondido, e `readyState complete`.
- **Hipótese refutada:** Vite frio estourando o prazo. A carga normal leva cerca de 1 s e a que cai não termina; prazo
  maior não resolve.
- **Correção:** a prova não usa HMR, então o WebSocket do Vite morre no contexto dela (`routeWebSocket` sem
  `connectToServer`). Prazo e asserções iguais.
- **Depois:** nas mesmas condições, 30 de 30 voltas passaram, com 120 navegações e nenhum `full-reload` recebido.
- **Pode repetir em outra prova:** gravar a cena em pasta vigiada e abrir com `networkidle` logo depois tem a mesma
  corrida.

---

## ✅ CORRIGIDO (#3497): a prova do sino perdia a aba do Ctrl+clique e o grupo Hoje na virada do dia

A `prova-3394-avisos-no-sino.mjs` caía no job `qualidade` por dois motivos, ambos da prova. O produto não mudou.

### Passo 9c: "o Ctrl+clique chegou ao link, mas nenhuma aba abriu em 10 s"

- **Causa:** corrida no evento `page` do Playwright 1.62.1 (Chromium 151). Na volta que falha, a aba nova responde o
  primeiro `Page.getFrameTree` com a URL vazia; o Playwright então espera um `Page.frameNavigated`, que não chega
  naquela sessão. Na volta comparada que passou, a resposta foi `about:blank`, que ele aceita na hora.
- **Medido:** laço só do passo 9, CPU da página 20 vezes mais lenta, máquina carregada, três execuções: caiu na volta 2
  (1 em 15), na 11 e na 3. Sem estrangular, 12 de 12 abriram. Nas falhas rastreadas, o navegador pediu a aba
  (`newTab`, `anchorClick`) e criou o alvo; na última, recebeu 200 e carregou `#/m/producao/perdas`, e o evento
  `page` não saiu em 25 s. O CI não guarda o protocolo: a corrida foi observada localmente, não lá.
- **Hipótese refutada:** o React tirar o `<a>` antes da ação padrão não impede a aba. Página mínima, retirada síncrona ou
  em microtarefa: 10 de 10 abas em cada. No Console, o link já estava fora do DOM na volta que passou e na que falhou.
- **Como reproduzir (fora do commit):** um `--import` que embrulha `JSON.parse` e, na primeira aba que o Playwright não
  criou, entrega o `getFrameTree` com URL vazia e descarta o `Page.frameNavigated` dela derruba a prova antiga com a
  mensagem do CI. Só a URL vazia não basta: numa execução em que a aba respondeu vazio por conta própria, ela passou.
- **Correção:** o 9c procura nos alvos do DevTools (`Target.getTargets`) uma aba nova com o endereço do link, em até
  10 s, e a fecha por lá. A asserção agora confere também o endereço.
- **Isto substitui o "Quando reabrir" da #3413.** Se o 9c cair com "não abriu ... noutra aba", o navegador não abriu a
  aba: olhe o produto. Outra prova que dependa de `waitForEvent('page')` ou `'popup'` pode sofrer a mesma corrida.

### Passo 1: o grupo "Hoje" não aparece nos primeiros minutos do dia

- **Causa:** os avisos eram datados pelo relógio real (`minutosAtras(3)`). Nos 3 primeiros minutos do dia (UTC no CI,
  run 46325001310) o mais novo caía em Ontem.
- **Como reproduzir (fora do commit):** relógio parado em 00:01 no Node e no navegador: a espera do título "Hoje" estoura.
- **Correção:** relógio parado às 15:00 de hoje nos dois lados; os avisos que chegam durante a prova seguem em ordem.

---

## ⚠️ TOLERADO (#3488): provas 3339-envio-duplo e 3381-medida falharam 1 vez no job qualidade

Duas provas falharam na mesma execução do job `qualidade` (workflow `console`), em 29/11/2026. Na reexecução do mesmo commit, as duas passaram. A causa não foi investigada.

- **Quando promover a corrigir:** segunda falha de qualquer das duas provas abre correção.
- **3381-medida:** promovida e corrigida na #3497 (entrada acima). A 3339 segue tolerada.

| Execução | Commit | Prova e linha | Erro |
|---|---|---|---|
| run 46235436889, 1ª tentativa | `936fbdc06` | `prova-3339-envio-duplo.mjs` (linha não aparece no log) | `b. o duplo clique em Enviar não pede o microfone`: "o microfone foi pedido 1 vez(es)  1 !== 0" |
| run 46235436889, 1ª tentativa | `936fbdc06` | `prova-3381-medida.mjs` (linha não aparece no log) | `FALHA prova-3381-medida.mjs (código 1)`; a linha do erro não aparece no log |

---

## ✅ CORRIGIDO (#3413): o prazo do Ctrl+clique da prova do sino contava antes do clique

A `prova-3394-avisos-no-sino.mjs` caiu 1 vez no passo 9c (linha 449 naquele commit), com "o Ctrl+clique não abriu
outra aba: o clique foi barrado". Foi no job `qualidade` da PR #3410, em d016a72e1 (run 46145588861, tentativa 1). Esse
commit só mexia em docs, e a suíte levou 853 s. A tentativa 2 do mesmo SHA passou, e o commit anterior da PR (a784f1bfb)
também.

- **Causa mais provável:** a espera da aba nova (`context.waitForEvent('page', { timeout: 3000 })`) era armada antes
  do clique, para não perder o evento, e o prazo contava dali. O próprio clique, porém, espera o link ficar clicável, e
  num runner lento isso pode passar de 3 s. A espera estourava com a aba a caminho, e o `.catch(() => null)` virava a
  mensagem "o clique foi barrado", que culpa o produto. O `abrirDestino` do `SinoDaSessao` não chama `preventDefault`
  com Ctrl, Cmd, Shift ou Alt. O log do CI não tem os tempos de cada passo, então o mecanismo foi reproduzido, não
  observado lá.
- **Hipótese refutada:** pela documentação, o evento `page` só sairia depois que o documento da aba nova respondesse,
  o que faria a lentidão do Vite pesar. Medido com o documento segurado 4 s por uma rota, o evento chegou em cerca de
  100 ms, com `about:blank`. O Vite não entra na conta. Com a CPU da página estrangulada 20 e 60 vezes, a aba chegou em
  menos de 0,6 s.
- **Como foi reproduzido:** com o link oculto por 3,5 s antes do clique (Red temporário, fora do commit), o clique
  terminou em 4,0 s, leu o aviso (`PATCH e3`), e a prova caiu com a mensagem do CI.
- **Correção:** a espera continua armada antes do clique, mas sem prazo próprio (`timeout: 0`, com `.catch` para o
  fechamento do contexto). O prazo de 10 s só começa depois que o clique termina. Com o link oculto por 3,5 s e por
  25 s, a prova passa (34,6 s e 54,8 s). Com um `preventDefault` posto no link (Red temporário), ela cai com a mensagem
  nova. Sem atraso, passou 3 de 3 vezes localmente, entre 30 e 35 s. As esperas de 3 s do 9e (Ctrl+Enter e
  Shift+clique) ficam como estão: não têm assert sobre a aba, e `destinos.context.close()` fecha a que sobrar.
- **Quando reabrir:** se o 9c cair com "nenhuma aba abriu em 10 s", trate como regressão do produto até prova em
  contrário. O Playwright só termina o clique depois de confirmar que o link o recebe, e a aba chega em menos de 1 s.
  Comece por um `preventDefault` no ramo das teclas modificadoras do `abrirDestino`. Esse ramo lê o aviso antes de
  retornar, então "o aviso foi lido" não inocenta o produto.

---

## ✅ CORRIGIDO (#3398): provas do Atendimento passavam do teto de 180 s do `rodar-provas` no CI

O job `qualidade` do workflow `console` caiu com código 143 (`[estourou 180s]`) na `prova-3386-r9.mjs` e na
`prova-3386-r8.mjs` no master em bcfeee654 (run 46094695856) e 0250268f6, e duas vezes seguidas na PR #3397 (run
46096512795). Todas as asserções davam ok; faltava tempo.

- **Por que era flaky:** cada prova sobe o próprio Vite e abre uma página por largura (1024, 1280, 1440) e tema (claro,
  escuro), às vezes com e sem o Assistente. No runner do GitHub, com 4 provas em paralelo, isso leva de 2 a 3 vezes o
  tempo local: a r9 inteira passa sozinha em 1m47s na máquina do Felipe e chegou a 148 s no CI. Qualquer prova acima de
  uns 120 s cai quando divide o runner com outras pesadas.
- **Como foi confirmado:** depois da #3407 (r9 dividida em A a C e D a H), o master 3bffd79de ficou verde (run
  46119442217), mas ainda com a r8 em 142 s e a r9-parte2 entre 103 s e 134 s nas duas tentativas.
- **Correção:** dividir sem mudar asserção, uma parte por processo do `rodar-provas` (teto segue 180 s).
  `prova-3386-r8` roda A e B, a `-parte2` C e a `-parte3` D. `prova-3386-r9` roda A a C, a `-parte2` D e a `-parte3`
  E a H. `prova-3363-fila-teclado` roda S1 e S2 e a `-parte2` S3 e S4; ela aborta se nenhum caso rodar no total.
- **Segunda rodada:** depois da PR #3409, o master 18b89f186 (run 46142048016, total de 1022 s contra 704 s) derrubou a
  `prova-3363-fila-teclado` (código 143) e levou a r8-parte2 (C e D) a 117 s. Medido à parte, o C da r8 leva 66 s e o D
  36 s localmente, daí a terceira parte.
- **Quando reabrir:** prova de navegador acima de 120 s no CI. Divida pelos itens dela do mesmo jeito; nunca suba o teto.

---

## ✅ CORRIGIDO (#3367): a prova da venda de balcão pedia o dia de um `UtcNow` lido depois da venda

Falhou 1 vez no job "Integração (parte 2)" do CI do master em `c191c8b25` (PR #3366, sem relação com caixa ou venda),
em 26/11/2026 às 03:00:00Z (00:00 em São Paulo), run 45745312637, tentativa 1:
`FinalizarVendaBalcaoIntegrationTests.VendaBalcao_paga_com_produto_novo_persiste_tudo_atomico`, "Expected totalDia to
be 75M, but found 0M (difference of -75)". A tentativa 2 do mesmo SHA passou sem mudança, e a mesma árvore passou na
PR (run 45744098319, 23:44 a 23:49 em São Paulo). Os outros 138 testes do assembly passaram no mesmo job.

- **Por que era flaky:** a prova faz a venda com o relógio real e, no fim, consultava o total com
  `HorarioBrasil.DataOperacional(DateTime.UtcNow)`, que lê o relógio de novo. O log fecha a prova 0,26 s depois de
  03:00:00Z, e ela leva cerca de 1 s: o pagamento foi carimbado antes da meia-noite de São Paulo e a consulta pediu o
  dia novo, que não tem pagamento. É o "Limite conhecido" da #2770 (a meia-noite entre o semeio e a consulta), numa
  prova que a #2770 não cobria.
- **Como foi confirmado:** o use case carimba `PagoEm` com `DateTime.UtcNow` e não tem relógio injetável, então a
  virada real não se força pela venda. Com o `PagoEm` gravado no último segundo do dia anterior, que é o que a
  meia-noite entre a venda e a consulta produz, a prova nova falhou com a derivação antiga (o helper pedindo
  `DataOperacional(DateTime.UtcNow)`) e a mensagem do CI (`to be 75M, but found 0M`), e passa pedindo o dia do
  `PagoEm` gravado. O rerun verde do mesmo SHA, depois da meia-noite, é o outro sinal.
- **Fix (#3367):** a prova pede o dia do `PagoEm` que o banco gravou, por `TotalDoDiaDoPagamentoAsync`. A venda foi
  para `VenderAsync`, que cerca o use case com `antes` e `depois` e prova que o carimbo é do relógio real. A prova nova
  `Total_do_dia_acompanha_o_instante_gravado_quando_a_meia_noite_cai_entre_a_venda_e_a_consulta` leva o `PagoEm` ao
  último segundo do dia anterior, confere 0 no dia novo e 75 pelo mesmo `TotalDoDiaDoPagamentoAsync`. Só teste.
- **Se voltar a falhar:** ver se alguma prova consulta o total do dia com `HorarioBrasil.DataOperacional(DateTime.UtcNow)`
  ou `HorarioBrasil.Hoje()` lido depois de semear. O dia sai de um instante que o banco gravou; com pagamentos em
  instantes diferentes, o certo é o intervalo do primeiro ao último, não um dia.
- **Limite conhecido:** a virada é simulada, não real: a prova nova move o `PagoEm` gravado e não exercita o use case
  sobre a meia-noite de verdade. Isso só some com relógio injetável no use case, que é mudança de produção e ficou
  fora da #3367.
- **Provas vizinhas conferidas (#3367):**
  - `RegistrarPagamentoPedidoConcorrenciaIntegrationTests.Saldo_de_encomenda_apos_sinal_online_quita_uma_vez_no_postgres`
    tinha a mesma janela, com dois instantes: o sinal leva o `agora` do semeio, o saldo leva o relógio do use case, e a
    consulta lia um terceiro `UtcNow`. Agora soma o intervalo do primeiro ao último `PagoEm` gravado
    (`GetTotalPagamentosPedidosNoIntervaloAsync`), sem depender de dia.
  - `PedidoDoPwaNoConsoleIntegrationTests.PedidoMistoRecebidoOntem_ConsolidadoHoje_RecebimentoFicaNoDiaOriginal` não
    falha na virada: o dia do recebimento sai do `PagoEm` gravado, e a consulta de "hoje" espera 0. Com a virada,
    "hoje" vira o dia seguinte, também vazio. Só muda qual dia vazio ela confere, falso verde aceito.
  - `BaixaDeLotesUnicaIntegrationTests` (campo `Hoje`, lido na carga da classe) não falha na virada: `Hoje` fica no
    máximo um dia atrás, e as validades usadas (-2, -1, 3, 5, 10, 20 e 30 dias) deslocam todas juntas e nenhuma fica a
    menos de um dia do limite entre vencido e válido. Nenhum veredito nem a ordem FEFO muda.

---

## ✅ CORRIGIDO (#3250): `ExecutorPorChaveTests` fixava qual de duas chaves pega a vaga primeiro

Falhou 1 vez no job "Unidade, arquitetura e Inventario" da PR #3247 (run 45286414101, tentativa 1, commit
`8ec22604c`), que não tocava em `.cs`: `O_limite_de_paralelismo_faz_chaves_diferentes_rodarem_uma_por_vez` esperava
`A inicio, A fim, B inicio` e viu `B inicio, A inicio, A fim`.

- **Por que era flaky:** `ExecutorPorChave.ExecutarAsync` começa com `await Task.Yield()`, então A e B, agendados
  juntos, voltam em ordem não garantida e disputam o `SemaphoreSlim(1)`. O contrato só promete ordem dentro da mesma
  chave. A exclusão mútua se manteve; o teste fixava a mais quem começa.
- **Como se confirmou:** o teste antigo falhou 39 vezes em 2000 repetições em sequência no mesmo processo, sempre com a
  mensagem do CI. Com um contexto de teste que roda B antes de A, falhou sempre.
- **Correção (#3250):** B só é agendado com A já na única vaga, sob uma `FilaManual` (contexto de sincronização do
  teste) que leva B até o semáforo na thread do teste antes de liberar A. Com o limite certo, B para no `WaitAsync`; se
  o limite deixasse duas chaves juntas, B rodaria ali e o teste falharia sempre (com `paralelismo: 2`, 200 de 200
  falhas). Sem espera de tempo e sem mudar o `ExecutorPorChave`. O teste novo passou em 2000 de 2000 em sequência,
  2000 de 2000 juntas (`Task.WhenAll`) e sob o contexto que, no teste antigo, rodava B antes de A.
- **Lição:** teste de concorrência não fixa a ordem entre trabalhos que o contrato deixa livres. Quem precisa começar
  primeiro entra antes de o outro existir, e o "não começou" se prova parando o outro num ponto conhecido, não com
  espera de tempo.

---

## ⚠️ TOLERADO (#3221): três provas de navegador do Console estouram 10 s na primeira tentativa do CI

Três falhas em três execuções do job `qualidade` (workflow `console`), em 23/11/2026, cada uma numa prova
diferente e sempre por espera de 10 s vencida. Nenhuma se repetiu: o job passou em seguida sem mudança de código.

| Execução | Commit | Prova e linha | Erro |
|---|---|---|---|
| master, run 45128292422, 1ª tentativa | `6b76d58d3` | `prova-2853-painel-assistente-navegador:116` | `locator.click` no botão Subir, 10 s |
| master, run 45135404512, 1ª tentativa | `a31803667` | `prova-2855-assistente-na-conversa-navegador:174` | `waitFor` detached, 10 s |
| PR 3222, run 45140513161 | `da36629c3` | `prova-1743-tamanhos-navegador:124` | `waitFor` visible da linha "Anotação para ... 1 kg", 10 s |

- **Por que é flaky:** causa não provada. O que se mediu: as três passam localmente na mesma árvore; a 2853 e a
  2855 passam com a CPU do navegador limitada em 1x, 4x, 8x e 12x (`Emulation.setCPUThrottlingRate`) e na suíte
  inteira local (425 ok); a 1743 passa com 5x (98 s) e, com 10x, não chega à linha 124: o executor a encerra no
  limite de 180 s, que é outra falha. Hipótese ainda sem prova para a 2853: `CanvasDoFluxo.jsx` reenquadra o canvas
  150 ms depois de abrir ou fechar o grupo e o clique pega o nó em movimento. Na 1743 a espera da linha 124 é a
  correção da #2982 (logo abaixo): se ela vence, a linha de 1 kg não apareceu em 10 s depois do clique em "Somar".
- **O que não é:** não é a corrida da `prova-1738` com a sugestão do Assistente, corrigida na #3223; aquela falhava
  por asserção e reproduz com CPU 10x. Também não há evidência de que as provas visuais novas saturem o Vite.
- **Como confirmar:** a mesma prova passa na execução seguinte do job no mesmo commit, sem mudança.
- **Por que não foi corrigido:** sem reprodução não há Red. A 2853 e a 2855 gravam `falha.png` em
  `EasyStock.Console/.build/`, mas o workflow `console` não publica artefato, então a tela da falha se perde.
- **Quando promover a "corrigir":** na próxima falha de qualquer uma das três. Antes disso, o passo que destrava
  é publicar `EasyStock.Console/.build/` como artefato do job `qualidade` quando ele falha (mudança de workflow,
  tier alto) e fazer a 1743 gravar screenshot na falha, como as outras duas.

---

## ✅ CORRIGIDO (#3223, registrado na #3221): `prova-1738-pedido-navegador` contava a sugestão do Assistente como escrita

Falhou 1 vez no workflow `console` do master em `a31803667` (23/11/2026), linha 103: a asserção "Montar e
recarregar não envia pedido nem inicia conversa na API" viu uma chamada que não era GET nem `marcar-lida`.

- **Por que era flaky:** a sugestão proativa do Assistente (`src/aplicacao/api/agente.js`) faz
  `POST /api/atendimento/conversas/{id}/sugestao` sozinha, 1,2 s depois de a conversa parar. Em máquina lenta a
  espera vencia no meio da prova.
- **Como se confirmou:** CPU do navegador 10x mais lenta: 5 de 5 falhas, a asserção listando só essa rota. Com a
  preferência do complemento desligada: 2 de 2 verdes.
- **Correção (#3223):** a prova roda com a preferência do complemento desligada e a asserção, sem afrouxar, diz
  método e rota do que viu.
- **Lição:** prova que proíbe escrita na API precisa desligar o que o Console dispara por temporizador.

---

## ✅ CORRIGIDO (#2982, registrado na #2973): `prova-1743-tamanhos-navegador` conta a linha de 1 kg antes de ela aparecer

Falhou 1 vez no workflow `console` do master em `925309989` (20/11/2026, 18:08Z), linha 127:
`Retirar 800 g preserva 1 kg`, esperado 1 e veio 0. A asserção de 600 g, logo antes, passou. O rerun do mesmo
SHA (attempt 2, 18:28Z) passou sem mudança nenhuma; a mesma prova também passou na PR #2963.

- **Por que é flaky:** depois de clicar "Somar Lasanha Bolonhesa Clássica 1 kg no pedido", a prova não espera a
  linha nova. Em seguida tira uma unidade de 800 g e conta "Anotação para ... 1 kg" com `.count()`, que lê o DOM
  na hora e não espera. Se a comanda ainda não renderizou a linha de 1 kg, a contagem dá 0. A linha de 600 g
  entrou antes do arrasto e por isso não sofre o mesmo atraso.
- **Como confirmar:** rodar de novo o job `console` no mesmo SHA. Passar no rerun sem mudança é o sinal.
- **Por que não foi corrigido:** a issue pediu só o registro. A correção é uma linha:
  `await page.getByRole('button', { name: 'Anotação para Lasanha Bolonhesa Clássica 1 kg', exact: true }).waitFor()`
  logo depois do clique de 1 kg.
- **Quando promover a "corrigir":** na segunda falha com a mesma mensagem, ou antes, se alguém mexer nessa prova.
- **Correção (#2982):** o `waitFor()` acima entrou logo depois do clique de 1 kg.

---

## ✅ CORRIGIDO (#2871): `prova-2395-ficha-navegador` lia o botão antes da troca de pessoa

Falhou no CI da PR #2874 em 19/11/2026 (17:27Z, linha 52, `true !== false`) e 1 vez em 21 rodadas locais. A prova
chamava `window.trocarPessoa()` e lia `isEnabled()` de "Manter texto para esta pessoa" logo em seguida; o `setState`
ainda não tinha sido aplicado e o botão às vezes seguia habilitado. Agora a prova espera o botão desabilitado
(`getByRole(..., { disabled: true }).waitFor()`) antes de afirmar.

---

## ✅ CORRIGIDO (#2770): provas do Caixa do dia falhavam nos primeiros minutos depois da meia-noite de São Paulo

Visto em `EasyStock.Infra.Postgre.IntegrationTests/Workflows/CaixaDoDiaNumerosIntegrationTests.cs`, em 16/11/2026
às 03:02:20Z (00:02 em São Paulo), em duas PRs sem relação com o caixa. Três provas falharam:
`Dia_fechado_mostra_o_fechamento_e_o_que_entrou_depois_fica_em_pos_fechamento` ("Expected caixa.PosFechamento to
be 80M ... but found 0.00M"), `Lancamento_gravado_depois_do_fechamento_some_do_retrato_e_o_estorno_diz_o_motivo_certo`
("Expected caixa.PosFechamento to be 30M, but found 0.00M") e
`Linha_de_pagamento_de_pedido_traz_numero_do_dia_cliente_e_quem_registrou` (lista sem a primeira linha).

- **Por que era flaky:** as provas derivavam os instantes de `DateTime.UtcNow` menos 5, 3, 2 ou 1 min e calculavam
  o dia operacional a partir de um deles. Nos primeiros minutos depois das 03:00Z parte dos lançamentos caía no
  dia anterior, e o dia consultado não continha o que o teste semeou. Os use cases usam o relógio real
  (`HorarioBrasil.Hoje()`, `DateTime.UtcNow`), então deslocar tudo para outro horário não resolvia.
- **Como foi confirmado:** `InstantesDoDiaOperacionalTests` com a derivação antiga (o próprio `agora`, sem
  empurrar para dentro do dia) falhou em 3 de 3 para `03:02:20Z`, `02:59:58Z` e `03:00:00Z`, com os lançamentos
  espalhados por 15/11 e 16/11.
- **Fix (#2770):** `InstantesDoDiaOperacional.Ancora` empurra `agora` para dentro do dia operacional dele, com
  folga para o maior recuo e o maior avanço da prova. Todas as provas do arquivo derivam daí, e a ordem e o
  espaçamento entre os instantes não mudam. A prova do helper roda sem banco e sem relógio, com `agora` fixo.
- **Se voltar a falhar:** ver se algum use case novo carimba ou filtra por um relógio que não seja o dia
  operacional de agora, ou se a prova voltou a semear com `DateTime.UtcNow.AddMinutes(-N)` solto. Instante
  semeado depois de `FecharCaixa` precisa ser derivado depois dele, como `Ancora(DateTime.UtcNow, ...)` de novo.
- **Limite conhecido:** as provas com banco só rodaram em horário comum; a virada é provada pelo helper, com
  `agora` fixo. Se a meia-noite real cair entre o semeio e o `FecharCaixa` da mesma prova (milissegundos a poucos
  segundos por dia), o fechamento vale para o dia novo e a prova ainda pode falhar. Isso só some com relógio
  injetável no use case, que é mudança de produção e ficou fora da #2770.
- **Classes vizinhas conferidas (#2769):** `CaixaFechamentoTravaIntegrationTests`,
  `SangriaSimultaneaIntegrationTests` e `MobileCashPromoverIntegrationTests` também semeiam com "agora menos N",
  mas nenhuma prova delas depende de a abertura cair no dia de hoje; não falham na virada.

---

## ✅ CORRIGIDO (#2814): três provas de navegador do Console dependiam de tempo e falhavam com a máquina carregada

Visto em 16/11/2026, em `npm run qualidade` na #2803, com outra medição de navegador na mesma máquina. Sozinhas,
as 3 passaram no mesmo commit.

| Prova | Falha | Causa |
|---|---|---|
| `prova-1728-teste-email-navegador.mjs` | `page.goto` passou de 10 s | o teto de 10 s da prova valia também para abrir a página |
| `prova-1743-tamanhos-navegador.mjs` | `5 !== 4` em "Tentativa bloqueada não escreve na API" | o POST `/sugestao`, que o aplicativo manda sozinho ao abrir a conversa, chegou depois da contagem |
| `prova-hub-navegador.mjs` | `waitFor` do `data-estado="carregando"` passou de 30 s | a leitura demorava 900 ms de relógio real; com a máquina lenta, acabava antes de a prova olhar |

- **Como foi confirmado:** com 8 processos ocupando CPU numa máquina de 12, a 1728 falhou de novo no `goto` de
  10 s e a 1743 falhou no próprio `goto`. As outras duas causas saem da mensagem da falha e do código: a da 1743
  nomeia o POST `/sugestao` a mais, e a do hub espera um estado que dura 900 ms.
- **Fix (#2814):** o hub segura a leitura num portão que a prova solta depois de conferir o "Carregando…" (três
  pontos da prova usavam os 900 ms). A 1743 conta só as escritas que mexem no pedido; `/marcar-lida` e `/sugestao`
  já eram aceitas pela asserção do fim da prova, mas a contagem de escritas não as ignorava. A 1728 e a 1743 dão
  60 s só à navegação; as esperas da tela seguem em 10 s. O hub não mexeu na navegação.
- **Se voltar a falhar:** `goto` acima de 60 s é máquina sem CPU, não a prova. No hub, ver se alguma leitura
  nova ficou fora do portão. Na 1743, ver se o aplicativo passou a mandar outra escrita ao abrir a conversa.
- **Limite conhecido:** com o portão fechado, a leitura presa conta os 25 s de `AbortSignal.timeout` do
  `usePulsoDoHall.js`, que o relógio falso da prova não controla. Se a prova levar mais de 25 s entre fechar e
  soltar o portão, o cartão vira "erro" em vez de "carregando". A entrada do hub mais abaixo (arrasto por toque) é
  outro ponto e segue tolerada. As provas da entrada #2809 não foram mexidas.

---

## ⚠️ TOLERADO (#2809): provas de navegador do Console estouram o tempo no gate local carregado

Visto em 16/11/2026, no head `777ffef10` da PR #2806, em duas rodadas completas de `npm run qualidade` com outras
sessões usando a máquina. Cada rodada falhou em uma prova diferente, sempre por timeout do Playwright:

| Rodada | Prova | Falha |
|---|---|---|
| 1 | `prova-1847-nota-resumo.mjs` | `click` em "Abrir Atendimento" passou de 5 s |
| 1 | `prova-2478-pedidos-navegador.mjs` | `waitFor` da navegação "Telas de Cadastros" passou de 12 s |
| 2 | `prova-1685-sinal-navegador.mjs` | `page.goto` passou de 8 s |

- **Por que é flaky:** causa provável, não medida. O runner roda as provas em paralelo, e cada prova de navegador
  abre seu Chromium (a 1847 sobe também seu próprio Vite). Com a CPU disputada, o `goto` e o primeiro render
  passam dos timeouts fixos de 5 a 12 s. Isolada, a 1847 levou 68 s.
- **Como confirmar:** `node ferramentas/rodar-provas.mjs <nome>` no mesmo commit. As 3 passaram isoladas, e cada
  uma passou na outra rodada completa. O CI do mesmo head ficou verde (job `qualidade`).
- **Por que não foi corrigido:** só aparece com a máquina carregada por fora. Subir timeout sem medir esconderia
  lentidão real da tela.
- **Quando promover a "corrigir":** se a mesma prova falhar em duas rodadas completas seguidas, ou se aparecer no CI.

---

## ⚠️ TOLERADO (#2697): impresso entrega/a5 falhou uma vez na suíte local carregada

Visto em `EasyStock.Api.UnitTests/Services/Impressao/PedidoImpressoHtmlTests.cs:107`,
`TodoDocumentoSaiEmTodoPapelComONumeroEOQr(documento: "entrega", modelo: "a5")`, em 15/11/2026. A suíte
local deu 2177/1 com os testes de integração Postgres rodando em paralelo na mesma máquina. A mensagem da
falha não foi guardada. Isolado, o teste passou 3 de 3.

- **Por que é flaky:** causa não confirmada. O teste usa dados fixos. A suspeita é o `RenderTimeout` do
  `ScribanRenderer`, que vale 500 ms fora do CI (o CI usa 2 s, ver #910 abaixo). Com
  `EASYSTOK_SCRIBAN_TIMEOUT_MS=1`, o teste falha com `TimeoutException`, então o mecanismo existe. Duas
  rodadas de carga não reproduziram: 3 e depois 8 suítes completas em paralelo, 0 falhas em 11.
- **Como confirmar:** rodar de novo. Se voltar, guardar a mensagem. `TimeoutException: Renderizacao de
  template excedeu 500ms` confirma a suspeita.
- **Por que não foi corrigido:** apareceu uma vez, só localmente e sob carga externa. Subir o timeout de
  produção ou mexer no teste sem reproduzir seria chute.
- **Quando promover a "corrigir":** na segunda falha, ou se aparecer no CI (lá o timeout já é 2 s).

---

## ✅ CORRIGIDO (#3431): prova do hub não via a troca de ordem depois do arrasto por toque

Visto em `EasyStock.Console/ferramentas/prova-hub-navegador.mjs:161`, no job `qualidade` da PR #2616 (run
43667676409, head `276a3b392`): `page.waitForFunction: Timeout 30000ms exceeded`, logo depois do log "Produção movido
para a posição 2 de 6". Em 28/11/2026 reapareceu na mesma espera (`:171`): master `c783b0345` 1 em 15 rodadas
isoladas, branch da PR #3430 2 em 12 e 1 vez no `npm run qualidade`.

- **Causa:** a falha não estava no toque, e sim no segundo passo de teclado, 13 linhas antes. O `KeyboardSensor` do
  dnd-kit 6.3.1 só liga o ouvinte de teclas num `setTimeout` depois de pegar o item (`attach` em `core.esm.js`). A prova
  usa `page.clock` falso. Com a máquina carregada, o `ArrowDown` e o `Escape` chegavam antes desse timer e se perdiam.
  O arrasto de teclado ficava preso, e o dnd-kit não começa outro arrasto com um ativo, então o toque era ignorado. A
  `assert.deepEqual(ordem, teclado)` passava sem provar nada, porque nada tinha mudado.
- **Hipótese refutada:** a suspeita era que a reordenação só aplicasse depois de um `runFor` posterior à espera. Na
  falha, um `runFor(60)` extra não muda a ordem. Só limitar a CPU da página (`Emulation.setCPUThrottlingRate` com rate
  6, 20 e 40) também não reproduz: deu 9 ok em 9. Hipótese, sem medição: a página lenta atrasa o timer e as teclas
  por igual.
- **Como foi reproduzido:**
  - Com 14 processos `node -e "for(;;){}"` numa máquina de 12 núcleos, a prova original falhou 1 vez em 12. O
    diagnóstico mostrou o anúncio "Cozinha sobre a posição 1 de 6" e `aria-pressed="true"` 8 s depois do `touchEnd`.
  - Com o relógio falso parado nesse passo, a falha sai com a mesma assinatura: 2 falhas em 7. Para repetir, ponha
    `await page.clock.pauseAt(await page.evaluate(() => Date.now() + 1))` logo depois de `const teclado = await
    ordem(page)` e `await page.clock.resume()` logo antes de `assert.deepEqual(await ordem(page), teclado)`.
  - Mandar os 12 `touchMove` sem esperar cada um mostrou uma segunda corrida: 2 falhas em 3, com "Cozinha solto na
    posição 1". O `touchEnd` chegava antes do render do `over`, e o dnd-kit soltava o cartão sobre ele mesmo.
- **Correção (só na prova):**
  - `pegarPeloTeclado` espera o `aria-pressed` e roda `clock.runFor(1)`, que solta o timer do sensor.
  - O segundo passo espera "sobre a posição 2" antes do Escape e espera o arrasto terminar antes de comparar a ordem.
    Agora prova que o Escape desfaz um movimento de fato.
  - O toque espera "sobre a posição 2" antes do `touchEnd`.
  - `PROVA_CPU_LENTA=6` limita a CPU da página. Não reproduz a falha (ver acima); serve só para conferir que a
    prova aguenta a página lenta.
- **Prova:**
  - A que conta: com a correção, a prova passou 10 de 10 nas duas condições de Red (relógio parado e toques em
    rajada). Sem o `runFor(1)`, ela volta a travar em "sobre a posição 1".
  - Indício, não prova (com 1 falha em 12, a antiga passaria 12 de 12 em cerca de 35% das vezes): sob a mesma carga
    de 14 processos, 12 de 12. Em rodadas isoladas, 20 de 20 sem limite e 20 de 20 com `PROVA_CPU_LENTA=6`.
- **Quando reabrir:** se uma espera de anúncio do hub estourar, confira primeiro se o `aria-pressed` sobrou de outro
  arrasto. Na troca de versão do dnd-kit, confira se o `KeyboardSensor` ainda liga o ouvinte num `setTimeout`. Se
  deixou de ligar, o `runFor(1)` sobra, mas não quebra nada.

---

## ✅ CORRIGIDO (#2357, #2010): stream do chat do site media relógio de parede abaixo de 2 s

Visto em `ChatSiteControllerTests.RespostaDaLojaChegaPeloStreamEmMenosDeDoisSegundos`: 2,43 s, 2,74 s e 3,25 s
em PRs de 23/10 (#1929, #1931), 2,05 s na #2310 e 2,275 s no master `d3c31ea72` (run 43175092348). Todas
passaram no rerun do mesmo SHA, em PRs que não tocam o chat.

- **Por que era flaky:** o stream lê a cada `IntervaloStream` (1 s) e o teste exigia a resposta em menos de 2 s
  de parede. Com o runner carregado, uma leitura lenta somada ao ciclo passava do limite.
- **Como foi confirmado:** com a leitura que acha a resposta atrasada em 1,5 s, o teste antigo falhava em 1 de 1.
- **Fix:** `RespostaDaLojaSaiNoStreamNaLeituraQueAEncontra` afirma a ordem, não o tempo: a resposta sai no
  stream antes da leitura seguinte, e `IntervaloStream` fica em até 1 s. O atraso de 1,5 s ficou no teste, então
  quem voltar a medir parede vê a falha sempre. 20 de 20 verdes localmente.
- **Se voltar a falhar:** não é mais carga do runner. Ver se o controller passou a escrever a mensagem depois
  da leitura seguinte ou se o intervalo subiu.

---

## ✅ CORRIGIDO (#2433): prova do Financeiro contava o Sair da tela de carregamento

Visto em `EasyStock.Console/ferramentas/prova-financeiro-navegador.mjs:69`, no job `console` do master em
`7edefc785` (run 43349117808). A tentativa 1 falhou com `1 !== 0` e a 2 passou com o mesmo SHA.

- **Por que era flaky:** a prova passou a rodar no CI com a #2410. Logo depois do `page.reload()`, o App
  mostra "Carregando seus módulos / Aguarde um instante.", e essa tela tem um botão Sair próprio
  (`App.jsx`, `if (!dados)`). Depois do segundo reload, a prova só esperava textos sumirem. Esses textos
  também não existem na tela de carregamento, e a `conferirSessao` contava Sair solto antes de a
  moldura montar. O log da falha mostra "Aguarde um instante.".
- **Como foi confirmado:** com `/api/auth/me/modulos` atrasado em 1,5 s, a prova falhava em 1 de 1, na
  mesma linha e com o mesmo `1 !== 0`.
- **Fix (#2433):**
  - A `conferirSessao` espera o avatar da conta à vista antes de contar. A tela de carregamento e a
    moldura nunca aparecem juntas, e com a tela pronta o Sair solto continua proibido.
  - O atraso de 1,5 s ficou na prova, no segundo reload. Assim, quem tirar a espera vê a falha sempre,
    não de vez em quando.
- **Se voltar a falhar:** não é mais a carga dos módulos. Ver qual tela tinha o Sair na captura.

---

## ✅ CORRIGIDO (#1680) — teste do canário de telemetria dependia do timeout de produção

Visto em `TelemetriaGeocodingTests.Sem_a_protecao_o_canario_vaza_no_span_e_no_log` (os três testes da
classe tinham a mesma exposição).

- **Por que era flaky:** o teste (I8.2, #1661) usa os clientes reais de CEP e de geocodificação contra
  um servidor local, e eles vinham com o timeout de produção (1 s no ViaCEP, 2 s no Nominatim). No run
  38318901505 (master `8831b2a9`) a primeira chamada, fria, passou de 1 s; o cliente do ViaCEP devolveu
  nulo, como manda o contrato dele, e o teste caiu em `NullReferenceException` na linha 93, com duração
  de 1 s. Já tinha falhado uma vez na máquina de dev antes do merge e foi mal diagnosticado como
  contagem de spans.
- **Como foi confirmado:** com o servidor local respondendo em 1,5 s, os três testes falhavam em 3 de 3.
- **Fix (#1680):** `PrazoLargoSoNoTeste` sobrepõe o timeout dos `HttpClient` só dentro do teste, e o
  servidor local passou a demorar 1,2 s de propósito. Assim o teste é determinístico nos dois sentidos:
  quem tirar o prazo largo vê a falha sempre, não de vez em quando.
- **Se voltar a falhar:** não é mais prazo. Olhar o que foi para span ou log.

---
## ✅ CORRIGIDO (#1822) — OTP em rajada e trava de outro host nos jobs

Vistos em PRs só de console, em 14/10/2026, e passando no master minutos antes.

- **`LoginTentativasConcorrenciaTests.RajadaDeCodigosCertosConsomeOOtpUmaVezSo`** (run 38642604450, PR #1815):
  uma das quatro requisições com o código certo recebeu `OtpTentativasExcedidasException`. **Era bug do código**,
  não do teste: a requisição que leu o OTP antes do consumo da outra tinha a reserva de tentativa recusada pelo
  `NOT Consumido` do WHERE, e o caso de uso tratava toda reserva recusada como tentativas esgotadas. Fix: reserva
  recusada com o OTP já consumido (lido sem rastreamento, `ConsumidoAsync`) responde `OtpInvalidoException`.
  Teste unitário determinístico: `ExecuteAsync_ReservaRecusadaPorqueOutraRequisicaoConsumiu_LancaOtpInvalido`.
- **`JobsEmDoisHostsIntegrationTests.*_ComATravaDoOutroHost_PulaARodada`** (run 38643283929, PR #1818): a rodada
  com a trava livre não registrou nada. **Era corrida do teste**: `DeterTravaAsync` soltava a trava fechando a
  conexão sem pool, e fechar não espera o backend do PostgreSQL sair; o `pg_try_advisory_lock` da rodada seguinte
  ainda achava a trava presa e pulava. Fix: `pg_advisory_unlock` explícito antes de fechar (`TravaDeOutroHost`).
- **Medição:** no master, 19 de 19 verdes numa máquina ociosa (a corrida não aparece fora da carga do CI; o OTP foi provado pelo teste unitário). Na branch, 40 de 40 verdes nos quatro testes. No CI a falha do OTP apareceu 3 vezes em 14/10 (#1815, #1818, #1821).
- **Se voltar a falhar:** no OTP, olhar quem mais recusa a reserva; nos jobs, conferir se outra conexão do
  mesmo teste segura a chave.

---
## ✅ CORRIGIDO (#1117) — gate de worktrees paralelos compartilhava a pasta de build

Visto em `MigrationDesignerHygieneTests` (qualquer arch-test pode ser a vitima).

- **Por que era flaky:** `gate.ps1` e `build-check.ps1` (ADR-0040/ADR-0029) compilavam com
  `-o %TEMP%\easystok-build-check`, pasta unica para todos os worktrees da maquina. Em 2026-09-29, com
  sessoes paralelas, o pre-commit de `chat-site-1097` falhou com `ReflectionTypeLoadException`
  (`ISessaoChatSiteRepository`/`SessaoChatSite` nao encontrados) e o stack trace apontava para
  `gate-zero-arch-tests`: o build do outro worktree sobrescreveu a saida entre o build e o robocopy.
  Reexecutar passava. Corrida, nao regressao.
- **Fix (#1117):** `scripts/poka-yoke/build-out-dir.ps1` deriva a pasta de um hash do caminho do repo:
  `%TEMP%\easystok-build-check-<hash8>`. Estavel no mesmo worktree (incremental preservado), distinta
  entre worktrees. As pastas antigas/orfas em `%TEMP%` podem ser apagadas a mao sem risco.
- **Se voltar a falhar:** confira se o stack trace aponta para outro caminho de repo; se sim, alguem
  reintroduziu pasta de saida fixa.

---

## ✅ CORRIGIDO (#910) — timeout 500ms do ScribanRenderer no CI

Afetava dois testes, mesma causa: `ScribanRendererTests.Templates_diferentes_geram_resultados_independentes`
e `EmailTemplateRenderSmokeTests.Template_de_email_renderiza_sem_erro_de_sintaxe`.

- **Por que era flaky:** os testes exercitam o `ScribanRenderer`, que impunha `RenderTimeout = 500ms`
  hardcoded. Em runner do CI (primeiro run pós-JIT, GC, testes em paralelo) a primeira renderização
  passava de 500ms e disparava `TimeoutException : Renderizacao de template excedeu 500ms`. Visto no
  run 28685566400 (triagem #822) e depois **2/2 consecutivos, sem carga concorrente**, no run
  29111058019 (master pós-#909) — o gatilho ">5%/sprint" deste próprio doc, cruzado.
- **Fix (#910):** `ScribanRenderer.RenderTimeout` passou a ler `EASYSTOK_SCRIBAN_TIMEOUT_MS` (fallback
  500ms); `ci.yml` seta `2000` no step de teste. **Prod e dev local seguem em 500ms** — a guarda de
  sanidade não foi diluída, só o piso do runner lento do CI.
- **Se voltar a falhar mesmo com 2s:** aí é renderização de fato lenta (regressão), não timing —
  investigar o template, não subir mais o teto.

---

## ⚠️ AMBIENTE (#1110) — Smart App Control bloqueia a DLL dos arch-tests no gate

Não é teste flaky, é bloqueio da máquina local. Fica aqui porque aparece como "gate estranho" no pre-commit.

- **Sintoma:** em 2026-09-29 o Windows Smart App Control bloqueou
  `.build\arch-gate\EasyStock.ArchitectureTests.dll` ("Uma política de Controle de Aplicativo bloqueou
  este arquivo", `0x800711C7`). O vstest pulou o assembly, disse "Nenhum teste corresponde ao filtro
  `Category=Architecture`" e **saiu 0**. O `gate.ps1` confiava só no exit code e dava VERDE falso.
- **Fix (#1110):** o `gate.ps1` grava TRX em `.build\arch-gate-results\arch.trx` e exige
  `Counters/@executed > 0`. Zero testes executados agora é VERMELHO com **exit 4**.
- **Se o gate der exit 4:** confira a mensagem do vstest. Com `0x800711C7`, o bloqueio é do Smart App
  Control (Segurança do Windows > Controle de aplicativos e navegador); rode de novo ou valide pelo CI.
  **Não** contorne com `--no-verify` nem afrouxe a checagem do TRX.

---

## Política geral

- **Não marcar teste como flaky sem documentar aqui.** Sem entrada neste arquivo + comment no próprio teste, o "sabe-se que é flaky" não é compartilhável (e some quando a memória do dev some).
- **`[Trait("Category","Flaky")]`** não é usado intencionalmente — flaky deve ser visível em qualquer run, não escondido em categoria opcional.
- **Re-run automático em CI:** não há. Teste desta lista que voltar a falhar é corrigido, não repetido.
