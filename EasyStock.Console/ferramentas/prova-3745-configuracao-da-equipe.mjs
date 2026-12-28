/* eslint-disable no-console */
// Prova da #3745: sem o atendimento automático, a aba Atendimento da Gestão ainda edita o que é da equipe
// (canhoto, endereço fora da área, modelo de retomada, prazo de resposta, preparo) e não fala do Assistente.
//
//   node ferramentas/prova-3745-configuracao-da-equipe.mjs
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'
import { transformWithOxc } from 'vite'

const url = new URL('../src/features/gestao/atendimento/AbaAtendimento.jsx', import.meta.url)
const codigo = (await transformWithOxc(readFileSync(url, 'utf8'), url.pathname, { jsx: { runtime: 'automatic' } })).code
let ativo
const iguais = (a, b) => a && b && a.length === b.length && a.every((v, i) => Object.is(v, b[i]))
const hooks = {
  createContext: (inicial) => ({ inicial }),
  useContext: (contexto) => g.contexto ?? contexto.inicial,
  useState(inicial) {
    const h = ativo, i = h.i++
    if (!(i in h.valores)) h.valores[i] = typeof inicial === 'function' ? inicial() : inicial
    return [h.valores[i], (valor) => { h.valores[i] = typeof valor === 'function' ? valor(h.valores[i]) : valor; h.sujo = true }]
  },
  useRef(inicial) { return ativo.valores[ativo.i++] ??= { current: inicial } },
  useId() { return ativo.valores[ativo.i++] ??= `prova-${ativo.i}` },
  useCallback(fn, deps) {
    const h = ativo, i = h.i++, anterior = h.valores[i]
    if (!anterior || !iguais(anterior.deps, deps)) h.valores[i] = { fn, deps }
    return h.valores[i].fn
  },
  useEffect(fn, deps) {
    const h = ativo, i = h.i++, anterior = h.efeitos.get(i)
    if (!anterior || !iguais(anterior.deps, deps)) h.pendentes.push(() => { anterior?.limpar?.(); h.efeitos.set(i, { deps, limpar: fn() }) })
  },
}
class Tela {
  constructor(componente, props = {}) { this.componente = componente; this.props = props; this.valores = []; this.efeitos = new Map(); this.sujo = true; this.renderizar() }
  renderizar() {
    let voltas = 0
    do {
      assert.ok(voltas++ < 20, 'sem ciclo de renderização')
      ativo = this; this.i = 0; this.pendentes = []; this.sujo = false
      this.arvore = this.componente(this.props)
      this.pendentes.forEach((fn) => fn())
    } while (this.sujo)
    return this.arvore
  }
  async atualizar() { for (let i = 0; i < 12; i++) { await Promise.resolve(); this.renderizar() } return this.arvore }
}
const g = globalThis.__config3745 = { hooks, acoes: {}, estado: {}, rascunhos: new Map(), corpos: [] }
g.chamarApi = async (caminho, opcoes = {}) => {
  g.corpos.push({ caminho, metodo: opcoes.metodo, corpo: opcoes.corpo })
  return caminho.endsWith('/modelo-retomada') ? { ...g.devolvido, modeloRetomadaNome: opcoes.corpo.nome } : g.devolvido
}
const inline = (source) => ({ format: 'module', shortCircuit: true, source })
registerHooks({
  resolve(spec, ctx, next) {
    if (spec === 'react') return { url: 'data:text/javascript,export const {createContext,useContext,useState,useRef,useCallback,useEffect,useId}=globalThis.__config3745.hooks', shortCircuit: true }
    if (spec === 'react/jsx-runtime') return { url: 'data:text/javascript,export const jsx=(type,props)=>({type,props});export const jsxs=jsx;export const Fragment="fragment"', shortCircuit: true }
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      for (const ext of ['.js', '.jsx']) { try { return next(spec + ext, ctx) } catch { /* próxima extensão */ } }
    }
    return next(spec, ctx)
  },
  load(caminho, ctx, next) {
    if (caminho === url.href) return inline(codigo)
    if (caminho.endsWith('/aplicacao/contextos.js')) return inline('export const useAcoes=()=>globalThis.__config3745.acoes;export const useAtendimento=()=>globalThis.__config3745.estado')
    if (caminho.endsWith('/aplicacao/acessoModulos.jsx')) return inline('export const useAcessoModulos=()=>({acoes:{editarAtendimento:true,controlarLoja:true}})')
    if (caminho.endsWith('/aplicacao/rascunhosDosAjustes.js')) return inline('export const useRascunhoDoAjuste=(c)=>globalThis.__config3745.rascunho(c);export const useGravacaoDoAjuste=()=>[false,()=>()=>{},()=>false]')
    if (caminho.endsWith('/infra/api/cliente.js')) return inline('export const chamarApi=(...a)=>globalThis.__config3745.chamarApi(...a)')
    if (caminho.endsWith('/infra/api/sessao.js')) return inline('export const lerSessao=()=>({});export const identidadeDaSessao=()=>"empresa:pessoa"')
    if (caminho.endsWith('.css')) return inline('export default new Proxy({},{get:(_,p)=>p})')
    if (caminho.endsWith('.jsx')) return inline([...readFileSync(new URL(caminho), 'utf8').matchAll(/^export (?:function|const) (\w+)/gm)].map((m) => `export const ${m[1]}='${m[1]}'`).join('\n'))
    return next(caminho, ctx)
  },
})
g.rascunho = (chave) => [g.rascunhos.get(chave) ?? null, (valor) => {
  const proximo = typeof valor === 'function' ? valor(g.rascunhos.get(chave) ?? null) : valor
  if (proximo === null) g.rascunhos.delete(chave); else g.rascunhos.set(chave, proximo)
}]
const { AbaAtendimento } = await import(url.href)
const { obterConfiguracao, salvarConfiguracao } = await import('../src/infra/api/configuracaoApi.js')

const expandir = (el) => typeof el?.type === 'function' && ['Pendencia', 'Retorno'].includes(el.type.name) ? el.type(el.props) : el
const andar = (el) => {
  if (!el || typeof el !== 'object') return []
  if (Array.isArray(el)) return el.flatMap(andar)
  const no = expandir(el)
  return no ? [no, ...andar(no.props?.children)] : []
}
const texto = (el) => typeof el !== 'object' || el === null ? String(el ?? '') : Array.isArray(el) ? el.map(texto).join('') : texto(expandir(el)?.props?.children)
// Tudo o que a pessoa lê: filhos, rótulos, dicas e títulos de campo.
const lido = (tela) => andar(tela.arvore).map((el) => [typeof el.props?.children === 'string' ? el.props.children : '', el.props?.rotulo, el.props?.dica, el.props?.title].filter(Boolean).join(' ')).join(' ')
const campo = (tela, rotulo) => andar(tela.arvore).find((el) => el.props?.rotulo === rotulo)

const padrao = { mensagemForaArea: 'Fora da área', respiroMinutos: 40, tempoPreparoPadraoMinutos: 60, modeloRetomadaNome: '', modeloRetomadaIdioma: 'pt_BR', slaRespostaMinutos: 5, fraseFechoCanhoto: 'Boa massa!' }
g.acoes = { carregarConfiguracao: async () => ({ ...padrao }), salvarConfiguracao, recarregarExpediente() {} }
g.estado = { agora: 0, expediente: { carregado: true, mensagemLojaFechada: '' }, lojaAberta: null, aberta: true }
const aba = new Tela(AbaAtendimento)
const noForm = andar(aba.arvore).find((el) => el.type?.name === 'OperacaoDoAtendimento')

let passou = 0
const falhas = []
async function provar(nome, fn) {
  try { await fn(); passou++; console.log('ok    ' + nome) } catch (erro) { falhas.push(nome); console.log(`FALHA ${nome}\n      ${String(erro.message).split('\n').slice(0, 3).join(' ')}`) }
}

await provar('a aba monta o formulário Operação do atendimento', async () => {
  assert.ok(noForm, 'componente OperacaoDoAtendimento ausente na aba')
})
const tela = noForm && new Tela(noForm.type, noForm.props)
await tela?.atualizar()

await provar('os seis campos da equipe aparecem, nos três grupos, com o valor gravado', async () => {
  assert.match(texto(tela.arvore), /Operação do atendimento/)
  for (const grupo of ['Imagem do pedido e entrega', 'Equipe', 'Horários e preparo']) assert.ok(texto(tela.arvore).includes(grupo), grupo)
  const esperado = {
    'Frase de fecho da imagem do pedido': 'Boa massa!', 'Mensagem para endereço fora da área': 'Fora da área', 'Modelo de retomada (WhatsApp)': '',
    'Prazo de primeira resposta (min)': 5, 'Tempo extra de preparo (min)': 40, 'Preparo padrão (min)': 60,
  }
  for (const [rotulo, valor] of Object.entries(esperado)) assert.equal(campo(tela, rotulo)?.props.value, valor, rotulo)
})

await provar('nenhum texto da aba nem do formulário fala do Assistente', async () => {
  assert.doesNotMatch(lido(tela), /assistente|rob[oôó]|automátic|saudação|sugest|tom\b|dona/i)
  assert.doesNotMatch(lido(aba), /assistente|rob[oôó]/i)
})

await provar('salvar manda só os campos da equipe, no PUT, e o modelo de retomada no PUT próprio', async () => {
  g.corpos.length = 0
  g.devolvido = { ...padrao }
  await salvarConfiguracao({ ...padrao, modeloRetomadaNome: 'retomada_casa', ativo: true, tom: 'x', fraseEspera: 'y', nomeDona: 'z' })
  const [geral, retomada] = g.corpos
  assert.equal(geral.metodo, 'PUT')
  assert.deepEqual(Object.keys(geral.corpo).sort(), ['fraseFechoCanhoto', 'mensagemForaArea', 'respiroMinutos', 'slaRespostaMinutos', 'tempoPreparoPadraoMinutos'])
  assert.equal(retomada?.caminho, '/api/atendimento/configuracao/modelo-retomada')
  assert.deepEqual(retomada.corpo, { nome: 'retomada_casa', idioma: 'pt_BR' })
})

await provar('o contrato de leitura da configuração segue exportado', async () => {
  assert.equal(typeof obterConfiguracao, 'function')
})

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
process.exit(falhas.length ? 1 : 0)
