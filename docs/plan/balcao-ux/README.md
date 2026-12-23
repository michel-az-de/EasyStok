# Balcão que se entende sozinho: plano de UX

Data: 28/10/2026. Base: master `c59b696e5`. Status: APROVADO pelo Felipe em 28/10 com as 6 recomendações da seção 9. Issue #2130.
Banca: 4 agentes (inventário no código, tela real medida, pesquisa de mercado, IA). Custo medido: 1,18 milhão de tokens.
Relatórios completos da banca em `banca/` (A inventário, B tela real, C pesquisa; a parte D, da IA, saiu com o atendimento automático na #3745); as capturas PNG da B ficaram fora do repo. Este plano absorve a #1766 e a parte do Balcão da #1777.

## 1. Diagnóstico em números

O Balcão FUNCIONA. Ele só não fala uma língua só: cada tela, ícone e botão foi nomeado na hora em que nasceu.

| Problema | Número medido | Fonte |
|---|---|---|
| A mesma coisa com vários nomes | "Balcão" tem 4 sentidos, "Resumo" 4 e "Atendimento" 4. A cesta do cliente tem 6 nomes. A IA tem 6 a 8 nomes | A |
| Um ícone com vários sentidos | `relogio` tem 7 sentidos, `check` 6 e `log-out` serve a Encerrar e a Sair da conta. Não existe engrenagem: Configurações usa `automacao` | A, conferido |
| Dois sistemas de ícone | `Icone` (95 chaves, metade em português e metade com nome Lucide) e `MarcaIcone` (34). O mesmo módulo tem ícone diferente no trilho e no Hall | A |
| Sem tooltip de verdade | Não existe componente; 37 de 54 botões só-ícone não têm dica | A |
| Ação com nome variável | 14 grupos de ação com nomes diferentes; dispensar tem 4 rótulos (Fechar 19, Voltar 20, Cancelar 15, Manter 11) | A |
| Primitivos ignorados | 58 `<button>` crus, 2 famílias de chip à mão, cerca de 25 selos à mão, 6 mecanismos de feedback, 36 modais com 14 larguras | A |
| Ruído | 42 a 52 controles visíveis ao mesmo tempo no desktop, 6 animações infinitas, 12 cores com significado | B |
| Gestos demais | Montar e cobrar leva 6 gestos no desktop e 8 no celular. Abrir a ficha leva 3 gestos, uma rolagem de 317 px e 2 fechamentos. Enviar o cardápio leva 3 gestos e se chama "Link de compra" | B |
| Celular | 10 de 21 alvos abaixo de 44 px na conversa; Voltar sai do app em vez de voltar à lista; as mensagens ficam com 56% da altura | B |

O que já está bom e FICA: 100% dos botões só-ícone têm nome acessível, a menor fonte é de 13 px, não há rolagem horizontal, o CSS não tem hex fora de `tokens.css`, o `prefers-reduced-motion` é respeitado e já existem tokens de movimento (90/150/220/320 ms). O motor de IA é bom e seguro por desenho; a casca é que parece beta.

## 2. Princípios (a régua de toda PR deste plano)

1. **Copiar o que a atendente já sabe.** O WhatsApp é a referência de conversa, o Gmail a de lista e ações, o Android a de navegação. Só inventamos o que nenhum deles tem: pedido, cobrança e cozinha.
2. **Um conceito, um nome, um ícone.** Isso vale para todo o console e é guardado por teste, não por boa vontade.
3. **Uma ação primária por tela.** O resto fica no menu ⋮ ou aparece só quando faz sentido (divulgação progressiva).
4. **A IA propõe, a pessoa confirma com 1 toque.** Nada com efeito sai sem confirmação.
5. **Desfazer em vez de "tem certeza?"** Confirmação fica só para o irreversível, com o botão nomeado pela ação.
6. **Medir antes e depois.** O roteiro Playwright da banca B vira ferramenta versionada, e cada onda fecha com os números da seção 7.

## 3. Gramática do console (Onda 1)

### 3.1 Vocabulário canônico (o que a tela diz)

| Conceito | Nome na tela | Sai da tela |
|---|---|---|
| Módulo | Atendimento | "Balcão" como nome de coluna e de aba |
| Lista de conversas | Conversas | Balcão |
| Uma conversa | Conversa (cabeçalho com o nome do cliente) | Atendimento (aba do celular) |
| Painel lateral do cliente | Cliente | Ficha, Resumo, "Resumo de Fulana" |
| Cesta em montagem | Pedido (Comanda N, como na #1883) | Seleção do atendimento, Seleção da comanda, Comanda compartilhada, Pedido atual, Link do cliente |
| Mandar o cardápio | Enviar cardápio | Link de compra, Fotos como segunda rota |
| Mandar a cobrança | Cobrar | Gerar cobrança, Link do pedido |
| Fechar o atendimento | Concluir conversa | Encerrar (4 botões) |
| Passar para outra pessoa | Passar conversa | Transferir, ícone sem rótulo |
| A IA | Assistente | Agente, Automático, Automáticas, IA assumir atendimento, agente do EasyStok |
| Quem responde | "Assistente respondendo" / "Você respondendo" | Modo, Automático |
| Regra fixa (regex) | Dica | cartões de regra dentro do balão da IA |
| Termos internos | proibidos na tela | Canhoto, Lead, Peça, esteira, Console, Hall, Trilho, "a dona" (13 ocorrências) |
| Hora ou prazo falado | "14h30", "18h", "9h40" (prazo ou horário falado) | "14:30" fora do relógio da mensagem; o relógio da mensagem é "HH:MM" |

### 3.2 Dicionário de ícones (uma biblioteca, um sentido)

Adotar **`lucide-react`**: é o mesmo traço que já está na tela, mais de 40 chaves já são caminhos copiados dele, e cada ícone tem nome canônico. `Icone` vira uma fachada fina sobre ele, as chaves passam a ser o NOME DO CONCEITO e o `MarcaIcone` é absorvido.

| Conceito | Lucide | Material Symbol (referência) | Hoje |
|---|---|---|---|
| Configurações | `settings` (engrenagem) | settings | `automacao` (sliders) |
| Buscar | `search` | search | `lupa` e `search`, duplicados |
| Filtrar | `list-filter` | filter_list | não existe |
| Mais opções | `ellipsis-vertical` (⋮) | more_vert | `ellipsis` horizontal |
| Voltar | `arrow-left` | arrow_back | sem cabeçalho no celular |
| Fechar | `x` | close | `fechar` e `x`, duplicados |
| Anexar | `paperclip` | attach_file | `anexo` |
| Enviar | `send-horizontal` | send | 2 ícones no composer |
| Áudio | `mic` | mic | ok |
| Fixar / Arquivar | `pin` / `archive` | push_pin / archive | fixar não existe |
| Passar conversa | `user-round-plus` | person_add | `user-plus` sem rótulo |
| Nota interna | `sticky-note` | sticky_note_2 | `nota` |
| Cliente | `user-round` | person | `ficha` |
| Pedido | `shopping-bag` | shopping_bag | `shopping-cart` e `package` |
| Cobrar | símbolo oficial do Pix (BCB) + `credit-card` | não existe `pix` | `dollar-sign` |
| Cardápio | `book-open` | menu_book | `cardapio` e o ícone do módulo |
| Entrega | `bike` | two_wheeler | `moto` |
| Concluir conversa | `circle-check` | check_circle | `log-out` |
| Sair da conta | `log-out` (só no menu da conta) | logout | `log-out` (14 usos) |
| Lembrete / Programar | `alarm-clock` / `calendar-clock` | alarm / schedule_send | `relogio` (7 sentidos) |
| Assistente (IA) | `sparkles` | auto_awesome | `agente` (robô) |
| Mensagem automática (fala do sistema, não o Assistente) | `bot` (robô) | smart_toy | `settings` (engrenagem) |
| Ajuda | `circle-help` | help | `ajuda` |

### 3.3 Componentes que passam a ser obrigatórios

| Componente | Regra | Substitui |
|---|---|---|
| `Tooltip` | hover e foco, atraso de 500 ms, "Verbo + objeto" e o atalho; nunca em toque | 100 `title` nativos |
| `BotaoIcone` | exige `rotulo`; gera o aria-label e o Tooltip sozinho; alvo de `--toque` (40 px no mouse, 48 px no toque); ícone de 16, 20 ou 24 px | 54 botões só-ícone |
| `MenuDeAcoes` | o menu ⋮, um só: gatilho `ellipsis-vertical` em `BotaoIcone`, itens com `motivo` ou `detalhe`, `marcado` para chave; sem item, o gatilho não existe; o que cada conversa oferece vem de `dominio/acoesDaConversa.js` (#2185) | 7 menus, com 5 rótulos e 3 ícones |
| `Pilula contagem` | o contador do app: 18 px, número tabular, tom neutro, marca ou perigo; a folha da tela só diz o lugar (#2185) | 8 desenhos de contador |
| `Aviso` (snackbar) | 3 tons, com "Desfazer" opcional, 1 por vez, no pé da tela | 6 mecanismos de feedback |
| `Selo` | status = cor + ícone + texto; no máximo 4 estados de conversa | cerca de 25 selos à mão |
| `Folha` | painel lateral no desktop e bottom sheet no celular | 5 overlays próprios, modal sobre modal |
| `Modal` | 3 larguras (`sm` 560, `md` 760, `lg` 880, tokens `--modal-*`), rodapé "Cancelar" + primário à direita | 14 larguras |
| `Vazio` | frase + próxima ação | estados vazios mistos |

**Guardas (testes de teto, padrão que o repo já usa):** nenhum `<button>` cru em `features/atendimento` e `features/caixa-de-entrada`; o `Icone` só aceita chave do dicionário; nenhum termo proibido em JSX; nenhuma duração ou easing literal em CSS. O teto começa no número atual e só desce.

### 3.4 Movimento

| Uso | Transição | Token |
|---|---|---|
| Trocar de conversa | fade through | 150 ms padrão |
| Lista → conversa (celular) | eixo compartilhado horizontal | 220 ms ênfase |
| Abrir Folha ou Modal | entrar subindo, SAIR descendo (hoje não há saída) | 220 / 150 ms |
| Aviso | fade | 150 ms |
| Urgência | 1 pulso ao chegar, depois estático | zera as 6 animações infinitas |

### 3.5 Copy

- Botão = verbo + objeto ("Cobrar R$ 84,00", "Enviar cardápio"). "Tentar de novo" é a forma única.
- Dispensar: **Cancelar** desiste do diálogo, **Fechar** sai de painel sem mudança, **Voltar** é só navegação. Em diálogo cujo assunto é cancelar, a dispensa vira "Manter pedido".
- Erro sem culpa e sem "Ops!": o que houve e o que fazer. Estado vazio sempre com a próxima ação.
- A voz da Casa vale só no que o cliente vê; o console fala em operação.

## 4. O Balcão estilo WhatsApp (Onda 2)

```
DESKTOP (>= 1280)                                      CELULAR (APK, < 600 dp)
+-----------+-------------------------+----------+     Conversas  ->  Conversa  ->  Cliente
| Conversas | Fulana  · respondendo ⋮ | Cliente  |     (lista)       (Voltar)      (folha)
| [busca]   |-------------------------|  Pedido  |     barra inferior: Conversas · Pedidos · Mais
| Todas     |  mensagens              |  Entrega |
| Não lidas |                         |  Cobrar  |
| Precisa   |-------------------------|          |
| Aguard.$  | 📎 [ / respostas  ] 🎤➤ |          |
+-----------+-------------------------+----------+
```

| # | Mudança | Hoje (medido) | Meta |
|---|---|---|---|
| 1 | Títulos visíveis nas 3 colunas: Conversas, a conversa e Cliente | nenhuma coluna tem título no desktop | 3 títulos |
| 2 | Chips de filtro: Todas, Não lidas, Precisa de você, Aguardando pagamento | chips cortados em 1280 e "Precisa de você 11" com 8 destacados | 4 chips, contador = destaque |
| 3 | Cartão de conversa como no WhatsApp: avatar, nome, prévia, hora, contador e 1 selo | 8 ou mais elementos por cartão | 5 elementos |
| 4 | Clicar no nome ou no avatar abre o Cliente | 3 gestos, 317 px de rolagem e 2 fechamentos | 1 toque |
| 5 | Composer: clipe, "/" para respostas (lista do tamanho da tela), áudio que vira enviar | 2 ícones de enviar e respostas num popover de 148 px | 1 enviar, "/" filtrando |
| 6 | Enviar cardápio no clipe e no "/cardapio" | 3 gestos e 2 rotas | 1 gesto |
| 7 | Pedido numa Folha sobre o Cliente, sem trocar a lista; ordem fixa Itens → Entrega → Pagamento → Cliente (#1766 itens 2, 4 e 5) | o cardápio troca a lista e a conversa encolhe 27% | conversa intacta |
| 8 | Cobrar com prévia do que o cliente vai receber | 6 gestos no desktop e 8 no celular, link sem prévia | 3 e 4 gestos |
| 9 | ⋮ do cabeçalho com Passar, Lembrete, Nota, Concluir e Fixar; 1 só "Concluir" com Desfazer (#1766 item 3) | 2 a 4 "Encerrar", modal tipo PDF | 1 ação + Desfazer |
| 10 | Celular: a pilha lista → conversa → Cliente usa o histórico, e o Voltar do Android volta | Voltar sai do app | Voltar volta |
| 11 | Celular: alvos de 44 px, cabeçalho de 56 px, sem subcabeçalho fixo | 10 de 21 alvos pequenos, cabeçalho de 132 a 176 px | 0 pequenos, mensagens com 75% ou mais |
| 12 | Configurações: uma porta, ⚙ no menu da conta, com a seção Atendimento dentro | 4 portas | 1 |

## 5. Assistente único (Onda 3)

Modelo mental: **um nome (Assistente), um ícone (✨) e um lugar.** O selo ✨ aparece só em texto que um modelo escreveu.

| # | O que | Já existe | Esforço |
|---|---|---|---|
| 1 | Resumo da conversa no topo: "quer 2 bolos para sábado, falta o endereço" | molde em `ResumirClienteUseCase` | P |
| 2 | Rascunho fantasma no composer, aceito com Tab, regerar ou descartar em 1 toque; funde "Sugerir resposta" e o completar | os dois existem separados | P/M |
| 3 | Chips de próxima ação (Enviar cardápio, Cobrar, Pedir endereço) | na mesma chamada do resumo | M |
| 4 | Extrair o pedido da conversa para a comanda, com os campos destacados e confirmação | `adicionarItem` existe; falta a proposta `propor_itens_no_pedido` | M |
| 5 | Cartões de regra viram "Dica", sem selo de IA; sai o cartão "Exemplo de análise de foto" | regex locais | P |
| 6 | Linha do tempo do que o Assistente fez por turno, com teto de custo diário | só `UsoIa` soma | M |

Fica como está: o atendimento automático segue desligado por padrão (#1889). Ligar o modo copiloto (o Assistente escreve, a pessoa aprova) é uma decisão posterior, depois do item 2 medido.

## 6. Consertos já (Onda 0: fixes de tier baixo, antes de tudo)

| # | Defeito | Evidência | Risco |
|---|---|---|---|
| 1 | O campo envia como pessoa com o Assistente atendendo, e o aviso "Assumir" fica fora da tela (y = -228 px) | B-02 | ALTO: duas vozes falando com o cliente |
| 2 | Falha no turno do agente só vai para o log e a conversa não escala (`ProcessarTurnoAgenteUseCase.cs:26-30`) | D | ALTO: cliente sem resposta |
| 3 | Dois classificadores de "precisa de você" (servidor e regex): o contador dá 11 e só 8 ficam destacados | B-61, D | médio |
| 4 | A tela abre numa conversa fora da fila e o foco não vai para o campo | B-01, B-04 | +1 clique por resposta |
| 5 | Loja no topo do celular: alvo de 32 x 44 px só-ícone; fora do horário fecha num toque (dentro do horário pede justificativa, conferido em `expediente.js:102`) | B-62 | médio |
| 6 | O completar com Tab manda a conversa ao provedor sem chave para desligar | D | privacidade |
| 7 | Botão fechar do cardápio sem nome acessível | B | baixo |

## 7. Como saber que deu certo

| Métrica | Hoje | Meta | Onda |
|---|---|---|---|
| Gestos para montar e cobrar (desktop / celular) | 6 / 8 | 3 / 4 | 2 |
| Gestos para abrir o Cliente | 3 + 2 fechamentos | 1 | 2 |
| Gestos para enviar o cardápio | 3 | 1 | 2 |
| Controles visíveis em 1280 | 42 a 45 | 30 ou menos | 2 |
| Alvos abaixo de 44 px no celular (conversa) | 10 | 0 | 2 |
| Animações infinitas | 6 | 0 | 1 |
| Nomes da IA na tela | 6 a 8 | 1 | 1/3 |
| Ícones com mais de 1 sentido | relógio 7, check 6, log-out 2 | 0 | 1 |
| Botões só-ícone sem Tooltip | 37 | 0 | 1 |
| SUS com atendentes (3 rodadas de 5, tarefas cronometradas) | não medido | 80 ou mais; responder em 15 s ou menos | 5 |

A meta de SUS e de tempo é proposta minha, não vem de fonte. A média de mercado do SUS é 68.

## 8. Ordem, PRs e tier

| Onda | Entrega | PRs | Tier |
|---|---|---|---|
| 0 | Consertos da seção 6 | 4 fixes (1 por tema) | baixo |
| 1 | ADR "Linguagem do console" + este plano versionado em `docs/plan/balcao-ux/` | 1 | ALTO (precisa de `aprovado`) |
| 1 | `lucide-react`, dicionário, Tooltip, BotaoIcone, Aviso, Selo, tokens de movimento e guardas | 2 | ALTO (`package.json`); depois baixo |
| 1 | Vocabulário e copy aplicados no Atendimento | 1 | baixo (spec aprovada) |
| 2 | Estrutura WhatsApp, itens 1 a 12 | 4 (lista, conversa e composer, Cliente e Pedido, celular) | baixo (spec aprovada) |
| 3 | Assistente, itens 1 a 6 | 3 (front, back do resumo e rascunho, extração) | baixo, exceto migração se houver |
| 4 | Mesma gramática nos outros módulos (#1777) | por módulo | depois da validação |
| 5 | Teste com atendentes + `scripts/ux/medir-balcao` versionado | 1 | baixo |

Com o plano aprovado e versionado, as PRs das ondas 1 a 3 viram "spec de plano aprovado" e saem do tier alto. O roteiro de medição da banca B entra na Onda 1 para que todo antes e depois seja comparável.

**Fora do escopo:** o APK piloto (#2129, outra frente, que consome a mesma gramática depois), os módulos congelados, ligar o atendimento automático e qualquer biblioteca nova além de `lucide-react`.

## 9. Decisões que só o Felipe toma

| # | Decisão | Recomendação | Alternativa |
|---|---|---|---|
| 1 | Nome na tela | **Atendimento → Conversas / Conversa / Cliente**, como no WhatsApp | manter "Balcão" como nome da lista |
| 2 | Biblioteca de ícones | **lucide-react** (mesmo traço, troca invisível) | Material Symbols Rounded (cara de Android e Gmail, troca o visual inteiro) |
| 3 | Ícone da IA | **✨ sparkles** (convenção de mercado) | manter o robô |
| 4 | Pedido no desktop | **Folha sobre o painel Cliente**, com a lista sempre visível | manter o cardápio no lugar da lista |
| 5 | #1766 (6 itens de 13/10) | **aceitar todos dentro da Onda 2** | decidir item a item |
| 6 | Completar com Tab | **manter, com chave de desligar e aviso de privacidade** | fundir com o rascunho só sob demanda |

Decidido pelo Felipe em 11/11/2026 (#2185): enviar numa conversa atendida por colega assume a conversa sem pedir confirmação e sem avisar o colega. Só o botão Assumir pede confirmação. O servidor também não barra (`EnviarMensagemConsoleUseCase` chama `Assumir` em todo envio humano).

## 10. Sprint transversal de linguagem e controles (#2140)

Pedido do Felipe em 28/10/2026: revisar a harmonia do sistema inteiro com banca e contrabanca, tomando Produtos e Pedidos do piloto PWA como referência. Esta execução não encerra as ondas anteriores nem substitui seus aceites.

### Decisões aplicadas

- Transferir a clareza e a hierarquia do piloto, sem normalizar rótulos automaticamente. Ações ambíguas conservam verbo e objeto; valores, consequências e permissões permanecem explícitos.
- Usar Conversas, Conversa e Cliente na navegação; Enviar cardápio e Concluir conversa nas ações; Assistente para quem responde. Contato substitui o jargão Lead sem prometer recência do cadastro.
- O componente `Botao` compartilha altura mínima de 40 px no desktop e 48 px em telas estreitas ou ponteiro de toque. O Composer deixou de impor exceções de 36/40/44 px. Campos, foco, temas e estados desabilitados seguem os tokens existentes.
- Secundários tonais, campos sem sombra interna e modais sem desfoque decorativo. Mantidos contraste, foco por teclado, proteção de rascunho e cores semânticas.
- Configurações usa engrenagem; Assistente usa sparkles; opções usa reticências verticais; concluir conversa deixa de usar o ícone de sair da conta. Sem nova dependência.
- Prazo de resposta vencido mantém trilho vermelho, motivo e texto acessível, com seleção e hover distinguíveis. Removido o pisca contínuo.
- No celular, o cabeçalho global fica em Conversas. Loja, sino e Mais continuam acessíveis ao voltar à lista pela barra inferior; deixam de ocupar espaço permanente em Conversa e Cliente. A troca de abas conserva conversa e rascunho.
- Concluir conversa mostra mensagem e consequências primeiro; avaliação, anotações e relatório ficam em Ver resumo da conversa. Na leitura de uma conversa anterior, o resumo começa aberto. Imprimir e os dados do relatório foram preservados.

### Banca e contrabanca

A banca revisou linguagem, componentes e fontes dos módulos. A contrabanca leu o diff e as capturas, contestando as propostas antes do fechamento:

| Achado | Correção |
|---|---|
| Compactação do piloto esconderia objeto e risco da ação | Não importar o normalizador; manter nomes explícitos |
| Remover pedido sugeria cancelamento, mas a operação apenas retirava da viagem | Retirar da viagem |
| Mensagem de permissão prometia consulta que o ramo não renderiza | Orientação à administração sem promessa falsa |
| Engrenagem extrapolava viewBox | Vetor corrigido dentro de 2..22 |
| Em 320 px, Enviar quebrava para terceira linha e Assumir para segunda | Composer e faixa ajustados preservando alvos de 48 px |
| Cabeçalho e prévia de relatório consumiam área de trabalho | Cabeçalho contextual e resumo expansível |

### Cobertura e limites

| Área | Revisão desta rodada |
|---|---|
| Componentes, navegação, Atendimento, Cliente e conclusão | Código, build e navegador local em modo demonstração |
| Início, Caixa, Configurações, Cozinha e Entregas | Código e navegação local de demonstração; capturas apenas após conteúdo montar |
| Gestão: cardápio, categorias, produção, insumos, receitas, calculadora, planejamento, perdas, impressão, integrações, respostas e avisos | Trechos alterados revisados no fonte; compilação e verificações do Console |
| Login | Leitura do fonte; sem alteração prioritária |
| API, perfis reais, dispositivos físicos e produção publicada | Não homologados nesta rodada; dependem de ambiente/sessão identificados |

As evidências locais ficam em `.build/harmonia-ux/`, fora do versionamento. A medição por viewport no navegador não equivale a prova em aparelho Android físico.

### Validação

- `npm run qualidade`: lint, camadas, verificações de moeda, 264 pares de contraste nos dois temas e build.
- Gate do repositório: build .NET e 60 testes de arquitetura aprovados.
- Regressões de sincronização, clareza, SLA, acessibilidade e composição visual executadas. Após as falhas de nomenclatura no primeiro CI, executada toda a bateria do workflow do Console: 97 scripts aprovados localmente. Expectativas de nomes atualizadas sem alterar contratos funcionais, revisadas pela contrabanca.
- A prova antiga #1870 conserva duas falhas de asserção já reproduzidas no baseline `f60107af8`: composição da faixa e implementação de Escape no menu da conta. Nenhuma foi introduzida por este sprint.
- No Vite de desenvolvimento, os diálogos abriram e desmontaram; no build de produção local, abriram normalmente. A hipótese é o evento close enfileirado durante a dupla montagem do StrictMode; a lógica de Modal não foi alterada nesta rodada.

A revisão integral por perfil e a aceitação estética do Felipe permanecem abertas. As ondas de Tooltip, BotaoIcone, Folha do pedido e navegação Android do plano continuam com seus próprios aceites.

## 11. Continuação com o ambiente informado pelo Felipe

Ambiente: `https://app.easystok.online/`. A sessão autenticada disponível carregou o frontend publicado `4f9304242d0252e95e924b8737588f435bdb9eb7`, ancestral da base desta PR. Não houve troca de perfil.

- Inspeção de consulta em 21 telas: Início; Itens do cardápio, Categorias e Banco de imagens; Estoque do dia, Produção do dia, Insumos, Receitas, Calculadora, Planejamento e Perdas; Canais, Integrações, Impressão, Usuários e Histórico de acesso; Caixa do dia; Painel de entregas, Agenda de encomendas e Janelas de entrega; Cozinha. O formulário Novo prato foi aberto e cancelado sem preencher ou salvar.
- Nenhuma ação operacional de cadastro, pedido, pagamento, envio ou configuração foi confirmada. Conversas não foram selecionadas: o código registra leitura ao abri-las. Isto é inspeção da interface publicada, não execução do candidato contra a API.
- A tentativa de prévia do candidato na origem de produção não foi suportada pela ferramenta. O HTML publicado permaneceu original e a interceptação foi removida. Não há comprovação de bloqueio de escritas; nenhuma é alegada como tal.
- O catálogo real confirmou o problema de busca alinhada no rodapé de um painel alto de chips. O candidato agora usa busca e Categoria no topo, com seletor nativo e contagens, disponibilidade abaixo e Limpar filtros quando existe recorte ativo. As categorias e a seleção continuam visíveis. Filtros, contagens e restrição de reordenação foram preservados.
- Complementadas retentativas e mensagens de erro do Cardápio e Produção; pesquisa de receita usa Assistente e ações explícitas. Preservadas atribuição, licença e consequência de substituir insumos. Lotes deixa de dizer ativos quando a mesma lista inclui vencidos. Links de retorno e legendas acessíveis seguem Conversas.
- O componente candidato foi exercitado no navegador por um harness local ignorado, com fixtures dos testes existentes e sem encaminhar chamadas ao backend. Categoria + disponibilidade, busca e Limpar filtros conferidos; campos, ajuda, menus e labels medidos em 48 px em 320/390. Capturas de 1440, 390 e 320 conferidas, com temas claro/escuro. Não é comparação com conteúdo idêntico: produção tinha 43 itens e a fixture tem 3.
- A captura inicial nomeada 390 tinha 365 px e recorte. Foi preservada com nome explícito de captura incompleta e substituída por evidência real de 390 x 844. Manifesto local com dimensões e SHA-256 em `.build/harmonia-ux/producao/manifesto.json`; imagens e dados da loja permanecem fora do Git.
- A bateria completa do workflow do Console voltou a passar: 97 scripts. As expectativas adaptadas de nomenclatura mantêm permissões, rascunhos, quantidades e idempotência.

Ao fim desta etapa permaneciam abertos o aceite visual, a validação do candidato no ambiente de API e os demais perfis e estados operacionais. A homologação local desses perfis continua na seção 12. Esta continuação não autoriza merge ou publicação.

## 12. Homologação com API e perfis reais (#2140, 29/10/2026)

Ambiente descartável exclusivo, sem dados ou credenciais de produção: API `127.0.0.1:18740`, PostgreSQL 17 `127.0.0.1:55740`, Console em build de produção com fonte `api` em `127.0.0.1:5194` e Mercado Pago falso em `127.0.0.1:18741`. Todos os listeners conferidos em loopback. API e Worker compilados após integrar `origin/master`, SHA `cdcec245f7305aaf58d5d130c97e47885aa8a31d`, confirmado por `/health/version`; `/health/ready` respondeu 200. Os complementos posteriores alteram apenas o Console e este registro.

Os três usuários de teste foram criados por HTTP e vinculados explicitamente aos perfis canônicos Dona, Atendimento e Cozinha. As permissões foram extraídas da DLL do candidato e relidas no banco: 19, 7 e 3 respectivamente. Os usuários demo legados não substituem essa matriz.

| Prova | Resultado |
|---|---|
| `onda1-perfis-http.ps1` | 70 verificações: login, módulos, entrada, capacidades, consultas permitidas, recusas de escrita e refresh dos três perfis |
| `jornada_pedido_a_dinheiro.py` | 28 passos: três clientes pelo chat do site, cadastro/endereço, prévia e pedido, link de pagamento com webhook falso, cartão, dinheiro, KDS, entrega e fechamento do caixa |
| Cardápio e Produção por HTTP | 28 requisições com status esperado e 13 verificações: cadastro/edição de categoria e prato, persistência, produção pela Cozinha, idempotência, contagem, perda e saldo; massa própria arquivada/ocultada ao fim |
| Receitas, custos e planejamento por HTTP | 23 requisições e 11 verificações: insumo a R$ 3,00, receita de 2 porções com 4 unidades, custo de R$ 6,00/porção; Dona e Cozinha calculam 6 porções com 12 unidades necessárias e R$ 36,00; escritas gerenciais da Cozinha recusadas e quantidade zero validada |
| Isolamento entre empresas | 13 verificações: EmpresaId divergente recusado; IDs de produto da outra empresa não consultáveis/alteráveis; produto e caixa da empresa B intactos |
| Interface com login real | Dona cadastra prato e conclui conversa; Atendimento ajusta disponibilidade e relê após recarregar; Cozinha registra lote e visualiza etiqueta e saldo; rota administrativa bloqueada |

Na jornada, a gaveta terminou em R$ 188,00: abertura de R$ 100,00 e pagamento em dinheiro de R$ 88,00. Pix e cartão somaram R$ 100,00 fora da gaveta; total do caixa de R$ 288,00. Dados relidos após o fechamento.

No navegador, as telas de Produção, consultas de insumos/receitas, Planejamento, Perdas, Caixa, Entregas, Agenda, Canais, Integrações, Impressão, Usuários e Histórico de acesso foram carregadas com API real. Conferidos os estados de consulta da Cozinha e Atendimento, navegação móvel, tema claro/escuro, preservação do rascunho entre Conversa e Cliente e ausência de transbordamento horizontal em 320 px. A etiqueta foi visualizada; não houve impressão física.

### Correções encontradas durante a homologação

- Removido o jargão Lead do resumo e do histórico. Contato sem cadastro conserva o fato conhecido sem presumir que um histórico ainda não consultado não tenha compras.
- O menu móvel de Gestão deixa de citar Balcão; Receitas apresenta descrição neutra para perfis de consulta e mostra Rende 1 porção no singular.
- Os botões de metadados da mensagem, incluindo automática, mediam 19 px em 320 px. Agora usam o mesmo token de alvo dos controles: 40 px no desktop e 48 px no toque. Mantidas a ação de abrir a definição, a identificação da origem e a possibilidade de reenviar.
- Os filtros da lista de conversas e o seletor Responsável ainda impunham 32 px; a faixa Não entregues, 44 px. Essas exceções também passam ao token compartilhado, mantendo as contagens, a rolagem dos canais e as ações.

### Revisão e limites

- `npm run qualidade` aprovado após os ajustes: lint, camadas, moeda, 264 pares de contraste e build. O workflow completo contém 98 comandos Node: 97 scripts diretos e um grupo de três arquivos `node --test`, com 14 testes aprovados. Todos passaram nesta execução.
- Gate final do repositório: build .NET e 60 testes de arquitetura aprovados.
- A contrabanca revisou as correções, contestou a afirmação Contato sem compras e conferiu a abrangência do CSS. A prova de renderização adicional passou em 39 verificações.
- No isolamento medido, o filtro de EmpresaId divergente retorna 403, embora a instrução do projeto peça 400. O acesso foi negado e os dados ficaram intactos. É uma discrepância preexistente de contrato, sem alteração de autorização neste PR.
- As provas extras, fora do workflow, têm falhas preexistentes: #1839 conserva uma asserção de fonte obsoleta sobre `aDevolver`; #1442 falha ao conferir `estadoInicial` após importação e em dois rótulos anteriores. A causa da primeira falha de #1442 não foi diagnosticada; os arquivos envolvidos foram comparados com o HEAD anterior e não mudaram com os ajustes de alvo. Nenhuma asserção foi alterada. Mantido também o registro da prova antiga #1870 da seção 10.
- Integrações externas permaneceram falsas, stub ou desligadas: o teste não comprova Mercado Pago real, Meta/WhatsApp, SMS, e-mail externo, LLM, Google Maps ou Lalamove. Android físico e impressão física continuam fora desta homologação. O ambiente publicado recebeu somente a inspeção de consulta da seção 11.

Evidências, roteiros locais, respostas e capturas em `.build/harmonia-ux/lab-real/`, ignorados pelo Git. O aceite técnico desta etapa é para revisão do PR; o aceite estético do Felipe e o merge/publicação são etapas posteriores.

## 13. Atendimento, ficha e Gestão reconstruídos (29/10/2026)

Superfícies quadradas, sem contornos decorativos; ações contextuais, Respostas em dropdown e Mais ferramentas. A tipografia da casa permanece na interface. Caveat é embarcada com sua licença OFL apenas nos post-its e apontamentos da comanda de papel, sem dependência nova. As denominações passam a Ficha, Pedido e entrega, itens e Cobrança pendente. O sinal discreto da cobrança respeita movimento reduzido, sem alterar o estado financeiro.

Gestão abre com busca de tarefas permitidas para a sessão. Entrar numa tarefa transfere o foco ao painel; voltar transfere à busca. Reabrir Gestão retorna à entrada. Etiquetas usa BotaoIcone compartilhado com nome acessível, bloqueios e impressão preservados. Notas internas só viram post-its após confirmação da API. Podem ser soltas na tela, arrastadas, movidas por setas, restauradas e recolhidas. O armazenamento local guarda apenas coordenadas por conversa/nota, sem texto nem autor.

A ficha reúne contato, tags, endereço, notas e histórico. A foto possui GET/POST/DELETE autenticados, validação do conteúdo, reprocessamento em JPEG de até 512 px e armazenamento privado. Não se presume foto de perfil no webhook da Meta. Calcular frete reutiliza o cálculo da vitrine da empresa da sessão, com endereço salvo e sem criar pedido. Fora da cobertura exige combinação, sem cotação falsa de zero. Pedido já criado abre a entrega existente; rascunho consulta o frete independentemente.

Baixar PDF produz arquivo pelo servidor com foto privada, cadastro, compras, notas, conversas, data no fuso operacional e paginação. O teste HTTP descobriu erro com foto retangular; a correção preserva proporção. Também foi corrigido o singular de pedido. A migration `20261029052346_AddFotoCliente` adiciona somente a coluna opcional da chave privada. O snapshot gerado atualiza metadados preexistentes de push, sem DDL de push nesta migration. Aplicação e comparação do modelo verificadas no PostgreSQL descartável.

### Evidência técnica

- Qualidade do Console aprovada: lint, camadas, moeda, contraste e build. Os 102 comandos Node do workflow foram executados: 101 diretos e um grupo de três arquivos com 14 testes TAP. Cinco provas foram adaptadas aos novos contratos visuais/acessíveis e passaram na reexecução; falhas originais e logs foram preservados. A prova 2146 passou em três verificações; seu trecho opcional Chromium não foi executado neste ambiente.
- Gate aprovado: build .NET e 60 testes de arquitetura. Testes focais de foto, processamento, acesso, frete e PDF aprovados. O renderizador cobre imagens quadradas, horizontais, verticais e ficha extensa com paginação.
- HTTP real: foto com 28 verificações; frete com 19 requisições e nove verificações; PDF com 12 verificações. A matriz nova executou 58 requisições e 79 verificações nos perfis Dona, Atendimento e Cozinha, incluindo 14 recusas e refresh mantendo permissões.
- O navegador cadastrou uma foto sintética e baixou o PDF correspondente. Arquivo aberto e renderizado: uma página, imagem incorporada, endereço, pedido e nota confirmados, sem cortes. Post-it moveu por teclado e arraste real, com posição conferida após recarga. Busca, foco e reabertura da Gestão e cotação real de R$ 12,00 também foram conferidos pela interface.

Laboratório em loopback: API 18740, PostgreSQL 55740, frontend 5194. Evidências ignoradas em `.build/harmonia-ux/reconstrucao/` e `.build/harmonia-ux/lab-real/`. A divergência preexistente de EmpresaId explícito (403 em vez de 400) permanece na seção 12, com acesso negado e dados intactos. Integrações externas reais, Android físico e impressão física não foram homologados. Produção recebeu somente a inspeção de consulta da seção 11.

Aceite técnico para revisão depende dos checks do commit final e da integração com o master atual. Aceite visual do Felipe, merge e publicação são etapas posteriores.

A revisão cruzada final encontrou a exceção do helper comum que aceita outra empresa para SuperAdmin. Os novos endpoints de foto e PDF agora exigem a empresa do JWT inclusive para esse nível. Foto recusa divergência com 400; no PDF a guarda específica também recusa SuperAdmin com 400, mantendo o filtro preexistente do CRM que responde 403 para os demais níveis antes da action. A bateria focal de autorização, módulos e controllers passou em 61 testes, incluindo recusa antes de acessar repositório, arquivo ou renderizador. Os demais endpoints do CRM não foram alterados.

A CI encontrou uma expectativa anterior do JSON da inbox sem o novo campo opcional `fotoUrl`. A comparação integral foi preservada e atualizada, com prova adicional de foto persistida retornando URL privada versionada e contato sem cadastro retornando nulo. A classe passou em cinco testes, sem ignorados, usando o PostgreSQL real do Testcontainers e sua fixture original; o banco do laboratório não foi usado nem alterado por essa prova.

## 14. Mesa de trabalho, viagem e composição da ficha

Os post-its acompanham somente a ficha selecionada. Podem ocupar a área da tela, ser redimensionados, movidos pelo cabeçalho ou pelas setas e recolhidos à ficha. O mesmo painel móvel recebe a comanda, a viagem e propostas da assistente. A posição é limitada à área visível e restaurada após recarregar. Entrada e saída usam movimentos curtos, respeitando a preferência por movimento reduzido. Os controles mantêm cantos quadrados e alvos de toque compartilhados; removidos também o contorno por sombra e a curva residual das mensagens recebidas.

As preferências locais guardam somente IDs e geometria, separadas por empresa e usuário. O texto das notas vem da API privada e fica em memória. Trocar de ficha esconde suas notas sem perder a posição; sair da conta limpa os dados visíveis. A lista agora carrega páginas de 50 notas, sem o limite anterior de cem, em uma área de rolagem limitada com prévias de duas linhas. O texto integral permanece no post-it aberto e na ficha. A origem de uma nota solta vira uma linha compacta, sem duplicar o post-it.

A viagem usa o pedido vinculado ao cliente, o itinerário e os estados existentes de Entregas. Exige Atendimento e Entregas, com validação da empresa do JWT e da relação cliente/pedido. O cálculo de frete pode manter a viagem iniciada ao lado da conversa, atualizando-a a cada 15 segundos. O sistema não tem posição GPS nessa projeção e não a simula. O mapa oficial embutido depende de `VITE_GOOGLE_MAPS_EMBED_KEY`, chave pública restrita por origem e API. Sem ela, aparecem aviso compacto, link para o Maps e paradas reais. A chave privada do cálculo de rotas não é exposta ao navegador.

`POST /api/atendimento/assistente/ficha` faz uma inferência nova a partir da conversa e do dossiê da empresa autenticada. Retorna de um a seis blocos de tipos fechados; rejeita tipos, ações e propriedades desconhecidas. Comanda e frete continuam usando valores reais da aplicação. Nota e rascunho são propostas que exigem a ação da atendente; o modelo não executa ferramentas, envia mensagens ou salva notas. O endpoint usa a política de limite de chamadas de IA. A interface descarta respostas da conversa anterior, da sessão anterior ou recebidas após encerramento.

O 503 investigado no laboratório vinha de `Anthropic:Enabled=false` e ausência de configuração ativa da API; não comprova falta de créditos. A ficha recebeu um provedor Claude Code CLI opcional, desligado por padrão, sem substituir o cliente dos agentes existentes. Para ativá-lo no ambiente autorizado: `MontagemFicha:Cli:Enabled=true`, `ExecutablePath` com caminho absoluto do executável oficial e autenticado pelo próprio CLI, e `TimeoutSegundos` entre 1 e 120 (padrão 60). Testado com Claude Code 2.1.268. A execução usa diretório temporário vazio, entrada privada por stdin, schema fechado, ferramentas/MCP/hooks/skills desligados e nenhuma persistência de sessão. Telemetria e captura de prompts são desativadas no processo filho. Há limite de saída, uma inferência simultânea e encerramento da árvore do processo por cancelamento ou timeout. O código não lê arquivos de credenciais nem altera o ambiente pai.

### Evidência desta rodada

- Os 105 comandos Node do workflow e a qualidade do Console passaram. A prova antiga #1804 exigia a seção de pedido removida; foi atualizada para exigir a abertura da comanda móvel e proibir a referência obsoleta, preservando a verificação de foco no horário.
- A prova de painel/mesa passou em 13 grupos, incluindo 120 notas independentes, migração das coordenadas, isolamento de sessão, teclado, cancelamento, redimensionamento e remontagem do componente com posição e tamanho exatos. O navegador confirmou duas notas e a comanda simultâneas, arraste real, redimensionamento, teclado, ocultação ao trocar de ficha e restauração das posições após voltar e recarregar. Recolher a comanda devolveu o foco ao botão de origem. Dois defeitos encontrados nessa conferência, sobrescrita da posição inicial e foco indevido ao voltar, foram corrigidos e repetidos.
- API e PostgreSQL reais do laboratório: 101 notas cadastradas pelo contrato HTTP e relidas em páginas de 50, 50 e uma, sem perdas ou duplicatas; 127 requisições e 20 verificações de notas. Viagem com 22 requisições e 11 verificações, incluindo permissões e isolamento. A fixture foi vinculada à conversa pelo domínio, preservando valores e estado, e relida por sete verificações HTTP. Frete de R$ 12,00 e viagem em rota foram conferidos pela interface, inclusive Ver ao lado.
- A integração controlada de composição da ficha passou em 20 verificações HTTP, com provedor falso identificado como tal, incluindo entradas inválidas, contexto de outra empresa, contrato fechado e ausência de escrita. Ela não comprova inferência real. O ensaio de limite de chamadas confirmou recusas 429 sem chamar o provedor.
- A inferência real pelo Claude autenticado passou primeiro no CLI e depois pela API secundária 18840: dez verificações HTTP, resposta válida em aproximadamente 23 segundos, sem chamar o provedor falso nem gravar mensagens ou notas. A aplicação enviou os dados sintéticos pelo stdin; credenciais não foram extraídas. Testes finais: 21 de integração do provedor, 33 de aplicação de IA, oito de controller da composição, 17 de aplicação de notas/viagem e dez de controller/repositório de notas/viagem, todos sem ignorados. Gate final com build e 60 testes de arquitetura aprovado.
- Na interface do commit a2d459ad0, a API principal 18740 compôs cinco blocos com Claude real. Soltar e recolher uma proposta transferiu o foco para sua alça e de volta a Organizar. Revisar nota abriu o texto proposto sem salvar automaticamente; Cancelar não gravou. A mesma conferência encontrou perda de foco nesse cancelamento e altura ilimitada da lista de notas. O ajuste final devolve o foco somente ao abridor válido no fechamento explícito, respeitando troca de conversa, ação externa e callback; uma conclusão assíncrona após desmontagem não fecha outra nota. A prova existente #1586 passou em 41 casos, sem novo comando no workflow. A interface confirmou retorno ao botão Adicionar nota após cancelar e após salvar uma nova nota pela API; os 105 comandos e a qualidade foram repetidos com sucesso.

Evidências ignoradas em `.build/harmonia-ux/movimentos/` e `.build/harmonia-ux/lab-real/`. As provas desta seção se referem ao candidato local; não representam publicação em produção. Fotos, PDF e jornadas por perfil da seção 13 continuam preservados.

## 15. Harmonia aprovada e aplicação transversal, 29/10/2026

Felipe aprovou a prancha 01 e pediu a mesma linguagem em todo o sistema. A direção usa branco quente, carvão marrom e âmbar pontual, superfícies retas sem contorno decorativo, Nunito na operação e Caveat apenas nos papéis. A escala comum é 15 px no corpo, 14 px no apoio e 13 px nos metadados; o trilho tem uma exceção de 12 px. Controles têm alvo de 40 px no computador e 48 px no toque. Foco visível, avisos, erros e movimento reduzido continuam explícitos. Fontes são locais, sem dependência do Google Fonts no Console.

A aplicação alcança a fundação compartilhada e as áreas de Atendimento, Gestão, Entregas, Cozinha, automações, acesso, avisos, lembretes, ajuda, cardápios e áreas públicas. A Cozinha conserva estados e urgências visíveis; a leitura física à distância não integra esta prova. A ponte visual do PWA preserva os scripts de pedidos, compras, produção, sincronização e impressão; as fontes e o CSS entram no cache offline, sem reescrever a operação.

No Atendimento, a conversa recebe a maior parte da largura, com lista e ficha compactas. Filtros de canal, responsável e ordenação ficam juntos e devolvem o foco após a escolha. Notas entram no fio como eventos recolhidos; o texto completo e os papéis móveis continuam disponíveis, só na ficha selecionada. A ficha apresenta identidade, pedido, notas e histórico antes dos recursos avançados, com acesso direto ao PDF. Enviar conserva rótulo e dica de teclado; ferramentas secundárias mantêm texto visível no menu estreito. Encerramento, cobrança, autorização e confirmação seguem o estado real do pedido.

As larguras usam `cdb.larguras.v2`: a migração da chave antiga acontece uma vez, sem apagar a origem. Escolhas novas, inclusive 360/420 ou os valores dos padrões, sobrevivem ao recarregamento. As posições dos post-its não são alteradas por essa migração.

A contrabanca repetiu consultas HTTP na API real do laboratório: 98 requisições, 141 verificações aprovadas, com perfis Dona, Atendimento e Cozinha, notas paginadas, foto e PDF privados, viagem e cálculo de frete. Não criou fixtures nem alterou notas, fotos, mensagens ou dinheiro. A consulta de PDF com empresa divergente é recusada com 403 pelo filtro existente; foto, frete e viagem recusam com 400. Essa diferença foi registrada, sem simular equivalência. Mapa embutido, provedores externos, aceite físico e publicação continuam fora dessa prova.

As evidências de UI, PWA offline, perfis e revisões ficam em `.build/harmonia-ux/`, inclusive `pwa-visual/resultado.json`, `prova-1847-nota-resumo.json` e `lab-real/qa-global-consultas-readonly.json`. Aprovação da prancha define a direção visual; não substitui testes do código nem aceite operacional de produção.

Na integração com o master, a fachada canônica do Lucide e a ADR-0063 foram preservadas. A prova de ícones passou em 21 verificações, incluindo aliases no componente real, canais e celular; o teto de termos internos caiu de 37 para 19. O workflow completo passou nos 105 comandos Node e na qualidade, com lint, gramática, camadas, moeda, contraste e build. O gate passou no build .NET e nos 60 testes de arquitetura. O PWA passou em 336 testes, com uma limitação explícita de IndexedDB no VM; recarga offline e fontes foram verificadas separadamente no Chromium real.

Na interface ligada à API, a ficha carregou a foto privada e baixou o PDF mantendo o foco no botão. O frete retornou R$ 12,00; a ausência da chave de mapa continuou visível. Gestão, categorias, Entregas e Cozinha carregaram dados do laboratório, sem alterar pedidos. Campos da ficha passaram a ocupar toda a coluna, com avisos na cor da casa e alvo de 40 px. O trilho foi conferido com texto ampliado em 200%, sem rótulos cortados ou sobrepostos. Essa evidência digital não certifica leitura física à distância nem aparelho Android.

A CI revelou que o piloto Android ainda copiava os desenhos utilitários anteriores ao Lucide. Foram alinhadas 26 geometrias ao componente real do Console, preservando seis marcas próprias e os handlers. Os testes agora renderizam `Icone` e `MarcaIcone` reais com as dependências já versionadas, comparam toda a geometria SVG e ampliam os aliases cobertos. A bateria do bridge passou em 211 testes, sem ignorados; o PWA repetiu 336 aprovados e um skip explícito. Isso valida contratos digitais, sem afirmar instalação ou uso físico do APK.

A banca final antes do merge encontrou um P2: com duas conversas do mesmo cliente, a lista podia ocultar uma nota como solta na segunda conversa, sem haver post-it visível. A indicação agora considera a conversa selecionada. Destacar explicitamente na outra conversa atualiza a referência única tanto em memória quanto no armazenamento de IDs. A regressão falhou antes do ajuste e passou depois, cobrindo A → B → A, texto completo, transferência explícita, recarga privada, ausência de duplicação/escrita no servidor, posição e foco. Passaram 14 grupos da Mesa/Painel, quatro de post-its, 41 da prova 1586 e a qualidade completa do Console. Os recortes de backend e contrabanca de publicação não apontaram outro P0/P1/P2 concreto; os checks do novo commit continuam necessários antes do merge.
