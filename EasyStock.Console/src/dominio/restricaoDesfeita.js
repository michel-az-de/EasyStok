// #4219: quando a cliente diz que a restrição acabou, ou que nunca houve. Só frase fechada desfaz, e só a da mesma pessoa; o resto fica,
// porque aviso a menos é risco à saúde. Não desfazem: "não tenho mais não" (a loja perguntou se havia outra), "não tenho alergia a isso",
// "ele não tem alergia" quando a alérgica é a filha, "já posso comer?", "foi engano" (o Pix), "mentira!" (o preço).
import { ALERGIA, INGREDIENTE, PARENTE, alergiaAcabou, liberou, naoTemAlergia, oracoesDe, perguntaSeAinda } from './falaDeRestricao.js'
import { RISO, rotulosDaLista } from './sinaisDoCliente.js'

const MEDICO = '(?:medic[oa]|dra?|doutora?|pediatra|nutri\\w*|alergista|gastro\\w*)'

// De quem é: 'eu' | 'casa' ("temos", "eu e minha filha") | 'filha mais nova' | 'julia' | 'ela' | 'ele' | 'alguem' ("um dos convidados
// tem") | null (não diz).
const O_PARENTE = new RegExp(`\\b(?:minhas?|meus?|noss[oa]s?|uma?|[oa])\\s+((?:outr[oa]s?\\s+)?${PARENTE}\\w*(?:\\s+mais\\s+(?:nov|velh)[oa]|\\s+cacula)?)`)
const PELO_NOME = new RegExp(`\\b[oa]\\s+(?!${ALERGIA}|${MEDICO}\\b)(\\w{3,})\\s+(?:(?:que|tambem|ja|so)\\s+)?(?:e|eh|tem|nao|passa|fica)\\b`)
const EU = /\b(?:eu|tenho|sou|estou|to|tou|posso|voltei|sarei|curei|superei|fiquei|me|mim|minha\s+(?:alergi|intoler|restri)\w*)\b/
export function deQuem(oracao) {
  const parente = O_PARENTE.exec(oracao)?.[1]
  if (/\b(?:temos|somos|podemos|em casa|todo mundo|a gente|familia)\b/.test(oracao) || (parente && /\b(?:eu|tenho|sou)\b/.test(oracao))) return 'casa'
  if (parente) return parente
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
// Tira das ditas o que a oração desfaz: o ingrediente dito, ou tudo daquela pessoa.
function tirar(ditas, oracao, quem = deQuem(oracao)) {
  const nomes = (oracao.match(CADA_INGREDIENTE) ?? []).map(nomeDe)
  const celiaca = /[cs]eliac/.test(oracao)
  return ditas.flatMap((dita) => {
    if (!mesmaPessoa(quem, dita, ditas) || (celiaca && !/[cs]eliac/.test(dita.declara))) return [dita]
    if (nomes.length === 0) return []
    const sobram = dita.nomes.filter((nome) => !nomes.includes(nome))
    if (sobram.length === dita.nomes.length) return [dita]
    // A frase que diz mais do que os nomes ("camarão e dipirona") continua de pé.
    return sobram.length > 0 || !dita.certo ? [{ ...dita, nomes: sobram }] : []
  })
}

// Logo depois da declaração, na fala seguinte ou no fim da mesma, a frase curta basta: "mentira kkk", "já passou".
const RECHEIO = new RegExp(`\\b(?:${RISO}|a|o|e|eu|era|foi|to|tou|tava|estava|estou|mas|ah|opa|ja|isso|el[ae]|hoje|agora|viu|gente|moca|so|tudo|ate|gracas|deus|porem|um|susto)\\b`, 'g')
export const semRecheio = (fala) => (fala.replace(RECHEIO, ' ').match(/\w+/g) ?? []).join(' ')
const BRINCADEIRA = /^(?:(?:mentira+|mentirinha|brincadeir\w*|brinks|brincando|brinquei|zoando|zuando|zoeira|zuera)(?: |$))+$/
const PASSOU = /^(?:passou|sumiu|curou|sarou|sarei|curei)?$/
const eBrincadeira = (oracao) => !oracao.includes('?') && BRINCADEIRA.test(semRecheio(oracao))
const eJaPassou = (oracoes) => oracoes.every((oracao) => !oracao.includes('?') && PASSOU.test(semRecheio(oracao))) && oracoes.some((oracao) => semRecheio(oracao) !== '')
const E_SERIO = /\b(?:verdade|serio|alergi\w*|mal)\b/
export function desfeitaNaMesmaFala(fala) {
  const oracoes = oracoesDe(fala)
  return oracoes.length === 2 && (eBrincadeira(oracoes[1]) || eJaPassou(oracoes.slice(1)))
}
// "Mentira!" depois de "Fica R$ 200" é do preço; depois de "Anotado!", é da alergia.
const SO_ANOTOU = /^\W*(?:(?:anot\w+|ok\w*|certo|certinho|pode|deixar|combinad\w*|beleza|blz|entend\w+|perfeito|tudo|bem|ta|bom|obrigad\w+|por|pela|informar|avis\w+|vou|ja|a|o|aqui|cozinha|equipe)(?:\W+|$))+$/

// A loja pergunta "Você ainda tem alergia a camarão?" e a resposta inteira diz que não.
const RESPONDE_QUE_NAO = new RegExp('^\\W*(?:(?:(?:n|nao)(?:\\s+(?:tenho|tem|sou|e|eh))?(?:\\s+mais)?(?:\\s+nao)?|(?:(?:ja|a|minha|alergia)\\s+)*(?:passou|sumiu|acabou|sarou|curou|sarei|curei)'
  + `|(?:(?:o|a|meu|minha)\\s+)?${MEDICO}\\s+(?:ja\\s+)?liberou(?:\\s+mes\\s+passado)?|ja\\s+(?:foi\\s+)?liberad[oa])(?:\\s+(?:gracas\\s+a\\s+deus|amem|felizmente|obrigad\\w+|viu))*|gracas\\s+a\\s+deus|amem|felizmente|obrigad\\w+|valeu)\\W*$`)
const SO_AGRADECE = /^\W*(?:gracas\s+a\s+deus|amem|felizmente|obrigad\w+|valeu)\W*$/
// Com isto em outra oração, a frase não é tão fechada assim: "não tenho mais alergia, só passo mal".
const RESSALVA = /\b(?:mal|pior\w*|ainda|cuidado|evit\w+|so|somente|apenas|menos|exceto|tirando|sera|ne|certo)\b/

// Devolve as que continuam valendo. `ultima`: a dita da fala anterior da cliente nesta conversa. `loja`: o que a loja escreveu desde então.
export function desfazer(ditas, { fala, loja, ultima }) {
  if (ditas.length === 0) return ditas
  const oracoes = oracoesDe(fala)
  const brincou = (!loja || SO_ANOTOU.test(loja)) && oracoes.some(eBrincadeira) && !E_SERIO.test(fala)
  if (ultima && (brincou || (!loja && eJaPassou(oracoes)))) return ditas.filter((dita) => dita !== ultima)

  const pergunta = (loja.match(/[^.!?\n]+[.!?]*/g) ?? []).at(-1) ?? ''
  if (perguntaSeAinda(pergunta) && oracoes.every((oracao) => !oracao.includes('?') && RESPONDE_QUE_NAO.test(oracao)) && !oracoes.every((oracao) => SO_AGRADECE.test(oracao))) {
    const dela = pergunta.replace(/\b(?:voce|vc)\b/g, 'eu').replace(/\bsua\b/g, 'minha').replace(/\bseu\b/g, 'meu')
    // "Ainda tem alergia?" é com quem está na conversa.
    return tirar(ditas, dela, deQuem(dela) === 'alguem' ? null : deQuem(dela))
  }

  const maisUma = /\b(?:mais|outr[ao]s?|alem)\b/.test(loja)
  const desfaz = (oracao) => !oracao.includes('?') && !oracoes.some((outra) => outra !== oracao && RESSALVA.test(outra)) && !/\b(?:isso|ne|sera|certo)\b/.test(oracao)
    && (alergiaAcabou(oracao) || liberou(oracao)
      || (naoTemAlergia(oracao) && deQuem(oracao) === 'eu' && !/\b(?:mais|nenhum\w*|outr[ao]s?)\b/.test(oracao) && !(maisUma && !oracao.match(CADA_INGREDIENTE))))
  return oracoes.filter(desfaz).reduce((ficam, oracao) => tirar(ficam, oracao), ditas)
}
