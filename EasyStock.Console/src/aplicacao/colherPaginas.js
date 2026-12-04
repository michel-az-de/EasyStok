// #3627: junta todas as páginas de uma lista paginada no servidor, para exportar o filtro inteiro e não só a
// página da tela. `buscarPagina(pagina, tamanho)` devolve `{ itens, total }`. O limite protege a aba de uma
// carteira enorme; `cortado` avisa quem exporta que a planilha não leva tudo.
export const LIMITE_DA_PLANILHA = 5000

export async function colherPaginas(buscarPagina, { tamanhoPagina = 200, limite = LIMITE_DA_PLANILHA } = {}) {
  const itens = []
  let total = 0
  for (let pagina = 1; itens.length < limite; pagina++) {
    const resposta = await buscarPagina(pagina, tamanhoPagina)
    const lote = resposta?.itens ?? []
    total = Number.isFinite(resposta?.total) ? resposta.total : itens.length + lote.length
    itens.push(...lote)
    if (lote.length < tamanhoPagina || itens.length >= total) break
  }
  const cortado = itens.length > limite || total > Math.min(itens.length, limite)
  return { itens: itens.slice(0, limite), total: Math.max(total, Math.min(itens.length, limite)), cortado }
}
