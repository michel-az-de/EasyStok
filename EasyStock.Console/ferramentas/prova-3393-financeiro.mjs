// Prova da #3393: padrão visual do Financeiro (crítica impeccable r3, 27/11). Domínio puro e regras de JSX e CSS;
// o desenho e o clique ficam em prova-financeiro-navegador.mjs.
//
// Roda com: node ferramentas/prova-3393-financeiro.mjs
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
const regra = (texto, seletor) => {
  const inicio = texto.indexOf(`${seletor} {`)
  assert.notEqual(inicio, -1, `regra ${seletor} não encontrada`)
  return texto.slice(inicio, texto.indexOf('}', inicio))
}
let ok = 0
const falhas = []
const caso = (nome, fn) => {
  try { fn(); ok++; console.log(`ok  ${nome}`) } catch (erro) { falhas.push(nome); console.log(`FALHA  ${nome}\n      ${String(erro.message).split('\n')[0]}`) }
}

const modulos = await import('../src/dominio/modulos.js')
const financeiro = await import('../src/dominio/financeiro.js')
const painel = ler('features/gestao/financeiro/PainelFinanceiro.jsx')
const estilo = ler('features/gestao/financeiro/financeiro.module.css')
const menu = ler('features/hall/MenuDosModulos.jsx')
const caixaJsx = ler('features/gestao/caixa/AbaCaixaApi.jsx')
const caixaCss = ler('features/gestao/caixa/abaCaixa.module.css')
const moduloFinanceiro = modulos.MODULOS.find((m) => m.id === 'financeiro')

caso('#3393 menu: Categorias, Centros de custo e Fechamentos formam o grupo Ajustes, com id e aba de antes', () => {
  const doGrupo = moduloFinanceiro.telas.filter((t) => t.grupo === 'ajustes').map((t) => `${t.id}:${t.aba}`)
  assert.deepEqual(doGrupo, ['categorias:financeiro-categorias', 'centros-custo:financeiro-centros', 'fechamentos-legados:fechamentos-legados'])
})

caso('#3393 menu: secoesDoMenu põe o grupo depois das telas soltas e some quando fica vazio', () => {
  const telas = moduloFinanceiro.telas
  const todas = modulos.secoesDoMenu(telas)
  assert.deepEqual(todas.map((s) => s.rotulo), [null, 'Ajustes'])
  assert.deepEqual(todas[1].telas.map((t) => t.id), ['categorias', 'centros-custo', 'fechamentos-legados'])
  assert.equal(todas.flatMap((s) => s.telas).length, telas.length, 'nenhuma tela some nem repete')
  const soCaixa = modulos.secoesDoMenu(telas.filter((t) => t.id === 'caixa'))
  assert.deepEqual(soCaixa.map((s) => s.rotulo), [null], 'o Operador que só vê o Caixa não vê um Ajustes vazio')
})

caso('#3393 menu: o título do grupo não é link (as provas contam os links do menu)', () => {
  assert.match(menu, /secoesDoMenu\(/)
  assert.match(menu, /<p key=\{`grupo-\$\{secao\.rotulo\}`\} className=\{css\.grupoMenu\}>\{secao\.rotulo\}<\/p>/)
})

caso('#3393 visão geral: saldo previsto de 30 dias = a receber − a pagar, em centavos, com as vencidas (r5)', () => {
  assert.equal(financeiro.saldoPrevisto30d({ totalAVencer30dReceber: 2620, totalVencidoReceber: 0, totalAVencer30dPagar: 3607.5, totalVencidoPagar: 799.35 }), -1786.85)
  assert.equal(financeiro.aPagarAte30d({ totalAVencer30dPagar: 0.1, totalVencidoPagar: 0.2 }), 0.3)
  assert.equal(financeiro.saldoPrevisto30d({ totalAVencer30dReceber: 100.1, totalAVencer30dPagar: 40.2 }), 59.9)
  assert.equal(financeiro.saldoPrevisto30d({ totalAVencer30dReceber: 0, totalAVencer30dPagar: 70 }), -70)
  assert.equal(financeiro.saldoPrevisto30d({}), 0)
})

caso('#3393 barras: escala relativa ao maior valor, sem dividir por zero', () => {
  assert.deepEqual(financeiro.escalaDasBarras([200, 50]), [100, 25])
  assert.deepEqual(financeiro.escalaDasBarras([0, 0]), [0, 0])
  assert.deepEqual(financeiro.escalaDasBarras([3, 1]).map(Math.round), [100, 33])
})

caso('#3393 contas: falta da lista soma só o que ainda falta (sem cancelada nem rascunho)', () => {
  const contas = [{ status: 'Aberta', pendente: 30.1 }, { status: 'ParcialmentePaga', pendente: 9.9 }, { status: 'Cancelada', pendente: 50 }, { status: 'Rascunho', pendente: 70 }, { status: 'Paga', pendente: 0 }]
  assert.equal(financeiro.faltaDaLista(contas), 40)
})

caso('#3393 contas: conta parcelada mostra a parcela do prazo e o total no apoio; a soma é a da Visão geral', () => {
  const parcela = (numero, dia, saldo) => ({ numero, saldo, valor: saldo, status: 'Aberta', dataVencimento: `${dia}T15:00:00Z` })
  const conta = { status: 'Aberta', pendente: 380, parcelas: [parcela(1, '2026-11-26', 95), parcela(2, '2026-12-26', 95), parcela(3, '2027-01-26', 190)] }
  const linha = (chip) => { const { rotulo, valor, faltaNoTotal } = financeiro.linhaDaConta(conta, chip, 'pagar', '2026-12-26'); return [rotulo, valor, faltaNoTotal] }
  assert.deepEqual(linha('abertas'), ['Parcela 1 de 3', 95, 380])
  assert.deepEqual(linha('hoje'), ['Parcela 2 de 3', 95, 380])
  assert.equal(financeiro.somaDoPrazo([conta], 'vencidas', '2026-12-26'), 95)
  assert.equal(financeiro.linhaDaConta({ ...conta, parcelas: [parcela(1, '2026-12-26', 380)] }, 'abertas', 'pagar', '2026-12-26').faltaNoTotal, null)
  // A linha paga a parcela do chip; o painel lateral paga a mais antiga em aberto.
  assert.equal(financeiro.linhaDaConta(conta, 'hoje', 'pagar', '2026-12-26').parcela.numero, 2)
  assert.equal(financeiro.proximaParcela(conta).numero, 1)
  const duasVencidas = { ...conta, parcelas: [parcela(1, '2026-10-26', 95), parcela(2, '2026-11-26', 95), parcela(3, '2027-01-26', 190)] }
  const vencidas = financeiro.linhaDaConta(duasVencidas, 'vencidas', 'pagar', '2026-12-26')
  assert.deepEqual([vencidas.rotulo, vencidas.valor, vencidas.parcela.numero], ['2 de 3 parcelas', 190, 1])
  // A lista segue a data que a linha mostra: com o chip, a da parcela do prazo; sem ele, a mais antiga em aberto.
  const atrasadaEDia30 = { ...conta, id: 'a', parcelas: [parcela(1, '2026-11-26', 95), parcela(2, '2026-12-30', 95)] }
  const dia28 = { ...conta, id: 'b', parcelas: [parcela(1, '2026-12-28', 95), parcela(2, '2027-01-28', 95)] }
  const ordem = (chip) => financeiro.ordenarPorVencimento([atrasadaEDia30, dia28], chip, '2026-12-26').map((c) => c.id).join()
  assert.equal(ordem('semana'), 'b,a', 'na semana, 28/12 vem antes de 30/12')
  assert.equal(ordem('abertas'), 'a,b', 'em abertas, a atrasada vem antes')
  assert.match(painel, /ordenarPorVencimento\(lista, chip\)/, 'a tela ordena com o chip escolhido')
  assert.match(painel, /<small>Resultado do dia<\/small>/, 'no Extrato, o valor do dia diz na tela o que é')
})

caso('#3393 revisão do polimento: vencido diz o alcance, explicação segue o recorte, um botão cheio e leitura de tela', () => {
  assert.match(painel, /rotulo=\{`Já vencido \$\{onde\}`\}/, 'F1: a soma é só das contas da página')
  assert.match(painel, /situacao === 'Vencida' \? !atrasada\(conta, parcela\)/, 'F2: a pílula Vencida fica quando a linha é de outra parcela')
  assert.match(painel, /semRecorte \? 'Pago e Recebido somam contas, pedidos/, 'F3: com filtro a explicação não promete pedidos e Caixa')
  assert.doesNotMatch(painel, /role="group"/, 'F4: div dentro de dl não leva role')
  assert.doesNotMatch(painel, /variante="primario"[^>]*>Cadastrar a primeira conta/, 'F7: o vazio não repete o primário do topo')
  assert.doesNotMatch(painel, /ref=\{chip ===/, 'os chips quebram linha, não há o que rolar')
  assert.doesNotMatch(caixaCss, /:empty[^}]*(display: none|visibility: hidden)/, 'F5: a região aria-live fica na árvore')
  assert.match(regra(caixaCss, '.abertura > .corpoDiferenca:empty'), /position: absolute/, 'F5: sem ocupar espaço')
  const css = ler('features/gestao/financeiro/financeiro.module.css')
  assert.match(css, /dd > small\.pedidosAReceber \{/, 'F6: a cor vence a de .numero small')
  assert.doesNotMatch(regra(css, '.selecionar small > span'), /nowrap/, 'F6: nome comprido quebra')
  assert.match(ler('features/gestao/caixa/AbaCaixaApi.jsx'), /variante=\{aConfirmar \? 'secundario' : 'primario'\} data-principal icone="mais"/, 'F7: confirmando a abertura, um botão cheio só')
})

caso('#3393 extrato: o nome vem primeiro e a parcela só quando há mais de uma; o resto aparece como veio', () => {
  assert.deepEqual(financeiro.descricaoDoMovimento('Pag. parcela 2/4 — Seguro'), { nome: 'Seguro', parcela: 'parcela 2 de 4' })
  assert.deepEqual(financeiro.descricaoDoMovimento('Recb. parcela 1/1 — Fulano'), { nome: 'Fulano', parcela: null })
  for (const texto of ['Pagamento do pedido nº 005', 'Ajuste: Pag. parcela 1/2 — x', 'Pag. parcela 1/2 - x']) assert.deepEqual(financeiro.descricaoDoMovimento(texto), { nome: texto, parcela: null })
})

caso('#3393 visão geral: herói do saldo só com os dois lados e diz o que fica de fora', () => {
  assert.match(painel, /verPagar && verReceber && <SaldoPrevisto/)
  assert.match(painel, /Não conta o dinheiro que já está no caixa nem os pedidos a receber/)
  // Polimento: a parte vencida passou para o bloco de cada lado, em vermelho.
  assert.match(painel, /<li className=\{vencido > 0 \? css\.valorSaida : undefined\}><span>Vencidas<\/span><b>\{moeda\(vencido\)\}<\/b><\/li>/, 'o topo mostra a parte vencida (r6)')
  assert.match(painel, /vencido=\{resumo\.totalVencidoPagar \?\? 0\}/)
  assert.match(painel, /vencido=\{resumo\.totalVencidoReceber \?\? 0\}/)
  assert.match(painel, /<Indicador nome="Resultado" valor=\{total\('receber'\) - total\('pagar'\)\} sinal \/>/, 'resultado do extrato com sinal (r6)')
  assert.match(painel, /<span>A receber menos a pagar · vencidas e próximos 30 dias<\/span>/, 'o número não é saldo: o nome diz o que ele é (r4)')
  assert.match(painel, /className=\{css\.barrasSaldo\}/)
})

caso('#3393 visão geral: Vencidas só aparece quando há algo vencido', () => {
  assert.match(painel, /\{vencido > 0 && <a className=\{`\$\{css\.cartaoVencidas\} \$\{css\.temVencida\}`\}/)
})

caso('#3393 visão geral: atalhos só no celular (o menu lateral já mostra as telas)', () => {
  assert.match(estilo, /@media \(min-width: 760px\) \{ \.atalhos \{ display: none; \} \}/)
})

caso('#3393 extrato: sinal explícito e entrada em verde, não só cor', () => {
  assert.match(estilo, /\.indicadoresTres \{ grid-template-columns: repeat\(3, minmax\(0, 1fr\)\); gap: var\(--e-2\); \}/, 'no celular os 3 totais ficam numa faixa e a lista sobe (r4)')
  assert.match(painel, /item\.lado === 'pagar' \? '−' : '\+'/)
  assert.match(regra(estilo, '.valorEntrada'), /color: var\(--sucesso\)/)
  assert.match(regra(estilo, '.estornado'), /text-decoration: line-through/, 'estornado riscado, não confundido com zero')
})

caso('#3393 contas: Pagar da linha não é primário e a lista mostra a falta somada', () => {
  assert.doesNotMatch(painel, /podeRegistrarNaConta\(conta, podeGerenciar\) && <Botao variante="primario"/)
  assert.match(painel, /const faltaNaLista = faltaDaLista\(consulta\.dados\?\.itens \?\? \[\]\)/)
  // Polimento: a soma saiu do rodapé para o topo da lista.
  assert.match(painel, /faltaNaLista > 0 && <Numero rotulo=\{`Falta \$\{lado\} \$\{onde\}`\} valor=\{moeda\(faltaNaLista\)\}/)
  assert.match(painel, /className=\{`\$\{css\.vence\} /)
})

caso('#3393 relatórios: gráfico Recebido x Pago com texto equivalente', () => {
  assert.match(painel, /<figure className=\{css\.grafico\}/)
  assert.match(painel, /<figcaption/)
  assert.match(regra(estilo, '.barraRecebido'), /background: var\(--sucesso\)/)
  assert.match(regra(estilo, '.parBarras > .barraPago, .legendaGrafico .barraPago'), /repeating-linear-gradient/, 'Pago se distingue por forma, não só por cor')
})

caso('#3393 números: indicador e valor com algarismos tabulares; zero esmaecido', () => {
  assert.match(regra(estilo, '.indicador > strong'), /font-variant-numeric: tabular-nums/)
  assert.match(estilo, /^\.valor \{[^}]*font-variant-numeric: tabular-nums/m)
  assert.match(regra(estilo, '.zero'), /color: var\(--tinta-3\)/)
})

caso('#3393 caixa: sem zebra, divisor de 1px e zero esmaecido nos 7 dias', () => {
  assert.doesNotMatch(caixaCss, /\.fluxo tbody tr:nth-child\(even\) \{ background/)
  assert.match(caixaCss, /\.fluxo tbody tr \+ tr > \* \{ border-top: var\(--b-1\) solid var\(--linha\); \}/)
  assert.match(regra(caixaCss, '.zero'), /color: var\(--tinta-3\)/)
  assert.match(caixaJsx, /className=\{valorDoFluxo\(l\.entrou\)\}/)
})

console.log(`\n${ok} ok, ${falhas.length} falha(s)`)
if (falhas.length) process.exit(1)
