import { moeda } from '../dominio/formato'
import { saldoApi } from '../dominio/pagamento'
import { lancamentosIguais, rotuloDoMetodo } from '../dominio/pedidosCadastro'
import { criarRegistroDePagamento } from './pagamentoDoPedido'

// #4136: a baixa à mão da conversa, com a regra do detalhe de Pedidos (#4133): sem resposta, só a releitura diz se o
// dinheiro entrou. Aqui o formulário segue aberto e aceita nova tentativa; por isso o envio sem resposta fica guardado
// por pedido, com a chave dele, e é conferido antes do próximo, de qualquer valor ou forma.
const SEM_CONFERIR = 'Não deu para conferir o pedido. O pagamento não foi registrado.'
const SEM_CONFERIR_COM_DUVIDA = 'Não deu para conferir o pedido. Nada foi enviado agora; o anterior segue sem confirmação.'
const jaRegistrado = ({ valor, metodo }, cabeOutro) =>
  `O pagamento de ${moeda(valor)} (${rotuloDoMetodo(metodo)}) enviado antes já está registrado.${cabeOutro ? ' Se este é outro, registre de novo.' : ''}`

// É o do envio quem tem o mesmo valor e a mesma forma e não estava no pedido lido antes de enviar. Pelo id, e não pela
// quantidade: outro aparelho pode desfazer um igual no meio.
const eDoEnvio = (envio, { valor, meio, pagamentoId }) =>
  !envio.antes.includes(pagamentoId) && lancamentosIguais([{ valor, metodo: meio }], envio) > 0
const entrou = (envio, pedido) => (pedido.pagamentosApi ?? []).some((pagamento) => eDoEnvio(envio, pagamento))

export function criarPagamentoConferido({ ler }) {
  const semResposta = new Map()
  // A leitura traz o pedido atual da conversa: outro pedido, ou nenhum, não confere este.
  const reler = (id, pedidoId) => ler(id).then((lido) => (lido?.pedidoId === pedidoId ? lido : null), () => null)

  return {
    // Devolve `{ ok, pedido? }` ou `{ erro, linkCancelado?, pedido? }`; `pedido` é o relido depois do envio.
    async registrar({ id, pedidoId, valor, metodo, aoFicarSemResposta }) {
      const { registrar, envio: anterior } = semResposta.get(pedidoId) ?? { registrar: criarRegistroDePagamento(), envio: null }
      const mesmo = anterior?.valor === valor && anterior.metodo === metodo
      const pedido = await reler(id, pedidoId)
      if (!pedido) return { erro: anterior ? SEM_CONFERIR_COM_DUVIDA : SEM_CONFERIR }
      if (anterior && entrou(anterior, pedido)) {
        semResposta.delete(pedidoId)
        const cabeOutro = saldoApi(pedido) > 0
        return mesmo && !cabeOutro ? { ok: true, pedido } : { erro: jaRegistrado(anterior, cabeOutro) }
      }
      const envio = { valor, metodo, antes: (pedido.pagamentosApi ?? []).map((p) => p.pagamentoId) }
      const resultado = await registrar({ pedidoId, pedido, valor, metodo })
      if (resultado.ok) semResposta.delete(pedidoId)
      if (resultado.semConfirmacao) {
        semResposta.set(pedidoId, { registrar, envio })
        aoFicarSemResposta(resultado.erro)
      }
      // Com o link cancelado antes da recusa, a tela também precisa do pedido como o EasyStok ficou.
      const relido = resultado.semConfirmacao || resultado.linkCancelado ? await reler(id, pedidoId) : null
      if (!resultado.semConfirmacao || !relido || !entrou(envio, relido)) return { ...resultado, pedido: relido }
      semResposta.delete(pedidoId)
      return { ok: true, pedido: relido }
    },
    // Quem desfaz já viu o pagamento na tela: não há mais dúvida. Com a chave antiga, registrar de novo voltaria a
    // resposta guardada do que foi desfeito, sem lançar nada.
    aoDesfazer(pedidoId, pagamento) {
      const envio = semResposta.get(pedidoId)?.envio
      if (envio && pagamento && eDoEnvio(envio, pagamento)) semResposta.delete(pedidoId)
    },
  }
}
