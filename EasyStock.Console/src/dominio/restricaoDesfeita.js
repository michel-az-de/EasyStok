// #4219: quando a cliente diz que a restrição acabou, ou que nunca houve. Só o que não deixa dúvida desfaz; o resto fica, porque aviso
// a menos é risco à saúde. Não desfazem: "não tenho mais não" (a loja perguntou se havia outra), "não tenho alergia a isso", "ele não tem
// alergia" quando a alérgica é a filha, "já posso comer?", "foi engano" (o Pix), "mentira!" (o preço).
import { INGREDIENTE, PARENTE, falaDeRestricao } from './falaDeRestricao.js'
import { RISO, rotulosDaLista } from './sinaisDoCliente.js'

const SAUDE = '(?:alergi[ac]\\w*|intoleran\\w*|[cs]eliac\\w*|aplv|restric\\w*)'
const TEM_SAUDE = new RegExp(`\\b${SAUDE}`)
const SARAR = '(?:passou|sumiu|acabou|curou|sarou)'
const LIBERAR = '(?:liber(?:ou|ad[ao]s?|aram))'
const MEDICO = '(?:medic[oa]|dra?|doutora?|pediatra|nutri\\w*|alergista|gastro\\w*)'

// De quem é: 'eu' | "minha filh" | "meu marid" | 'julia' | 'ela' | 'ele' | null (não dá para saber).
const MEU_PARENTE = new RegExp(`\\b(minha|meu)s?\\s+(${PARENTE})`)
const PELO_NOME = new RegExp(`\\b[oa]\\s+(?!${SAUDE}|${MEDICO})(\\w{3,})\\s+(?:(?:que|tambem|ja|so)\\s+)?(?:e|eh|tem|nao|passa|fica)\\b`)
const EU = /\b(?:tenho|sou|estou|to|tou|posso|voltei|sarei|curei|superei|fiquei|me|mim|minha\s+(?:alergi|intoler|restri))/
export function deQuem(oracao) {
  const parente = MEU_PARENTE.exec(oracao)
  // "Eu e minha filha temos alergia": das duas.
  if (parente) return /\b(?:eu|temos|somos)\b/.test(oracao) ? null : `${parente[1]} ${parente[2]}`
  if (EU.test(oracao)) return 'eu'
  return (/\b(el[ae])\b/.exec(oracao) ?? PELO_NOME.exec(oracao))?.[1] ?? null
}
const genero = (quem) => (/^(?:minha|ela)/.test(quem ?? '') ? 'ela' : /^(?:meu|ele)/.test(quem ?? '') ? 'ele' : quem)
// Sem nome ou só com "ela", desfaz quando não há outra pessoa com quem confundir.
function mesmaPessoa(quem, dita, ditas) {
  if (quem && quem === dita.quem) return true
  const citadas = [...new Set(ditas.map((d) => d.quem).filter(Boolean))]
  if (!quem) return citadas.length <= 1
  if (!dita.quem) return citadas.every((citada) => citada === quem)
  const doGenero = citadas.filter((citada) => genero(citada) === genero(quem))
  return [quem, dita.quem].some((q) => q === genero(q)) && doGenero.length === 1 && doGenero[0] === dita.quem
}

// O rótulo dos ingredientes que a fila conhece ("camarão") e a palavra dos outros ("mostarda", "kiwi").
export const nomeDe = (ingrediente) => rotulosDaLista(ingrediente)[0] ?? ingrediente.replace(/s$/, '')
const TEM_INGREDIENTE = new RegExp(`\\b${INGREDIENTE}`)
const CADA_INGREDIENTE = new RegExp(`\\b${INGREDIENTE}`, 'g')
const A_ALGO = new RegExp(`${SAUDE}\\s+(?:a|ao|aos|as|de|com)\\s+(?!nada\\b|nenhum|isso\\b|noss[ao]\\b)(\\w+)`)
// Tira das ditas o que a oração desfaz: o ingrediente dito, ou tudo daquela pessoa.
function tirar(ditas, oracao, quem) {
  const nomes = (oracao.match(CADA_INGREDIENTE) ?? [A_ALGO.exec(oracao)?.[1]]).filter(Boolean).map(nomeDe)
  const celiaca = /[cs]eliac/.test(oracao)
  return ditas.flatMap((dita) => {
    if (!mesmaPessoa(quem, dita, ditas) || (celiaca && !/[cs]eliac/.test(dita.fala))) return [dita]
    if (nomes.length === 0) return []
    const fora = (nome) => !nomes.includes(nome)
    const sobram = dita.nomes.filter(fora)
    return sobram.length === dita.nomes.length ? [dita] : sobram.length > 0 ? [{ ...dita, nomes: sobram, itens: dita.itens.filter(fora) }] : []
  })
}

// Logo depois da declaração, na fala seguinte ou no fim da mesma, a frase curta basta: "mentira kkk", "já passou".
const RECHEIO = new RegExp(`\\b(?:${RISO}|a|o|e|eu|era|foi|to|tou|tava|estava|estou|mas|ah|opa|ja|isso|el[ae]|hoje|agora|viu|gente|moca|so|tudo|ate|gracas|deus|porem)\\b`, 'g')
export const semRecheio = (fala) => (fala.replace(RECHEIO, ' ').match(/\w+/g) ?? []).join(' ')
const BRINCADEIRA = '(?:mentira+|mentirinha|brincadeir\\w*|brinks|brincando|brinquei|zoando|zuando|zoeira|zuera|sqn)'
const BRINCOU = new RegExp(`^${BRINCADEIRA}(?: ${BRINCADEIRA})*$|^que nao$`)
// "Mentira kkk to brincando, quero 2": dito assim, vale com o resto do pedido junto.
const ERA_BRINCADEIRA = new RegExp(`(?<!\\b(?:nao|nunca)\\s)\\b(?:to|tou|estou|tava|estava|era|foi)\\s+(?:so\\s+|tudo\\s+)?${BRINCADEIRA}\\b(?!\\s+(?:que|d[aoe]s?)\\b)`)
const PASSOU = new RegExp(`^(?:${SARAR}|sarei|curei|superou|superei|(?:${MEDICO} )?${LIBERAR})$`)
const oracoesDe = (fala) => fala.split(/[.!?;,\n]+/).map(semRecheio).filter(Boolean)
export const desfeitaNaMesmaFala = (fala) => oracoesDe(fala).slice(1).some((oracao) => BRINCOU.test(oracao) || PASSOU.test(oracao) || /^(?:nao|n) tem mais$/.test(oracao))
// "Mentira!" depois de "Fica R$ 200" é do preço; depois de "Anotado!", é da alergia.
const SO_ANOTOU = /^\W*(?:(?:anot\w+|ok\w*|certo|certinho|pode deixar|combinad\w*|beleza|blz|entend\w+|perfeito|tudo bem|ta bom|obrigad\w+|por|pela|informar|avisar|avis\w+|vou|ja|a|o|aqui|cozinha|equipe)\b\W*)+$/
const MAIS_UMA = /\b(?:mais|outr[ao]s?|alem)\b/

// A loja pergunta se ainda é assim e a resposta desliga o aviso, também em outra conversa. "Ainda tem alergia?" se responde "não";
// "ainda não pode leite?", "pode sim"; "continua sem glúten?", "não mais" (ali "não" e "pode" querem dizer que continua).
const AINDA = /\b(?:ainda|continua\w*|segue\w*|persiste)\b/
const NAO_PODE_ISSO = new RegExp(`\\bnao\\s+(?:\\w+\\s+)?(?:pod|com[ei]|tom|beb|consom).*\\b${INGREDIENTE}`)
const SEM_ISSO = new RegExp(`\\b(?:sem|tir\\w+|evit\\w+)\\b.*\\b${INGREDIENTE}`)
const DISSE_NAO = /^(?:(?:n+|n+a+o+|na+um|nops?)\b ?)+(?:(?:tenho|tem|sou|e|mais|nao|precisa|passou|sarou|sarei|curou|curei|liberou)\b ?)*$/
const JA_PODE = /^(?:(?:ja|agora) )?(?:pod\w+|poss\w+|com[oe]m?\w*|tom[oa]m?) (?:sim|normal|tudo|de tudo)\b/
const NAO_MAIS = /^(?:nao|n) (?:precisa )?mais\b/
const acabou = (pergunta, oracoes) => oracoes.some((oracao) => PASSOU.test(oracao))
  || (NAO_PODE_ISSO.test(pergunta) ? oracoes.some((oracao) => JA_PODE.test(oracao))
    : SEM_ISSO.test(pergunta) ? NAO_MAIS.test(oracoes[0]) : TEM_SAUDE.test(pergunta) && !/\bnao\b/.test(pergunta) && DISSE_NAO.test(oracoes[0]))

// A qualquer tempo, nunca em pergunta: diz que não tem MAIS, que passou, que o médico liberou, ou nega o próprio ingrediente.
const COISA = '(?:(?:o|a|os|as|de|do|da|essa|esse|nenhuma?)\\s+)*'
const CONSUMIR = '(?:comer|beber|tomar|consumir)'
const DESFAZ = [
  `\\b(?:nao|n)\\s+(?:tenho|temos|tem|sou|somos|e)\\s+mais\\s+${COISA}(?:alergia|alergic[ao]|intolerancia|intolerante|[cs]eliac[ao]|restricao|aplv)\\b`,
  `\\b(?:nao|n)\\s+(?:tenho|temos|tem|sou|somos|e)\\s+(?:${COISA}${SAUDE})\\s+(?:a|ao|aos|as|de|com)\\s+${INGREDIENTE}`,
  `\\b${SAUDE}(?:\\s+\\w+){0,4}?\\s+(?:ja\\s+)?(?:${SARAR}|(?:era|foi)\\s+(?:so\\s+)?${BRINCADEIRA}|(?:deu|foi)\\s+(?:negativ\\w+|descart\\w+))\\b`,
  `\\b(?:sarou|sarei|curou|curei|superou|superei|descart\\w+|livre|livrei|livrou)\\s+(?:se\\s+)?${COISA}${SAUDE}`,
  `\\b(?:(?:ja|agora)\\s+(?:posso|podemos|pode)|volt(?:ei|ou|amos)\\s+a|${LIBERAR}(?:\\s+(?:pra|para))?)\\s+(?:${CONSUMIR}\\s+)?${COISA}${INGREDIENTE}`,
].map((padrao) => new RegExp(padrao))
const RESSALVA = /\b(?:so|somente|apenas|alem|menos|exceto|tirando|fora|mas|porem|ainda|cuidado|pior\w*)\b/
const SO_CONFIRMA = /^\W*(?:\w+|nao e|e isso)\W*$/
const NEGA_LIBERAR = /\b(?:nao|n|nem|nunca)\s+(?:\w+\s+)?(?:posso|podemos|pode|liber|volt)/

// Devolve o que continua valendo e `resto`: a fala sem as orações que desfazem ("não sou mais alérgica a leite, agora é camarão").
// `ultima`: a dita da fala anterior da cliente nesta conversa. `loja`: o que a loja escreveu desde então.
export function desfazer(ditas, { fala, loja, ultima }) {
  const fica = { ditas, resto: fala }
  if (ditas.length === 0) return fica
  const curta = semRecheio(fala)
  const lojaFalaDisso = TEM_SAUDE.test(loja) && !MAIS_UMA.test(loja)
  const logoDepois = (BRINCOU.test(curta) && (!loja || lojaFalaDisso || SO_ANOTOU.test(loja))) || (PASSOU.test(curta) && (!loja || lojaFalaDisso))
  const semUltima = () => ditas.filter((dita) => dita !== ultima)
  if (ultima && logoDepois) return { ditas: semUltima(), resto: '' }
  if (ultima && !fala.includes('?') && !RESSALVA.test(fala) && ERA_BRINCADEIRA.test(fala)) {
    return { ditas: semUltima(), resto: fala.split(/(?<=[,.!;\n])/).filter((oracao) => !ERA_BRINCADEIRA.test(oracao)).join('') }
  }

  // Com duas perguntas, o "não" é da última.
  const ainda = (loja.match(/[^.!?\n]+[.!?\n]*/g) ?? []).filter((frase) => frase.includes('?')).at(-1)?.replace(/,?\s*(?:ne|certo)\s*(?=[?])/, '').split(',').at(-1)
  const semDuvida = !fala.includes('?') && ![RESSALVA, AINDA, NEGA_LIBERAR, TEM_INGREDIENTE].some((padrao) => padrao.test(fala)) && !falaDeRestricao(fala)
  if (ainda && AINDA.test(ainda) && semDuvida && acabou(ainda, oracoesDe(fala))) {
    const daCliente = ainda.replace(/\bsua\b/g, 'minha').replace(/\bseu\b/g, 'meu').replace(/\b(?:voce|vc)\b/g, 'eu tenho')
    return { ditas: tirar(ditas, daCliente, deQuem(daCliente.replace(/\beu tenho\b(?=.*\bminha\b|.*\bmeu\b)/, ''))), resto: '' }
  }

  let restam = ditas
  const resto = (fala.match(/[^.!?;\n]+[.!?;\n]*/g) ?? []).flatMap((frase) => {
    if (RESSALVA.test(frase) || (loja && MAIS_UMA.test(loja) && !TEM_INGREDIENTE.test(frase))) return [frase]
    const oracoes = frase.split(/(?<=,)/)
    // "Não tenho mais alergia, pode mandar o de camarão?": a pergunta é só a última oração.
    const pergunta = frase.includes('?') && (/\bsera\b/.test(frase) || SO_CONFIRMA.test(oracoes.at(-1)) ? oracoes : oracoes.slice(-1))
    return oracoes.filter((oracao) => {
      if ((pergunta && pergunta.includes(oracao)) || NEGA_LIBERAR.test(oracao) || !DESFAZ.some((padrao) => padrao.test(oracao))) return true
      restam = tirar(restam, oracao, deQuem(oracao) ?? deQuem(frase))
      return false
    })
  }).join('')
  return { ditas: restam, resto }
}
