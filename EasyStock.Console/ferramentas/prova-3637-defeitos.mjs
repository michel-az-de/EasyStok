/* eslint-disable no-console */
// Prova da #3637: as regras por trás dos defeitos pequenos do Console. Tela, foco e pedidos à API ficam em
// prova-3637-defeitos-navegador.mjs.
//
//   node --import ./ferramentas/ambienteDoVite.mjs ferramentas/prova-3637-defeitos.mjs
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'

registerHooks({ resolve(spec, contexto, proximo) {
  if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) { try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ } }
  return proximo(spec, contexto)
} })
const src = (caminho) => import(`../src/${caminho}.js`)

let falhas = 0
async function caso(nome, corpo) {
  try { await corpo(); console.log(`ok     ${nome}`) } catch (erro) { falhas++; console.log(`FALHA  ${nome}\n         ${erro.message.split('\n').slice(0, 8).join('\n         ')}`) }
}

await caso('menu: Banco de imagens só para quem edita o cardápio', async () => {
  const { moduloPorId, telasDoMenu } = await src('dominio/modulos')
  const tem = (opcoes) => telasDoMenu(moduloPorId('cardapio'), opcoes).some((tela) => tela.id === 'imagens')
  assert.equal(tem({ fonteApi: true, acoes: { editarCardapio: true } }), true, 'quem edita o cardápio vê')
  assert.equal(tem({ fonteApi: true, acoes: { editarCardapio: false } }), false, 'quem não edita não vê')
  assert.equal(tem({ fonteApi: true, acoes: {} }), false, 'permissão que o servidor não mandou não abre a tela')
})

await caso('receita: o rendimento alto demais tem frase própria', async () => {
  const { erroDaReceita } = await src('aplicacao/receitas')
  const frase = (rendimento) => erroDaReceita({ rendimento, unidadeRendimento: 'Un', linhas: [] })
  for (const alto of ['1000001', '1000000,5', '1.000.000,5', '2.000.000', '12345678']) assert.match(frase(alto) ?? '', /passa de 1\.000\.000/, alto)
  assert.match(frase('1.000.000') ?? '', /sem ponto de milhar/, 'um milhão com pontos não é lido, e a frase diz como escrever')
  for (const vazio of ['', '0', '-3', 'abc', null, undefined]) assert.match(frase(vazio) ?? '', /maior que zero/, String(vazio))
  for (const bom of ['4', '1,5', '1000000']) assert.equal(frase(bom), null, bom)
})

await caso('estoque do dia: o que é uma contagem absurda', async () => {
  const { contagemForaDoComum } = await src('aplicacao/estoqueDoDia')
  const guardado = (fisico, saldo = fisico) => ({ fisico, saldo })
  const tabela = [
    [guardado(3), '30', true], [guardado(5), '20', true], [guardado(40), '350', true], [guardado(0), '12', true], [null, '12', true],
    [guardado(3), '4', false], [guardado(0), '8', false], [null, '8', false], [guardado(40), '60', false], [guardado(3), '0', false], [guardado(3), '', false],
    [guardado(12, 0), '12', false],
  ]
  for (const [alvo, contagem, absurda] of tabela) assert.equal(contagemForaDoComum(alvo, contagem), absurda, `guardado ${alvo?.fisico ?? 'nada'}, contagem ${contagem || 'vazia'}`)
})

await caso('extrato: suprimento e sangria saem marcados, o resto não', async () => {
  const { extratoFinanceiro } = await src('dominio/financeiro')
  const em = '2026-12-28T15:00:00Z'
  const movimento = (id, tipo, categoria) => ({ id, tipo, categoria, valor: 100, dataMovimento: em })
  const linhas = extratoFinanceiro([], [
    movimento('a', 'entrada', 'Suprimento'), movimento('b', 'saida', ' SANGRIA '), movimento('c', 'saida', 'Gás'), movimento('d', 'entrada', null),
  ], '2026-12-28', '2026-12-28', [{ hora: em, tipo: 'venda', valor: 30, metodo: 'dinheiro', origem: 'Venda' }])
  const marca = (id) => linhas.find((linha) => linha.id === id).trocaDeGaveta === true
  assert.deepEqual(['a', 'b', 'c', 'd'].map(marca), [true, true, false, false])
  assert.equal(linhas.length, 5, 'a linha marcada continua na lista')
  assert.equal(linhas.filter((linha) => linha.trocaDeGaveta === true).length, 2, 'a venda não sai marcada')
})

await caso('porções: a única vira a primeira linha e volta quando sobra só ela', async () => {
  const { comPorcaoNova, soAUnica } = await src('dominio/porcoes')
  const resumo = (linhas) => linhas.map((l) => [l.rotulo, l.preco, l.padrao, l.id])
  const duas = comPorcaoNova([], { porcao: '800 g', centavos: 6400 })
  assert.deepEqual(resumo(duas), [['800 g', '64,00', true, null], ['', '', false, null]])
  assert.deepEqual(resumo(comPorcaoNova([], { porcao: ' ', centavos: 0 })), [['', '', false, null]], 'sem nome nem preço não há porção para manter')
  assert.deepEqual(resumo(comPorcaoNova([])), [['', '', false, null]], 'quem não passa a porção única segue como antes')
  assert.deepEqual(resumo(comPorcaoNova([], { porcao: '', centavos: 6400 })), [['', '64,00', true, null], ['', '', false, null]], 'só com preço, o preço fica')
  const comprido = 'x'.repeat(70)
  assert.equal(comPorcaoNova([], { porcao: comprido, centavos: 100 })[0].rotulo, comprido, 'nome comprido não é cortado: o campo avisa')
  const tres = comPorcaoNova(duas, { porcao: 'outro', centavos: 1 })
  assert.equal(tres.length, 3, 'com porções na lista, entra só a nova')
  assert.equal(new Set(tres.map((l) => l.chave)).size, 3, 'cada linha com a sua chave')

  const [unica, nova] = duas
  assert.equal(soAUnica([unica]), unica)
  assert.equal(soAUnica([nova]), null, 'a linha nova sozinha não vira tamanho único')
  assert.equal(soAUnica(duas), null, 'com duas, nada volta')
  for (const dado of [{ peso: '800 g' }, { embalagemId: 'e1' }, { disponivel: false }]) assert.equal(soAUnica([{ ...unica, ...dado }]), null, `não perde ${Object.keys(dado)[0]}`)
  assert.equal(soAUnica([{ ...unica, chave: 'v1', id: 'v1' }]), null, 'porção já gravada nunca some sozinha')
})

await caso('cozinha: o dia lembrado é da pessoa e da empresa', async () => {
  const { guardarAmanhaDesde, lerAmanhaDesde } = await src('aplicacao/diaDaCozinha')
  const dados = new Map()
  const trocar = (valor) => Object.defineProperty(globalThis, 'sessionStorage', { value: valor, configurable: true })
  const entrar = (empresa, usuario) => dados.set('easystok.sessao', JSON.stringify({ empresa: { id: empresa }, usuario: { id: usuario }, expiraEm: Date.now() + 60000 }))
  trocar({ getItem: (k) => dados.get(k) ?? null, setItem: (k, v) => dados.set(k, v), removeItem: (k) => dados.delete(k) })
  entrar('empresa-1', 'pessoa-1')
  assert.equal(lerAmanhaDesde(), null, 'começa sem dia guardado')
  guardarAmanhaDesde('2026-12-28')
  assert.equal(lerAmanhaDesde(), '2026-12-28')
  entrar('empresa-1', 'pessoa-2')
  assert.equal(lerAmanhaDesde(), null, 'outra pessoa no mesmo aparelho começa em Hoje')
  entrar('empresa-2', 'pessoa-1')
  assert.equal(lerAmanhaDesde(), null, 'outra empresa também')
  entrar('empresa-1', 'pessoa-1')
  guardarAmanhaDesde(null)
  assert.equal(lerAmanhaDesde(), null, 'Hoje apaga o que estava guardado')
  assert.deepEqual([...dados.keys()], ['easystok.sessao'], 'e não deixa resto no aparelho')
  const quebrado = () => { throw new Error('armazenamento bloqueado') }
  trocar({ getItem: quebrado, setItem: quebrado, removeItem: quebrado })
  guardarAmanhaDesde('2026-12-28')
  assert.equal(lerAmanhaDesde(), null, 'sem armazenamento a tela segue, só não lembra')
})

if (falhas) { console.log(`\n${falhas} falha(s).`); process.exitCode = 1 } else console.log('\n#3637: regras aprovadas.')
