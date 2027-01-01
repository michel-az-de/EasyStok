// #4161: na dúvida, "sem X" acende a restrição alimentar, porque ingrediente não fecha em lista. Estas frases do dia a dia usam "sem" e não
// falam de comida: acesas, pediam para conferir os ingredientes de quem só queria uma resposta.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'
registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
})
const { INTENCOES, classificarIntencao, sinalDoCliente } = await import('../src/dominio/sinaisDoCliente.js')
const conversa = (falas) => ({ id: 'c1', estado: 'Aberto', cliente: { tags: [] }, mensagens: falas.map((texto) => ({ dir: 'in', texto })) })
const acende = (falas) => {
  const c = conversa(falas)
  const aviso = sinalDoCliente(c).paraDona === 'restricao'
  assert.equal(classificarIntencao(c).intencao === INTENCOES.RESTRICAO, aviso, `a triagem e o aviso discordam em ${falas.join(' / ')}`)
  return aviso
}
const erradas = (grupos, esperado) => grupos.map((g) => [g].flat()).filter((falas) => acende(falas) !== esperado).map((falas) => falas.join(' / '))

assert.deepEqual(erradas([
  'Ainda sem resposta?', 'Estou sem retorno', 'Sem novidade do meu pedido?', 'Fiquei sem entender', 'Estou sem dinheiro agora', 'Tô sem internet',
  'Estou sem carro, vocês entregam?', 'Sem previsão?', 'Estou sem tempo',
  // As parecidas, uma frase por palavra da lista.
  'Estou sem notícias', 'Sem notícia ainda', 'Sem novidades?', 'Sem respostas até agora', 'Sem confirmação ainda', 'Ficou sem registro',
  'Não achei, sem registros', 'Sem considerar o frete, quanto fica?', 'Sem prejuízo', 'Sem prejuízos', 'Sem dúvidas', 'Fiquei sem sinal',
  'Estava sem wi-fi', 'Estou sem wifi', 'Fiquei sem bateria', 'Estava sem celular', 'Entrega sem taxa?', 'Entrega sem frete?', 'Entrega sem custo?',
  'Sem desconto?', 'Chega sem atraso?', 'Chega sem demora?', 'Sem estresse',
  // Duas na mesma fala: todas precisam ser do dia a dia.
  'Sem pressa, sem drama', 'Sem problema, sem stress', ['Ainda sem resposta?', 'Estou sem tempo'],
], false), [], 'acenderam sem falar de comida')

assert.deepEqual(erradas([
  'Pode ser sem cebola?', 'Sem lactose', 'Quero a lasanha sem queijo', 'Pode fazer sem xuxu?',
  // A triagem junta as últimas falas: a frase do dia a dia não esconde o ingrediente dito antes ou depois dela.
  ['Ainda sem resposta?', 'Pode ser sem cebola?'], ['Pode ser sem cebola?', 'Ainda sem resposta?'], 'Sem pressa, mas sem cebola', 'Estou sem tempo. Quero sem pimenta',
  // Palavras que ficam fora da lista de propósito: numa frase de verdade, a comida vem logo depois.
  'Pode ser sem grana padano?', 'Ela fica sem conseguir comer camarão', 'Sem contar que não posso com camarão', 'Veio camarão sem avisar',
], true), [], 'apagaram um ingrediente')

console.log('prova-4161-frase-com-sem: ok')
