import { falhaDeLeitura } from '../dominio/falha.js'

// #3627: junta todas as páginas de uma lista paginada no servidor, para exportar o filtro inteiro e não só a
// página da tela. `buscarPagina(pagina, tamanho)` devolve `{ itens, total }`. O limite protege a aba de uma
// carteira enorme; `cortado` avisa quem exporta que a planilha não leva tudo.
export const LIMITE_DA_PLANILHA = 5000

// Defeito do próprio Console (TypeError) segue cru: quem mostra troca pela frase de recarregar a página.
const naoGerou = (erro) => { throw erro instanceof TypeError ? erro : new Error(falhaDeLeitura('A planilha não foi gerada.', erro)) }

export async function colherPaginas(buscarPagina, { tamanhoPagina = 200, limite = LIMITE_DA_PLANILHA } = {}) {
  const itens = []
  let total = 0
  for (let pagina = 1; itens.length < limite; pagina++) {
    const resposta = await buscarPagina(pagina, tamanhoPagina).catch(naoGerou)
    const lote = resposta?.itens ?? []
    total = Number.isFinite(resposta?.total) ? resposta.total : itens.length + lote.length
    itens.push(...lote)
    if (lote.length < tamanhoPagina || itens.length >= total) break
  }
  // A paginação é por posição: um pedido novo no meio da coleta empurra a lista e repete uma linha na página seguinte.
  const vistos = new Set()
  const unicos = itens.filter((item) => item?.id == null || (!vistos.has(item.id) && vistos.add(item.id)))
  // Cortado é só o limite da planilha; a lista que andou durante a coleta não conta como corte.
  const cortado = unicos.length > limite || total > limite
  return { itens: unicos.slice(0, limite), total: Math.max(total, Math.min(unicos.length, limite)), cortado }
}
