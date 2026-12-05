// #1769: o dia escolhido na fila da Cozinha (Hoje ou Amanhã) fica guardado enquanto a aba está
// aberta. Recarregar a página voltava para "Hoje" e escondia os pedidos de amanhã que ela olhava.
// Guarda o dia em que "Amanhã" foi escolhido (`amanhaDesde`), o mesmo valor que a tela já usa:
// na virada do dia `diaDaFilaDaCozinha` volta sozinha para Hoje (#1584).
const CHAVE = 'easystok.cozinha.amanhaDesde'

export function lerAmanhaDesde(armazenamento) {
  try {
    const guardado = (armazenamento ?? globalThis.sessionStorage).getItem(CHAVE)
    return /^\d{4}-\d{2}-\d{2}$/.test(guardado ?? '') ? guardado : null
  } catch { return null }
}

export function guardarAmanhaDesde(valor, armazenamento) {
  try {
    const onde = armazenamento ?? globalThis.sessionStorage
    if (valor) onde.setItem(CHAVE, valor)
    else onde.removeItem(CHAVE)
  } catch { /* sem armazenamento, a escolha vale só até recarregar */ }
}
