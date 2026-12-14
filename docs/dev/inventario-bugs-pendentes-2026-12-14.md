# Bugs que ainda faltam corrigir

Data: 14/12/2026, 16h (São Paulo). Base: `master` em `db24a0cbf`, o mesmo sha da produção.

Origem: os 126 achados do inventário de 13/12/2026 (issue #3753) e o que apareceu durante a correção. Este arquivo é a fotografia do dia; o estado atual está nas issues.

Gravidade: **P2** é caso de borda ou com contorno. **P3** é dívida, código morto ou defesa extra. Não há P0, e o único P1 foi corrigido na #3771.

## Resumo

| Grupo | Quantos | Situação em 14/12, 16h |
|---|---|---|
| Achados ainda no `master` | 6 | saem com a PR #3752, em andamento |
| Issues P2 | 7 | em sessão própria, iniciada às 15h47 |
| Issues P3 | 7 | ninguém cuidando |
| Issue no site | 1 | ninguém cuidando |

Das 15 issues, 8 são a parte que ficou de achados do inventário e 7 apareceram nas revisões.

Três só vão para código depois da aprovação do Felipe: #3792, #3798 e #3797.

## 1. Achados ainda no `master`

Todos ficam no atendimento automático, que a PR #3752 remove. No `90df563a8` dela, quatro já não têm o código (`assistente-2`, `assistente-3`, `assistente-5` e `navegacao-1`) e dois já não têm o envio automático que causava o problema (`assistente-4` e `atend-conversa-1`). São leitura de revisor, e nenhum foi reproduzido em teste.

A conferência depois do merge está na #3778. O `navegacao-1` não consta do aceite dela, então confira junto. Se a #3752 for fechada sem merge, cada achado é reproduzido em teste e corrigido, ou refutado com prova.

As linhas foram conferidas no `master` em `db24a0cbf`.

| Achado | Grav. | Onde | O que acontece |
|---|---|---|---|
| `assistente-2` | P2 | `EasyStock.Application/Services/Atendimento/Ferramentas/EncaminharParaResponsavelFerramenta.cs:27` | O assistente encaminha ao responsável e silencia o cliente em todas as conversas, sem ver se há pedido em andamento. |
| `assistente-3` | P2 | `EasyStock.Application/Services/Atendimento/Ferramentas/EnviarResumoPedidoFerramenta.cs:30` | O resumo aceita qualquer pedido aberto do mesmo cliente, não só o da conversa. |
| `assistente-4` | P2 | `EasyStock.Application/UseCases/Atendimento/Webhook/ProcessarEventoWhatsAppUseCase.cs:443` | Se a mídia falha ao entrar na fila, o assistente não responde, e a reentrega é descartada como duplicata. |
| `atend-conversa-1` | P2 | `EasyStock.Application/UseCases/Atendimento/Webhook/ProcessarEventoWhatsAppUseCase.cs:149` | O eco do aplicativo pode chegar antes da gravação da resposta do assistente. A conversa passa para a equipe e a resposta some do histórico. A mesma corrida, com envio feito por pessoa, está aberta na #3089. |
| `assistente-5` | P3 | `EasyStock.Application/UseCases/Atendimento/Webhook/ProcessarMidiaWhatsAppJobUseCase.cs:62` | Áudio que falha no primeiro download: o assistente pede texto, e a transcrição que chega depois fica sem resposta. |
| `navegacao-1` | P3 | `EasyStock.Console/src/app/Moldura.jsx:114` | "Respostas automáticas" abre uma janela pelo menu Mais e outra tela pelo topo. |

Falta também o fim do `assincrono-4` (P3): dos quatro jobs que copiavam a trava do banco, só o `CobrancaPedidoJob` ainda não usa o `PostgresAdvisoryLock`. A #3752 reescreve esse job, então a troca vem depois dela. Está anotado na #3778.

## 2. Issues P2

| Issue | Vem de | O que falta | Antes de começar |
|---|---|---|---|
| #3783 | revisão da #3769 | Conta a receber com baixa parcial não é ajustada quando o cliente paga o pedido inteiro. O mesmo dinheiro pode ser baixado duas vezes. | Escolher a regra para a parte já baixada. |
| #3789 | revisão da #3785 | Se a Lalamove falha na hora do cancelamento, o pedido fica cancelado e a corrida pode seguir ativa e cobrada, sem nova tentativa. | Nada. |
| #3784 | `dinheiro-3` | O webhook do Pix da Efí espera cabeçalhos que a documentação da Efí não descreve. O Pix da Efí não está em uso: corrigir antes de ligar. | Merge da #3752, que muda o mesmo `RegistrarPagamentoPedidoUseCase.cs`. |
| #3777 | PR #3774 | O link de confirmar e-mail aponta para uma página que não existe neste repositório, e o endpoint ainda aceita o token na query string. | Tier alto, por ser autenticação. |
| #3779 | revisão da #3774 | No cache em memória, o contador perde a validade a partir do segundo incremento, e a resposta automática da plataforma deixa de sair para aquele número. | Merge da #3752, que muda o mesmo `EasyStock.Worker/Program.cs`. |
| #3798 | `pwa-mobile-3` | Um reenvio velho do aparelho pode voltar o status de um pedido que o console já entregou. | Desenho aprovado pelo Felipe. Pede coluna nova. |
| #3792 | `relatorios-5` | O faturamento sai de três fontes que podem dar números diferentes. | Regra aprovada pelo Felipe. |

## 3. Issues P3

| Issue | Vem de | O que falta | Antes de começar |
|---|---|---|---|
| #3800 | `dinheiro-1` | Cancelar pedido com conta já paga, inteira ou em parte, não avisa o operador de que sobrou valor a estornar. O aviso fica só no log. | Nada. |
| #3794 | `pwa-mobile-1` | Reentrega de pedido cancelado que tinha sinal conta o valor cheio no dia da reentrega. Na segunda reentrega, os dias anteriores mudam. | Pede coluna nova. |
| #3773 | revisão da #3772 | A sessão do cliente do site cai 30 dias depois do login, mesmo para quem usa todo dia. | Nada. |
| #3793 | revisão da #3788 | Depois de trocar de empresa, o console fica reenviando um id de impressão da empresa anterior. Não vaza dado. | Nada. |
| #3781 | revisão da #3771 | As rotas de relatório rápido do aparelho não têm quem as chame, e duas delas devem falhar no PostgreSQL. | Decidir entre remover e consertar. |
| #3797 | `seguranca-sessao-5` | Aparelho pareado pelo segredo do APK deveria esperar a aprovação da dona. | Desenho aprovado pelo Felipe. |
| #3799 | `banco-modelo-7` | As consultas a `vaga_ocupada` contam só com o isolamento do banco. Falta filtrar a empresa também na aplicação. | Nada. |

## 4. No site

| Issue | Vem de | O que falta |
|---|---|---|
| `michel-az-de/casa-da-baba#253` | `entregas-5` | A API já aceita o frete que o cliente viu e recusa o pedido se ele subiu. Falta o site enviar esse valor e pedir nova confirmação. |

## Ordem sugerida

1. PR #3752: tira os 6 achados e libera a #3779 e a #3784.
2. Dinheiro: #3783, #3789 e #3800.
3. Acesso, cache e Pix: #3777, #3779 e #3784.
4. Com a aprovação do Felipe: #3792, #3798 e #3797.
5. O resto: #3794, #3773, #3793, #3781, #3799 e `michel-az-de/casa-da-baba#253`.

## Fora desta lista

Cinco achados foram refutados e 22 ficaram como estão, com o motivo registrado. Três desses 22 deixaram a correção para uma issue daqui: `dinheiro-3` (#3784), `relatorios-5` (#3792) e `seguranca-sessao-5` (#3797). O destino de cada um dos 126 está na [tabela final da #3753](https://github.com/michel-az-de/EasyStok/issues/3753#issuecomment-7693764878).
