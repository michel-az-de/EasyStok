// Bateria negativa do agendamento no Web (Razor/Alpine) e na PWA. Executa trechos REAIS extraídos dos arquivos
// do produto em tempo de execução (nada é copiado para cá). Se o trecho mudar de forma, o caso falha na extração.
import { readFileSync } from 'node:fs'
import { runInNewContext } from 'node:vm'
import { caso, rodar, assert } from './neg-agendamento-base.mjs'

const ler = (c) => readFileSync(new URL(c, import.meta.url), 'utf8')
const razor = ler('../../EasyStock.Web/Views/Pedidos/Index.cshtml')
const pwa = ler('../../EasyStock.Api/wwwroot/pwa/js/app-nucleo.js')
const trecho = (fonte, regex, nome) => { const m = fonte.match(regex); assert.ok(m, `trecho não achado: ${nome}`); return m[0] }

const podeEnviar = () => trecho(razor, /podeEnviar\(\)\s*\{[^\n]*\},/, 'podeEnviar')
const calculoUtc = () => trecho(razor, /const agendadoUtc = [\s\S]*?: null;/, 'agendadoUtc')
const instanteWeb = (form) => Function(`${calculoUtc()}; return agendadoUtc`).call({ form })

caso('W01 "Agendar para depois" marcado sem data', 'o envio é bloqueado (ou não vira pedido imediato)', () => {
  const tela = Function(`return {${podeEnviar()} clienteValido: () => true, itensValidos: () => true }`)()
  tela.form = { agendarAtivo: true, agendadoParaEm: '' }
  const pode = tela.podeEnviar()
  assert.equal(pode, false, `podeEnviar()=${pode} e o corpo sairia com agendadoParaEm=${instanteWeb(tela.form)}`)
})
caso('W02 hora digitada vale na hora da loja', '10:00 de 05/12 = 2026-12-05T13:00:00.000Z', () =>
  assert.equal(instanteWeb({ agendarAtivo: true, agendadoParaEm: '2026-12-05T10:00' }), '2026-12-05T13:00:00.000Z'))
caso('W03 ano com 5 dígitos', 'recusa tratada, sem exceção "Invalid time value"', () =>
  assert.doesNotThrow(() => instanteWeb({ agendarAtivo: true, agendadoParaEm: '20266-12-05T10:00' })))
caso('W04 min do campo na hora da loja', '2026-11-29T22:31', () => {
  const g = trecho(razor, /get agendamentoMin\(\)\s*\{[\s\S]*?\n\s*\},/, 'agendamentoMin')
  const D = class extends Date { static now() { return Date.parse('2026-11-30T01:30:00Z') } }
  assert.equal(Function('Date', `return {${g}}.agendamentoMin`)(D), '2026-11-29T22:31')
})

const funcao = (nome) => trecho(pwa, new RegExp(`function ${nome}\\([^)]*\\) \\{[\\s\\S]*?\\r?\\n\\}`), nome)
function selo(iso, agora = '2026-11-29T12:00:00Z') {
  const D = class extends Date { constructor(...a) { super(...(a.length ? a : [Date.parse(agora)])) } static now() { return Date.parse(agora) } }
  const ctx = { Date: D, isToday: (ms) => new D(ms).toDateString() === new D().toDateString() }
  return runInNewContext(`${funcao('renderScheduledBadge')}; renderScheduledBadge(${Date.parse(iso)})`, ctx)
}
caso('P01 selo da PWA usa a hora da loja', '15:00Z aparece como 12:00', () => assert.match(selo('2026-11-29T15:00:00Z'), /> ?📅 [^<]*12:00</u))
caso('P02 selo distingue o mês', 'pedido de 30/12 mostra o mês 12', () => {
  const visivel = selo('2026-12-30T15:00:00Z').replace(/^<span[^>]*>/, '').replace('</span>', '')
  assert.match(visivel, /\/12|dez/, `texto visível="${visivel}"`)
})
caso('P03 selo sem agendamento', 'vazio', () => assert.equal(runInNewContext(`${funcao('renderScheduledBadge')}; renderScheduledBadge(null)`, {}), ''))

function salvarComData(valor) {
  const bloco = trecho(pwa, /let scheduledAtMs = null;[\s\S]*?scheduledAtMs = t;\r?\n\s*\}/, 'validação do saveOrder')
  const avisos = []
  const ms = Function('isScheduled', 'isRetro', 'document', 'showToast', `${bloco}; return scheduledAtMs`)(
    true, false, { getElementById: () => ({ value: valor }) }, (m) => avisos.push(m))
  return { ms, avisos }
}
caso('P04 PWA: data passada', 'recusa com aviso', () => assert.match(salvarComData('2020-01-01T10:00').avisos[0], /futuro/))
caso('P05 PWA: data vazia', 'recusa com aviso', () => assert.match(salvarComData('').avisos[0], /em branco/))
caso('P06 PWA: data a anos de distância (2099)', 'recusa ou pede confirmação', () => {
  const r = salvarComData('2099-01-01T10:00')
  assert.ok(r.avisos.length, `aceito sem aviso: scheduledAtMs=${r.ms}`)
})
caso('P07 PWA: hora digitada vale na hora da loja', '10:00 de 05/12/2030 = 13:00Z', () =>
  assert.equal(new Date(salvarComData('2030-12-05T10:00').ms).toISOString(), '2030-12-05T13:00:00.000Z'))
await rodar()
