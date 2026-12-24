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

const { enderecoDoCep, preencherPeloCep, ofertaDoCep, usarEnderecoDoCep, avisoDaBuscaDoCep, valoresIniciaisDoCadastro, enderecoParaSalvar, ruaTrocadaPeloCep, cepAindaPreenche, temPosVenda } = await import('../src/dominio/cadastroDoLead.js')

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
assert.equal(preencherPeloCep(mexido, 'Rua B').enderecoSemCep, 'Rua B, 10', 'trocou a rua, o número fica')
assert.equal(preencherPeloCep(mexido, 'Rua A, Centro'), mexido, 'mesmo CEP: não toca')
const refeito = { ...preenchido, enderecoSemCep: 'Rua das Flores, 3' }
assert.equal(preencherPeloCep(refeito, 'Rua B'), refeito, 'escrito do zero: não toca')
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

const vencidoPeloCepDigitado = { ...doCep, enderecoSemCep: 'Rua Outra, 3' }
// CEP trocado sem achado (errado, ou salvo antes de a busca voltar) não deixa a rua do anterior.
const trocado = { ...doCep, cep: '99999-999' }
const semNada = preencherPeloCep(trocado, '')
assert.deepEqual({ ...semNada, retirado: undefined }, { ...trocado, enderecoSemCep: '', peloCep: '', retirado: undefined })
assert.equal(preencherPeloCep(doCep, ''), doCep, 'mesmo CEP sem resposta: o texto fica')
const completado = { ...trocado, enderecoSemCep: 'Avenida Paulista, Bela Vista, 1000' }
const semRua = preencherPeloCep(completado, '')
assert.equal(semRua.enderecoSemCep, '1000', 'CEP novo sem resultado: sai a rua velha, fica a sobra')
assert.equal(preencherPeloCep(semRua, ''), semRua)
assert.equal(preencherPeloCep(semRua, 'Rua B, Moema').enderecoSemCep, 'Rua B, Moema, 1000', 'a sobra volta no endereço novo')
// O mesmo CEP redigitado traz a rua de volta mesmo com a busca fora do ar.
assert.equal(preencherPeloCep({ ...semRua, cep: doCep.cep }, '').enderecoSemCep, 'Avenida Paulista, Bela Vista, 1000')
assert.equal(preencherPeloCep({ ...semNada, cep: doCep.cep }, '').enderecoSemCep, 'Avenida Paulista, Bela Vista')
const apagouSobra = { ...semRua, cep: doCep.cep, enderecoSemCep: '' }
assert.equal(preencherPeloCep(apagouSobra, ''), apagouSobra, 'apagou o número: não volta sozinho')
// O número escrito entre a rua e o bairro, a ordem do exemplo do campo, também é sobra.
const noMeio = { ...trocado, enderecoSemCep: 'Avenida Paulista, 1000, apto 5, Bela Vista' }
assert.equal(preencherPeloCep(noMeio, 'Rua B, Moema').enderecoSemCep, 'Rua B, Moema, 1000, apto 5')
assert.equal(preencherPeloCep(noMeio, '').enderecoSemCep, '1000, apto 5')
assert.equal(salvar('Avenida Paulista 1000, Bela Vista'), 'Avenida Paulista, 1000, Bela Vista')
assert.equal(salvar('Avenida Paulistana, Bela Vista'), 'Avenida Paulistana, Bela Vista', 'outra rua: não muda')
// O nome completado à mão é texto da pessoa: só vírgula, hífen ou número separam a sobra.
for (const completo of ['Avenida Paulista Nova, 10, Bela Vista', 'Avenida Paulista, Bela Vista Alta, 10']) {
  assert.equal(salvar(completo), completo)
  const comOutroCep = { ...trocado, enderecoSemCep: completo }
  assert.equal(preencherPeloCep(comOutroCep, 'Rua B, Moema'), comOutroCep)
}
assert.equal(salvar('Avenida Paulista, Bela Vista nº 1000'), 'Avenida Paulista, nº 1000, Bela Vista')
// O Salvar só espera a busca que ainda pode escrever no campo.
for (const form of [vazio, doCep, completado, semRua]) assert.equal(cepAindaPreenche(form), true)
for (const form of [digitado, vencidoPeloCepDigitado]) assert.equal(cepAindaPreenche(form), false)
// A rua trocada com o número já escrito pede conferência; tocar no texto ou voltar ao CEP de antes tira o aviso.
assert.equal(ruaTrocadaPeloCep(preencherPeloCep(noMeio, 'Rua B, Moema')), true)
assert.equal(ruaTrocadaPeloCep(preencherPeloCep(semRua, 'Rua B, Moema')), true)
assert.equal(ruaTrocadaPeloCep({ ...preencherPeloCep(semRua, 'Rua B, Moema'), enderecoSemCep: 'Rua B, Moema, 7' }), false)
assert.equal(ruaTrocadaPeloCep(preencherPeloCep({ ...semRua, cep: doCep.cep }, 'Avenida Paulista, Bela Vista')), false, 'a mesma rua')
assert.equal(ruaTrocadaPeloCep(doCep), false)
assert.equal(ruaTrocadaPeloCep(digitado), false)
const outraSobra = { ...semRua, enderecoSemCep: 'Rua C, 5' }
assert.equal(preencherPeloCep(outraSobra, 'Rua B, Moema'), outraSobra, 'reescreveu: não toca')
const vencidoPeloCep = { ...doCep, enderecoSemCep: 'Rua Outra, 3', cep: '99999-999' }
assert.equal(preencherPeloCep(vencidoPeloCep, ''), vencidoPeloCep, 'texto do zero nunca se perde')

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
