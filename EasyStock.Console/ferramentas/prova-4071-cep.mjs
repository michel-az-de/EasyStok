// Prova #4071 (ponto 6): o CEP escreve o endereço sem passar por cima do digitado. Regra pura, Node puro.
//   node ferramentas/prova-4071-cep.mjs
import { registerHooks } from 'node:module'
import assert from 'node:assert/strict'

registerHooks({
  resolve(especificador, contexto, proximo) {
    try {
      return proximo(especificador, contexto)
    } catch (erro) {
      if (especificador.startsWith('.') && !/\.m?jsx?$/.test(especificador)) {
        return proximo(especificador + '.js', contexto)
      }
      throw erro
    }
  },
})

const { enderecoDoCep, preencherPeloCep, ofertaDoCep, usarEnderecoDoCep, avisoDaBuscaDoCep, valoresIniciaisDoCadastro, enderecoParaSalvar } = await import('../src/dominio/cadastroDoLead.js')

const nomeInicial = (nome) => valoresIniciaisDoCadastro({ nome, contato: 'visitante-59', canal: 'ChatSite', cliente: {} }).nome
assert.equal(nomeInicial('visitante-59'), '', 'código do canal não é nome')
assert.equal(nomeInicial('Visitante do site'), '')
assert.equal(nomeInicial('Ines'), 'Ines')

assert.equal(enderecoDoCep({ logradouro: 'Rua A', bairro: 'Centro' }), 'Rua A, Centro')
assert.equal(enderecoDoCep({ logradouro: null, bairro: 'Centro' }), 'Centro')
assert.equal(enderecoDoCep(undefined), '')

const vazio = { enderecoSemCep: '  ', cep: '01001-000' }
const preenchido = preencherPeloCep(vazio, 'Rua A, Centro')
assert.equal(preenchido.enderecoSemCep, 'Rua A, Centro')
assert.equal(preencherPeloCep(preenchido, 'Rua B').enderecoSemCep, 'Rua B', 'trocou o CEP, texto intocado: atualiza')
const mexido = { ...preenchido, enderecoSemCep: 'Rua A, Centro, 10' }
assert.equal(preencherPeloCep(mexido, 'Rua B'), mexido, 'a pessoa mexeu: não toca')
assert.equal(preencherPeloCep(vazio, ''), vazio, 'sem achado não escreve')

const digitado = { enderecoSemCep: 'Rua das Flores, 3' }
assert.equal(preencherPeloCep(digitado, 'Rua A'), digitado)
assert.equal(ofertaDoCep(digitado, 'Rua A'), 'Rua A', 'com texto digitado oferece')
assert.equal(ofertaDoCep(mexido, 'Rua A, Centro'), '', 'completar o número não vira oferta')
assert.equal(ofertaDoCep(mexido, 'Rua B'), 'Rua B', 'outro CEP depois de mexer: oferece')
assert.equal(ofertaDoCep(vazio, 'Rua A'), '')
assert.equal(ofertaDoCep(digitado, ''), '')
const usado = usarEnderecoDoCep(digitado, 'Rua A')
assert.equal(usado.enderecoSemCep, 'Rua A')
assert.equal(ofertaDoCep(usado, 'Rua A'), '')

const base = { termo: '01001-000', carregando: false, erro: null, achado: 'Rua A' }
assert.equal(avisoDaBuscaDoCep({ ...base, termo: '' }), undefined)
assert.equal(avisoDaBuscaDoCep({ ...base, carregando: true }), 'Buscando o endereço')
assert.equal(avisoDaBuscaDoCep({ ...base, erro: 'x' }), 'Não consegui buscar o endereço agora. Escreva à mão')
assert.equal(avisoDaBuscaDoCep({ ...base, achado: '' }), 'CEP não encontrado. Escreva o endereço')
assert.equal(avisoDaBuscaDoCep(base), undefined)
// O número escrito no fim do que o CEP trouxe vai para entre a rua e o bairro ao salvar.
const doCep = usarEnderecoDoCep({ enderecoSemCep: '', cep: '01310-100' }, 'Avenida Paulista, Bela Vista')
const salvar = (texto) => enderecoParaSalvar({ ...doCep, enderecoSemCep: texto })
assert.equal(salvar('Avenida Paulista, Bela Vista, 1000'), 'Avenida Paulista, 1000, Bela Vista')
assert.equal(salvar('Avenida Paulista, Bela Vista 1000'), 'Avenida Paulista, 1000, Bela Vista')
assert.equal(salvar('Avenida Paulista, Bela Vista, 1000, apto 5'), 'Avenida Paulista, 1000, apto 5, Bela Vista')
assert.equal(salvar('Avenida Paulista, 1000, Bela Vista'), 'Avenida Paulista, 1000, Bela Vista', 'escreveu no meio: não muda')
assert.equal(salvar('Rua Outra, 3'), 'Rua Outra, 3', 'refez o texto: não muda')
assert.equal(salvar(' Avenida Paulista, Bela Vista '), 'Avenida Paulista, Bela Vista')
assert.equal(salvar('Avenida Paulista, Bela Vistazinha'), 'Avenida Paulista, Bela Vistazinha', 'emendou a palavra: não muda')
assert.equal(enderecoParaSalvar(digitado), 'Rua das Flores, 3')

// CEP trocado sem achado (errado, ou salvo antes de a busca voltar) não deixa a rua do anterior.
const trocado = { ...doCep, cep: '99999-999' }
assert.deepEqual(preencherPeloCep(trocado, ''), { ...trocado, enderecoSemCep: '', peloCep: '' })
assert.equal(preencherPeloCep(doCep, ''), doCep, 'mesmo CEP sem resposta: o texto fica')
const completado = { ...trocado, enderecoSemCep: 'Avenida Paulista, Bela Vista, 1000' }
assert.equal(preencherPeloCep(completado, ''), completado, 'a pessoa mexeu: não apaga')
console.log('ok prova-4071-cep')
