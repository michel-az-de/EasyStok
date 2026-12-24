# Spec: cliente novo no topo da fila e origem do contato no atendimento (#3972)

- Data: 2026-12-22
- Origem: pedido do Felipe em 22/12/2026 sobre um caso real do dia, diagnóstico em produção, pesquisa de mercado e banca Opus sem contexto (aprovado com ajustes)
- Tier: baixo para esta PR (só documento). Depois de mergeada, dá às fatias S1 a S3 o tier baixo da ADR-0055; a S4 já é `fix`
- Estado: aprovada pelo Felipe em 22/12/2026 14h00 (croqui, corte desta rodada, destaque e recriação da ponte)
- Substituída em parte em 23/12/2026 por `atendimento-omnichannel.md`: grupo "Novos sem pedido", cartão verde de "Visto", faixa amarela e selo "Novo · sem pedido" (vira "Novo")
- Repositórios: EasyStok (S1, S2, S4) e casa-da-baba (S3, PR própria)
- Croqui aprovado: `docs/dev/anexos-atendimento-lead-2026-12-22/croqui-atendimento.png`, com o fonte `.html` ao lado. O exemplo é inventado: pessoas, pedido e conversa

## 1. Problema medido

Em 22/12/2026 uma pessoa nova abriu o chat do site, passou para o WhatsApp 1 minuto depois, recebeu resposta pelo celular da loja e desistiu. No console, as duas conversas eram linhas comuns da fila, nada dizia de onde ela veio e as respostas da equipe não apareciam.

| Medida em produção, 22/12/2026 | Valor |
|---|---|
| Conversas desde 20/11 | 30 (20 no WhatsApp, 10 no chat do site) |
| Conversas desde 20/11 com origem gravada | 0 |
| Pedidos desde 20/11 com origem gravada | 0 de 13 |
| Conversas de WhatsApp em 30 dias com 3 ou mais mensagens do cliente e nenhuma resposta da equipe gravada | 8 de 20 |
| Clientes novos em conversa em 60 dias | 17, dos quais 2 compraram |

## 2. Causas

| Sintoma | Causa | Evidência |
|---|---|---|
| Origem sempre vazia | O site envia a campanha desde 20/11 (#2928, S3), mas só UTM e id de clique, e só com consentimento. Visita orgânica (Instagram, busca, acesso direto) não deixa origem | casa-da-baba `src/ui/campanha-anuncio.js`; `OrigemAnuncio.DoSite` devolve nulo sem UTM nem id de clique |
| Tela não mostra a origem | A inbox não projeta a `OrigemAnuncio` da conversa | `ConversaRepository.ListarInboxAsync` |
| Cliente novo perdido na fila | A urgência tem 3 degraus (restrição alimentar, SLA estourado, precisa de você) e nenhum olha se a pessoa já comprou | `EasyStock.Console/src/dominio/conversa.js`, `ordenarSemSla` |
| Resposta do celular não aparece | A ponte WPPConnect não envia ao webhook o que sai pelo aparelho | `scripts/wppconnect/configurar.cjs` (`onSelfMessage = false`), #2915 |
| Não lidas infladas | Mensagem só de registro, ou vazia, soma em não lidas | `ProcessarEventoWhatsAppUseCase.GravarEntradaAsync` |

## 3. Como o mercado resolve

- Salesforce Omni-Channel: a fila tem prioridade de roteamento e prioridade secundária; o lead carrega origem e estágio.
- HubSpot: origem de tráfego original e mais recente, com a classe (busca orgânica, social orgânico, social pago, direto).
- Chatwoot, de código aberto: a conversa tem prioridade e guarda o referenciador e a hora de início.
- Meta: o eco das mensagens enviadas pelo aplicativo do celular chega ao sistema e não deve acordar o robô.

Esta spec adota três coisas dali: um degrau de prioridade para quem nunca comprou, a origem classificada (anúncio ou orgânica) à vista na fila, e o eco do celular gravado como fala humana.

## 4. Desenho

- **Fila.** Na ordenação Urgência, quem nunca comprou (sem cadastro, ou cadastro sem pedido válido) e precisa de resposta fica abaixo só da restrição alimentar sem resposta. É um degrau em `ordenarSemSla`, não um grupo novo.
- **Destaque.** Cartão com fundo `--marca-claro` e contorno `--marca`, selo "Novo · sem pedido" e tempo de espera em `--erro` depois do SLA de resposta. O ponto pulsa uma vez ao chegar e para (ADR-0063 D4).
- **Selos.** A palavra "Lead" não aparece no cartão (ADR-0063 D1). O selo segue a tabela logo abaixo desta lista.
- **Origem.** A inbox e o detalhe da conversa passam a expor a `OrigemAnuncio`. O console mostra o chip de origem no cartão, a faixa "Veio de" no cabeçalho e o bloco "De onde veio" na ficha. Sem origem: "Origem não informada" no chat do site e "WhatsApp direto" no WhatsApp.
- **Origem orgânica.** O site classifica a visita sem campanha pelo referenciador e pelo navegador embutido, e envia `utm_source` com a classe e `utm_medium` = `organico`, com a mesma regra de consentimento do `utm_*`. Nenhuma coluna nova: vira `Fonte` e `Meio`. O relatório de pedidos por anúncio exclui `Meio` = `organico`.
  Regras de precedência (`OrigemAnuncio.Resolver`, uma só para conversa, sessão do chat e pedido): (1) origem orgânica nunca substitui origem já gravada, de anúncio ou orgânica, e só preenche quando não há; (2) origem de anúncio segue "o último anúncio vence", inclusive sobre uma orgânica gravada. `Meio` é gravado em minúsculas, então `Organico` também vale.
- **Mesma pessoa em dois canais.** O cabeçalho mostra o caminho em ordem de hora, como "chat do site 10:12 → WhatsApp 10:20". As conversas continuam separadas, porque assumir, concluir e não lidas são por conversa.
- **Código do contato.** Não há entidade nova. O número do atendimento identifica a conversa e o selo muda sozinho quando a pessoa compra.
- **Eco do celular.** Com `onSelfMessage = true`, o que a equipe digita no aparelho entra na conversa como fala humana. Áudio entra como aviso de texto. O eco de envio que não é humano não assume a conversa, e o eco sem destinatário resolvido é descartado.
- **Multi-tenant.** Sem tabela nem coluna nova e sem migração. A S1 e a S2 só leem `atendimento_conversas`, `clientes` e `pedidos`; a S3 grava `Fonte` e `Meio` pelo fluxo que já existe e a S4 grava mensagem e estado da conversa nas tabelas que já existem. Tudo com `EmpresaId`, filtro global e RLS.

"Espera resposta", para o cliente novo, é: sem pedido, dentro do alcance (não encerrada nem bloqueada) e última fala dele sem resposta, ou já em "Precisa de você" por outro motivo (`clienteNovoEsperando` em `dominio/atencao.js`). Não espera o SLA: o tempo de espera só fica vermelho depois do prazo de resposta. A regra vale na aba "Precisa de você" (lista, contador e próxima da fila) e em "Todas".

| Quem é | Espera resposta | Selo do cartão | Lugar na fila |
|---|---|---|---|
| Sem cadastro, ou cadastro sem pedido válido | Sim | "Novo · sem pedido" | Degrau do topo, com destaque |
| Sem cadastro | Não | "Contato", como hoje | Ordem normal |
| Cadastro sem pedido válido | Não | "Sem pedido", no lugar de "Lead" | Ordem normal |
| Já comprou | Tanto faz | O selo de cliente que já existe | Ordem normal |

## 5. Fatias

| S | Repo | Entrega | Arquivos principais | Teste (Red primeiro) |
|---|---|---|---|---|
| S1 | EasyStok | Inbox e detalhe da conversa expõem a origem; relatório de pedidos por anúncio exclui `Meio` = `organico` | `ConversaRepository.cs`, `ConversaAtendimentoResults.cs`, `ReceitaAnalyticsQueries.cs`, `OrigemAnuncio.cs` (constante) | Integração do repositório da inbox com e sem origem; relatório com pedido orgânico fora |
| S2 | EasyStok | Console: degrau no topo, cartão destacado, selos da tabela da seção 4 (o "Lead" do cartão vira "Sem pedido"), chip de origem, faixa "Veio de" e bloco "De onde veio" | `dominio/conversa.js`, `apresentacaoDoCartao.js`, `PainelConversas.jsx`, `PainelAtendimento.jsx`, `features/ficha-cliente/`, `traducaoConversas.js` | `npm run provas -- atendimento`, prova nova `prova-3972-cliente-novo-no-topo.mjs` e `verificar-gramatica.mjs` |
| S3 | casa-da-baba | Origem orgânica guardada na sessão e enviada em `campanha` com consentimento, fora das tags | `src/ui/campanha-anuncio.js`, `src/ui/analytics-context.js` | Unitários: cada classe, campanha vence orgânica, sem consentimento nada sai, orgânica fora de `safePageLocation()` |
| S4 | EasyStok | Eco do celular: `onSelfMessage = true`, eco não assume conversa de envio não humano, eco com LID sem resolução descartado, registro fora das não lidas e passo a passo da ponte | `ProcessarEventoWhatsAppUseCase.cs`, `WppConnectWebhookParser.cs`, `scripts/wppconnect/configurar.cjs`, `docs/dev/whatsapp-coexistencia.md` | Testes do #2118 (I1 e I2) falhando antes; `EcoDoEnvioDoConsoleIntegrationTests` verde; `configurar.test.cjs` |

Ordem: S1, S3 e S4 em paralelo; S2 depois de S1. Deploy: API (S1 e S4), console (S2), site (S3, só depois do filtro do relatório no ar) e a ponte por último. A S4 é `fix` das issues #2915 e #2118 e não depende desta spec para o tier.

Fica para a próxima rodada: uma linha por pessoa (vínculo no servidor), motivo ao concluir conversa de quem não comprou, resumo do que a pessoa quer escrito pelo Assistente, áudio do eco com player e transcrição, origem lida da frase do botão de WhatsApp, corrigir origem à mão, ficha com blocos recolhidos, o aviso falso "Integração parada: WhatsApp" e a tela de Cadastros, que ainda diz "Leads e clientes".

## 6. LGPD e riscos

| Risco | Tratamento |
|---|---|
| Origem orgânica sem base legal | Mesma regra do `utm_*`: só sai do navegador com consentimento de analytics ou marketing. Guarda só a classe (por exemplo `instagram`), nunca a URL do referenciador |
| Orgânico contar como venda de anúncio | `Meio` = `organico` fica fora do relatório de pedidos por anúncio; a S1 entra no ar antes da S3 |
| Orgânica apagar a origem de anúncio | Quem veio de anúncio (inclusive Click-to-WhatsApp) e depois abre o site direto perderia o anúncio da conversa e do pedido. Regras 1 e 2 da seção 4 no domínio: orgânica só preenche origem vazia, anúncio vence orgânica. O site nunca manda orgânico junto com utm ou id de clique |
| Origem orgânica vazar para GA4, Ads e Meta | Chave de armazenamento própria no site, fora de `safePageLocation()` |
| Eco calar a automação | Eco de envio não humano não assume a conversa, com teste antes de ligar a flag |
| Cliente criado com o número da loja | Eco com LID sem resolução é descartado, com teste antes de ligar a flag |
| Recriar a ponte derrubar a sessão do QR | Feito com aviso ao Felipe e alguém com o celular da loja na mão; o rollback é voltar a flag para `false` |
| Duas conversas da mesma pessoa no topo | Aceito nesta rodada: o cabeçalho mostra o caminho. O vínculo no servidor vem na próxima |

## 7. Aceite

- [ ] Quem nunca comprou, dentro do alcance e com a última fala sem resposta (ou já em "Precisa de você") aparece desde o primeiro minuto, na aba "Precisa de você" e em "Todas", acima das demais e abaixo só da restrição alimentar sem resposta; o tempo de espera só fica vermelho depois do SLA.
- [ ] O cartão mostra "Novo · sem pedido" e o chip de origem; nenhum texto da tela de Atendimento usa a palavra "Lead".
- [ ] O cabeçalho mostra a faixa "Veio de" e a ficha mostra o bloco "De onde veio".
- [ ] Visita orgânica com consentimento chega ao EasyStok com `Meio` = `organico`; sem consentimento não chega nada.
- [ ] O relatório de pedidos por anúncio não lista pedido de origem orgânica.
- [ ] Origem orgânica não substitui origem já gravada (teste de integração).
- [ ] Texto respondido pelo celular da loja aparece na conversa, e a conversa de envio automático não fica assumida por causa do eco.
- [ ] Prova em produção de cada item acima.

## 8. Decisões do Felipe em 22/12/2026 14h00

1. Tela: croqui aprovado como está.
2. Corte: entram agora a origem, o cliente novo no topo e o texto respondido pelo celular. O resto fica para a próxima rodada.
3. Destaque: pulsa uma vez e fica destacado, como manda a ADR-0063.
4. Ponte: recriar hoje, depois dos testes, com aviso antes.
