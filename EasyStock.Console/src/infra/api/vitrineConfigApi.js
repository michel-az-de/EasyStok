import { chamarApi } from './cliente'

// Configuração da vitrine pela própria loja (policy Admin, `api/minha-vitrine/configuracao`). Aqui só o
// desconto no primeiro pedido pelo site (#3545). O PUT com campo nulo não muda nada; percentual 0 desliga
// e limpa a data. Os dois devolvem a configuração inteira.
const C = '/api/minha-vitrine/configuracao'
const doDesconto = (c) => ({
  percentual: c?.descontoPrimeiroPedidoPercentual ?? null,
  ate: c?.descontoPrimeiroPedidoAte ?? null,
})

export const obterDescontoPrimeiroPedido = () => chamarApi(C).then(doDesconto)
export const gravarDescontoPrimeiroPedido = (corpo) => chamarApi(C, { metodo: 'PUT', corpo }).then(doDesconto)
