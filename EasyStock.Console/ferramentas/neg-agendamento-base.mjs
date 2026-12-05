// Base das provas negativas do agendamento (29/11). Carrega o código REAL de src/; troca só as bordas:
// fonte de dados (modo API), sessão, fetch e, quando pedido, um React mínimo para exercitar os hooks no Node.
//   node --import ./ferramentas/ambienteDoVite.mjs ferramentas/neg-agendamento-x.mjs
import { registerHooks } from 'node:module'
import assert from 'node:assert/strict'

export { assert }
export const FUSO_DO_PROCESSO = process.env.TZ ?? '(sem TZ)'

export function ligar({ reactFalso = false } = {}) {
  registerHooks({
    resolve(id, contexto, proximo) {
      if (reactFalso && id === 'react') return { url: 'neg:react', shortCircuit: true }
      if (id.startsWith('.') && !/\.(m?js|jsx|json|css)$/i.test(id)) {
        try { return proximo(id + '.js', contexto) } catch { /* resolução padrão */ }
      }
      return proximo(id, contexto)
    },
    load(url, contexto, proximo) {
      if (url === 'neg:react') {
        const nomes = ['useState', 'useEffect', 'useRef', 'useCallback', 'useMemo']
        return { format: 'module', shortCircuit: true, source: nomes.map((n) => `export const ${n} = (...a) => globalThis.__negReact.${n}(...a)`).join('\n') }
      }
      if (url.endsWith('/infra/fonteDados.js')) return { format: 'module', shortCircuit: true, source: "export const FONTE_API = true; export const API_BASE = ''" }
      if (reactFalso && url.endsWith('/aplicacao/recargaAoVivo.js')) {
        return { format: 'module', shortCircuit: true, source: 'export const ligarRecargaAoVivo = ({ recarregar }) => { globalThis.__negRecarregar = recarregar; return () => {} }' }
      }
      return proximo(url, contexto)
    },
  })
  globalThis.sessionStorage = { getItem: () => JSON.stringify({ token: 'teste', expiraEm: Date.now() + 3600000, empresa: { id: 'empresa' } }), setItem() {}, removeItem() {} }
}

// React mínimo: estado, ref e efeito com dependências; cada setState redesenha na hora.
let atual = null
const mudou = (a, b) => !a || !b || a.length !== b.length || a.some((v, i) => !Object.is(v, b[i]))
const celula = (criar) => { const i = atual.i++; atual.celulas[i] ??= criar(atual); return atual.celulas[i] }
globalThis.__negReact = {
  useState(inicial) {
    const c = celula((inst) => {
      const nova = { v: typeof inicial === 'function' ? inicial() : inicial }
      nova.set = (x) => {
        const v = typeof x === 'function' ? x(nova.v) : x
        if (Object.is(v, nova.v)) return
        nova.v = v
        inst.desenhar()
      }
      return nova
    })
    return [c.v, c.set]
  },
  useRef: (v) => celula(() => ({ current: v })),
  useEffect(fn, deps) {
    const c = celula(() => ({ deps: null, limpar: null }))
    if (mudou(c.deps, deps)) { c.deps = deps ?? null; atual.efeitos.push({ c, fn }) }
  },
  useCallback(fn, deps) { const c = celula(() => ({ deps: null })); if (mudou(c.deps, deps)) Object.assign(c, { deps, v: fn }); return c.v },
  useMemo(fn, deps) { const c = celula(() => ({ deps: null })); if (mudou(c.deps, deps)) Object.assign(c, { deps, v: fn() }); return c.v },
}

export function montarHook(fn) {
  const inst = { celulas: [], i: 0, efeitos: [], saida: null, desenhando: false, sujo: false }
  inst.desenhar = () => {
    if (inst.desenhando) { inst.sujo = true; return }
    inst.desenhando = true
    try {
      do {
        inst.sujo = false; inst.i = 0; inst.efeitos = []; atual = inst
        inst.saida = fn()
        atual = null
        for (const { c, fn: efeito } of inst.efeitos) { c.limpar?.(); c.limpar = efeito() || null }
      } while (inst.sujo)
    } finally { inst.desenhando = false; atual = null }
  }
  inst.desenhar()
  return { get atual() { return inst.saida }, redesenhar: inst.desenhar }
}

export const assentar = async (voltas = 6) => { for (let i = 0; i < voltas; i += 1) await new Promise((r) => setTimeout(r, 0)) }
export const json = (data, status = 200) => new Response(JSON.stringify(status < 400 ? { data } : data), { status })
export const erroApi = (status, code, message) => json({ error: { code, message } }, status)

// `esperado` é escrito no caso, antes de rodar. Falha = o obtido (mensagem do assert) vai para a tabela.
const casos = []
export const caso = (id, esperado, fn) => casos.push({ id, esperado, fn })
export async function rodar() {
  const relogio = Date.now
  const buscar = globalThis.fetch
  let falhas = 0
  console.log(`TZ=${FUSO_DO_PROCESSO} offsetDoAparelho=${new Date('2026-11-29T12:00:00Z').getTimezoneOffset()}min`)
  for (const c of casos) {
    try {
      const obtido = await c.fn()
      console.log(`PASSOU | ${c.id} | esperado: ${c.esperado} | obtido: ${obtido ?? 'como esperado'}`)
    } catch (e) {
      falhas += 1
      console.log(`FALHOU | ${c.id} | esperado: ${c.esperado} | obtido: ${String(e.message).replace(/\s+/g, ' ').slice(0, 220)}`)
    } finally { Date.now = relogio; globalThis.fetch = buscar }
  }
  console.log(`TOTAL ${casos.length} casos, ${casos.length - falhas} passaram, ${falhas} falharam`)
  process.exit(falhas ? 1 : 0)
}
