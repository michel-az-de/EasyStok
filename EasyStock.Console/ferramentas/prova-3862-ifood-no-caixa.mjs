// Prova da F1.6 (#3862): o que o iFood vai repassar aparece no caixa, mas nunca entra na gaveta.
// Roda com: node ferramentas/prova-3862-ifood-no-caixa.mjs
import { registerHooks } from 'node:module'
import { readFileSync, readdirSync } from 'node:fs'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { join } from 'node:path'
import assert from 'node:assert/strict'
import { transformWithOxc } from 'vite'
import { createElement as h } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'

// Os componentes são renderizados de verdade (react-dom/server), como na prova-2232-ficha: o .jsx é compilado aqui,
// o CSS Module vira um Proxy (a classe é o próprio nome) e o modo de dados é o da API.
const raiz = fileURLToPath(new URL('../src/', import.meta.url))
const jsx = new Map(await Promise.all(readdirSync(raiz, { recursive: true }).filter((n) => n.endsWith('.jsx')).map(async (nome) => {
  const arquivo = join(raiz, nome)
  const codigo = readFileSync(arquivo, 'utf8').replaceAll('import.meta.env', '({ DEV: false })')
  return [pathToFileURL(arquivo).href, (await transformWithOxc(codigo, arquivo, { jsx: { runtime: 'automatic' } })).code]
})))
registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      for (const ext of ['.js', '.jsx']) { try { return proximo(especificador + ext, contexto) } catch { /* próximo formato */ } }
    }
    return proximo(especificador, contexto)
  },
  load(url, contexto, proximo) {
    if (jsx.has(url)) return { format: 'module', source: jsx.get(url), shortCircuit: true }
    if (url.endsWith('.css')) return { format: 'module', source: 'export default new Proxy({}, { get: (_, p) => String(p) })', shortCircuit: true }
    if (url.endsWith('/infra/fonteDados.js')) return { format: 'module', source: 'export const FONTE_API=true;export const API_BASE="";', shortCircuit: true }
    return proximo(url, contexto)
  },
})

const ler = (caminho) => readFileSync(new URL(`../src/${caminho}`, import.meta.url), 'utf8')
let ok = 0
const falhas = []
const caso = (nome, fn) => {
  try { fn(); ok++; console.log(`ok  ${nome}`) } catch (erro) { falhas.push(nome); console.log(`FALHA  ${nome}\n      ${String(erro.message).split('\n')[0]}`) }
}

const caixa = await import('../src/dominio/caixa.js')
const { caixaDiaDaApi } = await import('../src/infra/api/caixaApi.js')

const diaBase = {
  data: '2026-12-17', saldoInicial: 100, totalVendas: 0, totalEntradasExtras: 0, totalSaidasExtras: 0,
  totalPagamentosPedidos: 19, saldoEsperado: 119, movimentos: [], linhasExtras: [{ valor: 19, meio: 'pix' }],
}

caso('API: pagoNoIfood chega ao dia', () => assert.equal(caixaDiaDaApi({ ...diaBase, pagoNoIfood: 42.5 }).pagoNoIfood, 42.5))
caso('API antiga sem o campo vira 0', () => assert.equal(caixaDiaDaApi(diaBase).pagoNoIfood, 0))
caso('o método ifood se chama "iFood"', () => assert.equal(caixa.nomeDoMetodoCaixa('ifood'), 'iFood'))
caso('ifood não é método de lançamento manual', () => assert.ok(!caixa.METODOS_CAIXA.includes('ifood')))
caso('ifood nunca entra na gaveta nem em Pix e cartão', () => {
  const sem = caixa.gavetaDoDia(diaBase)
  const com = caixa.gavetaDoDia({ ...diaBase, linhasExtras: [...diaBase.linhasExtras, { valor: 80, meio: 'ifood' }] })
  assert.deepEqual(com, sem)
})
caso('linhasPagoNoIfood: só aparece quando maior que zero', () => {
  assert.deepEqual(caixa.linhasPagoNoIfood({ pagoNoIfood: 0 }), [])
  assert.deepEqual(caixa.linhasPagoNoIfood({}), [])
  assert.deepEqual(caixa.linhasPagoNoIfood({ pagoNoIfood: 42.5 }), [{ rotulo: caixa.ROTULO_PAGO_NO_IFOOD, valor: 42.5 }])
})
caso('o resumo do dia expõe a linha fora das duas contas (que seguem fechando no total)', () => {
  const dia = { ...diaBase, pagoNoIfood: 42.5 }
  const { lugar, origem, pagoNoIfood } = caixa.resumoEmDuasContas(dia, caixa.gavetaDoDia(dia))
  assert.deepEqual(pagoNoIfood, [{ rotulo: caixa.ROTULO_PAGO_NO_IFOOD, valor: 42.5 }])
  assert.ok(!lugar.some((l) => /iFood/.test(l.rotulo)) && !origem.some((l) => /iFood/.test(l.rotulo)))
})
caso('o rótulo diz o que foi pago no iFood e que está fora do caixa', () => assert.equal(caixa.ROTULO_PAGO_NO_IFOOD, 'Pago no iFood (fora do caixa)'))
caso('a linha do iFood ocupa a linha inteira como o total, com o valor menor e secundário', () => {
  const css = ler('features/gestao/caixa/abaCaixa.module.css')
  const regra = css.match(/\.resumoPagoNoIfood\s*\{([^}]*)\}/)?.[1] ?? ''
  assert.match(regra, /grid-column:\s*1 \/ -1/)
  assert.match(regra, /justify-content:\s*space-between/)
  const dd = css.match(/\.resumoPagoNoIfood dd\s*\{([^}]*)\}/)?.[1] ?? ''
  assert.match(dd, /font-size:\s*var\(--t-corpo\)/)
  assert.match(dd, /color:\s*var\(--tinta-2\)/)
})

// Modal de fechar o caixa (#3862): o iFood sai da grade de 3 colunas e os rótulos da grade quebram linha.
const modal = ler('features/gestao/caixa/ModalFecharCaixa.jsx')
const cssCaixa = ler('features/gestao/caixa/abaCaixa.module.css')
const regraCss = (seletor) => cssCaixa.match(new RegExp(`${seletor.replace(/[.]/g, '\\.')}\\s*\\{([^}]*)\\}`))?.[1] ?? ''
caso('modal: a linha do iFood é rótulo à esquerda e valor à direita, secundário', () => {
  assert.match(regraCss('.resumoPagoNoIfoodModal div'), /justify-content:\s*space-between/)
  const dd = regraCss('.resumoPagoNoIfoodModal dd')
  assert.match(dd, /font-size:\s*var\(--t-corpo\)/)
  assert.match(dd, /color:\s*var\(--tinta-2\)/)
  assert.match(dd, /font-weight:\s*(400|normal)/)
})
caso('modal: a grade usa a classe própria e o rótulo quebra linha sem reticências', () => {
  assert.match(modal, /<dl className=\{css\.resumoLista \$\{css\.resumoModal\}\}|<dl className=\{`\$\{css\.resumoLista\} \$\{css\.resumoModal\}`\}/)
  const dt = regraCss('.resumoModal dt')
  assert.match(dt, /white-space:\s*normal/)
  assert.match(dt, /overflow:\s*visible/)
  assert.match(dt, /text-overflow:\s*clip/)
})
caso('modal: o valor fica no pé da célula, alinhado entre os itens da linha', () => assert.match(regraCss('.resumoModal div'), /justify-content:\s*space-between/))
caso('a regra de reticências compartilhada continua valendo nas outras telas', () => assert.match(regraCss('.resumoLista dt'), /text-overflow:\s*ellipsis/))

// Desfazer pagamento (#3862): o pagamento do iFood não se desfaz; o botão some e o "último" pula o iFood.
const cobrancaDom = await import('../src/dominio/cobranca.js')
const pagamentoDom = await import('../src/dominio/pagamento.js')
const pedidoApi = (pagamentosApi, extra = {}) => ({ pagamentosApi, statusApi: 'aguardando', ...extra })
caso('desfazer: pedido só com pagamento ifood não mostra o botão', () => {
  assert.equal(cobrancaDom.podeDesfazerPagamento(pedidoApi([{ meio: 'ifood', em: 1, pagamentoId: 'i' }])), false)
  assert.equal(cobrancaDom.podeDesfazerPagamento(pedidoApi([{ meio: ' iFood ', em: 1, pagamentoId: 'i' }])), false)
})
caso('desfazer: ifood mais manual mostra o botão', () => assert.equal(cobrancaDom.podeDesfazerPagamento(pedidoApi([
  { meio: 'dinheiro', em: 1, pagamentoId: 'm' }, { meio: 'ifood', em: 2, pagamentoId: 'i' }])), true))
caso('desfazer: sinal da reserva mais ifood não mostra o botão', () => assert.equal(cobrancaDom.podeDesfazerPagamento(pedidoApi([
  { meio: 'pix', em: 1, pagamentoId: 's' }, { meio: 'ifood', em: 2, pagamentoId: 'i' }], { sinalNaReserva: true })), false))
caso('desfazer: o último pagamento a desfazer pula o ifood', () => {
  const pedido = pedidoApi([{ meio: 'dinheiro', em: 1, pagamentoId: 'm' }, { meio: 'ifood', em: 2, pagamentoId: 'i' }])
  assert.equal(pagamentoDom.ultimoPagamentoApi(pedido).pagamentoId, 'm')
  assert.equal(pagamentoDom.ultimoPagamentoApi(pedidoApi([{ meio: 'ifood', em: 2, pagamentoId: 'i' }])), null)
})

// Devoluções (#3862): pagamento do iFood é "não manual" mas não tem estorno online; quem devolve é o iFood.
const pgDev = (metodo, manual) => ({ id: metodo, metodo, manual, valor: 20 })
caso('devoluções: só ifood não aponta para o estorno online', () => {
  assert.equal(cobrancaDom.temEstornoOnline([pgDev('ifood', false)]), false)
  assert.equal(cobrancaDom.temEstornoOnline([pgDev(' iFood ', false), pgDev('dinheiro', true)]), false)
})
caso('devoluções: pagamento online do Mercado Pago aponta para o estorno online', () => {
  assert.equal(cobrancaDom.temEstornoOnline([pgDev('pix', false)]), true)
  assert.equal(cobrancaDom.temEstornoOnline([pgDev('ifood', false), pgDev('pix', false)]), true)
})
caso('devoluções: só manual não aponta para o estorno online', () => assert.equal(cobrancaDom.temEstornoOnline([pgDev('dinheiro', true)]), false))
caso('devoluções: sem dados, nada', () => assert.equal(cobrancaDom.temEstornoOnline(undefined), false))
caso('devoluções: a ficha usa a regra e não o "não manual" cru', () => {
  const bloco = ler('features/ficha-cliente/BlocoDevolucoes.jsx')
  assert.match(bloco, /temEstornoOnline\(dados\?\.pagamentos\)/)
  assert.doesNotMatch(bloco, /some\(\(p\) => !p\.manual\)/)
})
caso('acerto: cancelado pago só no iFood não tem acerto a conferir na loja', () => assert.equal(cobrancaDom.temAcertoNaLoja([pgDev('ifood', false)]), false))
caso('acerto: o que a loja recebeu segue pedindo conferência, mesmo com iFood junto', () => assert.equal(cobrancaDom.temAcertoNaLoja([pgDev('ifood', false), pgDev('dinheiro', true)]), true))
// iFood 60 no dia 17 e 40 em dinheiro no dia 18, cancelado: a loja só devolve os 40, e no dia que entrou.
const cancelamentoIfoodEmDois = { aDevolver: 40, pagamentos: [
  { pagoEm: '2026-12-17T12:00:00-03:00', valor: 60, devolvido: 0, metodo: 'ifood' },
  { pagoEm: '2026-12-18T12:00:00-03:00', valor: 40, devolvido: 0, metodo: 'dinheiro' },
] }
caso('a devolver do dia: o pagamento do iFood do dia não entra na devolução da loja', () => {
  assert.equal(caixa.aDevolverDoDia(cancelamentoIfoodEmDois, '2026-12-17'), 0)
  assert.equal(caixa.aDevolverDoDia(cancelamentoIfoodEmDois, '2026-12-18'), 40)
})
caso('acerto: recebimento zerado ou sem dados não pede conferência', () => {
  assert.equal(cobrancaDom.temAcertoNaLoja([{ ...pgDev('dinheiro', true), valor: 0 }]), false)
  assert.equal(cobrancaDom.temAcertoNaLoja(undefined), false)
})
caso('acerto: a ficha usa a regra', () => assert.match(ler('features/ficha-cliente/BlocoDevolucoes.jsx'), /conferirAcerto = cancelado && temAcertoNaLoja\(dados\?\.pagamentos\)/))


// Render real (#3862): componentes montados com dados, sem regex no JSX.
const { ModalFecharCaixa } = await import('../src/features/gestao/caixa/ModalFecharCaixa.jsx')
const { ResumoDoDia } = await import('../src/features/gestao/caixa/AbaCaixaApi.jsx')
const { LinhaRecebido } = await import('../src/features/ficha-cliente/BlocoDevolucoes.jsx')
const marcacao = (el) => renderToStaticMarkup(el).replaceAll(/<!-- -->/g, '')
const textoDe = (html) => html.replaceAll(/<[^>]+>/g, ' ').replaceAll(/\s+/g, ' ')
const modalCom = (extra) => marcacao(h(ModalFecharCaixa, { resumo: { ...diaBase, ...extra }, gaveta: caixa.gavetaDoDia({ ...diaBase, ...extra }), aoFechar() {}, aoConfirmar() {} }))
const resumoCom = (extra) => { const dia = { ...diaBase, ...extra }; return marcacao(h(ResumoDoDia, { dia, gaveta: caixa.gavetaDoDia(dia) })) }
caso('render do modal: com pagoNoIfood > 0 mostra "Pago no iFood" e o valor, fora da grade, em "Ver a conta"', () => {
  const html = modalCom({ pagoNoIfood: 42.5 })
  assert.match(textoDe(html), /Pago no iFood \(fora do caixa\) R\$\s?42,50/)
  assert.ok(!/receber do iFood/i.test(html))
  // #4133 (K7): o campo contado vem primeiro; o que foi pago no iFood fica recolhido em "Ver a conta".
  const em = (trecho) => html.indexOf(trecho)
  assert.ok(em('Quanto você contou') < em('<summary>Ver a conta') && em('<summary>Ver a conta') < em('resumoPagoNoIfoodModal') && em('resumoPagoNoIfoodModal') < em('</details>'))
  assert.match(html, /<\/dl><dl class="[^"]*resumoPagoNoIfoodModal/, 'fora da grade')
})
caso('render do modal: com pagoNoIfood 0 ou ausente a linha some', () => {
  assert.ok(!/iFood/.test(modalCom({ pagoNoIfood: 0 })))
  assert.ok(!/iFood/.test(modalCom({})))
})
caso('render do resumo: com pagoNoIfood > 0 mostra a linha e a nota do bruto e das taxas', () => {
  const texto = textoDe(resumoCom({ pagoNoIfood: 42.5 }))
  assert.match(texto, /Pago no iFood \(fora do caixa\) R\$\s?42,50/)
  assert.match(texto, /O que foi pago no iFood não está no total do caixa: o iFood repassa depois, já descontadas as taxas\./)
  assert.ok(!/receber do iFood/i.test(texto))
})
caso('render do resumo: com pagoNoIfood 0 não há linha nem nota do iFood', () => assert.ok(!/iFood/.test(textoDe(resumoCom({ pagoNoIfood: 0 })))))

// Nome do meio (#3862): a ficha e o resumo das entregas escreviam "cobrança" para o iFood.
caso('nomeDoMeio("ifood") é "iFood"', () => assert.equal(cobrancaDom.nomeDoMeio('ifood'), 'iFood'))

// Conferir acerto (#3862): o que foi pago no iFood volta pelo iFood, não sai da gaveta.
const linhaRecebido = (pagamentos, totalDevolvido = 0, comOnline = false) => textoDe(marcacao(h(LinhaRecebido, { pagamentos, totalDevolvido, comOnline })))
caso('recebido: só iFood diz que a devolução, se houver, é do iFood e que não sai da gaveta, sem "manual R$ 0,00"', () => {
  const t = linhaRecebido([pgDev('ifood', false)])
  assert.match(t, /Pago no iFood: R\$\s?20,00\./)
  assert.match(t, /Se houver devolução, quem faz é o iFood; não sai da gaveta\./)
  assert.ok(!/Devolução manual/.test(t))
})
caso('recebido: pedido misto separa o do iFood do que a loja devolve', () => {
  const t = linhaRecebido([pgDev('ifood', false), pgDev('dinheiro', true)])
  assert.match(t, /Recebido: R\$\s?40,00 \(R\$\s?20,00 pagos no iFood, cuja devolução é do iFood, e R\$\s?20,00 na loja\)\./)
  assert.match(t, /Devolução manual confirmada: R\$\s?0,00\./)
})
caso('recebido: estorno online sem devolução manual não escreve "manual R$ 0,00"', () => assert.ok(!/Devolução manual/.test(linhaRecebido([pgDev('pix', false)], 0, true))))
caso('recebido: sem iFood o texto não muda', () => assert.equal(linhaRecebido([pgDev('dinheiro', true)], 5).trim(), 'Recebido: R$ 20,00. Devolução manual confirmada: R$ 5,00.'))

console.log(`\n${ok} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
