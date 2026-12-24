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

const { enderecoDoCep, preencherPeloCep, ofertaDoCep, usarEnderecoDoCep, avisoDaBuscaDoCep, valoresIniciaisDoCadastro, enderecoParaSalvar, escreverNumero, ruaTrocadaPeloCep, temPosVenda } = await import('../src/dominio/cadastroDoLead.js')
const { partesDoEndereco } = await import('../src/dominio/formato.js')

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
assert.equal(preencherPeloCep(vazio, ''), vazio, 'sem achado não escreve')
assert.equal(preencherPeloCep(preenchido, 'Rua A, Centro'), preenchido, 'mesmo CEP: não toca')
assert.equal(preencherPeloCep(preenchido, ''), preenchido, 'mesmo CEP sem resposta: o texto fica')
assert.equal(preencherPeloCep(preenchido, 'Rua B').enderecoSemCep, 'Rua B', 'trocou o CEP, texto intocado: atualiza')
assert.equal(preencherPeloCep({ ...preenchido, enderecoSemCep: 'Rua A, Centro ' }, 'Rua B').enderecoSemCep, 'Rua B', 'espaço esquecido no fim não é texto da pessoa')

// O que a pessoa escreveu no Endereço nunca é trocado, nem quando começa pelo texto do CEP: a rua nova vira oferta.
for (const escrito of ['Rua das Flores, 3', 'Rua A, Centro, 10', 'Rua A, 10, Centro', 'Rua A Nova, Centro', 'Rua A, Centro n 10']) {
  const form = { ...preenchido, enderecoSemCep: escrito, cep: '04077-000' }
  assert.equal(preencherPeloCep(form, 'Rua B'), form, escrito)
  assert.equal(preencherPeloCep(form, ''), form, `${escrito}: CEP sem resposta`)
  assert.equal(ofertaDoCep(form, 'Rua B'), 'Rua B', escrito)
  assert.equal(enderecoParaSalvar(form), escrito)
}

const digitado = { enderecoSemCep: 'Rua das Flores, 3' }
const mexido = { ...preenchido, enderecoSemCep: 'Rua A, Centro, 10' }
assert.equal(preencherPeloCep(digitado, 'Rua A'), digitado)
assert.equal(ofertaDoCep(digitado, 'Rua A'), 'Rua A', 'com texto digitado oferece')
assert.equal(ofertaDoCep(mexido, 'Rua A, Centro'), '', 'completar o texto não vira oferta')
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

// Número e complemento têm campo próprio: o CEP corrigido troca a rua, eles ficam e a tela pede a conferência do número.
const comNumero = { ...escreverNumero(preenchido, '1000'), complemento: 'apto 5' }
const numeros = ({ numero, complemento }) => [numero, complemento]
assert.equal(ruaTrocadaPeloCep(preenchido), false)
assert.equal(ruaTrocadaPeloCep(comNumero), false)
const outraRua = preencherPeloCep({ ...comNumero, cep: '04077-000' }, 'Rua B, Moema')
assert.equal(outraRua.enderecoSemCep, 'Rua B, Moema')
assert.deepEqual(numeros(outraRua), ['1000', 'apto 5'])
assert.equal(ruaTrocadaPeloCep(outraRua), true)
assert.equal(ruaTrocadaPeloCep(escreverNumero(outraRua, '1001')), false, 'mexeu no número: conferido')
assert.equal(ruaTrocadaPeloCep({ ...outraRua, numero: ' ' }), false, 'sem número não há o que conferir')
assert.equal(ruaTrocadaPeloCep({ ...outraRua, enderecoSemCep: 'Rua C, 5' }), false, 'reescreveu a rua')
// CEP trocado sem achado (errado, ou salvo antes de a busca voltar) não deixa a rua do anterior.
const semRua = preencherPeloCep({ ...comNumero, cep: '99999-999' }, '')
assert.equal(semRua.enderecoSemCep, '')
assert.deepEqual(numeros(semRua), ['1000', 'apto 5'])
assert.equal(preencherPeloCep(semRua, ''), semRua)
assert.equal(ruaTrocadaPeloCep(semRua), false)
assert.equal(ruaTrocadaPeloCep(preencherPeloCep(semRua, 'Rua B, Moema')), true)
// O mesmo CEP redigitado traz a rua de volta mesmo com a busca fora do ar.
const deVolta = preencherPeloCep({ ...semRua, cep: vazio.cep }, '')
assert.equal(deVolta.enderecoSemCep, 'Rua A, Centro')
assert.equal(ruaTrocadaPeloCep(deVolta), false, 'a mesma rua')

// Ao salvar, número e complemento vão para depois da rua, a ordem que `partesDoEndereco` lê.
const salvar = (enderecoSemCep, numero, complemento) => enderecoParaSalvar({ enderecoSemCep, numero, complemento })
assert.equal(salvar('Avenida Paulista, Bela Vista', '1000'), 'Avenida Paulista, 1000, Bela Vista')
assert.equal(salvar(' Avenida Paulista, Bela Vista ', ' 1000 ', ' apto 5 '), 'Avenida Paulista, 1000, apto 5, Bela Vista')
assert.equal(salvar(' Avenida Paulista, Bela Vista ', ' ', ''), 'Avenida Paulista, Bela Vista')
assert.equal(salvar('Rua B - Moema', '10'), 'Rua B, 10, Moema')
assert.equal(salvar('Rua 23 de Maio, 1º de Maio', '10', 'casa 2'), 'Rua 23 de Maio, 10, casa 2, 1º de Maio')
assert.equal(salvar('Rua B', '10'), 'Rua B, 10')
assert.equal(salvar('', '10', 'casa 2'), '10, casa 2', 'sem rua o que foi digitado não se perde')
assert.equal(salvar('Praça da Sé, 123, Sé', '', 'apto 5'), 'Praça da Sé, 123, apto 5, Sé', 'número escrito no Endereço segue antes do complemento')
assert.equal(salvar('Rua X, 1º de Maio', '', 'casa 2'), 'Rua X, casa 2, 1º de Maio', 'a última parte é o bairro')
assert.equal(salvar('  '), '')
assert.deepEqual(partesDoEndereco(`${salvar('Avenida Paulista, Bela Vista', '1000', 'apto 5')}, 01310-100`),
  { rua: 'Avenida Paulista', numero: '1000', complemento: 'apto 5', bairro: 'Bela Vista', cep: '01310-100', cidade: '', uf: '' })

// Pós-venda: sem cadastro, só quem comprou.
const conversaCom = (pedido, extra = { conta: 'lead' }) => ({ ...extra, pedido })
const posVenda = (pedido, extra, fonteApi = true) => temPosVenda(conversaCom(pedido, extra), { fonteApi })
assert.equal(posVenda({ estado: 'cancelado' }), false, 'visitante que não comprou')
assert.equal(posVenda({ estado: 'aguardando' }), false)
assert.equal(posVenda({ estado: 'entregue' }), true)
assert.equal(posVenda({ estado: 'cancelado', totalPagoApi: 50 }), true, 'dinheiro recebido')
assert.equal(posVenda({ estado: 'cancelado', cobranca: { pagaEm: 1 } }, undefined, false), true)
assert.equal(posVenda({ estado: 'cancelado', ocorrencia: {} }), true, 'problema relatado segue à mão')
const cliente = { conta: 'cliente', clienteId: 'x' }
assert.equal(posVenda({ estado: 'aguardando' }, cliente), true, 'cadastrado no modo API segue igual')
assert.equal(posVenda({ estado: 'cancelado' }, cliente, false), true)
assert.equal(posVenda({ estado: 'aguardando' }, cliente, false), false)
assert.equal(posVenda(undefined, cliente), false)
console.log('ok prova-4071-cep')
