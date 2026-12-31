// Regressões de cálculo e de revisão explícita das sugestões públicas.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'
import { readFileSync } from 'node:fs'
registerHooks({
  resolve(s, c, proximo) {
    if (s.startsWith('.') && !/\.[a-z]+$/i.test(s)) { try { return proximo(s + '.js', c) } catch { /* resolução original */ } }
    return proximo(s, c)
  },
  load(url, c, proximo) {
    if (url.endsWith('/infra/fonteDados.js')) return { format: 'module', shortCircuit: true, source: "export const FONTE_API=true; export const API_BASE=''" }
    if (url.endsWith('.json')) return { format: 'module', shortCircuit: true, source: 'export default ' + readFileSync(new URL(url), 'utf8') }
    return proximo(url, c)
  },
})
const { avisoDoNumero, numeroDaReceita, quantidadeDaReceita, custoDoRascunho, rascunhoDaSugestao } = await import('../src/aplicacao/calculosReceita.js')
const { erroDaReceita } = await import('../src/aplicacao/receitas.js')
const { detalheDaReceitaDaApi } = await import('../src/infra/api/producaoApi.js')
const { copiaDaReceita } = await import('../src/dominio/decisaoDaReceita.js')
const { moeda } = await import('../src/dominio/formato.js')
let passou = 0
const conferir = (nome, fn) => { fn(); passou++; process.stdout.write(`ok ${nome}\n`) }
const insumos = [{ id: 'farinha', nome: 'Farinha de trigo', unidade: 'G', custo: 0.02 }, { id: 'leite', nome: 'Leite', unidade: 'L', custo: 4 }]
const linha = (insumoId, quantidade, unidade) => ({ insumoId, quantidade, unidade })
const calcular = (linhas, rendimento = '2', unidadeRendimento = 'Un', cadastro = insumos) => custoDoRascunho({ linhas, rendimento, unidadeRendimento }, cadastro)
conferir('decimal pt-BR, dot e quantidade pequena preservados', () => {
  assert.equal(numeroDaReceita('1,25'), 1.25); assert.equal(numeroDaReceita('.5'), 0.5); assert.equal(numeroDaReceita('0.0001'), 0.0001)
  for (const v of ['', '-1', 'Infinity', '1e3', '1.000.000', '1000001']) assert.ok(Number.isNaN(numeroDaReceita(v)))
  assert.equal(quantidadeDaReceita(0.0001), '0,0001'); assert.equal(quantidadeDaReceita(0.00000001), '0,00000001')
})
// #4129: "1.500" serve a mil e quinhentos e a um e meio. Só ponto depois de 1 a 3 dígitos e antes de três casas deixa a dúvida.
conferir('ponto de milhar não vira decimal calado, e o resto segue valendo', () => {
  for (const [texto, frase] of [
    ['1.000', 'É 1000 ou 1? Escreva sem o ponto.'], ['1.500', 'É 1500 ou 1,5? Escreva sem o ponto.'], [' 12.500 ', 'É 12500 ou 12,5? Escreva sem o ponto.'], ['01.500', 'É 1500 ou 1,5? Escreva sem o ponto.'],
    ['999.999', 'É 999999 ou 999,999? Escreva sem o ponto.'], ['1.000,5', 'Escreva sem ponto de milhar.'], ['1.000.000', 'Escreva sem ponto de milhar.'],
    ['1000001', 'O número passa de 1.000.000.'], ['2.000.000', 'O número passa de 1.000.000.'],
    // Tirar só o ponto de "1,500.00" daria 1,5: aqui o problema não é ponto de milhar.
    ...['1,500.00', '1..5', '1.50.', '1.000.00'].map((v) => [v, 'Use só vírgula, e apenas nos decimais.']),
  ]) { assert.ok(Number.isNaN(numeroDaReceita(texto)), texto); assert.equal(avisoDoNumero(texto), frase, texto) }
  for (const [texto, numero] of [
    ['0.125', 0.125], ['0.0001', 0.0001], ['.5', 0.5], ['.500', 0.5], ['1.25', 1.25], ['1.5', 1.5], ['1.0000', 1], ['1,5', 1.5], ['1,500', 1.5], ['1500', 1500], ['1250.500', 1250.5], ['1000000', 1000000],
  ]) { assert.equal(numeroDaReceita(texto), numero, texto); assert.equal(avisoDoNumero(texto), null, texto) }
  assert.equal(numeroDaReceita(1.125), 1.125, 'valor que já é número não tem dúvida')
  for (const v of [-1, Infinity, 1000001]) assert.ok(Number.isNaN(numeroDaReceita(v)), `${v} segue fora`)
  for (const v of ['', '0', '.', '-3', 'abc', '1.500 g', null, undefined]) assert.equal(avisoDoNumero(v), null, `${v}: a frase é a da tela, "maior que zero"`)
})
conferir('salvar com a dúvida diz qual campo e o que escrever', () => {
  const erro = (rendimento, quantidade) => erroDaReceita({ rendimento, unidadeRendimento: 'Kg', linhas: [linha('leite', '1', 'L'), linha('farinha', quantidade, 'Kg')] })
  assert.equal(erro('1.500', '1'), 'Confira o rendimento. É 1500 ou 1,5? Escreva sem o ponto.')
  assert.equal(erro('1,5', '1.000'), 'Confira a quantidade do insumo. É 1000 ou 1? Escreva sem o ponto.')
  assert.equal(erro('1,5', '1.000,5'), 'Confira a quantidade do insumo. Escreva sem ponto de milhar.')
  assert.equal(erro('', '1.000'), 'Confira a quantidade do insumo. É 1000 ou 1? Escreva sem o ponto.', 'a dúvida sai antes do que falta: é ao campo dela que o foco vai')
  assert.equal(erro('', '1'), 'Diga quanto a receita rende (maior que zero).')
  assert.equal(erro('1,5', '0'), 'Quantidade de cada insumo maior que zero.')
  assert.equal(erro('1,5', '1,125'), null)
})
conferir('número que o sistema escreve no campo sai com vírgula e volta igual', () => {
  const ida = rascunhoDaSugestao({ rendimento: 1.125, unidadeRendimento: 'Kg', linhas: [{ nome: 'Leite', quantidade: 12.375, unidade: 'L' }] }, insumos)
  assert.deepEqual([ida.rendimento, ida.linhas[0].quantidade], ['1,125', '12,375'])
  const copia = copiaDaReceita({ rendimento: 2.125, unidadeRendimento: 'Un', linhas: [{ insumoId: 'leite', quantidade: 2.25, unidade: 'L' }] }, 0.5)
  assert.deepEqual([copia.rendimento, copia.linhas[0].quantidade], ['2,125', '1,125'])
  for (const [texto, numero] of [[ida.rendimento, 1.125], [ida.linhas[0].quantidade, 12.375], [copia.rendimento, 2.125], [copia.linhas[0].quantidade, 1.125]]) assert.equal(numeroDaReceita(texto), numero, texto)
})
conferir('massa e volume usam referências cadastradas com conversão', () => {
  assert.deepEqual(calcular([linha('farinha', '0,5', 'Kg'), linha('leite', '250', 'Ml')]), { custos: [10, 1], total: 11, porRendimento: 5.5 })
})
conferir('custo parcial, dimensão incompatível e quantidade inválida não viram total', () => {
  for (const l of [linha('leite', '1', 'Kg'), linha('ausente', '1', 'G'), linha('farinha', 'Infinity', 'G')]) {
    const r = calcular([linha('farinha', '1', 'G'), l]); assert.equal(r.total, null); assert.equal(r.porRendimento, null)
  }
})
conferir('custo zero conhecido é válido, custo desconhecido permanece null', () => {
  assert.equal(calcular([linha('zero', '3', 'Un')], '2', 'Un', [{ id: 'zero', unidade: 'Un', custo: 0 }]).total, 0)
  assert.equal(calcular([linha('zero', '3', 'Un')], '2', 'Un', [{ id: 'zero', unidade: 'Un', custo: null }]).total, null)
})
conferir('rendimento sem unidade não inventa custo por porção', () => {
  assert.equal(calcular([linha('farinha', '500', 'G')], '2', '').porRendimento, null)
  assert.match(erroDaReceita({ rendimento: '2', unidadeRendimento: '', linhas: [linha('farinha', '500', 'G')] }), /unidade do rendimento/)
})
conferir('IA preserva lacunas e exige revisão antes de salvar', () => {
  const r = rascunhoDaSugestao({ rendimento: null, unidadeRendimento: null, linhas: [{ nome: 'Farinha de trigo', quantidade: null, unidade: null }, { nome: 'Não cadastrado', quantidade: 1, unidade: 'Un' }] }, insumos)
  assert.equal(r.rendimento, ''); assert.equal(r.unidadeRendimento, ''); assert.equal(r.linhas[0].insumoId, 'farinha')
  assert.equal(r.linhas[0].quantidade, ''); assert.equal(r.linhas[0].unidade, ''); assert.equal(r.linhas[1].insumoId, '')
  assert.ok(erroDaReceita(r)); assert.equal(calcular(r.linhas, r.rendimento, r.unidadeRendimento).total, null)
})
conferir('nomes ambíguos não são vinculados automaticamente', () => {
  const r = rascunhoDaSugestao({ rendimento: 1, unidadeRendimento: 'Un', linhas: [{ nome: 'Farinha de trígo', quantidade: 100, unidade: 'G' }] }, [...insumos, { ...insumos[0], id: 'duplicado' }])
  assert.equal(r.linhas[0].insumoId, '')
})
conferir('referência original fora do catálogo mantém custo sem derivar do arredondado', () => {
  const d = detalheDaReceitaDaApi({ linhas: [{ insumoId: 'antigo', insumo: 'Antigo', quantidade: 0.3, unidade: 'Kg', custo: 1.23, unidadeDoInsumo: 'Kg', custoReferencia: 4.11 }] })
  const referencias = d.linhas.map((l) => ({ id: l.insumoId, unidade: l.unidadeDoInsumo, custo: l.custoReferencia }))
  const r = calcular(d.linhas, '0.25', 'Kg', referencias)
  assert.equal(r.total, 1.233); assert.equal(Number(r.porRendimento.toFixed(2)), 4.93)
  assert.equal(calcular([{ ...d.linhas[0], insumoId: 'outro' }], '1', 'Kg', referencias).total, null)
})
conferir('meio centavo coincide com a ficha, soma antes de arredondar e dividir', () => {
  const r = calcular([linha('meio', '0,1', 'Kg')], '1', 'Kg', [{ id: 'meio', unidade: 'Kg', custo: 1.15 }])
  assert.equal(r.total, 0.115); assert.match(moeda(r.total), /0,12/); assert.match(moeda(r.porRendimento), /0,12/)
  const soma = calcular([linha('meio', '0,1', 'Kg'), linha('meio', '0,1', 'Kg')], '2', 'Kg', [{ id: 'meio', unidade: 'Kg', custo: 1.15 }])
  assert.equal(soma.total, 0.23); assert.match(moeda(soma.total), /0,23/); assert.match(moeda(soma.porRendimento), /0,12/)
  assert.match(moeda(calcular([linha('meio', '0,0999', 'Kg')], '1', 'Kg', [{ id: 'meio', unidade: 'Kg', custo: 1.15 }]).total), /0,11/)
})
process.stdout.write(`${passou}/${passou} provas de produção, cálculo e IA passaram.\n`)
