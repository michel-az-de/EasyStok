import { SITUACOES } from './areaEntrega'
import { telefoneNaTela } from './cadastros'
import { ehVisitante } from './nomeDoContato'
import { mascaraCep, partesDoEndereco, SEPARADOR, soDigitos } from './formato'
import { pedidoEncerrado } from './pedido'

// #3207 (S82): converter lead em cliente tem um caminho só. A lógica mora aqui, sem tela.

export const ROTULO_CADASTRAR_CLIENTE = 'Cadastrar cliente'
export const ROTULO_VINCULAR_LEAD = 'Já é cliente? Vincular a um cadastro'
export const ROTULO_CONFERIR_IDENTIDADE = 'Conferir identidade'

// Lead é a conversa de quem ainda não tem cadastro. Na demonstração o cliente antigo também não
// traz clienteId, por isso a conta decide e o clienteId só confirma que não há cadastro ligado.
export const leadSemCadastro = (conversa) => conversa?.conta === 'lead' && !conversa.clienteId

// #4071: sem cadastro, pós-venda é só de quem comprou (entregue ou dinheiro recebido); cancelado sem pagar não.
export function temPosVenda(conversa, { fonteApi = false } = {}) {
  const { pedido } = conversa
  if (!pedido) return false
  if (pedido.ocorrencia) return true
  if (leadSemCadastro(conversa)) return pedido.estado === 'entregue' || pedido.totalPagoApi > 0 || Boolean(pedido.cobranca?.pagaEm)
  return fonteApi || pedidoEncerrado(pedido)
}

// Qual ação o cartão mostra. Lead: "Cadastrar cliente" é a principal e vincular a um cadastro que já
// existe fica como ação discreta (só com o servidor, que é quem confere os candidatos). Cliente:
// só a conferência de identidade, como antes.
export function acoesDoCartao(conversa, { fonteApi = false } = {}) {
  const cadastrar = leadSemCadastro(conversa)
  return {
    cadastrar,
    vincular: Boolean(fonteApi),
    rotuloDoVinculo: cadastrar ? ROTULO_VINCULAR_LEAD : ROTULO_CONFERIR_IDENTIDADE,
  }
}


// #4071: um botão só, o que a situação pede. `dono` é o nome do cadastro que já tem o telefone.
export function botaoDaSituacao(conversa, { dono = null } = {}) {
  if (!leadSemCadastro(conversa)) return null
  if (dono) return { tipo: 'vincular', rotulo: `Vincular a ${dono}` }
  const nome = conversa.contatoInformado?.nome || conversa.nome
  const temNome = Boolean(nome) && !ehVisitante(nome) && soDigitos(nome).length < 10
  return { tipo: 'cadastrar', rotulo: temNome && telefoneDaConversa(conversa) ? 'Converter em cliente' : ROTULO_CADASTRAR_CLIENTE }
}

// O que a conversa já captou, na ordem de confiança: cadastro da conversa, contato informado pelo
// visitante do site, número do canal (só no WhatsApp; nos outros canais o contato é um id externo).
// No modo API o número do canal é o próprio `contato`; na demonstração vem em `telefoneCanal`. Um id
// com "@" ou com mais de 13 dígitos (o lid da ponte, com ou sem "@") não é telefone e fica de fora.
// Nada sobrescreve o que a dona digitar.
const numeroDoContato = (contato) => {
  const texto = String(contato ?? '')
  return texto.includes('@') || texto.replace(/\D/g, '').length > 13 ? null : contato
}
export function telefoneDaConversa(conversa) {
  const doCanal = conversa.canal === 'WhatsApp' ? conversa.cliente?.telefoneCanal || numeroDoContato(conversa.contato) : null
  const candidatos = [conversa.cliente?.telefone, conversa.contatoInformado?.telefone, doCanal]
  const achado = candidatos.find((c) => soDigitos(c).length >= 10)
  return achado ? telefoneNaTela(achado) : ''
}

// Endereço é um campo só na tela (rua, número, complemento e bairro, sem o CEP); o CEP tem a própria
// validação de área. Usa o endereço captado da conversa e, na falta, o já gravado.
export function valoresIniciaisDoCadastro(conversa) {
  const partes = partesDoEndereco(conversa.cliente?.enderecoCapturado || conversa.cliente?.endereco || '')
  return {
    // #4071: o nome corrigido no lápis vale sobre o que o visitante escreveu; "visitante-59" é o código do canal, não um nome.
    nome: (conversa.nomeDaDona && conversa.nome) || conversa.contatoInformado?.nome || (ehVisitante(conversa.nome) || conversa.nome === conversa.contato ? '' : conversa.nome),
    telefone: telefoneDaConversa(conversa),
    enderecoSemCep: [partes.rua, partes.numero, partes.complemento, partes.bairro].filter(Boolean).join(', '),
    cep: partes.cep ? mascaraCep(partes.cep) : '',
  }
}

// #4071: o que o CEP escreve no campo "Endereço" (rua e bairro, o que vier).
export const enderecoDoCep = (item) => [item?.logradouro, item?.bairro].filter(Boolean).join(', ')

// Texto que não veio do CEP é da pessoa: ninguém o troca, e salvar não espera a busca por ele.
export const enderecoEscritoAMao = (form) => {
  const texto = form.enderecoSemCep.trim()
  return texto !== '' && texto !== form.peloCep
}

export const usarEnderecoDoCep = (form, achado) => ({ ...form, enderecoSemCep: achado, peloCep: achado, cepDoTexto: form.cep })

// Só escreve em campo vazio ou no que o próprio CEP escreveu antes (`peloCep`); o digitado fica e a rua nova vira oferta.
// CEP trocado sem achado não fica com a rua do anterior; o mesmo CEP redigitado a traz de volta sem depender da busca.
export function preencherPeloCep(form, achado) {
  if (enderecoEscritoAMao(form)) return form
  const texto = form.enderecoSemCep.trim()
  const mesmoCep = form.cep === form.cepDoTexto
  const nova = achado || (mesmoCep && form.peloCep) || ''
  if (nova === texto && (!texto || mesmoCep)) return form
  return nova ? usarEnderecoDoCep(form, nova) : { ...form, enderecoSemCep: '' }
}

// O número da casa no endereço escrito à mão é a primeira parte, depois da rua, que começa com número: "45", "45A", "nº 45",
// "número 45", "45 apto 12", "s/n". "13 de Julho" e "2º Distrito" são bairro, e "05435-000" é CEP. O texto do CEP nunca traz número.
const COM_NUMERO = /^(?!\d{2}\.?\d{3}-?\d{3}\b)(?:n(?:[úu]m(?:ero)?|ro?)?[º°o.:]*\s*)?((\d+(?:\.\d{3})*(?!\d|[ºª°]|[oa]?\s+de\b)(?:[a-z]\b|[\s-][a-z]\b(?![\s\/.]*\d))?|s\/n\b).*)$/i
function separarNumero(form) {
  const [rua, ...partes] = form.enderecoSemCep.trim().split(SEPARADOR)
  const lidas = enderecoEscritoAMao(form) ? partes.map((parte) => COM_NUMERO.exec(parte)) : []
  const qual = lidas.findIndex(Boolean)
  return { rua, escrito: lidas[qual]?.[1], numero: lidas[qual]?.[2], demais: partes.filter((_, i) => i !== qual) }
}

// O número é do endereço em que foi escrito. O endereço mudou depois e não traz número: a tela pede a conferência até alguém mexer no campo.
export const escreverNumero = (form, numero) => ({ ...form, numero, enderecoDoNumero: form.enderecoSemCep.trim() })
export function numeroAConferir(form) {
  const texto = form.enderecoSemCep.trim()
  return Boolean(form.numero?.trim() && texto) && texto !== form.enderecoDoNumero && !separarNumero(form).numero
}

// Endereço e campo com números diferentes: a tela não escolhe (escolher por quem foi digitado por último gravava o número errado), pergunta e não salva.
const comparavel = (numero) => numero.toLowerCase().replace(/^n|\W/g, '')
export function erroDosNumeros(form) {
  const noCampo = form.numero?.trim()
  const { numero: noTexto, escrito } = separarNumero(form)
  if (!noCampo || !noTexto || [noTexto, escrito].map(comparavel).includes(comparavel(noCampo))) return null
  return `O endereço diz ${noTexto} e o Número diz ${noCampo}. Deixe só um`
}

// Com a rua do CEP, número e complemento têm campo próprio; no endereço salvo entram depois da rua, onde `partesDoEndereco` os lê.
export function enderecoParaSalvar(form) {
  const texto = form.enderecoSemCep.trim()
  const numero = form.numero?.trim() ?? ''
  const complemento = form.complemento?.trim() ?? ''
  if (!numero && !complemento) return texto
  const { rua, escrito = numero, demais } = separarNumero(form)
  return [rua, escrito, complemento, ...demais].filter(Boolean).join(', ')
}

// Oferece o achado quando há texto digitado. Quem só completou o número não recebe a oferta de volta.
export const ofertaDoCep = (form, achado) => {
  const texto = form.enderecoSemCep.trim()
  return achado && texto && texto !== achado && form.peloCep !== achado ? achado : ''
}

export function avisoDaBuscaDoCep({ termo, carregando, erro, achado }) {
  if (!termo) return undefined
  if (carregando) return 'Buscando o endereço'
  if (erro) return 'Não consegui buscar o endereço agora. Escreva à mão'
  return achado ? undefined : 'CEP não encontrado. Escreva o endereço'
}

// Aberta pelo botão, a Ficha já é o caminho de cadastrar: o banner do endereço capturado só fica quando
// oferece uma decisão de área (fora ou no limite, na demonstração), que o formulário não tem.
export const bannerDoEnderecoCapturado = (cadastrarLead, situacaoArea) =>
  !cadastrarLead || situacaoArea === SITUACOES.FORA || situacaoArea === SITUACOES.LIMITE
