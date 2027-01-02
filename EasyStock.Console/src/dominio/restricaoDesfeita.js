// #4219: quando a cliente diz que a restrição acabou, ou que nunca houve. Só frase fechada desfaz, e só a da mesma pessoa ("sem cebola" volta com "pode pôr cebola"); o resto fica,
// porque aviso a menos é risco à saúde. Não desfazem: "não tenho mais não" (a loja perguntou se havia outra), "não tenho alergia a isso",
// "ele não tem alergia" quando a alérgica é a filha, "já posso comer?", "foi engano" (o Pix), "mentira!" (o preço).
import { ALERGIA, INGREDIENTE, PARENTE, alergiaAcabou, falaDeRestricao, liberou, naoTemAlergia, oracoesDe, perguntaDeAlergia, perguntaSeAinda, respondeQueLibera, voltouAtras } from './falaDeRestricao.js'
import { RISO, rotulosDaLista } from './sinaisDoCliente.js'

const MEDICO = '(?:medic[oa]|dra?|doutora?|pediatra|nutri\\w*|alergista|gastro\\w*)'

// De quem é: 'eu' | 'casa' ("temos", "eu e minha filha") | 'filha mais nova' | 'julia' | 'ela' | 'ele' | 'alguem' ("um dos convidados
// tem") | null (não diz).
const O_PARENTE = new RegExp(`\\b(?:minhas?|meus?|noss[oa]s?|uma?|[oa])\\s+((?:outr[oa]s?\\s+)?${PARENTE}\\w*(?:\\s+mais\\s+(?:nov|velh)[oa]|\\s+cacula)?)`)
const PELO_NOME = new RegExp(`\\b[oa]\\s+(?!${ALERGIA}|${MEDICO}\\b)(\\w{3,})\\s+(?:(?:que|tambem|ja|so)\\s+)?(?:e|eh|tem|nao|passa|fica)\\b`)
// "A alergia dela passou", "a alergia da Julia passou".
const ALERGIA_DE = new RegExp(`${ALERGIA}(?:\\s+(?:a|ao|aos|as)\\s+${INGREDIENTE})?\\s+d(?:(el[ae])|[oa]s?\\s+(?!${INGREDIENTE}|eu\\b)(\\w{2,}))\\b`)
const EU = /\b(?:eu|tenho|sou|estou|to|tou|posso|voltei|sarei|curei|superei|fiquei|me|mim|minha\s+(?:alergi|intoler|restri)\w*)\b/
export function deQuem(oracao) {
  const parente = O_PARENTE.exec(oracao)?.[1]
  if (/\b(?:temos|somos|podemos|em casa|todo mundo|a gente|familia)\b/.test(oracao) || (parente && /\b(?:eu|tenho|sou)\b/.test(oracao))) return 'casa'
  if (parente) return parente
  const dela = ALERGIA_DE.exec(oracao)
  if (dela) return dela[1] ?? dela[2]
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

// Logo depois da declaração, na fala seguinte ou no fim da mesma, a frase curta basta: "mentira kkk", "já passou".
const RECHEIO = new RegExp(`\\b(?:${RISO}|a|o|e|eu|era|foi|to|tou|tava|estava|estou|mas|ah|opa|ja|isso|el[ae]|hoje|agora|viu|gente|moca|so|tudo|ate|gracas|deus|porem|um|susto)\\b`, 'g')
export const semRecheio = (fala) => (fala.replace(RECHEIO, ' ').match(/\w+/g) ?? []).join(' ')
const BRINCADEIRA = /^(?:(?:mentira+|mentirinha|brincadeir\w*|brinks|brincando|brinquei|zoando|zuando|zoeira|zuera)(?: |$))+$/
const PASSOU = /^(?:passou|sumiu|curou|sarou|sarei|curei)?$/
const eBrincadeira = (oracao) => !oracao.includes('?') && BRINCADEIRA.test(semRecheio(oracao))
const eJaPassou = (oracoes) => oracoes.every((oracao) => !oracao.includes('?') && PASSOU.test(semRecheio(oracao))) && oracoes.some((oracao) => semRecheio(oracao) !== '')
// "Comi camarão e me deu alergia, mas já passou": passou a crise. "Tenho alergia" + "já passou": acabou a alergia.
const REACAO = /\b(?:deu|dei|tive|teve|tivemos|fiquei|ficou|passei|passou|comi|comeu|senti|sentiu|atacou|passando|inch\w+|empol\w+|vomit\w+|vermelh\w+|cocando|coceiras?)\b/
export const eEstado = (fala) => tiposDe(fala).length > 0 && !REACAO.test(fala)
const E_SERIO = /\b(?:verdade|serio|alergi\w*|mal)\b/
export function desfeitaNaMesmaFala(fala) {
  const oracoes = oracoesDe(fala)
  return oracoes.length === 2 && (eBrincadeira(oracoes[1]) || (eEstado(oracoes[0]) && eJaPassou(oracoes.slice(1))))
}
const liberaTambem = (oracao) => !oracao.includes('?') && (/^(?:desculp\w*|perdao)?$/.test(semRecheio(oracao)) || voltouAtras(oracao) || respondeQueLibera(oracao))
// "Era brincadeira" e "tô brincando" são do que ela mesma disse; só "mentira!" e "é brincadeira viu" também são espanto.
const DE_SI = /\b(?:era|foi|to|tou|estou|tava|estava)\s+(?:\w+\s+){0,2}?(?:mentir|brinca|brinks|zoa|zua|zoe|zue)\w*|\bbrinquei\b/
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
// Com isto em outra oração, a frase não é tão fechada assim: "não tenho mais alergia, só passo mal".
const RESSALVA = /\b(?:mal|pior\w*|ainda|cuidado|evit\w+|so|somente|apenas|menos|exceto|tirando|sera|ne|certo)\b/

// "Uma sem cebola" + "E a outra?" + "pode pôr cebola": é do outro prato.
const DE_OUTRO = /\be\s+(?:(?:n|pr|d)?[oa]s?\s+)?(?:seus?|suas?|outr[oa]s?|del[ea]s?|d[oa]s?\s+\w+|(?:pra|para)\s+(?:voces?|vcs?))\b[^?]*\?/
// Devolve as que continuam valendo. `ultima`: a dita da fala anterior da cliente nesta conversa. `loja`: o que a loja escreveu desde então.
export function desfazer(ditas, { fala, loja, ultima }) {
  if (ditas.length === 0) return ditas
  const oracoes = oracoesDe(fala)
  // "É brincadeira viu, tudo leva queijo" e "mentira, vocês entregam aqui?" são espanto: com ele, só cabe o que também libera.
  const brincou = (!loja || SO_ANOTOU.test(loja)) && oracoes.some(eBrincadeira) && !E_SERIO.test(fala) && oracoes.every((oracao) => eBrincadeira(oracao) || liberaTambem(oracao) || (DE_SI.test(fala) && falaDeRestricao(oracao) === null))
  if (ultima && (brincou || (!loja && ultima.estado && eJaPassou(oracoes)))) return ditas.filter((dita) => dita !== ultima)

  const voltam = oracoes.filter(voltouAtras).flatMap(nomesDe)
  if (voltam.length > 0 && !DE_OUTRO.test(loja) && oracoes.every((oracao) => voltouAtras(oracao) || falaDeRestricao(oracao) === null)) {
    ditas = ditas.flatMap((dita) => (dita.forte ? [dita] : semOsNomes(dita, voltam)))
  }

  const pergunta = perguntaDaLoja(loja)
  const diQueNao = (oracao) => RESPONDE_QUE_NAO.test(oracao) || (respondeQueLibera(oracao) && COME_DE_TUDO.test(oracao))
  if (perguntaSeAinda(pergunta) && oracoes.some(diQueNao) && oracoes.every((oracao) => !oracao.includes('?') && (diQueNao(oracao) || ACOMPANHA.test(oracao) || respondeQueLibera(oracao)))) {
    const dela = pergunta.replace(/\b(?:voce|vc)\b/g, 'eu').replace(/\bsua\b/g, 'minha').replace(/\bseu\b/g, 'meu')
    // "Ainda tem alergia?" é com quem está na conversa.
    return tirar(ditas, dela, { quem: deQuem(dela) === 'alguem' ? null : deQuem(dela) })
  }

  // "E a ovo, tem alergia?" + "não tenho alergia": a resposta é sobre o ovo. Sem ingrediente na pergunta, não se sabe: o que foi dito fica.
  const perguntou = (loja.match(/[^.!?\n]+[?]/g) ?? []).findLast(perguntaDeAlergia)
  const desfaz = (oracao) => !oracao.includes('?') && !oracoes.some((outra) => outra !== oracao && RESSALVA.test(outra)) && !/\b(?:isso|ne|sera|certo)\b/.test(oracao)
    && (alergiaAcabou(oracao) || liberou(oracao)
      || (naoTemAlergia(oracao) && deQuem(oracao) === 'eu' && !/\b(?:mais|nenhum\w*|outr[ao]s?)\b/.test(oracao)))
  return oracoes.filter(desfaz).reduce((ficam, oracao) => {
    const acabou = alergiaAcabou(oracao) || liberou(oracao)
    const nomes = nomesDe(oracao).length > 0 || !perguntou ? nomesDe(oracao) : nomesDe(perguntou)
    if (perguntou && nomes.length === 0 && (!acabou || /\b(?:mais|outr[ao]s?|alem)\b/.test(perguntou))) return ficam
    // "Alergia a ovo", sem dizer de quem, não sai com "eu não tenho alergia": pode ser da filha.
    const fora = acabou ? [] : ficam.filter((dita) => dita.quem !== 'eu')
    const restam = tirar(ficam.filter((dita) => !fora.includes(dita)), oracao, { nomes })
    return ficam.flatMap((dita) => (fora.includes(dita) ? [dita] : restam.filter((outra) => outra.mensagem === dita.mensagem)))
  }, ditas)
}
