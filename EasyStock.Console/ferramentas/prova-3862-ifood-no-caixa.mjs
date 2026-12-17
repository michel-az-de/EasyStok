// Prova da F1.6 (#3862): o que o iFood vai repassar aparece no caixa, mas nunca entra na gaveta.
// Roda com: node ferramentas/prova-3862-ifood-no-caixa.mjs
import { registerHooks } from 'node:module'
import { readFileSync } from 'node:fs'
import assert from 'node:assert/strict'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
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

caso('API: aReceberIfood chega ao dia', () => assert.equal(caixaDiaDaApi({ ...diaBase, aReceberIfood: 42.5 }).aReceberIfood, 42.5))
caso('API antiga sem o campo vira 0', () => assert.equal(caixaDiaDaApi(diaBase).aReceberIfood, 0))
caso('o método ifood se chama "iFood"', () => assert.equal(caixa.nomeDoMetodoCaixa('ifood'), 'iFood'))
caso('ifood não é método de lançamento manual', () => assert.ok(!caixa.METODOS_CAIXA.includes('ifood')))
caso('ifood nunca entra na gaveta nem em Pix e cartão', () => {
  const sem = caixa.gavetaDoDia(diaBase)
  const com = caixa.gavetaDoDia({ ...diaBase, linhasExtras: [...diaBase.linhasExtras, { valor: 80, meio: 'ifood' }], movimentos: [{ tipo: 'entrada', valor: 30, meio: 'ifood' }] })
  assert.deepEqual(com, sem)
})
caso('linhasAReceber: só aparece quando maior que zero', () => {
  assert.deepEqual(caixa.linhasAReceber({ aReceberIfood: 0 }), [])
  assert.deepEqual(caixa.linhasAReceber({}), [])
  assert.deepEqual(caixa.linhasAReceber({ aReceberIfood: 42.5 }), [{ rotulo: caixa.ROTULO_A_RECEBER_DO_IFOOD, valor: 42.5 }])
})
caso('o resumo do dia expõe a linha fora das duas contas (que seguem fechando no total)', () => {
  const dia = { ...diaBase, aReceberIfood: 42.5 }
  const { lugar, origem, aReceber } = caixa.resumoEmDuasContas(dia, caixa.gavetaDoDia(dia))
  assert.deepEqual(aReceber, [{ rotulo: caixa.ROTULO_A_RECEBER_DO_IFOOD, valor: 42.5 }])
  assert.ok(!lugar.some((l) => /iFood/.test(l.rotulo)) && !origem.some((l) => /iFood/.test(l.rotulo)))
})
caso('o rótulo diz que o iFood está fora do caixa', () => assert.match(caixa.ROTULO_A_RECEBER_DO_IFOOD, /fora do caixa/))
caso('o modal de fechar renderiza as linhas de linhasAReceber', () => assert.match(ler('features/gestao/caixa/ModalFecharCaixa.jsx'), /linhasAReceber\(resumo\)\.map\(/))
caso('o resumo do dia renderiza cada linha de aReceber', () => assert.match(ler('features/gestao/caixa/AbaCaixaApi.jsx'), /aReceber\.map\(\(l\) => <div key=\{l\.rotulo\} className=\{css\.resumoAReceber\}>/))
caso('a linha do iFood ocupa a linha inteira como o total, com o valor menor e secundário', () => {
  const css = ler('features/gestao/caixa/abaCaixa.module.css')
  const regra = css.match(/\.resumoAReceber\s*\{([^}]*)\}/)?.[1] ?? ''
  assert.match(regra, /grid-column:\s*1 \/ -1/)
  assert.match(regra, /justify-content:\s*space-between/)
  const dd = css.match(/\.resumoAReceber dd\s*\{([^}]*)\}/)?.[1] ?? ''
  assert.match(dd, /font-size:\s*var\(--t-corpo\)/)
  assert.match(dd, /color:\s*var\(--tinta-2\)/)
})

// Modal de fechar o caixa (#3862): o iFood sai da grade de 3 colunas e os rótulos da grade quebram linha.
const modal = ler('features/gestao/caixa/ModalFecharCaixa.jsx')
const cssCaixa = ler('features/gestao/caixa/abaCaixa.module.css')
const regraCss = (seletor) => cssCaixa.match(new RegExp(`${seletor.replace(/[.]/g, '\\.')}\\s*\\{([^}]*)\\}`))?.[1] ?? ''
caso('modal: a linha do iFood fica fora da grade, depois do </dl> e antes do campo contado', () => {
  const fimGrade = modal.indexOf('</dl>')
  const iFood = modal.indexOf('linhasAReceber(resumo).map(')
  assert.ok(fimGrade > 0 && iFood > fimGrade, 'linhasAReceber ainda está dentro da grade')
  assert.ok(iFood < modal.indexOf('<CampoReais'), 'a linha do iFood precisa vir antes do campo contado')
  assert.match(modal, /className=\{css\.resumoAReceberModal\}/)
})
caso('modal: a linha do iFood é rótulo à esquerda e valor à direita, secundário', () => {
  assert.match(regraCss('.resumoAReceberModal div'), /justify-content:\s*space-between/)
  const dd = regraCss('.resumoAReceberModal dd')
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

console.log(`\n${ok} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
