import { FORMA_NA_ENTREGA, trocarFormaPagamento, registrarPagamentoManual } from '../infra/api/comandaApi'
import { MOTIVO_BAIXA_SEM_APROVACAO, baixaCancelaCobrancaOnline, baixaEsperaAprovacao } from '../dominio/cobranca'
import { criarChaveDeEnvio } from './chaveDeEnvio'

// #3076 (E4, L1): a baixa à mão do pedido, a mesma na conversa (`comanda.js`) e no detalhe de Pedidos. Não lê a
// conversa: recebe o `pedidoId` e o pedido no formato da comanda (`statusApi`, `requerAprovacao`, `cobranca`).
// Mantém as regras de antes: uma chave de idempotência por envio (repetir logo depois de uma queda não lança
// duas vezes), recusa sem aprovação, link do Mercado Pago pendente vira "na entrega" antes da baixa, a
// mensagem da API para `pedido_ja_pago` e o aviso de quando a rede não confirmou o registro.
// Devolve `{ ok: true }` ou `{ erro, semConfirmacao, linkCancelado }`; quem chama decide reler e avisar. `linkCancelado` diz que a
// baixa passou pela troca da forma, que pode ter falhado; `formaTrocada`, que ela deu certo.
// #4133: `iguaisAntes` são os ids dos pagamentos iguais que o pedido já tinha. Repetir o que não entrou reusa a chave; outro
// recebimento igual, depois de um que entrou, leva chave nova, senão voltaria a resposta guardada do primeiro.
// #4170: quem confere o pedido e vê que o envio sem resposta entrou chama `darPorRegistrado`. Sem isso, desfeito esse pagamento, lançar o
// mesmo de novo em até 2 minutos levaria a mesma chave, e a API devolveria a resposta guardada sem gravar.
// #4169: `aReceberVisto` é o que faltava receber na tela. Se mudou, o EasyStok não grava.
export const SEM_CONFIRMACAO_DO_PAGAMENTO = 'Não foi possível confirmar o registro do pagamento. Conferindo o pedido; veja o saldo antes de tentar de novo.'
// #4169: o que falta receber não é mais o que a pessoa via, e nada foi gravado. A frase da API já diz isso.
export const saldoMudou = (codigo) => codigo === 'pendente_mudou' || codigo === 'pedido_ja_pago'
export const envioSemConfirmacao = (erro) => !erro?.status || erro.status >= 500 || erro.codigo === 'IDEMPOTENCY_IN_FLIGHT'

export function criarRegistroDePagamento({ registrar = registrarPagamentoManual, trocarForma = trocarFormaPagamento, chaves = criarChaveDeEnvio() } = {}) {
  return function registrarPagamentoDoPedido({ pedidoId, pedido, valor, metodo, iguaisAntes, aReceberVisto }) {
    if (baixaEsperaAprovacao(pedido)) return Promise.resolve({ erro: MOTIVO_BAIXA_SEM_APROVACAO, aprovacao: true })
    const linkCancelado = baixaCancelaCobrancaOnline(pedido)
    let formaTrocada = false
    const chave = chaves.para({ pedidoId, valor, metodo, iguaisAntes, aReceberVisto })
    return (linkCancelado ? trocarForma(pedidoId, FORMA_NA_ENTREGA).then(() => { formaTrocada = true }) : Promise.resolve())
      .then(() => registrar(pedidoId, valor, metodo, chave, { aReceberVisto }))
      .then(
        () => { chaves.confirmar(chave); return { ok: true } },
        (erro) => {
          const semConfirmacao = envioSemConfirmacao(erro)
          const mensagem = saldoMudou(erro?.codigo) ? erro.message
            : semConfirmacao ? SEM_CONFIRMACAO_DO_PAGAMENTO
              : `Pagamento não registrado: ${erro?.message ?? 'tente de novo.'}`
          return { erro: mensagem, semConfirmacao, linkCancelado, formaTrocada, codigo: erro?.codigo, aReceber: erro?.dados?.aReceber,
            darPorRegistrado: () => chaves.confirmar(chave) }
        },
      )
  }
}
