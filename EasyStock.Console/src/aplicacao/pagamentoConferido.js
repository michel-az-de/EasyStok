import { baixaCancelaCobrancaOnline } from '../dominio/cobranca'
import { moeda } from '../dominio/formato'
import { saldoApi } from '../dominio/pagamento'
import { lancamentosIguais, rotuloDoMetodo } from '../dominio/pedidosCadastro'
import { VALIDADE_DA_CHAVE_MS } from './chaveDeEnvio'
import { criarRegistroDePagamento } from './pagamentoDoPedido'

// #4136: a baixa à mão da conversa, com a regra do detalhe de Pedidos (#4133): sem resposta, só a releitura diz se o
// dinheiro entrou. Aqui o formulário segue aberto e aceita nova tentativa; por isso cada envio sem resposta fica
// guardado, com a chave dele, e é conferido antes do próximo do mesmo pedido, de qualquer valor ou forma.
const SEM_CONFERIR = 'Não deu para conferir o pedido. O pagamento não foi registrado.'
const SEM_CONFERIR_COM_DUVIDA = 'Não deu para conferir o pedido. Nada foi enviado agora; o anterior segue sem confirmação.'
const LINK_NOVO = 'O pedido tem um link de pagamento em aberto. Nada foi registrado. Marque pago de novo para cancelar o link e registrar o pagamento.'
const jaRegistrado = ({ valor, metodo }, cabeOutro) =>
  `O pagamento de ${moeda(valor)} (${rotuloDoMetodo(metodo)}) enviado antes já está registrado.${cabeOutro ? ' Se este é outro, registre de novo.' : ''}`

// É o do envio quem tem o mesmo valor e a mesma forma e não estava no pedido lido antes de enviar. Pelo id, e não pela
// quantidade: outro aparelho pode desfazer um igual no meio.
const eDoEnvio = (envio, { valor, meio, pagamentoId }) =>
  !envio.antes.includes(pagamentoId) && lancamentosIguais([{ valor, metodo: meio }], envio) > 0
const entrou = (envio, pedido) => (pedido.pagamentosApi ?? []).some((pagamento) => eDoEnvio(envio, pagamento))

export function criarPagamentoConferido({ ler }) {
  const semResposta = new Set()
  const doPedido = (pedidoId) => [...semResposta].filter((envio) => envio.pedidoId === pedidoId)
  // A leitura traz o pedido atual da conversa: outro pedido, ou nenhum, não confere este.
  const reler = (id, pedidoId) => ler(id).then((lido) => (lido?.pedidoId === pedidoId ? lido : null), () => null)

  return {
    // `naTela` é o pedido que a pessoa via ao confirmar. Devolve `{ ok, aviso?, pedido }` ou `{ erro, linkCancelado?, pedido? }`;
    // `pedido` é o relido, `null` quando não releu.
    async registrar({ id, pedidoId, naTela, valor, metodo, aoFicarSemResposta }) {
      // Vencida a chave, um segundo toque não é mais provável: quem já via o pagamento na tela está registrando outro.
      for (const envio of doPedido(pedidoId)) if (Date.now() - envio.em > VALIDADE_DA_CHAVE_MS && entrou(envio, naTela)) semResposta.delete(envio)
      const pedido = await reler(id, pedidoId)
      const duvidas = doPedido(pedidoId)
      if (!pedido) return { erro: duvidas.length ? SEM_CONFERIR_COM_DUVIDA : SEM_CONFERIR }
      const mesmo = duvidas.find((envio) => envio.valor === valor && envio.metodo === metodo)
      const registrado = mesmo && entrou(mesmo, pedido) ? mesmo : duvidas.find((envio) => entrou(envio, pedido))
      if (registrado) {
        semResposta.delete(registrado)
        const saldo = saldoApi(pedido)
        const frase = jaRegistrado(registrado, saldo >= valor)
        // Repetir o que já está registrado fecha o formulário: com ele aberto, um Enter a mais cobraria de novo.
        return registrado === mesmo ? { ok: true, aviso: saldo > 0 ? frase : null, pedido } : { erro: frase }
      }
      // O formulário avisa que a baixa cancela o link. Quem não tinha esse aviso na tela, porque o link só veio nesta leitura, confirma de novo.
      if (baixaCancelaCobrancaOnline(pedido) && !baixaCancelaCobrancaOnline(naTela)) return { erro: LINK_NOVO }
      const envio = mesmo ?? { pedidoId, valor, metodo, registrar: criarRegistroDePagamento(), antes: (pedido.pagamentosApi ?? []).map((p) => p.pagamentoId) }
      const resultado = await envio.registrar({ pedidoId, pedido, valor, metodo })
      if (resultado.ok) semResposta.delete(envio)
      if (resultado.semConfirmacao) {
        envio.em = Date.now()
        semResposta.add(envio)
        aoFicarSemResposta(resultado.erro)
      }
      // Com o link cancelado antes da recusa, a tela também precisa do pedido como o EasyStok ficou.
      const relido = resultado.semConfirmacao || resultado.linkCancelado ? await reler(id, pedidoId) : null
      if (!resultado.semConfirmacao || !relido || !entrou(envio, relido)) return { ...resultado, pedido: relido }
      semResposta.delete(envio)
      return { ok: true, pedido: relido }
    },
    // Com a chave antiga, registrar de novo voltaria a resposta guardada do que foi desfeito, sem lançar nada. O envio
    // segue guardado: se o desfazer não chegar ao EasyStok, a próxima leitura ainda acha o pagamento.
    aoDesfazer(pedidoId, pagamento) {
      if (!pagamento) return
      for (const envio of doPedido(pedidoId)) if (eDoEnvio(envio, pagamento)) envio.registrar = criarRegistroDePagamento()
    },
  }
}
