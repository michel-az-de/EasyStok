// #3508: sugestão de alérgenos no editor do prato. Regras puras: ingredientes, ficha técnica e o texto do campo.
import assert from 'node:assert/strict'
import { test } from 'node:test'
import { ALERGENOS_RDC, acrescentarAlergeno, divergenciaDaFicha, lerFichaDeAlergenos, montarSugestoes, sugerirPelosIngredientes } from '../src/dominio/alergenos.js'

const chaves = (texto) => sugerirPelosIngredientes(texto).sugestoes.map((s) => s.chave).sort()
const provaveis = (texto) => sugerirPelosIngredientes(texto).sugestoes.filter((s) => s.provavel).map((s) => s.chave).sort()
const avisos = (texto) => sugerirPelosIngredientes(texto).avisos.join(' ')
const ficha = (alergenos, outros = '') => ({ alergenos, outros })

test('leite de coco não sugere leite', () => {
  assert.deepEqual(chaves('frango, leite de coco, cheiro-verde'), [])
  assert.deepEqual(chaves('creme de leite de coco e manteiga de cacau'), [])
  assert.deepEqual(chaves('leite de coco e creme de leite'), ['leite'])
  assert.deepEqual(chaves('leite de amêndoas'), ['amendoa'])
})

test('farinha de arroz não sugere trigo', () => {
  assert.deepEqual(chaves('farinha de arroz, macarrão de arroz, farinha de mandioca'), [])
  assert.deepEqual(chaves('noz-moscada, trigo sarraceno, massa de tomate, peças de frango'), [])
  assert.deepEqual(chaves('farinha de arroz e farinha de trigo'), ['trigo'])
  assert.deepEqual(chaves('farinha de amêndoas'), ['amendoa'])
})

test('pesto sugere o provável e avisa sobre castanhas', () => {
  assert.deepEqual(provaveis('molho pesto da casa'), ['leite'])
  assert.match(avisos('molho pesto da casa'), /Pesto.*pinoli/)
})

test('empanado sugere trigo e ovos como prováveis, com aviso', () => {
  assert.deepEqual(provaveis('filé empanado'), ['ovos', 'trigo'])
  assert.match(avisos('filé empanado'), /Empanado/)
})

test('molho branco sugere leite e trigo como prováveis, com aviso', () => {
  assert.deepEqual(provaveis('molho branco'), ['leite', 'trigo'])
  assert.match(avisos('molho branco'), /Molho branco/)
})

test('vocabulário da RDC 727/2022: 18 itens, sem lactose, ligado à lista fechada da etiqueta', () => {
  assert.deepEqual([...new Set(ALERGENOS_RDC.map((a) => a.item))], Array.from({ length: 18 }, (_, i) => i + 1))
  assert.ok(!ALERGENOS_RDC.some((a) => /lactose/.test(a.termo)))
  const etiqueta = ['gluten', 'lactose', 'ovo', 'soja', 'amendoim', 'castanhas', 'peixe', 'crustaceos', 'outros']
  assert.ok(ALERGENOS_RDC.every((a) => etiqueta.includes(a.etiqueta)))
  assert.equal(ALERGENOS_RDC.find((a) => a.chave === 'leite')?.etiqueta, 'lactose')
  assert.equal(sugerirPelosIngredientes('camarão rosa').sugestoes[0]?.termo, 'crustáceos (camarão)')
})

test('ficha técnica: lê o AtributosJson do produto e ignora o ilegível', () => {
  assert.deepEqual(lerFichaDeAlergenos('{"alergenos":["lactose","outros"],"alergenos_outros":"gergelim"}'), ficha(['lactose', 'outros'], 'gergelim'))
  assert.equal(lerFichaDeAlergenos('{quebrado'), null)
  assert.equal(lerFichaDeAlergenos(null), null)
})

test('selos: a ficha vem primeiro; lactose da ficha vira leite; sem repetir', () => {
  const selos = montarSugestoes({ ingredientes: 'ovos, creme de leite, camarão', texto: '', ficha: ficha(['lactose', 'ovo']) })
  assert.deepEqual(selos.map((s) => [s.termo, s.origem]), [['leite', 'ficha'], ['ovos', 'ficha'], ['crustáceos (camarão)', 'ingredientes']])
  assert.match(selos[0].nota, /lactose não é alérgeno/i)
})

test('selos: marca o que já está no texto e o que não cabe nos 200 caracteres', () => {
  const selo = (texto) => montarSugestoes({ ingredientes: 'queijo', texto, ficha: null })[0]
  assert.equal(selo('Contém leite').noCampo, true)
  assert.equal(selo('Não contém leite').noCampo, false)
  assert.equal(selo('Leite de coco').noCampo, false)
  assert.equal(selo('x'.repeat(198)).cabe, false)
})

test('divergência entre a ficha técnica e o texto do cardápio', () => {
  assert.deepEqual(divergenciaDaFicha(ficha(['lactose', 'ovo']), 'Contém ovos'), { faltamNoTexto: ['leite'], faltamNaFicha: [] })
  assert.deepEqual(divergenciaDaFicha(ficha(['ovo']), 'Contém ovos e trigo'), { faltamNoTexto: [], faltamNaFicha: ['trigo'] })
  assert.deepEqual(divergenciaDaFicha(ficha(['lactose']), 'Sem leite'), { faltamNoTexto: ['leite'], faltamNaFicha: [] })
  assert.deepEqual(divergenciaDaFicha(ficha(['gluten', 'castanhas', 'outros'], 'gergelim'), 'Trigo, nozes e gergelim'), null)
  assert.equal(divergenciaDaFicha(ficha(['ovo']), 'Ovos'), null)
  assert.equal(divergenciaDaFicha(null, 'Ovos'), null)
})

test('o selo só acrescenta: nunca sobrescreve e respeita 200 caracteres', () => {
  assert.equal(acrescentarAlergeno('', 'leite'), 'Leite')
  assert.equal(acrescentarAlergeno('Contém trigo', 'leite'), 'Contém trigo, leite')
  assert.equal(acrescentarAlergeno('Contém:', 'leite'), 'Contém: leite')
  assert.equal(acrescentarAlergeno('Contém trigo.', 'leite'), 'Contém trigo. Contém leite')
  // Emendar com vírgula inverteria o sentido da frase.
  assert.equal(acrescentarAlergeno('Não contém glúten', 'ovos'), 'Não contém glúten. Contém ovos')
  assert.equal(acrescentarAlergeno('Pode conter amendoim', 'leite'), 'Pode conter amendoim. Contém leite')
  assert.equal(acrescentarAlergeno('x'.repeat(193), 'leite')?.length, 200)
  assert.equal(acrescentarAlergeno('x'.repeat(194), 'leite'), null)
})
