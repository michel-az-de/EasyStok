import { identidadeDaSessao, lerSessao } from '../infra/api/sessao'

// #3637: o dia em que "Amanhã" foi escolhido na Cozinha, guardado na aba do navegador para sobreviver ao recarregar.
// Leva o dono junto: outra pessoa ou outra empresa no mesmo aparelho começa em Hoje.
const CHAVE = 'easystok.cozinha.amanha'
const dono = () => identidadeDaSessao(lerSessao())

export function lerAmanhaDesde() {
  try {
    const { de, dia } = JSON.parse(sessionStorage.getItem(CHAVE)) ?? {}
    return de === dono() ? dia ?? null : null
  } catch { return null }
}

export function guardarAmanhaDesde(dia) {
  try {
    if (dia) sessionStorage.setItem(CHAVE, JSON.stringify({ de: dono(), dia }))
    else sessionStorage.removeItem(CHAVE)
  } catch { /* sem armazenamento, a escolha vale até recarregar */ }
}
