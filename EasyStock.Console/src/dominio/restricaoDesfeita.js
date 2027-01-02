// #4219: quando a cliente diz que a restrição acabou, ou que nunca houve. Aviso a menos é risco à saúde, e por isso a alergia só sai com a mensagem
// INTEIRA dizendo isso, de um destes jeitos:
//  - "era brincadeira" ou "já passou", logo depois de declarar;
//  - o ingrediente pelo nome: "não tenho mais alergia a camarão", "o médico liberou o camarão";
//  - "não", quando a loja pergunta "ainda tem alergia a camarão?".
// "Não tenho mais alergia", sem o nome, fica: também quer dizer "não tenho outra". O que é só do pedido ("sem cebola") sai com "pode pôr cebola".
import { ALERGIA, INGREDIENTE, PARENTE, alergiaAcabou, alergiaPassou, falaDeRestricao, liberou, naoTemAlergia, oracoesDe, perguntaSeAinda, respondeQueLibera, soDeclara, voltouAtras } from './falaDeRestricao.js'
import { RISO, rotulosDaLista } from './sinaisDoCliente.js'

const MEDICO = '(?:medic[oa]|dra?|doutora?|pediatra|nutri\\w*|alergista|gastro\\w*)'

// De quem é: 'eu' | 'casa' ("temos", "eu e minha filha") | 'filha mais nova' | 'julia' | 'ela' | 'ele' | 'alguem' ("um dos convidados
// tem") | null (não diz).
const O_PARENTE = new RegExp(`\\b(?:minhas?|meus?|noss[oa]s?|uma?|[oa])\\s+((?:outr[oa]s?\\s+)?${PARENTE}\\w*(?:\\s+mais\\s+(?:nov|velh)[oa]|\\s+cacula)?)`)
const PELO_NOME = new RegExp(`\\b[oa]\\s+(?!${ALERGIA}|${INGREDIENTE}|${MEDICO}\\b)(\\w{2,})\\s+(?:(?:que|tambem|ja|so|ainda)\\s+)?(?:e|eh|tem|nao|passa|fica|continua|segue)\\b`)
// "A alergia a camarão dela passou" é a da filha.
const ALERGIA_DELA = new RegExp(`${ALERGIA}\\s+(?:a|ao|aos|as)\\s+${INGREDIENTE}\\s+d(el[ae])\\b`)
const EU = /\b(?:eu|tenho|sou|estou|to|tou|posso|voltei|sarei|curei|superei|fiquei|me|mim|minha\s+(?:alergi|intoler|restri)\w*)\b/
export function deQuem(oracao) {
  const parente = O_PARENTE.exec(oracao)?.[1]
  if (/\b(?:temos|somos|podemos|em casa|todo mundo|a gente|familia)\b/.test(oracao) || (parente && /\b(?:eu|tenho|sou)\b/.test(oracao))) return 'casa'
  if (parente) return parente
  const dela = ALERGIA_DELA.exec(oracao)?.[1]
  if (dela) return dela
  if (EU.test(oracao)) return 'eu'
  const quem = (PELO_NOME.exec(oracao) ?? /\b(el[ae])\b/.exec(oracao))?.[1]
  return quem ?? (/\b(?:tem|e|eh|sao|comem?|podem?)\b/.test(oracao) ? 'alguem' : null)
}
// Sem dizer quem, ou só com "ela", desfaz quando há uma pessoa só; "ela" nunca é a própria cliente nem "meu marido".
const OUTRO_GENERO = { ela: /^(?:ele|pai|\w*o)\b/, ele: /^(?:ela|mae|mulher|\w*a)\b/ }
function mesmaPessoa(quem, dita, ditas) {
  const dela = dita.quem ?? 'eu'
  if (quem && !['ela', 'ele', 'alguem'].includes(quem)) return quem === dela
  const umaSo = new Set(ditas.map((d) => d.quem ?? 'eu')).size === 1
  return umaSo && (!quem || (dela !== 'eu' && dela !== 'casa' && !OUTRO_GENERO[quem]?.test(dela)))
}

// O rótulo dos ingredientes que a fila conhece ("camarão") e a palavra dos outros ("mostarda", "kiwi").
export const nomeDe = (ingrediente) => rotulosDaLista(ingrediente)[0] ?? ingrediente.replace(/s$/, '')
const CADA_INGREDIENTE = new RegExp(INGREDIENTE, 'g')
const nomesDe = (texto) => (texto.match(CADA_INGREDIENTE) ?? []).map(nomeDe)
// Quem diz que não tem alergia não falou da intolerância, da doença celíaca nem do que passa mal.
const TIPOS = [/al+er?[gj]i|anafila/, /intoleran/, /[cs]eliac/, /\baplv\b/, /\brestric/, /diabet/]
export const tiposDe = (texto) => TIPOS.filter((tipo) => tipo.test(texto)).map(String)
// A frase que diz mais do que os nomes ("camarão e dipirona", "sem cebola e sem alho") continua de pé.
function semOsNomes(dita, nomes) {
  const sobram = dita.nomes.filter((nome) => !nomes.includes(nome))
  if (sobram.length === dita.nomes.length) return [dita]
  return sobram.length > 0 || !dita.certo ? [{ ...dita, nomes: sobram }] : []
}
// Tira das ditas o que a oração desfaz: o ingrediente dito, ou tudo daquela pessoa que seja do mesmo tipo.
function tirar(ditas, oracao, { quem = deQuem(oracao), nomes = nomesDe(oracao) } = {}) {
  const tipos = tiposDe(oracao)
  return ditas.flatMap((dita) => {
    if (!mesmaPessoa(quem, dita, ditas)) return [dita]
    if (nomes.length === 0) return dita.tipos.length > 0 && dita.tipos.every((tipo) => tipos.includes(tipo)) ? [] : [dita]
    // "Ainda tem a restrição a leite?" vale para "não pode leite".
    if (tipos.length > 0 && !/\brestric/.test(oracao) && !dita.tipos.some((tipo) => tipos.includes(tipo))) return [dita]
    return semOsNomes(dita, nomes)
  })
}
// Tira só das que `cabe` aceita; as outras ficam onde estavam.
function tirarDas(ditas, cabe, oracao, opcoes) {
  const restam = tirar(ditas.filter(cabe), oracao, opcoes)
  return ditas.flatMap((dita) => (cabe(dita) ? restam.filter((outra) => outra.mensagem === dita.mensagem) : [dita]))
}

// Logo depois da declaração, na fala seguinte ou no fim da mesma, a frase curta basta, desde que não diga mais nada: em "capricha hein, tô brincando", a
// brincadeira é outra, e "é brincadeira viu" é espanto.
const RECHEIO = new RegExp(`\\b(?:${RISO}|a|era|foi|to|tou|tava|estava|estou|mas|ah|opa|eu|viu|gente|moca|so|desculp\\w*)\\b`, 'g')
export const semRecheio = (fala) => (fala.replace(RECHEIO, ' ').match(/\w+/g) ?? []).join(' ')
const BRINCADEIRA = /^(?:(?:mentira+|mentirinha|brincadeir\w*|brinks|brincando|brinquei|zoando|zuando|zoeira|zuera)(?: |$))+$/
const eBrincadeira = (fala) => !fala.includes('?') && BRINCADEIRA.test(semRecheio(fala))
const eJaPassou = (fala) => !fala.includes('?') && semRecheio(fala) === 'ja passou'
// A declaração sem mais nada ("camarão me faz mal"): é dela que a brincadeira fala. Em "não esquece senão eu brigo kkk", a brincadeira é a briga.
export const soDizIsso = (fala) => soDeclara(fala) || (oracoesDe(fala).length === 1 && fala.match(/\w+/g).length <= 6)
export function desfeitaNaMesmaFala(fala) {
  const [dita, depois, mais] = oracoesDe(fala)
  return Boolean(depois) && !mais && ((soDizIsso(dita) && eBrincadeira(depois)) || (soDeclara(dita) && eJaPassou(depois)))
}
// "Mentira!" depois de "Fica R$ 200" é do preço; depois de "Anotado!", é da alergia.
const SO_ANOTOU = /^\W*(?:(?:anot\w+|ok\w*|certo|certinho|pode|deixar|combinad\w*|beleza|blz|entend\w+|perfeito|tudo|bem|ta|bom|obrigad\w+|por|pela|informar|avis\w+|vou|ja|a|o|aqui|cozinha|equipe)(?:\W+|$))+$/

// A loja pergunta "Você ainda tem alergia a camarão?" e a resposta inteira diz que não.
const RESPONDE_QUE_NAO = new RegExp('^\\W*(?:(?:gracas\\s+a\\s+deus|felizmente|ah|olha|entao|ja)\\s+)*(?:(?:(?:n|nao)(?:\\s+(?:tenho|tem|sou|e|eh))?(?:\\s+mais)?(?:\\s+nao)?|(?:tenho|tem|sou)(?:\\s+mais)?\\s+(?:n|nao)|(?:(?:ja|a|minha|alergia)\\s+)*(?:passou|sumiu|acabou|sarou|curou|sarei|curei)'
  + `|(?:(?:o|a|meu|minha)\\s+)?${MEDICO}\\s+(?:ja\\s+)?liberou(?:\\s+mes\\s+passado)?|ja\\s+(?:foi\\s+)?liberad[oa])(?:\\s+(?:gracas\\s+a\\s+deus|amem|felizmente|obrigad\\w+|viu))*)\\W*$`)
// Sozinhos não respondem: "graças a Deus", "melhorei", "pode pôr".
const ACOMPANHA = /^\W*(?:gracas\s+a\s+deus|amem|felizmente|obrigad\w+|valeu|melhorei)\W*$/
const COME_DE_TUDO = /\bcom(?:o|er)\s+(?:de\s+)?tudo\b/
// "Da última vez você disse que tem alergia a camarão. Ainda tem?" e "… alergia a camarão? Só pra confirmar".
const SO_AINDA = /^\W*(?:(?:voce|vc|e)\s+)*(?:ainda|continua)(?:\s+(?:tem|e|eh|esta|com|assim|alergic\w*))*\W*$/
const SO_COMPLETA = /^(?:\W*\b(?:so|pra|para|por|favor|confirmar|anotar|saber|garantir|atualizar|aqui|no|o|cadastro|obrigad\w+)\b)+\W*$/
function perguntaDaLoja(loja) {
  const frases = (loja.match(/[^.!?\n]+[.!?]*/g) ?? []).filter((frase) => /\w/.test(frase))
  while (frases.length > 1 && SO_COMPLETA.test(frases.at(-1))) frases.pop()
  const ultima = frases.at(-1) ?? ''
  return SO_AINDA.test(ultima) ? `${frases.at(-2) ?? ''} ${ultima}` : ultima
}
// "Uma sem cebola" + "E a outra?" + "pode pôr cebola": é do outro prato. "E você?" + "pode mandar com camarão": é de outra pessoa.
const DE_OUTRO = /\be\s+(?:(?:(?:n|pr|d)?[oa]s?\s+)?(?:seus?|suas?|outr[oa]s?|del[ea]s?|d[oa]s?\s+\w+)|(?:(?:pra|para)\s+)?(?:voces?|vcs?))\b[^?]*\?/
// A oração inteira nega a alergia ao ingrediente que ela diz. "Leite de coco" não é leite, e "mais alergia a camarão, né" e "acho que não tenho mais" não afirmam.
const DE_OUTRO_TIPO = new RegExp(`${INGREDIENTE}\\s+(?:de|do|da|sem|com)\\b`)
const nega = (oracao) => nomesDe(oracao).length > 0 && !/[?]|\b(?:ne|ach[eo]i?)\b/.test(oracao) && !DE_OUTRO_TIPO.test(oracao)
  && (alergiaAcabou(oracao) || liberou(oracao) || naoTemAlergia(oracao))
const SAUDACAO = /^\W*(?:(?:oi+|ola|opa|bom|boa|dia|tarde|noite|tudo|bem|moca|gente)(?:\W+|$))*$/

// "Ops, tenho sim", "não, tenho sim", "não sei se ainda tenho", "não é brincadeira": a fala anterior não valia. Se a loja perguntou
// outra coisa no meio ("tem troco?"), não conta. "Sim" sozinho pode ser resposta ao "ok, anotado": só vale sem fala da loja ou se ela perguntou da alergia.
const DESDIZ = /\b(?:tenho|tem|sou|continuo)\s+(?:sim|ainda)\b|\b(?:sim|ainda|verdade|dizer|ops|opa|errei|mentira|brincadeira|brincando)\W+(?:(?:eu|ela|ele)\s+)?(?:tenho|tem|sou|continuo)\b|\bbrincadeira\s+nada\b|\b(?:e|eh|falando)\s+seri[oa]\b/
const SO_SIM = /^\W*(?:(?:opa|ops|errei|desculp\w*|na\s+verdade|quer\s+dizer|digo|mentira|alias|ah|pera\w*|espera)\W+)*(?:sim+|tenho|tem|sou)\W*$/
const AINDA = /\b(?:nao\s+(?:tem|e|eh|sente)\b.*\bmais|ainda|alergi\w*)\b.*[?]/
const ERA = /\b(?:era|foi)\b/
const O_NAO = /(?:\bnao\W+)+(?=(?:(?:eu|ela|ele|ainda|na\s+verdade)\s+)*(?:tenho|tem|sou|continuo)\s+(?:sim|ainda)\b)|(?:\bnao\W+)*\bnao\s*[,.!]+\s*(?=(?:(?:eu|ela|ele|ainda|na\s+verdade)\s+)*(?:tenho|sou|continuo)\b)/
const NAO_E_BRINCADEIRA = /\bnao\s+(?:(?:e|eh|era|foi|to|tou|estou|tava)\s+)?(?:brincadeira|brincando|mentira|zoeira|zoando|zuera|zuando)\b/
export function desdiz(fala, loja) {
  const daAlergia = AINDA.test(loja)
  if (loja.includes('?') && !daAlergia) return false
  const semNao = fala.replace(O_NAO, '')
  return NAO_E_BRINCADEIRA.test(fala) || (DESDIZ.test(semNao) && !/\bnao\b(?!\s+sei\b)/.test(semNao)) || (SO_SIM.test(semNao) && (!loja || daAlergia || !/\bsim/.test(fala)))
    || (!loja && eBrincadeira(fala) && !ERA.test(fala))
}

// Devolve as que continuam valendo. `ultima`: a dita da fala anterior da cliente nesta conversa. `loja`: o que a loja escreveu desde então.
// `trecho`: a última coisa que a loja escreveu, que vale para todas as respostas até ela escrever de novo.
export function desfazer(ditas, { fala, loja, ultima, trecho }) {
  if (ditas.length === 0) return ditas
  if ((ultima?.sozinha && (!loja || SO_ANOTOU.test(loja)) && eBrincadeira(fala)) || (ultima?.estado && !loja && eJaPassou(fala))) return ditas.filter((dita) => dita !== ultima)

  const oracoes = oracoesDe(fala)
  const voltam = oracoes.filter(voltouAtras).flatMap(nomesDe)
  if (voltam.length > 0 && !DE_OUTRO.test(loja) && oracoes.every((oracao) => voltouAtras(oracao) || falaDeRestricao(oracao) === null)) {
    ditas = ditas.flatMap((dita) => (dita.forte ? [dita] : semOsNomes(dita, voltam)))
  }

  const pergunta = perguntaDaLoja(loja)
  const diQueNao = (oracao) => RESPONDE_QUE_NAO.test(oracao) || (respondeQueLibera(oracao) && COME_DE_TUDO.test(oracao))
  if (perguntaSeAinda(pergunta) && oracoes.some(diQueNao) && oracoes.every((oracao) => !oracao.includes('?') && (diQueNao(oracao) || ACOMPANHA.test(oracao) || respondeQueLibera(oracao)))) {
    const dela = pergunta.replace(/\b(?:voce|vc|(?:[oa]\s+)?(?:senhora?|sra?))\b/g, 'eu').replace(/\bsua\b/g, 'minha').replace(/\bseu\b/g, 'meu')
    // "Ainda tem alergia?" é com quem está na conversa.
    // "Já passou" pode ser a crise: só acaba com a alergia dita sem mais nada.
    return tirarDas(ditas, (dita) => dita.estado || !oracoes.some((oracao) => /\b(?:passou|sumiu|acabou|sarou|curou)\b/.test(oracao)), dela, { quem: deQuem(dela) === 'alguem' ? null : deQuem(dela) })
  }

  const negadas = oracoes.filter(nega)
  const nomes = negadas.flatMap(nomesDe)
  // "Era brincadeira, não tenho" desmente a alergia; "não tenho mais, mentira" desmente o "não tenho".
  const soAcompanha = (oracao, i) => ACOMPANHA.test(oracao) || SAUDACAO.test(oracao) || semRecheio(oracao) === '' || (eBrincadeira(oracao) && (ERA.test(oracao) || oracoes.slice(i).some(nega)))
    || (respondeQueLibera(oracao) && nomesDe(oracao).every((nome) => nomes.includes(nome)))
  // "Não tenho alergia a camarão, na verdade é a amendoim": com mais alguma coisa na mensagem, fica tudo, e a faixa mostra as duas frases.
  if (!oracoes.every((oracao, i) => nega(oracao) || soAcompanha(oracao, i))) return ditas
  return negadas.reduce((ficam, oracao) => {
    // "E o irmão?" + "não tem alergia a leite": sem dizer quem, a resposta é de quem a loja perguntou.
    if (trecho.includes('?') && [null, 'alguem', 'ela', 'ele'].includes(deQuem(oracao))) return ficam
    // "Alergia a ovo", sem dizer de quem, não sai com "eu não tenho alergia a ovo": pode ser da filha.
    return tirarDas(ficam, (dita) => (alergiaAcabou(oracao) || liberou(oracao) ? dita.estado || !alergiaPassou(oracao) : dita.quem === 'eu'), oracao)
  }, ditas)
}
