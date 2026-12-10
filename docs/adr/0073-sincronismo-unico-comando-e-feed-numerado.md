# ADR-0073 · Sincronismo único: comando com intenção para subir, feed numerado para descer

- Status: Aceito
- Data: 2026-12-10
- Decisor: Felipe (decisões de 10/12/2026, registradas na issue #3701)
- Substitui: ADR-0059 D3 (fila de conflitos com a dona decidindo) e ADR-0060 D3 (pull por carimbo do servidor)
- Mantém: ADR-0060 D1 (estoque por movimento) e D2 (caixa com edição e estorno)
- Relacionados: issues #3701, #400, #866, #3338, #2477; especificação em `docs/plan/sync-unico-3701/README.md`

## Contexto

O aparelho da loja (APK Casa da Baba, PWA embutida) e o ERP guardam o pedido em dois modelos: o espelho
`mobile_orders` e a entidade `Pedido`. Os dois só se encontram quando o pedido é criado. O levantamento de
10/12/2026 mediu a consequência em produção: o envio leva 1 a 2 s, mas a agenda diverge.

- A agenda só é copiada do espelho para o `Pedido` na criação (`OrderLinker.cs:146-164`).
- A descida tem dois caminhos com filtros diferentes: o espelho (`SyncController.cs:504-521`) e o pull reverso
  (`SyncReversePullService.cs:299-346`). Pedido com `MobileOrderId` sai do reverso (l.304).
- O cursor é o relógio, com folga de 30 s (`SyncController.cs:425`). Falha do reverso vira aviso e o cursor
  avança (l.560-563; o cursor devolvido é o `serverTime` da l.443).
- Pedido do aparelho não ocupa vaga de entrega; a Agenda do Console lê `VagasOcupadas`
  (`AgendaPedidosQuery.cs:11-16`). Em 10/12, nenhum dos três pedidos agendados pelo aparelho aparecia nela.

Desde 10/10 foram doze PRs de correção pontual. Nenhuma tratou a classe do problema.

## Decisão

1. **Um modelo.** O ERP é a única verdade. O espelho `mobile_*` deixa de ser um segundo modelo e é removido ao
   fim da migração.
2. **Subida por comando com intenção.** O aparelho envia comandos (`pedido.criar`, `pedido.reagendar`,
   `pedido.mudarStatus`, `pedido.cancelar` e equivalentes dos outros tipos) pela fila que já existe, com o
   `MutationId` como chave de idempotência. O objeto inteiro deixa de subir.
3. **Uma transação.** Dedup, regra de negócio (os mesmos casos de uso do Console), gravação e registro no feed
   acontecem na mesma transação.
4. **Descida por feed numerado.** Toda escrita em dado sincronizado, de qualquer origem, gera uma linha no feed,
   capturada em um ponto central. O aparelho pede as mudanças depois do número N. O relógio deixa de ser cursor.
5. **Eco.** O aparelho recebe de volta o resultado do próprio comando, no estado oficial do servidor.
6. **Conflito: último a chegar por campo, com histórico.** Dois lados que mexem em campos diferentes não se
   sobrescrevem; no mesmo campo vale o comando que o servidor aplicar por último, e o valor anterior fica no
   histórico do pedido. Substitui a ADR-0059 D3. Fonte: Felipe, 10/12/2026, "segue com as 3 recomendadas".
7. **Agenda offline.** A data sobe como dia e hora da loja e o servidor converte no fuso de Brasília. Hora fora
   de janela é aceita e aparece como "fora de janela". Venda offline em janela que lotou entra com aviso, não é
   recusada.
8. **Conferência contínua.** Aparelho e servidor comparam contagem e resumo por tipo; diferença recarrega o tipo
   e aparece em painel.
9. **Estoque continua por movimento** (ADR-0060 D1): o comando de estoque é o movimento, nunca o saldo.

## Alternativas descartadas

- **Continuar corrigindo por ponto.** Doze PRs em dois meses não fecharam a classe.
- **Só incluir pedido sem vaga na Agenda do Console.** Resolve a tela, mantém os dois modelos, o site segue
  vendendo janela tomada e o reagendamento segue sem descer.
- **Adotar produto pronto de sincronismo offline.** A metade de subida já existe e está provada; um produto
  traria dependência nova e tiraria a regra de negócio do ERP. O formato consagrado (comandos para cima,
  mudanças numeradas para baixo) é adotado com implementação própria.
- **Manter a fila de conflitos da ADR-0059 D3.** Exige decisão humana a cada conflito e nunca foi construída.
  Comando por intenção reduz o conflito real a "mesmo campo, dois lados", que o histórico resolve.

## Limitação conhecida

- Número de sequência confirmado fora de ordem faria o aparelho pular mudança (classe do #2477). O número vem
  de uma linha contadora por empresa, travada até o commit, o que serializa a gravação por empresa. A
  especificação exige teste próprio.
- A captura central não vê `ExecuteUpdate`, `ExecuteDelete` nem SQL cru. Esses caminhos ficam proibidos em
  entidade sincronizada, com teste que os procura.
- "Último a chegar" pode sobrescrever uma alteração válida feita offline horas antes. O histórico permite
  reverter, mas não avisa por conta própria. A conferência e o painel são a rede de segurança.
- Enquanto as fases convivem, existem dois caminhos de descida. A comparação entre eles é o critério de corte.

## Consequências

- Somem o vínculo posterior, o pedido órfão, a folga de 30 s, o filtro por `MobileOrderId` e o segundo pull.
- Todo caminho que grava dado sincronizado passa a ser inventariado e coberto pela captura central.
- O aparelho precisa informar versão de protocolo; versão antiga recebe "atualize".
- A #400 é fechada por esta decisão quando a fase 5 entrar. A #866 (outbox de pedido) vira dependência
  reaproveitada, não trabalho paralelo.
