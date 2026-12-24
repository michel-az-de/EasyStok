import { rostosDoAtendimento } from './pulsoDoHall'

// #4069: os rostos do cartão são de quem está esperando, uma vez por pessoa, com foto primeiro. Quem espera é decidido
// pela mesma regra do número: cada conversa é perguntada a `rostosDoAtendimento`.
const MAX_ROSTOS = 4
const espera = (item) => rostosDoAtendimento({ atendimento: { dados: { itens: [item] } } }).precisa

export function rostosDeQuemEspera(fontes) {
  const fonte = fontes?.atendimento
  if (!fonte || fonte.estado === 'erro' || !Array.isArray(fonte.dados?.itens)) return null
  const pessoas = new Map()
  for (const item of fonte.dados.itens) {
    const { total, rostos } = espera(item)
    if (!total) continue
    const chave = item.clienteId || item.contatoTelefone || item.id
    if (!pessoas.get(chave)?.foto) pessoas.set(chave, rostos[0])
  }
  const todas = [...pessoas.values()].sort((a, b) => Boolean(b.foto) - Boolean(a.foto))
  const resto = todas.length - MAX_ROSTOS
  return { rostos: todas.slice(0, MAX_ROSTOS), resto: resto > 0 ? `+${resto}` : '' }
}
