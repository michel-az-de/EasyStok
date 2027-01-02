// #4219: o que UMA fala da cliente conta sobre comida que alguém não pode ou não quer. Folha do domínio: recebe o texto já sem acento e
// em minúscula. Na dúvida, conta: aviso a mais incomoda, a menos fere. Responde de quem é a restrição:
//  'pessoa': alergia, doença, sintoma e ordem médica ("o médico proibiu queijo"), dela ou de quem vai comer. Vale em outra conversa;
//  'pedido': o que ela não quer naquela comida ("s/ cebola", "aqui a gente não come carne"). Vale até a conversa ser concluída.

// "s/ cebola", "sem-cebola", "sem *cebola*", "ñ posso c/ camarão". "S/n" e "s/ número" são de endereço.
export const porExtenso = (fala) => fala.replace(/[*_~]/g, '').replace(/[^\S\n]{2,}/g, ' ').replace(/\bs\s?\/\s*(?!num)(?=\w{3})|\bsem-(?=\w)/g, 'sem ')
  .replace(/\bc\s?\/\s*(?=\w{3})/g, 'com ').replace(/\b(?:n+|na+um|num|nun)\s+(?=(?:\w+\s+)?(?:pod|poss|com[eo]\b|consi?g|toler))/g, 'nao ')

// Lista fechada de propósito: com um destes, o aviso fica até o fim da conversa. "Sem" e palavra de fora da lista continua acendendo
// nas três últimas falas, como sempre (`pareceComposicao`).
const EXATOS = 'abacate|acai|acelga|acerola|acucar|aipim|alface|alho|aliche|ameixa|amora|anchova|arroz|atum|avela|aveia|azeite|bacon|banana|batata|cacau|cafe|caju|canela|caqui|caranguejo|carne|centeio|cereja|chia|cevada|chocolate|chuchu|xuxu|coco|coentro|cominho'
  + '|couve|creme|curry|doce|ervilha|feijao|figado|figo|framboesa|frango|goiaba|fritura|gengibre|gordura|hortela|inhame|iogurte|jaca|jilo|kiwi|lactose|lagosta|laranja|leite|lentilha|limao|linhaca|louro|lula|maca|macadamia|mamao|mandioca|manga|manteiga|maracuja|mel|melancia|melao|merluza|mexerica|mexilhao|milho|molho|morango|mortadela'
  + '|nata|noz|nozes|oleo|oregano|ostra|ovo|palmito|parmesao|passas|peixe|pepino|pera(?!\\s+(?:ai|la)\\b)|peru|pessego|pesto|picles|pimenta|pimentao|pinhao|pistache|pitaya|polvo|porco|quiabo|quinoa|ricota|rucula|sal|salame|salmao|salsa|salsinha|sardinha'
  + '|siri|sodio|soja|tamara|tangerina|tapioca|tempero|tilapia|tofu|tomate|tomilho|trigo|uva|vagem|vinagre|vinho'
const RADICAIS = 'abacax|abobor|abobrinh|acafr|alcaparr|alcool|amendo|aspartam|azeiton|bacalhau|berinjel|beterrab|brocol|cafein|calabres|camar[ao]|castanh|catupir|cebol|cenour'
  + '|champi[gn]|cheddar|cheiro verde|cogumel|conservant|corant|crustace|embutid|espinafr|farinha|frutos do mar|gergeli|glutamat|glute[nm]|gorgonzol|grao de bico|laticini'
  + '|linguic|maionese|manjeric|margarin|marisc|mostard|mu[csz]+arel|presunt|provolon|queij|repolh|requeij|salsich|shimej|shitak|shoyu|sulfit'
export const INGREDIENTE = `\\b(?:(?:${EXATOS})(?:s|es)?\\b|(?:${RADICAIS})\\w*)`
// Entre o gatilho e o ingrediente: "sem nenhum camarão", "não posso nada de leite". "Sem o de camarão" é o prato que faltou.
const ATE_O_INGREDIENTE = `\\s+(?!(?:o|a|os|as)\\s+(?:de|do|da|com)\\s)(?:(?:o|a|os|as|um|uma|de|do|da|dos|das|com|mais|muit[oa]|tant[oa]|nada|nem|nunca|nenhum\\w*|qualquer|ess[ae]s?|est[ae]s?|aquel[ae]s?|comer|ver|ter|sentir|cheiro|gosto|pedaco|chegar|perto)\\s+){0,5}${INGREDIENTE}`
const TEM_INGREDIENTE = new RegExp(INGREDIENTE)
const CADA_INGREDIENTE = new RegExp(INGREDIENTE, 'g')
const SEM = new RegExp(`\\b(?:sem|zero)${ATE_O_INGREDIENTE}`)

// A palavra basta: ninguém pede marmita falando de gastrite por outro motivo.
const DOENCA = new RegExp('\\b(?:diabet|gastrit|refluxo|ulcera|crohn|colite|esofagit|diverticul|renal\\b|hemodialis|hipertens|colesterol|glicose|glicemi|insulin|triglic|bariatric'
  + '|favismo|fenilceton|histamin|pylori|urticari|epipen|glote\\b|quimio|anticoagul|acido urico|pressao (?:\\w+ )?(?:alta|baixa)\\b|pedras? n[ao]s? (?:rim|rins|vesicula)|risco de vida)')

// Quem mais come: "minha filha", "uma convidada", "o menino".
export const PARENTE = '(?:filh|mae|pai\\b|marid|espos|mulher|irma|sogr|vo\\b|vovo|avo|net[oa]|sobrinh|namorad|noiv|companheir|amig|colega|cunhad|ti[oa]\\b|prim[oa]|bebe|nenem|crianc|afilhad|pequen|menin|cacula|convidad)'

const PODE = 'nao\\s+(?:\\w+\\s+)?(?:pode|posso|podem|podemos|podendo|consigo|consegue|devo|deve)'
const COMER = '(?:comer|beber|tomar|ingerir|consumir|provar|cheirar|encostar)'
const MUITO = '(?:(?:muito|super|bem|tao|sempre|extremamente)\\s+)?'
const FAZ_MAL = `f(?:az|azem|ez|izeram)\\s+${MUITO}mal`
// Do que mais se "não pode com" e se "passa mal": nada disso se come.
const NAO_E_COMIDA = '(?:(?:iss?o|isto|ess[ae]s?|est[ae]s?|voces?|vcs?|el[ae]s?|gente|tant[oa]s?|demora|espera|fila|barulho|calor|frio|fome|saudades?|vontade|preco|valor|frete|conta)\\b)'
const COM_COMIDA = `\\s+com\\s+(?!(?:(?:o|a|os|as)\\s+)?${NAO_E_COMIDA})`
// Com um ingrediente na fala é da pessoa ("não posso comer queijo"); sem ele, só desta conversa ("não consigo comer tudo isso").
const NAO_PODE_COMER = new RegExp(`\\b${PODE}(?:\\s+(?:(?:mais|nem|nunca|ainda|muito)\\s+)*${COMER}\\b|(?:\\s+(?:mais|nada))*${COM_COMIDA})`)
const NAO_QUER = new RegExp([
  `\\bnao\\s+(?:suporto|aguento|(?:\\w+\\s+)?(?:come|como|comem|comemos|consome|consumo))${ATE_O_INGREDIENTE}`,
  `\\b(?:evit(?:o|a|ar|amos|ando)|cortei|parei\\s+(?:de|com))${ATE_O_INGREDIENTE}`,
  `(?<!\\b(?:tem|sobrou|veio|falta|faltou)\\s)\\bnada${ATE_O_INGREDIENTE}`,
  // "Gergelim fora", "lactose zero", "porco não", "amendoim e castanha, nada disso".
  `${INGREDIENTE}(?:\\s+(?:fora|zero)\\b|\\s+nao\\W*$|.*\\bnada\\s+d(?:isso|ess[ea]s)\\b)`,
  // Passa com o tempo: fica nesta conversa.
  '\\b(?:gravid|gestant|amament)',
].join('|'))
// Diz o risco sem precisar do nome do ingrediente.
const FAZ_MAL_A_ELA = new RegExp([
  `\\b${PODE}${ATE_O_INGREDIENTE}`,
  // "Amendoim não posso", "se tiver soja minha filha não pode".
  `${INGREDIENTE}\\s+(?:(?:el[ea]s?|eu|a\\s+gente|(?:a\\s+|o\\s+)?(?:meu|minha)\\s+\\w+)\\s+)?nao\\s+(?:posso|pode|podem|podemos)\\b(?!\\s+\\w+[aei]r\\b)`,
  `\\bnao\\s+(?:tolero|tolera|digiro|digere)${ATE_O_INGREDIENTE}`,
  `\\bproibi(?:d[oa]s?|ram|u)\\s+(?:de\\s+)?${COMER}\\b`,
  `\\bpass(?:o|a|am|amos|ar)\\s+${MUITO}mal\\b(?!\\s+d[eo]\\s)(?!\\s+com\\s+(?:(?:o|a|os|as)\\s+)?${NAO_E_COMIDA})`,
  `(?<!\\bo que )\\b(?:me|te|lhe|nos)\\s+${FAZ_MAL}\\b|\\b${FAZ_MAL}\\s+(?:pra|pro|para|a|ao)\\s+(?:mim|ele|ela|minha|meu|gente)\\b`,
  `\\bnao\\s+(?:(?:me|lhe)\\s+)?(?:cai|caem|faz|fazem)\\s+${MUITO}bem\\b|\\bnao\\s+me\\s+dou\\s+${MUITO}bem${COM_COMIDA}`,
  `(?<!\\b(?:nao|nem)\\s)\\b(?:tenho|temos|(?:el[ea]|${PARENTE}\\w*)\\s+tem)\\s+(?:\\w+\\s+){0,2}?problemas?\\s+(?:\\w+\\s+){0,2}?com\\s+(?:(?:o|a|os|as)\\s+)?${INGREDIENTE}`,
  '\\bme\\s+cai(?:em)?\\s+mal\\b|\\bsensi(?:vel|veis|bilidade)\\s+(?:a|ao|aos|as)\\b',
].join('|'))
// Só com um ingrediente na mesma fala: "minha médica adorou" e "entrega no hospital" não falam de comida. "O médico liberou a carne" é o contrário.
const MEDICO = '(?:o|a|meu|minha|um|uma|d[oa]|pel[oa])\\s+(?:medic[oa]|dra?|doto|doutora?|nutri\\w*|pediatra|gastro(?!nom)\\w*|cardio\\w*|endocrin\\w*|dermat\\w*|ginec\\w*|alergist\\w*)(?!(?:\\s+(?!(?:so|nao|nem|ainda)\\b)\\w+){0,3}\\s+liber(?:ou|aram)\\b(?!.*\\b(?:so|somente|apenas|menos|sem)\\b))'
const SINTOMA = `proibi\\w*(?!\\s+de\\s+\\w+r\\b)|vet(?:ou|ad\\w*)|soro|azia|colicas?|enxaqueca|diarrei\\w*|gases|enjoos?|nausea\\w*|vomit\\w*|tontura|palpitac\\w*|taquicardi\\w*|falta de ar|sem ar`
  + '|coceira|cocando|aftas?|asma|irritac\\w*|rinite|dor(?:es)?\\s+(?:de|no|na)|garganta|estomago|intestino|barriga|banheiro|labios?|inch(?:o|a|am|ad\\w*|ac\\w*)|estuf\\w*|empachad\\w*'
  + '|(?:em)?pipoca(?:d\\w+|ndo)|empol\\w*|empipoc\\w*|placas?|boca formig\\w*|fic[oa]\\s+(?:\\w+\\s+)?vermelh\\w*|reac(?:ao|oes)|crises?|rins?|figado|remedio|choque|de cama|nem\\s+(?:cheirar|encostar)|quase\\s+morr\\w*(?!\\s+de\\b)'
  + `|(?:fui|vou|parei|paro|foi|vai|leva)\\s+(?:parar\\s+)?(?:pr[oa]|n[oa]|ao)\\s+(?:hospital|ps\\b|pronto|upa\\b|emergencia)|pass(?:ei|ou)\\s+mal|${FAZ_MAL}`
  + '|mat(?:a|am|ou)\\s+(?:(?:a|o)\\s+)?(?:meus?|minhas?|el[ea])(?!\\s+(?:fome|vontade|saudade|sede))|me\\s+mat(?:a|am|ou)(?!\\s+de\\b)'
  + '|me\\s+(?:adoece|ataca|estufa|incha|coca|destroi|queima|fecha|arrebenta|derruba)\\w*|me\\s+da\\s+(?!(?:um|uma|o|a|os|as|\\d)\\b)\\w+|(?:se|quando)\\s+(?:(?:eu|el[ea])\\s+)?(?:com[eo]r?|prov\\w+|encost\\w+|tom[aeo]r?|beb[eo]r?)\\b.*\\bmorr[eo]\\b(?!\\s+d[eo]\\b)'
const COM_INGREDIENTE = new RegExp(`\\b(?:${MEDICO}|${SINTOMA})\\b`)
// "Vai ovo? É que ela não pode", sem dia nem hora na oração: "não posso hoje, só amanhã" é da entrega.
const NAO_PODE_SOLTO = /\bnao\s+(?:\w+\s+)?(?:pode|posso|podem|podemos)\b(?!\s+(?:\w+\s+)?\w+[aeio]r\b)/
const TEMPO = /\b(?:hoje|amanha|agora|sabado|domingo|segunda|terca|quarta|quinta|sexta|dia|horas?|cedo|tarde|noite|semana|almoco|jantar|horario)\b/
const naoPodeSolto = (fala) => fala.split(/[.!?;\n]/).some((oracao) => NAO_PODE_SOLTO.test(oracao) && !TEMPO.test(oracao))


// A alergia declarada: a palavra de saúde basta. Só não conta a oração que, INTEIRA, diz que não tem, que passou ou que é de outra coisa
// (remédio, pó, gato). São formas fechadas: com uma palavra a mais ("sou alérgica não coloca camarão") ela conta.
const DE_COMIDA = `(?:\\s+alimentar\\w*|(?=\\s*(?::|\\s(?:a|ao|aos|as|de|com)\\s)\\s*${INGREDIENTE}))`
export const ALERGIA = `\\b(?:(?:hiper|super)?al+er?[gj]i(?!st)\\w*|intoleran\\w*|[cs]eliac\\w*|aplv\\b|anafila\\w*|restric(?:ao|oes)${DE_COMIDA})`
const TEM_ALERGIA = new RegExp(ALERGIA)
// "Passei mal com o camarão de vocês" é do pedido entregue (reclamação); com alergia dita junto, ou "camarão me faz mal", é dela.
const PASSOU_MAL = /\bpass(?:ei|ou|amos|aram) mal\b.*\b(?:de ?(?:voces|vcs)|dai|que (?:eu )?(?:pedi|comprei))\b/
export const passouMalComOPedido = (fala) => PASSOU_MAL.test(fala) && !TEM_ALERGIA.test(fala)
const QUEM = '(?:(?:eu|nos|a gente|aqui|la|em casa|na familia|da familia|todo mundo|tod[oa]s?|el[ea]s?|(?:(?:o|a|os|as)\\s+)?(?:meus?|minhas?|noss[oa]s?)\\s+\\w+'
  + '|gracas a deus|felizmente|que eu (?:saiba|sei)|na verdade|acho que|ent?ao|olha|ah|oi|bom|mas|e|ja|tambem|ainda|sim|nao|n|por aqui)\\s+){0,9}'
const FIM = '(?:\\s+(?:nao|n|viu|ta|ne|aqui|la|em casa|na familia|da familia|por aqui|gracas a deus|felizmente|amem|obrigad\\w*|brigad\\w*|valeu|vlw|gente|moc[ao]|amor|querid\\w*|que eu (?:saiba|sei)|conhecidas?'
  + '|alimentar\\w*|nenhum\\w?|alguma|ainda|tambem|mesmo|sim|ok|beleza|blz|k+|rs+))*\\W*$'
const LISTA = `(?:(?:o|a|os|as)\\s+)?${INGREDIENTE}(?:\\s+(?:(?:e|ou|nem|a|ao|as|aos|de)\\s+)*${INGREDIENTE})*`
const A_ALGO = `(?:\\s+(?:a|ao|aos|as|de|com)\\s+(?:nada|(?:nenhum\\w?\\s+|qualquer\\s+)?(?:alimento|comida|coisa|ingrediente)s?|isso|${LISTA}))?`
const DETERMINA = '(?:(?:mais|nenhum\\w?|uma?|qualquer|tipo|de|a|essa|esse|muita|problemas?|historico|casos?|com)\\s+)*'
const E_OUTRA = `(?:\\s+(?:ou|nem|e(?!\\s+${ALERGIA}${A_ALGO}\\W*$))\\s+(?:${ALERGIA}|restric\\w+|doenca|nada)${A_ALGO})*`
const fechada = (...formas) => new RegExp(formas.map((forma) => `^\\W*${QUEM}${forma}${FIM}`).join('|'))
const NAO_TEM = fechada(
  `(?:n+|n+a+o+|na+um|num|nunca|jamais|nem|ninguem|ngm)\\s+${QUEM}(?:(?:tenho|temos|tem|tive|tivemos|teve|ha|existe|possu\\w+)\\s+)${DETERMINA}${ALERGIA}${A_ALGO}(?:\\s+(?:e|ou|nem)\\s+(?:${ALERGIA}|restric\\w+|nada)${A_ALGO})*`,
  `(?:n+|n+a+o+|na+um|num|nunca|nem|ninguem|ngm)\\s+${QUEM}(?:(?:sou|somos|sao|e|eh|seja)\\s+)?${DETERMINA}${ALERGIA}${A_ALGO}${E_OUTRA}`,
  `(?:(?:e|somos|familia)\\s+)*(?:sem|zero|nenhum\\w?|nada\\s+de)\\s+${DETERMINA}${ALERGIA}${A_ALGO}${E_OUTRA}`,
  `(?:(?:tenho|temos|sou|somos|tem|de|sobre|quanto|a|alguma)\\s+)*${ALERGIA}${A_ALGO}\\s*:?\\s*(?:(?:eu|a gente|aqui)\\s+)?(?:n|nao|nenhum\\w?|zero|nada|ninguem)(?:\\s+(?:tenho|temos|tem|sou|somos|e|ha))?`,
  `(?:era|eram|tinha|tinham|tive|teve|tivemos)\\s+${DETERMINA}${ALERGIA}${A_ALGO}(?:\\s+(?:antes|antigamente|na infancia|quando\\s+(?:era\\s+)?(?:bebe|crianca|pequen\\w*|(?:mais\\s+)?nov[oa])))?`,
)
// "Não tenho mais alergia", "a alergia passou", "sarei da alergia": nem declara nem deixa de pé o que foi dito (`restricaoDesfeita`).
const SARAR = '(?:passou|sumiu|acabou|curou|sarou|(?:deu|foi)\\s+(?:negativ\\w+|descartad\\w+))'
const NAO_TENHO_MAIS = fechada(`(?:n|nao|nunca)\\s+(?:tenho|temos|tem|sou|somos|e|eh)\\s+mais\\s+(?:(?:a|essa|de)\\s+)*${ALERGIA}${A_ALGO}`)
const ACABOU = fechada(
  `(?:(?:a|minha|essa|aquela)\\s+)*${ALERGIA}${A_ALGO}(?:\\s+(?:del[ae]|d[oa]s?\\s+\\w+(?:\\s+\\w+)?))?\\s+(?:ja\\s+)?${SARAR}`,
  `(?:(?:me|se)\\s+)?(?:sarei|sarou|curei|curou|superei|superou|livrei|livrou|(?:estou|to|fiquei|ficou|esta)\\s+(?:livre|curad[oa]))\\s+(?:(?:da|de|a|minha|dessa|essa)\\s+)*${ALERGIA}${A_ALGO}`,
)
// "Ainda não sarei da alergia", "a alergia passou não": continua.
const AINDA_NAO = /\b(?:n+|nao|nem|nunca|ainda)\b/
export const alergiaAcabou = (oracao) => NAO_TENHO_MAIS.test(oracao) || (ACABOU.test(oracao) && !AINDA_NAO.test(oracao))
const SO_MAIS_UMA = new RegExp(`^\\W*(?:(?:ou|nem)\\s+)?${ALERGIA}(?:\\s+(?:a|ao|aos|as|de|com)\\s+\\w+)?\\W*$`)
const DE_OUTRA_COISA = new RegExp(`\\b(?:cachorr|cadel|gatinh|gat[oa]s?\\b|dog|pet\\b).*${ALERGIA}|${ALERGIA}\\s+(?:a|ao|aos|as|de|do|da|com)\\s+(?:\\w+\\s+){0,2}?(?:poeira|po\\b|acaro|mofo|perfume|esmalte|penicilin|dipiron|antibiotic|remedi|medicament`
  + '|picada|mosquito|inset|abelha|formiga|gat[oa]s?\\b|cachorr|pelos?\\b|polen|louca\\b|faxina|sabao|detergente|maquiage|cosmetic|fila|demora|espera|atras\\w*|trabalh|segunda|acordar|academia|mentira|preguica|boleto'
  + '|(?:gente|homem|pessoa)\\s+(?:chat|fals|feia|mal|folgad|lerd|enrolad|ignorant|burr|ruim|grossa|mentiros|que\\b))')
const DO_PUBLICO = new RegExp('\\b(?:p|pra|para|pros?|pras?)\\s+(?:\\w+\\s+)?(?:quem|pessoas|clientes|gente|publico|alergi[ac]|alergicos|celiac|intoler)'
  + '|\\b(?:linha|opc(?:ao|oes)|cardapio|produtos?|tabela|indic\\w*|recomend\\w*|moda|todo\\s+mundo|(?:se|caso)\\s+(?:\\w+\\s+){0,2}(?:alguem|algum\\w*|tem|tiver|tenha|houver|for))\\b')
// Na pergunta, só com a pessoa dita: "sou alérgica a camarão o nhoque leva?", "a Sofia é alérgica, tem problema?", "é pra minha filha".
const DIZ_DE_QUEM = new RegExp(`\\b(?:sou|somos|estou|to|tou|tenho|temos|el[ea]s?|meus?|minhas?|noss[oa]s?|em casa|${PARENTE}\\w*)\\b.*${ALERGIA}`
  + `|\\b[oa]\\s+\\w{3,}\\s+(?:e|eh|tem|ta|esta)\\s+(?:(?:muito|super|bem)\\s+)?${ALERGIA}`)
const PRA_ALGUEM = new RegExp(`\\b(?:p|pra|para|pro|com)\\s+(?:mim|(?:(?:o|a)\\s+)?(?:meu|minha|noss[oa])s?\\s+${PARENTE})`)
// Depois do "não": "só camarão", "minha filha tem (a leite)", "minha filha, camarão", "a leite eu tenho", "agora é camarão".
const EXCECAO = new RegExp([
  `^\\W*(?:e\\s+)?(?:so|somente|apenas|menos|exceto|fora|tirando|a nao ser)\\s+(?:(?:a|ao|o|os|as|com|mesmo|e)\\s+)*(?:${INGREDIENTE}|(?:(?:minhas?|meus?|noss[oa]|uma?)\\s+)*${PARENTE})`,
  `${PARENTE}\\w*\\s+(?:(?:que|sim|tambem|ja)\\s+)*(?:tem|e|eh|sim)(?:\\s+(?:sim|tambem))?(?:\\s+(?:a|ao|aos|as|com)\\s+.*)?\\W*$`,
  `${PARENTE}\\w*\\W+(?:(?:a|ao|e|eh|com)\\s+)*${INGREDIENTE}`,
  `^\\W*(?:e\\s+)?(?:a|ao|aos|as)\\s+${INGREDIENTE}\\s+(?:(?:eu|el[ea])\\s+)?(?:sim|tenho|tem|sou|e)\\b`,
  `^(?!.*[?])\\W*(?:(?:e|agora|hoje)\\s+)*(?:e|eh|sou|tenho|tem)\\s+(?:(?:so|somente|apenas)\\s+)?(?:(?:a|ao|aos|as)\\s+)?${LISTA}${FIM}`,
].join('|'))
// As orações da fala, cada uma com a pontuação dela.
export const oracoesDe = (fala) => (fala.match(/[^.!?;,\n]+[.!?;,\n]*/g) ?? [])
  .flatMap((frase) => frase.split(/\b(?:porque|pois|mas|porem|so que)\b/)).filter((oracao) => /\w/.test(oracao))
export const naoTemAlergia = (oracao) => NAO_TEM.test(oracao)
const negaAlergia = (oracao) => NAO_TEM.test(oracao) || alergiaAcabou(oracao)

// Cada oração com o que diz de alergia: 'pessoa', 'pedido' (a do público, ou só perguntada), 'nega' ou null.
function dizDaAlergia(oracao, negou, fala) {
  if (!TEM_ALERGIA.test(oracao)) return negou && EXCECAO.test(oracao) ? 'pessoa' : null
  if (negaAlergia(oracao) || (negou && SO_MAIS_UMA.test(oracao))) return 'nega'
  if (DE_OUTRA_COISA.test(oracao) && !TEM_INGREDIENTE.test(oracao)) return null
  return DIZ_DE_QUEM.test(oracao) || PRA_ALGUEM.test(fala) || (!oracao.includes('?') && !DO_PUBLICO.test(oracao)) ? 'pessoa' : 'pedido'
}
function lerAlergia(fala) {
  let negou = false
  return oracoesDe(fala).map((oracao) => {
    const diz = dizDaAlergia(oracao, negou, fala)
    negou ||= diz === 'nega'
    return { oracao, diz }
  })
}

// "Meu colesterol que lute kkk" é piada e não passa desta conversa; "sou diabética rs" é dela.
const RINDO = /\b(?:k[kj]+|rs+|(?:ha|he|hua|hue){2,}\w*)\b/
const E_DE_ALGUEM = new RegExp(`\\b(?:sou|tenho|temos|(?:el[ea]|${PARENTE}\\w*)\\s+(?:e|eh|tem|ta|esta))\\b`)
export function falaDeRestricao(fala) {
  const dita = porExtenso(fala)
  const alergias = lerAlergia(dita).map(({ diz }) => diz)
  if (alergias.includes('pessoa')) return 'pessoa'
  const temIngrediente = TEM_INGREDIENTE.test(dita)
  const naoPodeComer = NAO_PODE_COMER.test(dita)
  const doenca = DOENCA.test(dita)
  const fazMal = FAZ_MAL_A_ELA.test(dita) || (temIngrediente && (naoPodeComer || COM_INGREDIENTE.test(dita)))
  if ((fazMal || (doenca && (!RINDO.test(dita) || E_DE_ALGUEM.test(dita)))) && !passouMalComOPedido(dita)) return 'pessoa'
  return alergias.includes('pedido') || doenca || naoPodeComer || NAO_QUER.test(dita) || SEM.test(dita) || (temIngrediente && naoPodeSolto(dita)) ? 'pedido' : null
}

// "Quero a de camarão" e "2 tortas de frango" são pedido, não restrição.
const PEDE = /\d|[?]|\b(?:quero|queria|quer|mand[ae]|pode|ve|vou|vai|gost\w+|ador\w+|amo|uma?|dois|duas|tres|tortas?|marmitas?|caldos?|ainda)\b|^\s*(?:o|a|os|as)\s+(?:de|do|da)\b/
// Os nomes ditos na recusa, para o aviso da fila dizer "Sem camarão". Frase que também pede ou pergunta ("quero a de camarão, queijo me
// faz mal") fica sem nome: o aviso geral é melhor do que o ingrediente errado.
export function ingredientesRecusados(fala) {
  const frases = (porExtenso(fala).match(/[^.!?;\n]+[.!?;\n]*/g) ?? []).map((frase) => frase.replace(/[^,]*\?/, ''))
  return frases.filter((frase) => falaDeRestricao(frase) && !PEDE.test(frase.replace(/\bnao\s+pode\w*/g, ''))).flatMap((frase) => frase.match(CADA_INGREDIENTE) ?? [])
}

// Para a faixa escrever "Sem camarão" no lugar da frase dela, os nomes têm de dizer TUDO: "alergia a camarão e dipirona", "sou alérgica a
// camarão e meu filho a kiwi" e "ovo me faz mal" saem com a frase. Só as formas fechadas daqui dão certeza.
const nomesEm = (texto) => [...(texto.match(CADA_INGREDIENTE) ?? []), ...(/[cs]eliac/.test(texto) ? ['gluten'] : []), ...(/\baplv\b/.test(texto) ? ['leite'] : [])]
export const SO_O_ITEM = new RegExp(`^\\W*(?:(?:e|eh|so|somente|apenas|principalmente|tambem|sou|tenho|agora|a|ao|as|aos|de)\\s+)*(${LISTA})${FIM}`)
const DIZ_TUDO = new RegExp(`(?:${ALERGIA}(?:\\s+(?:alimentar\\w*|forte|grave|sever[ao]|seri[ao]))*\\s*:?\\s*(?:(?:e|eh|so|a|ao|aos|as|de|com)\\s+)*(?:proteinas?\\s+d[oa]s?\\s+)?`
  + `|\\b(?:sem|zero)\\s+(?:nada\\s+de\\s+)?|\\bnao\\s+(?:pod\\w+|poss\\w+|com[eo]\\w*|consom\\w+|toler\\w+)\\s+(?:${COMER}\\s+)?(?:nada\\s+)?(?:(?:de|com)\\s+)?)`
  + `(${LISTA})\\b(?!\\s+(?:(?:e|ou|nem|mais|com|alem)\\b|tambem\\s+\\w))`)
const DIETA = /\b([cs]eliac\w*|aplv)\b(?!\s+(?:(?:e|ou|nem|mais|com)\b|tambem\s+\w))/
const SO_DIZ_QUE_TEM = fechada(`(?:(?:tenho|temos|tem|sou|somos|e|eh|estou|to|lembra|que)\\s+)*${DETERMINA}${ALERGIA}(?:\\W+lembra\\w*)?`)
const TEM_PARENTE = new RegExp(`\\b${PARENTE}`)
export const citaIngrediente = (frase) => TEM_INGREDIENTE.test(frase) && !PEDE.test(frase)
// "…a camarão, pinoli": a palavra solta depois da lista pode ser mais um item.
const CORTESIA = new RegExp(`^(?:\\s+(?:(?:por\\s+)?(?:favor|gentileza)|pf\\w*|cuidado|atencao|nao\\s+(?:coloc\\w+|por|us[ae]r?|bot[ae]\\w*|posso|pode)|muito|bom|boa|dia|tarde|noite|oi|ola|tudo|bem|certo|desde|ja))*${FIM}`)
const podeSerItem = (oracao) => /^\W*(?:\w+\W+){0,2}\w+\W*$/.test(oracao) && ![PEDE, AFIRMA, SO_EU, DE_ALGUEM].some((padrao) => padrao.test(oracao)) && !CORTESIA.test(` ${oracao}`)
// `respondendo`: a loja acabou de perguntar da alergia, e "camarão" sozinho já é o item.
export function nomesDaRestricao(fala, respondendo = false) {
  const nomes = []
  const declara = []
  let certo = true
  let generica = true
  let emAberto = false
  let continua = respondendo
  for (const { oracao, diz } of lerAlergia(porExtenso(fala))) {
    const restringe = diz !== 'nega' && (diz !== null || falaDeRestricao(oracao) !== null)
    const lista = restringe ? DIZ_TUDO.exec(oracao) ?? DIETA.exec(oracao) : null
    const item = !lista && (continua || diz === 'pessoa') ? SO_O_ITEM.exec(oracao) : null
    if (lista) {
      const depois = oracao.slice(lista.index + lista[0].length)
      const resto = `${oracao.slice(0, lista.index)} ${depois}`
      if ([TEM_INGREDIENTE, TEM_ALERGIA, DOENCA].some((padrao) => padrao.test(resto)) || TEM_PARENTE.test(depois)) certo = false
    } else if (item) emAberto = false
    else if (restringe) {
      emAberto = true
      if (!SO_DIZ_QUE_TEM.test(oracao)) { certo = false; generica = false }
    } else if (diz !== 'nega' && (citaIngrediente(oracao) || (continua && podeSerItem(oracao)))) certo = false
    if (lista || item) nomes.push(...nomesEm((lista ?? item)[1]))
    if (restringe || item) declara.push(oracao)
    continua = restringe || item !== null || (respondendo && diz !== 'nega')
  }
  return { nomes: [...new Set(nomes)], certo: certo && !emAberto && nomes.length > 0, generica: generica && nomes.length === 0, declara: declara.join(' ') }
}

// A resposta curta só diz algo com a pergunta da loja logo antes. São três, e em cada uma a resposta quer dizer uma coisa:
//  tem?   "Alguém tem alergia?", "algo que faz mal?", "problema com camarão?": evita quem diz "sim", "minha filha", "camarão";
//  tiro?  "Quer sem cebola?", "tem algo que eu deva tirar?": "sim", "pode", "cebola";
//  ponho? "Vai com pimenta?", "pode comer glúten?", "tudo bem ter leite?": "não", "melhor evitar", "ele não pode".
const DE_ALERGIA = /\b(?:alergi|intoler|celiac|diabet|aplv|restri[cs](?!\w*\s+(?:de|no|na|pra|para)\s+(?:horario|entrega|acesso|endereco|data|dia)))/
const TEM = new RegExp(`\\bnao\\s+(?:come|comem|(?:pode|podem)(?:\\s+${COMER}|\\s*[?]|(?:\\s+com)?${ATE_O_INGREDIENTE}))`
  + `|\\bproibid|\\bevit(?:a|ar|am)\\b|\\b(?:faz|fazem|passam?)\\s+mal\\b|\\bproblema\\b.*\\b${INGREDIENTE}|\\b${INGREDIENTE}.*\\bproblema\\b`)
const TIRO = new RegExp(`\\b(?:sem|fora)${ATE_O_INGREDIENTE}|${INGREDIENTE}\\s+fora\\b|^(?=.*\\b(?:(?:re)?tir(?:o|a|ar|e|amos)|incomoda|atrapalha)\\b)(?=.*\\b(?:${INGREDIENTE}|algum\\w*|algo\\b))`)
const PONHO = new RegExp(`\\b(?:coloc\\w+|ponho|por|bot[ao]r?|us(?:o|ar)|com|ter|tem|tiver|leva|quer|aceita|come|comem|comer|pode|podem)\\b.*\\b${INGREDIENTE}`)
// "Vai querer o nhoque de frango?" + "não": o que ela não quer é o prato.
const PRATO = '(?:tortas?|marmitas?|caldos?|molhos?|nhoques?|lasanhas?|risotos?|moranga|escondidinhos?|empad\\w+|bobo|e?strogonof\\w*|panquecas?|quiches?|saladas?|sopas?|massas?|pratos?|combos?|kits?|porc(?:ao|oes)|recheios?|sabor(?:es)?)'
const TEM_PRATO = new RegExp(`\\b${PRATO}\\b`)
const PRATO_DE = new RegExp(`\\b${PRATO}\\s+(?:de|do|da|com|ao|a)\\s+${INGREDIENTE}(?:\\s+(?:e|com)\\s+${INGREDIENTE})*`, 'g')
// "Alguém tem alergia a camarão?" + "não" é boa notícia: ali o ingrediente não é o que a loja vai pôr.
const ALERGIA_A = new RegExp(`\\b(?:alergi|intoler|restri|problema)\\w*\\s+(?:a|ao|aos|as|de|com)\\s+${INGREDIENTE}(?:(?:\\s*,\\s*|\\s+)(?:(?:e|ou|a|ao|as|aos|de)\\s+)*${INGREDIENTE})*`, 'g')
const ELA_NAO_PODE = new RegExp(`\\b(?:el[ea]s?|a gente|${PARENTE}\\w*)\\s+nao\\s+(?:pod|com[eo])`)
const EITA = /^\W*(?:(?:vix[ie]|ixi|ih+|eita|ai|hum+|nossa|opa|poxa|oi|entao|olha|ah|ow)\b\W*)+/
const NEGOU = /\b(?:n+|n+a+o+|na+um|nops?|nem|nad\w+|nenhum\w*|ninguem)\b/
const SO_NAO = /^\W*(?:(?:(?:melhor|prefiro(?:\s+que)?)\s+)?(?:n+|n+a+o+|na+um|nops?|nem|jamais)\b(?!\s+(?:tem|ha|faz|vejo|sei)\b)|(?:melhor|prefiro)\s+(?:evitar|tirar)|(?:(?:melhor|prefiro|quero|pode ser)\s+)?sem\b(?!\s+(?:problema|pressa|crise|duvida|estresse))|deus\s+me\s+livre)|\bnao\W*$/
const DISPENSA = /\b(?:obrigad\w*|hoje|por enquanto|agora|so isso|ja (?:tenho|pedi)|caro|valeu|vlw|precis\w+)\b/
const NAO_PODE = /\bnao\s+(?:pod|poss|com[eo]|aguent|toler)/
const PODE_TIRAR = /\b(?:si+[mn]+|s+|aham|uhum|isso|assim|sem|fora|(?:re)?tir[aeo]r?|incomoda|atrapalha|prefiro|precisa|deve|claro|confirm\w+|continua|sempre|por favor|pf\w*|pode|quero|exato|certo|mand[ae]|tod[ao]s|d[ao]s\s+(?:duas|dois|tres))\b(?!.*\b(?:taxa|frete|entrega)\b)/
const FICA_COM = /\bcom\b(?!\s+certeza)|\b(?:deix[ae](?!\s+(?:de\s+)?fora)|normal|complet[oa]|gosto|amo|ador\w+|pode\s+(?:por|colocar|botar))\b/
const soIngrediente = (fala) => fala.split(/[.!;,\n]+/).some((oracao) => citaIngrediente(oracao) && !TEM_PRATO.test(oracao))

// "Sim", "tenho", "eu", "camarão", "minha filha de 3 anos". "Tenho uma dúvida" e "minha filha adora" são de outro assunto.
const AFIRMA = new RegExp(`^\\W*(?:(?:eu|aqui|a gente)\\s+)?(?:(?:problema\\s+)?si+[mn]+|s+|aham|uhum|isso|temos|tenh[ou](?!\\s+(?:(?:uma?|outra)\\s+)?(?:que|de|interesse|duvida|pergunta))`
  + `|sou(?=\\W*$|\\s+(?:sim|(?:a|ao|aos|as)\\s+${INGREDIENTE})\\b)|tem(?=\\W*$|\\s+(?:sim|uma?|a)\\b))\\b`)
const SO_EU = /^\W*(?:(?:so|sou|sim|e)\s+)*eu(?:\s+(?:sim|tenho|sou|tambem|mesm[oa]|e\b.*))?\W*$/
const DE_ALGUEM = new RegExp(`\\b(?:el[ea]s?|${PARENTE}\\w*)\\b`)
const OUTRO_ASSUNTO = /\b(?:com[eo]\w*|ador\w+|gost\w+|quer\w*|am[ao]|busc\w+|peg\w+|pag\w+|pass\w+|cheg\w+|receb\w+|mor[ao]\w*|lig\w+|fal\w+|pedi\w*)\b/
const IDADE = /\b(?:de|com|tem)\s+\d+(?:\s+(?:an\w+|mes(?:es)?)\b|\W*$)/g
function confirmaAlergia(dita, antes) {
  let negou = antes === 'nao'
  return oracoesDe(dita.replace(IDADE, ' ')).some((oracao) => {
    if (EXCECAO.test(oracao)) return true
    if (NEGOU.test(oracao)) { negou = true; return false }
    if (negou) return antes !== 'nao' && SO_O_ITEM.test(oracao)
    return AFIRMA.test(oracao) || SO_EU.test(oracao) || soIngrediente(oracao)
      || (DE_ALGUEM.test(oracao) && !OUTRO_ASSUNTO.test(oracao) && !PEDE.test(oracao.replace(/\buma?\s+(?=\w)/g, '')))
  })
}
// Os nomes são os dela; só com "sim", ou sem nenhum, valem também os da pergunta. O que ela nega ou pede fica de fora. `certo` como em
// `nomesDaRestricao`: "sim, camarão e jabuticaba" e "Tem alergia a camarão ou lichia?" + "sim" saem com a frase.
function nomesDaResposta(pergunta, dita) {
  const nega = (oracao) => NEGOU.test(oracao) && !NAO_PODE.test(oracao)
  const oracoes = oracoesDe(dita.replace(/\b(?:quero|queria|quer|mand[ae]|vou|vai)\b[^]*/, ''))
  const dela = oracoes.filter((oracao) => !nega(oracao)).flatMap(nomesEm)
  if (dela.length === 0 && oracoes.some((oracao) => nega(oracao) && TEM_INGREDIENTE.test(oracao))) return { nomes: [], certo: false }
  const daLoja = dela.length === 0 || AFIRMA.test(dita) ? nomesEm(pergunta) : []
  return {
    nomes: [...new Set([...daLoja, ...dela])],
    certo: (dela.length === 0 || nomesDaRestricao(dita, true).certo) && (daLoja.length === 0 || nomesDaRestricao(pergunta).certo),
  }
}

// O que a fala responde à loja: `vale` como em `falaDeRestricao`, os nomes e se são `certo`s. `loja`: tudo o que ela escreveu desde a fala anterior da
// cliente. `antes`: o que a cliente já respondeu a isso ('sim', 'nao', 'outra' coisa); aí só a pergunta de alergia segue de pé.
export function respostaDeRestricao(loja, fala, antes = null) {
  const frases = porExtenso(loja).match(/[^.!?\n]+[.!?]*/g) ?? []
  const perguntas = frases.filter((frase, i) => frase.includes('?') || i === frases.length - 1)
  const dita = porExtenso(fala).replace(EITA, '')
  const naoPode = NAO_PODE.test(dita)
  const deAlergia = perguntas.findLast((p) => DE_ALERGIA.test(p))
  const doQueFazMal = deAlergia ?? perguntas.findLast((p) => TEM.test(p))
  if (doQueFazMal && (naoPode || confirmaAlergia(dita, antes))) {
    // "Tem alergia? Posso confirmar o pedido?" + "sim": na dúvida acende, mas só nesta conversa.
    const respondeAEla = soIngrediente(dita) || deAlergia === perguntas.findLast((p) => p.includes('?'))
    const daPessoa = deAlergia && respondeAEla && (antes !== 'outra' || /\b(?:tenho|temos|sou)\b/.test(dita) || DE_ALGUEM.test(dita))
    return { vale: daPessoa ? 'pessoa' : 'pedido', ...nomesDaResposta(deAlergia?.slice(deAlergia.search(DE_ALERGIA)) ?? doQueFazMal, dita) }
  }
  if (antes || FICA_COM.test(dita)) return null
  const negou = () => oracoesDe(dita).some(negaAlergia)
  const tiro = perguntas.find((p) => TIRO.test(p))
  if (tiro) {
    return !NEGOU.test(dita) && (soIngrediente(dita) || PODE_TIRAR.test(dita) || /[👍👌✅]/u.test(dita)) && !negou() ? { vale: 'pedido', ...nomesDaResposta(tiro, dita) } : null
  }
  if ((!naoPode && (!SO_NAO.test(dita) || DISPENSA.test(dita))) || negou()) return null
  const ponho = perguntas.filter((p) => p.includes('?')).map((p) => p.replace(ALERGIA_A, ' '))
    .map((p) => (ELA_NAO_PODE.test(dita) || /\bevit/.test(dita) || /\bus(?:o|ar|amos)\b/.test(p) ? p : p.replace(PRATO_DE, ' '))).find((p) => PONHO.test(p))
  return ponho ? { vale: naoPode ? 'pessoa' : 'pedido', nomes: nomesEm(dita).length > 0 ? nomesEm(dita) : nomesEm(ponho), certo: false } : null
}
export const disseNao = (fala) => NEGOU.test(porExtenso(fala))

// "Você ainda tem alergia a camarão?": a única pergunta cuja resposta desliga o aviso de outro dia (`restricaoDesfeita`).
const AINDA_TEM = new RegExp(`^\\W*(?:(?:oi+|ola|bom dia|boa tarde|boa noite|ah|e|entao|so|me|diz|confirma\\w*|por favor)\\W+)*(?:(?:voce|vc|el[ea]|(?:[oa]\\s+)?(?:sua|seu)\\s+\\w+|[oa]\\s+\\w+)\\s+)?`
  + `(?:ainda|continua\\w*|segue)\\s+(?:(?:tem|e|eh|esta|ta|com|sendo|tendo|a|essa)\\s+)*${ALERGIA}${A_ALGO}(?:\\W+(?:ne|certo))?\\W*$`)
export const perguntaSeAinda = (frase) => frase.includes('?') && AINDA_TEM.test(frase)
// "Agora posso comer camarão", "voltei a comer ovo", "o médico liberou leite e ovo". "Leite de soja" e "sem ovo" não entram.
const LISTA_E = `(?:(?:de|do|da|o|a|os|as)\\s+)*${INGREDIENTE}(?:\\s+(?:e|ou)\\s+(?:(?:de|do|da|o|a|os|as)\\s+)*${INGREDIENTE})*(?:\\s+(?:normal\\w*|de\\s+novo|sim|ja|agora))*`
const LIBEROU = fechada(
  `(?:(?:ja|agora)\\s+)+${QUEM}(?:posso|pode|podemos)\\s+(?:voltar\\s+a\\s+)?(?:${COMER}\\s+)?${LISTA_E}`,
  `volt(?:ei|ou|amos)\\s+a\\s+${COMER}\\s+${LISTA_E}`,
  `(?:(?:o|a|meu|minha)\\s+)*(?:medic[oa]|dra?|doutora?|pediatra|nutri\\w*|alergista|gastro\\w*)\\s+(?:(?:ja|me)\\s+)*liberou\\s+(?:${COMER}\\s+)?${LISTA_E}`,
)
export const liberou = (oracao) => LIBEROU.test(oracao) && !AINDA_NAO.test(oracao)
