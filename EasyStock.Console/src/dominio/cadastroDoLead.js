import { SITUACOES } from './areaEntrega'
import { telefoneNaTela } from './cadastros'
import { ehVisitante } from './nomeDoContato'
import { mascaraCep, partesDoEndereco, soDigitos } from './formato'

// #3207 (S82): converter lead em cliente tem um caminho só. A lógica mora aqui, sem tela.

export const ROTULO_CADASTRAR_CLIENTE = 'Cadastrar cliente'
export const ROTULO_VINCULAR_LEAD = 'Já é cliente? Vincular a um cadastro'
export const ROTULO_CONFERIR_IDENTIDADE = 'Conferir identidade'

// Lead é a conversa de quem ainda não tem cadastro. Na demonstração o cliente antigo também não
// traz clienteId, por isso a conta decide e o clienteId só confirma que não há cadastro ligado.
export const leadSemCadastro = (conversa) => conversa?.conta === 'lead' && !conversa.clienteId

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
    // #4071: "visitante-59" é o código do canal, não um nome para gravar.
    nome: conversa.contatoInformado?.nome || (ehVisitante(conversa.nome) || conversa.nome === conversa.contato ? '' : conversa.nome),
    telefone: telefoneDaConversa(conversa),
    enderecoSemCep: [partes.rua, partes.numero, partes.complemento, partes.bairro].filter(Boolean).join(', '),
    cep: partes.cep ? mascaraCep(partes.cep) : '',
  }
}

// #4071: o que o CEP escreve no campo "Endereço" (rua e bairro, o que vier).
export const enderecoDoCep = (item) => [item?.logradouro, item?.bairro].filter(Boolean).join(', ')

export const usarEnderecoDoCep = (form, achado) => ({ ...form, enderecoSemCep: achado, peloCep: achado, cepDoTexto: form.cep })

// Só escreve em campo vazio ou no que o próprio CEP escreveu antes (`peloCep`); o digitado fica.
// Trocado o CEP e sem achado, a rua do anterior sai: não pode ser gravada com o CEP novo.
export function preencherPeloCep(form, achado) {
  const doCep = Boolean(form.peloCep) && form.enderecoSemCep === form.peloCep
  if (!achado) return doCep && form.cep !== form.cepDoTexto ? { ...form, enderecoSemCep: '', peloCep: '' } : form
  return form.enderecoSemCep.trim() && !doCep ? form : usarEnderecoDoCep(form, achado)
}

// O número é escrito no fim de "Rua, Bairro", e `partesDoEndereco` leria a última parte como bairro:
// o que sobra depois do texto do CEP vai para entre a rua e o bairro.
export function enderecoParaSalvar({ enderecoSemCep, peloCep }) {
  const texto = enderecoSemCep.trim()
  const resto = peloCep && texto.startsWith(peloCep) ? texto.slice(peloCep.length) : ''
  const sobra = /^[\s,-]/.test(resto) ? resto.replace(/^[\s,-]+/, '') : ''
  if (!sobra) return texto
  const [rua, ...bairro] = peloCep.split(', ')
  return [rua, sobra, ...bairro].join(', ')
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
