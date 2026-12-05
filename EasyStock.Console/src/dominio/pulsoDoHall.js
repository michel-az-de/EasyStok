import { contadoNoFechamento } from './caixa.js'

// Contagens da leitura atual. Não interpreta SLA sem o expediente da loja.
export function indicadoresDoHall(fontes, ids) {
  return ids.map((id) => {
    const fonte = fontes[id === 'cozinha' || id === 'entregas' ? 'pedidos' : id]
    const dados = fonte?.dados
    let valor = null
    let detalhe = ''
    let titulo = null
    if (id === 'atendimento') {
      if (dados) valor = dados.itens.filter((c) => c.situacao === 'Assumida' && (c.aguardaResposta || !c.assumidaPorUsuarioId)).length
      detalhe = 'Assumidas com resposta pendente ou sem responsável.'
    } else if (id === 'cozinha') {
      if (dados) valor = dados.itens.filter((p) => ['aguardando', 'preparando'].includes(p.status)).length
      detalhe = 'Fila de hoje e pendências de ontem.'
    } else if (id === 'entregas') {
      if (dados) valor = dados.itens.filter((p) => p.status === 'pronto').length
      detalhe = 'Pedidos prontos na fila de hoje e de ontem.'
    } else {
      if (Number.isFinite(dados?.saldoEsperado)) valor = dados.saldoEsperado
      // #1769: a API manda `aberto` também no dia que já fechou, então fechado vem primeiro. Antes
      // o hall seguia dizendo "Saldo esperado no caixa" depois do fechamento. Fechado, o número é
      // o que ela contou na gaveta (lido da observação do fechamento) e o título diz que fechou.
      const conferido = dados?.fechado ? contadoNoFechamento(dados.fechamento?.observacoes) : null
      if (dados?.fechado) {
        titulo = 'Caixa fechado hoje'
        if (conferido) valor = conferido.contado
      }
      detalhe = !dados ? '' : dados.aberturaPendenteCrossDay ? 'Caixa de outro dia ainda aberto. Confira o fechamento.'
        : dados.fechado ? (conferido ? 'Contado na gaveta no fechamento.' : 'Total do dia, incluindo Pix e cartão.')
          : dados.aberto ? 'Total do caixa, incluindo Pix e cartão. Confira a gaveta no financeiro.' : 'Caixa do dia ainda não aberto.'
    }
    const atual = fonte?.estado === 'ok' && valor !== null
    return { id, valor, detalhe, titulo, atual, parcial: Boolean(dados?.parcial), estado: fonte?.estado ?? 'carregando', em: fonte?.em, erro: fonte?.erro }
  })
}
