# Inventário do back end do EasyStok

Data: 29/12/2026. Base: `master` em `06eef6887`. Issue #4140, épico #2171. Complementa o `inventario-bugs-melhorias-2026-12-20.md`, que cobre o produto inteiro; aqui entra só o back end e só o que esta rodada decidiu trabalhar.

Método: medição do código, build e testes de base; revisão de tudo que mudou no back end desde 20/12 (281 arquivos, +7.908 e -1.181 linhas) com foco em isolamento entre empresas; banca de 5 revisores independentes (idempotência HTTP, SOLID, sincronização do aparelho, jobs e mensagens, clean code), sem um ver o achado do outro; 3 verificadores que tentaram refutar cada achado no código. Gravidade, tier e status seguem as definições do inventário de 20/12.

## Diagnóstico

Nenhum P0 e nenhum P1. A banca trouxe 22 achados; a verificação confirmou 12, confirmou 10 em parte, não refutou nenhum e deixou 6 em P2 e 16 em P3 (o único P1 proposto caiu para P2). O isolamento entre empresas está inteiro no que mudou desde 20/12: os 30 usos novos de `IgnoreQueryFilters` filtram a empresa de forma explícita ou são varredura de job, sem SQL cru, sem rota anônima nova e sem tarefa solta. O que pesa é de três naturezas.

1. **A regra certa existe e nem todo caminho passa por ela.** O Caixa tem uma trava do dia, mas estorno de parcela, abertura e devolução de pedido gravavam sem ela. O saldo do pedido tem um dono (`SaldoFinanceiroPedido`), mas 18 classes o recebem como opcional e, sem ele, usam outra conta. O arredondamento de dinheiro tem um dono (`Dinheiro.Arredondar`) e mais de 60 cópias.
2. **A idempotência é boa onde chega.** O middleware grava a intenção antes de executar, compara o conteúdo e devolve a resposta guardada. Só que ele age em 113 das 329 rotas POST, e só quando o cliente manda a chave. Criar conta a pagar ou a receber, dar baixa parcial, abrir o caixa, repor estoque e lançar lote não tinham nenhuma proteção.
3. **O tamanho está concentrado.** 79 métodos passam de 100 linhas e 64 têm complexidade acima de 25, em 7.683. Os maiores são o envio e a leitura do aparelho, a edição de produto, a comanda e a saída de estoque.

Risco menor, mas com efeito visível: o despachante de avisos reservava 50 mensagens de uma vez, então um deploy no meio do lote deixava as que faltavam sem envio e sem nova tentativa.

## 1. Tamanho medido

| Projeto | Arquivos | Linhas |
|---|---:|---:|
| Domain | 402 | 27.602 |
| Contracts | 4 | 176 |
| Application | 1.083 | 76.164 |
| Infra.Postgre (sem as 248 migrações) | 340 | 28.338 |
| Infra.Async | 59 | 7.045 |
| Infra.Integrations | 92 | 8.575 |
| Infra.Notifications | 32 | 2.304 |
| Observabilidade | 3 | 146 |
| Api | 325 | 41.858 |
| Worker | 14 | 1.879 |
| **Total** | **2.354** | **194.087** |

| Medida (por expressão regular, aproximada) | Valor |
|---|---:|
| Controllers e rotas | 145 e 738 (GET 286, POST 329, PUT 53, PATCH 28, DELETE 42) |
| Arquivos `*UseCase.cs` e entidades | 371 e 164 |
| Métodos com mais de 50, 80 e 100 linhas | 357, 137 e 79 |
| Métodos com complexidade acima de 15 e de 25 | 207 e 64 |
| Construtores com mais de 10 e de 15 dependências | 44 e 12 |
| Use case injetado em use case | 129 em 82 arquivos (126 em 79 em 01/11) |
| Casos de teste | 10.880 |

Linha de base antes de mexer: build Release sem erro; 12.652 testes sem banco verdes e 2 ignorados; os testes com Postgres seguem o CI verde do mesmo commit.

## 2. O que esta rodada trabalha

| Bloco | Alvo | Princípio | Achados | Issue | Tier | PR |
|---|---|---|---|---|---|---|
| 1 | Toda gravação no Caixa atrás da trava do dia; estorno de parcela com um ajudante só para os dois lados; releitura da conta a pagar | Idempotência, DRY | `solid-2`, parte de `http-1`, `manutencao-testes-5` e `-10` | #378 | baixo | #4148 |
| 2 | Conta e baixa com chave de repetição; baixa repetida devolve o mesmo pagamento; todo POST de dinheiro e estoque declara a própria proteção | Idempotência | `http-1`, `http-2`, `http-3` | #917 (S9) | baixo | #4152 |
| 3 | `Dinheiro.Arredondar` e status que baixa estoque com um dono só | DRY | `manutencao-testes-3` e `-4` | #2373 (S5) | baixo | #4151 |
| 4 | Relógio injetado onde ele já chega | Testabilidade, DIP | `manutencao-testes-7` | #4141 (S6) | baixo | #4157 |
| 5 | `SaldoFinanceiroPedido` obrigatório | DIP, uma regra só | A6 | #4142 (S7) | baixo | #4154 |
| 6 | Edição de produto sem recriar variação, com o método dividido | SRP, clean code | `limpo-2`, `limpo-3` | #4143 (S8) | baixo | #4153 |
| 7 | Aviso reservado um por vez; mensagem programada presa volta a ter desfecho | Idempotência | `async-1`, `async-2` | #4144 | baixo | #4150 |
| 8 | Recebimento de fornecedor atrás de trava | Concorrência | `limpo-1` | #4145 | baixo | #4155 |

Cada bloco sai em PR própria, com teste que falhava antes (correção) ou guarda executável com lista que só diminui (refactor).

## 3. Achados da banca

| Id | Veredito | Gravidade | O que é | Destino |
|---|---|---|---|---|
| `http-1` | parcial | P2 | Duas baixas simultâneas da mesma parcela: a segunda não via a primeira no lado Pagar, e a repetição com a mesma referência virava erro de índice | blocos 1 e 2 |
| `http-2` | confirmado | P2 | Criar conta sem documento duplica quando a resposta se perde | bloco 2 |
| `http-3` | confirmado | P3 | Corrida avulsa da viagem é registrada sem chave pelo console | bloco 2 |
| `http-4` | parcial | P3 | Cobrança Pix da conta nasce no provedor antes da gravação; provedor desligado em produção | #3828, antes de ligar |
| `solid-1` | confirmado | P3 | Cancelar a conta a receber não encerra a cobrança Pix dela; P1 se o provedor for ligado | #2110, antes de ligar |
| `solid-2` | confirmado | P2 | Devolução de pedido gravava no Caixa sem a trava do dia | bloco 1 |
| `solid-3` | confirmado | P3 | Venda de balcão avisa as telas antes da gravação final | #4146 |
| `sync-1` | parcial | P2 | Cancelar no console não chega ao aparelho | decidido na ADR-0060; mudar pede decisão do Felipe |
| `sync-2` | parcial | P3 | Saldo do espelho do aparelho somado sem trava num caso raro | #3710 (o espelho sai) |
| `sync-3` | parcial | P3 | Rota de venda do aparelho sem nenhum chamador | #4146 |
| `sync-4` | parcial | P3 | Preenchimento retroativo de vendas sem trava, só por gerente | #4146 |
| `limpo-1` | parcial | P3 | Recebimento por item de fornecedor lê e regrava sem trava | bloco 8 |
| `limpo-2` | confirmado | P2 | Editar produto apaga e recria as variações | bloco 6 |
| `limpo-3` | confirmado | P3 | Erro inesperado na edição de produto vira 409 com texto do banco | bloco 6 |
| `async-1` | confirmado | P2 | Lote de avisos perdido quando o processo reinicia no meio | bloco 7 |
| `async-2` | confirmado | P3 | Mensagem programada presa em "enviando" depois de uma queda | bloco 7 |
| `async-3` | confirmado | P3 | Pedido de saída da lista gravado depois da confirmação do webhook | #4146 |
| `limpo-4` a `limpo-6` | confirmados ou parciais | P3 | Aviso de vencimento de conta: carimbo, janela um dia adiantada e gravação única. Avisos desligados por padrão | #4146, antes de ligar |
| `limpo-7` | parcial | P3 | Resumo de saídas soma em memória | #4146 |
| `limpo-8` | parcial | P3 | Pedido avulso credita cliente por nome parecido | #4146: decisão do Felipe |

## 4. Achados de back end abertos em 20/12

| Destino | Ids |
|---|---|
| Entram nesta rodada | `manutencao-testes-3`, `-4`, `-5`, `-7`, `-10` |
| Esperam a #3710 (o espelho do aparelho sai) | `perf-backend-1`, `perf-backend-2`, `manutencao-testes-2`, `reg-dinheiro-2` |
| Seguem abertos com issue | `manutencao-testes-1` (#2298), `-6` (#829), `reg-dinheiro-4` |
| Pedem migração, tier alto | `reg-dinheiro-3`, `perf-backend-4`, `perf-backend-7`, `reg-aparelho-3` |
| Seguem abertos sem dono | `perf-backend-3`, `-5`, `-6`, `reg-atendimento-3`, `-5`, `manutencao-testes-8`, `-9`, `operacao-2`, `-3` |

## 5. Idempotência por rota

São 329 rotas POST. O middleware de `Idempotency-Key` cobre 113, por prefixo, e só age quando o cliente manda a chave. As outras não estão todas desprotegidas: muitas já resistem à repetição pelo próprio estado (a segunda chamada encontra a conta emitida, o pedido cancelado, o lote finalizado) ou por índice único. A tabela mostra as que mexem em dinheiro, estoque, entrega ou mensagem e estão fora do middleware. Leitura estática do código.

| Rota | O que segura a repetição hoje | Quem chama | Destino |
|---|---|---|---|
| `contas-a-pagar` e `contas-a-receber`, criar | Nada, quando a conta não tem documento nem origem | Console, Web | bloco 2 |
| `.../parcelas/{id}/pagamentos` | Referência única; baixa parcial sem referência entra duas vezes | Console, Web | bloco 2 |
| `contas-*`: emitir, cancelar, nova parcela, estornar | Estado e controle de versão; estorno atrás de trava (bloco 1) | Console, Web | coberto |
| `contas-a-receber/.../pix` | Devolve a cobrança válida; duas ao mesmo tempo não | Web | #2110, antes de ligar o provedor |
| `caixa/abrir` | Índice único por loja e dia: a segunda abertura é recusada | Web | coberto |
| `caixa/fechar` | Estado, trava e índice único | Console, Web | coberto |
| `estoque/reposicao`, `lotes` (criar) e `lotes/{id}/itens` | Nada | Web | #917: precisa de chave gerada no formulário do Web |
| `estoque/estorno/{id}` | Estado, com a linha travada | Console, Web | coberto |
| `estoque/desacertos/{id}/ajustar` | A contagem é absoluta: a segunda não muda nada | Console | coberto |
| `lotes/{id}/finalizar` | Estado | Web | coberto |
| `fornecedores/pedidos/{id}/receber-*` | Quantidade recebida é total, com índice único | Web | coberto; itens diferentes ao mesmo tempo no bloco 8 |
| `atendimento/logistica/*` | Chave no corpo, sob trava | Console | coberto |
| `atendimento/chamados-entregador` | Nada: abre outro chamado | Console | #917 |
| `atendimento/esteira/lote`, `kds/pedidos/status-lote` | Mesmo status não refaz efeito, com o pedido travado | Console | coberto |
| `storefront/pedidos/{id}/aprovar` e `recusar` | Estado, com o pedido travado | Console, Web | coberto |
| `campanhas/{id}/ondas` | A mesma onda é barrada; repetir dispara a próxima | nenhum chamador achado | #917 |
| `reports/{key}/runs` | Mesmo pedido em 5 minutos é reaproveitado | Web | #4102 |
| `cadastros/contas-bancarias`, `lojas` | Nada: cadastro em dobro, visível na lista | Console, Web | #917 |
| `categorias`, `usuarios` | Nome e e-mail repetidos são recusados | Console, Web | coberto |

O Web manda a chave em `estoque/estorno`, mas gera uma nova a cada envio e a rota não está na lista: hoje não faz efeito. Quem protege ali é o estado da saída.

## 6. Fora desta rodada

- Console, PWA, Web e Admin, salvo o console mandar a chave de uma rota nova coberta.
- Arquivos com PR aberta de outra sessão: `BatchLinker`, `PedidoEstoqueIntegrationService`, `DataUtc`, `RegistrarEntradaEstoqueUseCase`, `ReporEstoqueUseCase`.
- Refactor na área da #3710 (vínculos do aparelho, envio e leitura reversa): vai ser removida.
- RLS nas tabelas `mobile_*` (S4): espera a #3710.

## 7. Limites desta leitura

A banca declarou não ter lido: a execução dos relatórios, os consumidores de evento de integração, parte dos webhooks do WhatsApp, vários jobs da Api, as regras dentro dos controllers grandes, a consulta de estornos, o chamado de entregador e o miolo de `CadastrarProduto`, `CriarPedido` e `RegistrarSaidaEstoque`. As medidas de método vêm de expressão regular e servem para comparar antes e depois, não como número exato.
