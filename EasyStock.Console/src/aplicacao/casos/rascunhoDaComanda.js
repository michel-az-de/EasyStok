import {
  ajustarSaldo, alternarDisponibilidade, baixarSaldo, devolverSaldo, itemPorSku, semControleDeSaldo,
  textoDoAlerta,
} from '../../dominio/cardapio'
import { conversaEncerrada } from '../../dominio/conversa'
import {
  chaveDaLinha, comFalta, comItem, comObservacao, novoPedido, pedidoEncerrado, semItem,
} from '../../dominio/pedido'
import * as acao from '../acoes'
import { comBaixaDeProducao, comDevolucaoDeProducao, comMensagem, mapear } from '../reducer/auxiliares'

// A comanda que a dona monta antes de o pedido existir no EasyStok (rascunho local) e o saldo do dia. O modo API
// também despacha estes casos: `aplicacao/api/comanda.js` e `api/cardapio.js` usam as ações locais correspondentes.
const comIdentidadeDaProposta = (pedido, conversa) => ({ ...pedido,
  identidadeProposta: { clienteId: conversa.clienteId ?? null, vinculoRevisao: conversa.vinculoRevisao ?? 0 },
})

// #3520: quantidade digitada passa longe do saldo. O que passa fica marcado na linha e não volta ao estoque quando
// ela desce; sem a marca, subir e descer criava saldo. Há excesso, há um aviso por ajuste.
const passaDoSaldo = (item, quantidade) => Boolean(item) && !semControleDeSaldo(item) && quantidade > item.estoque
const vendidoSemSaldo = (cardapio, sku, quantidade) => {
  const item = cardapio.find((i) => i.sku === sku)
  return passaDoSaldo(item, quantidade) ? quantidade - item.estoque : 0
}

export const casosRascunhoDaComanda = {
  [acao.RECONFERIR_PESSOA_COMANDA]: (estado, { id, identidade }) => mapear(estado, id, c => (
    c.pedido && !c.pedido.pedidoId && identidade?.clienteId && Number.isInteger(identidade.vinculoRevisao)
      && identidade.vinculoRevisao >= 0 && identidade.clienteId === c.clienteId && identidade.vinculoRevisao === c.vinculoRevisao
      ? { ...c, pedido: comIdentidadeDaProposta(c.pedido, identidade) } : c
  )),
  // #1686 (item 3): pedido entregue ou cancelado não recebe item (a trava do ADICIONAR_ITEM fica),
  // mas a mesma conversa abre uma comanda nova, em rascunho. O pedido antigo segue no EasyStok e
  // a leitura dele não apaga o rascunho (`pedidoMesclado`). Pedido em andamento não é trocado.
  [acao.NOVA_COMANDA]: (estado, { id, numeroPedido }) => mapear(estado, id, (c) => (
    c.pedido && !pedidoEncerrado(c.pedido) ? c : { ...c, pedido: comIdentidadeDaProposta(novoPedido(numeroPedido), c) }
  )),

  // Saldo zero avisa, nunca trava a venda.
  [acao.ADICIONAR_ITEM]: (estado, {
    id, item, numeroPedido, alertaId, agora, qtd = 1, obs = '',
  }) => {
    const conversa = estado.conversas.find((c) => c.id === id)
    // Pedido cancelado não edita comanda (dominio/pedido.js, pedidoEncerrado):
    // sem esta trava, um item novo entrava numa comanda que já morreu.
    if (pedidoEncerrado(conversa?.pedido)) return estado
    // #2185 (E10): conversa concluída não monta comanda (o painel do cardápio ainda abria nela).
    if (conversaEncerrada(conversa)) return estado
    const semSaldo = vendidoSemSaldo(estado.catalogo.cardapio, item.sku, qtd)
    const comProduto = mapear(estado, id, (c) => ({
      ...c,
      pedido: comItem(c.pedido?.identidadeProposta || c.pedido?.itens?.length ? c.pedido : comIdentidadeDaProposta(c.pedido ?? novoPedido(numeroPedido), c), item.sku, { obs, qtd, semSaldo }),
    }))
    return {
      ...comProduto,
      catalogo: { ...estado.catalogo, cardapio: baixarSaldo(estado.catalogo.cardapio, item.sku, qtd) },
      // Rodada 13 (issue #43, RN-50): sku com lote lançado baixa dele; sem
      // lote, `producao` não muda (comBaixaDeProducao é no-op).
      producao: comBaixaDeProducao(estado.producao, item.sku, qtd, agora),
      alertasEstoque: passaDoSaldo(itemPorSku(estado.catalogo.cardapio, item.sku) ?? item, qtd)
        ? [...estado.alertasEstoque, { id: alertaId, texto: textoDoAlerta(item) }]
        : estado.alertasEstoque,
    }
  },

  [acao.REMOVER_ITEM]: (estado, { id, chave }) => {
    const conversa = estado.conversas.find((c) => c.id === id)
    const linha = conversa?.pedido?.itens.find((l) => chaveDaLinha(l) === chave)
    if (!linha) return estado
    const { sku } = linha
    return {
      ...mapear(estado, id, (c) => ({ ...c, pedido: semItem(c.pedido, chave) })),
      catalogo: { ...estado.catalogo, cardapio: devolverSaldo(estado.catalogo.cardapio, sku, linha.qtd - (linha.semSaldo ?? 0)) },
      producao: comDevolucaoDeProducao(estado.producao, sku, linha.qtd),
    }
  },

  // O +/- da comanda soma ou tira saldo igual ao caminho de ADICIONAR_ITEM,
  // então a mesma checagem de saldo zero roda aqui: aumentar quantidade pelo
  // +/- também pode zerar o item, e antes disso não nascia alerta nenhum
  // (QA2-18). #3520: o campo manda `para`, a quantidade desejada; o passo sai da linha de agora.
  [acao.AJUSTAR_QUANTIDADE]: (estado, {
    id, chave, delta, para, alertaId, agora,
  }) => {
    const conversa = estado.conversas.find((c) => c.id === id)
    const linha = conversa?.pedido?.itens.find((l) => chaveDaLinha(l) === chave)
    if (!linha) return estado
    const { sku } = linha
    const nova = para ?? linha.qtd + delta
    if (nova <= 0) return casosRascunhoDaComanda[acao.REMOVER_ITEM](estado, { id, chave })
    const passo = nova - linha.qtd
    if (passo === 0) return estado
    const item = itemPorSku(estado.catalogo.cardapio, sku)
    const falta = linha.semSaldo ?? 0
    const novaFalta = passo > 0 ? falta + vendidoSemSaldo(estado.catalogo.cardapio, sku, passo) : Math.max(falta + passo, 0)
    return {
      ...mapear(estado, id, (c) => ({
        ...c,
        pedido: {
          ...c.pedido,
          itens: c.pedido.itens.map((l) => (chaveDaLinha(l) === chave ? comFalta({ ...l, qtd: nova }, novaFalta) : l)),
        },
      })),
      catalogo: {
        ...estado.catalogo,
        cardapio: passo > 0
          ? baixarSaldo(estado.catalogo.cardapio, sku, passo)
          : devolverSaldo(estado.catalogo.cardapio, sku, Math.max(-passo - falta, 0)),
      },
      // Rodada 13 (issue #43): mesmo caminho de ADICIONAR_ITEM/REMOVER_ITEM.
      producao: passo > 0
        ? comBaixaDeProducao(estado.producao, sku, passo, agora)
        : comDevolucaoDeProducao(estado.producao, sku, -passo),
      alertasEstoque: passo > 0 && passaDoSaldo(item, passo)
        ? [...estado.alertasEstoque, { id: alertaId, texto: textoDoAlerta(item) }]
        : estado.alertasEstoque,
    }
  },

  // Texto livre por item, sem checagem de saldo nem toque em estoque: é
  // anotação da comanda, não mudança de quantidade (QA2-01).
  [acao.AJUSTAR_OBSERVACAO]: (estado, { id, chave, texto }) =>
    mapear(estado, id, (c) => (c.pedido ? { ...c, pedido: comObservacao(c.pedido, chave, texto) } : c)),

  // Ligar e desligar item do dia é a cozinha dizendo o que existe, não venda.
  // O item sai do DIA, nunca da lista (RN-16): quem procura continua achando,
  // com o estado escrito.
  [acao.ALTERNAR_DISPONIBILIDADE]: (estado, { sku }) => ({
    ...estado,
    catalogo: {
      ...estado.catalogo,
      cardapio: alternarDisponibilidade(estado.catalogo.cardapio, sku),
    },
  }),

  // Acerto de saldo na mão. É ela contando o congelador, e o número dela vence o
  // do sistema. Era a frustração do áudio 14: produzir um quilo, vender 500 g e
  // o sistema dizer que não tem.
  [acao.AJUSTAR_SALDO]: (estado, { sku, delta }) => ({
    ...estado,
    catalogo: {
      ...estado.catalogo,
      cardapio: ajustarSaldo(estado.catalogo.cardapio, sku, delta),
    },
  }),

  // Escolher janela ocupa vaga e trocar devolve, sem ninguém somar nada: a
  // ocupação é contada dos pedidos (dominio/entrega.js), então mover o pedido JÁ
  // é mover a vaga. Trocar de janela nunca exige cancelar e refazer o pedido,
  // erro que o Zé Delivery comete e que a Baymard mede em mercado online.
  //
  // Encaixe forçado de antes é apagado aqui: se ela voltou para uma janela com
  // vaga, o estouro daquele pedido deixou de existir.
  [acao.ESCOLHER_JANELA]: (estado, { id, janela }) =>
    mapear(estado, id, (c) => (c.pedido
      ? { ...c, pedido: { ...c.pedido, janela, encaixeForcado: null } }
      : c)),

  // Encaixe fora de vaga. No automático isso não existe: o agente passa para a
  // dona (D7 e RN-53). Aqui ela força, com confirmação, e fica registrado o que
  // estourou, quando e por quê. Registro na conversa também, porque quem vê a
  // conversa depois precisa entender por que aquela janela tem gente demais.
  [acao.FORCAR_ENCAIXE]: (estado, { id, janela, faixa, motivo, agora, mensagemId }) =>
    mapear(estado, id, (c) => (c.pedido
      ? comMensagem(
        {
          ...c,
          pedido: {
            ...c.pedido,
            janela,
            encaixeForcado: { em: agora, faixa, motivo },
          },
        },
        {
          dir: 'sistema',
          texto: `Encaixe forçado na janela de ${faixa}. ${motivo}`,
        },
        { id: mensagemId, agora },
      )
      : c)),
}
