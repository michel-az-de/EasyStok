// #4219: o que UMA fala da cliente conta sobre comida que alguém não pode ou não quer. Folha do domínio: recebe o texto já sem acento e
// em minúscula. Na dúvida, conta: aviso a mais incomoda, a menos fere. Responde de quem é a restrição:
//  'pessoa': alergia, doença, sintoma e ordem médica ("o médico proibiu queijo"), dela ou de quem vai comer. Vale em outra conversa;
//  'pedido': o que ela não quer naquela comida ("s/ cebola", "aqui a gente não come carne"). Vale até a conversa ser concluída.

// "s/ cebola", "sem-cebola", "sem *cebola*", "ñ posso c/ camarão". "S/n" e "s/ número" são de endereço.
export const porExtenso = (fala) => fala.replace(/[*_~]/g, '').replace(/\bs\s?\/\s*(?!num)(?=\w{3})|\bsem-(?=\w)/g, 'sem ')
  .replace(/\bc\s?\/\s*(?=\w{3})/g, 'com ').replace(/\b(?:n+|na+um|num|nun)\s+(?=(?:\w+\s+)?(?:pod|poss|com[eo]\b|consi?g|toler))/g, 'nao ')

// Lista fechada de propósito: com um destes, o aviso fica até o fim da conversa. "Sem" e palavra de fora da lista continua acendendo
// nas três últimas falas, como sempre (`pareceComposicao`).
const EXATOS = 'acelga|acucar|aipim|alface|alho|aliche|ameixa|anchova|arroz|atum|avela|aveia|azeite|bacon|banana|batata|cacau|cafe|caju|canela|caranguejo|carne|centeio|chia|cevada|chocolate|chuchu|xuxu|coco|coentro|cominho'
  + '|couve|creme|curry|doce|ervilha|feijao|figado|figo|frango|goiaba|fritura|gengibre|gordura|hortela|inhame|iogurte|jilo|kiwi|lactose|lagosta|leite|lentilha|limao|linhaca|louro|lula|maca|macadamia|mandioca|manga|manteiga|maracuja|mel|melancia|melao|milho|molho|morango'
  + '|nata|noz|nozes|oleo|oregano|ovo|palmito|parmesao|passas|peixe|pepino|peru|pessego|pesto|picles|pimenta|pimentao|pistache|polvo|porco|quiabo|quinoa|ricota|rucula|sal|salame|salmao|salsa|salsinha'
  + '|siri|sodio|soja|tempero|tofu|tomate|tomilho|trigo|uva|vagem|vinagre|vinho'
const RADICAIS = 'abacax|abobor|abobrinh|acafr|alcaparr|alcool|amendo|aspartam|azeiton|bacalhau|berinjel|beterrab|brocol|cafein|calabres|camar[ao]|castanh|catupir|cebol|cenour'
  + '|champi[gn]|cheddar|cheiro verde|cogumel|conservant|corant|crustace|embutid|espinafr|farinha|frutos do mar|gergeli|glutamat|gluten|gorgonzol|grao de bico|laticini'
  + '|linguic|maionese|manjeric|marisc|mostard|mu[csz]+arel|presunt|provolon|queij|repolh|requeij|salsich|shimej|shitak|shoyu|sulfit'
export const INGREDIENTE = `(?:(?:${EXATOS})(?:s|es)?\\b|(?:${RADICAIS})\\w*)`
// Entre o gatilho e o ingrediente: "sem nenhum camarão", "não posso nada de leite". "Sem o de camarão" é o prato que faltou.
const ATE_O_INGREDIENTE = `\\s+(?!(?:o|a|os|as)\\s+(?:de|do|da|com)\\s)(?:(?:o|a|os|as|um|uma|de|do|da|dos|das|com|mais|muit[oa]|tant[oa]|nada|nem|nunca|nenhum\\w*|qualquer|ess[ae]s?|est[ae]s?|aquel[ae]s?|comer|ver|ter|sentir|cheiro|gosto|pedaco)\\s+){0,4}${INGREDIENTE}`
const TEM_INGREDIENTE = new RegExp(`\\b${INGREDIENTE}`)
const CADA_INGREDIENTE = new RegExp(`\\b${INGREDIENTE}`, 'g')
const SEM = new RegExp(`\\b(?:sem|zero)${ATE_O_INGREDIENTE}`)

// A palavra basta: ninguém pede marmita falando de gastrite por outro motivo.
const DOENCA = new RegExp('\\b(?:diabet|gastrit|refluxo|ulcera|crohn|colite|esofagit|diverticul|renal\\b|hemodialis|hipertens|colesterol|glicose|glicemi|insulin|triglic|bariatric'
  + '|favismo|fenilceton|histamin|pylori|urticari|epipen|glote\\b|quimio|anticoagul|acido urico|pressao (?:\\w+ )?(?:alta|baixa)\\b|pedras? n[ao]s? (?:rim|rins|vesicula)|risco de vida)')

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
  '\\bnao\\s+(?:me\\s+)?cai(?:em)?\\s+bem\\b|\\bme\\s+cai(?:em)?\\s+mal\\b|\\bsensi(?:vel|veis|bilidade)\\s+(?:a|ao|aos|as)\\b',
].join('|'))
// Só com um ingrediente na mesma fala: "minha médica adorou" e "entrega no hospital" não falam de comida.
const MEDICO = '(?:o|a|meu|minha|um|uma|d[oa]|pel[oa])\\s+(?:medic[oa]|dra?|doto|doutora?|nutri\\w*|pediatra|gastro(?!nom)\\w*|cardio\\w*|endocrin\\w*|dermat\\w*|ginec\\w*|alergist\\w*)'
const SINTOMA = `proibi\\w*(?!\\s+de\\s+\\w+r\\b)|vet(?:ou|ad\\w*)|soro|azia|colicas?|enxaqueca|diarrei\\w*|gases|enjoos?|nausea\\w*|vomit\\w*|tontura|palpitac\\w*|taquicardi\\w*|falta de ar|sem ar`
  + '|coceira|cocando|aftas?|asma|irritac\\w*|rinite|dor(?:es)?\\s+(?:de|no|na)|garganta|estomago|intestino|barriga|banheiro|labios?|inch(?:o|a|am|ad\\w*|ac\\w*)|estuf\\w*|empachad\\w*'
  + '|(?:em)?pipoca(?:d\\w+|ndo)|empol\\w*|empipoc\\w*|placas?|boca formig\\w*|fic[oa]\\s+(?:\\w+\\s+)?vermelh\\w*|reac(?:ao|oes)|crises?|rins?|figado|remedio|choque|de cama|nem\\s+(?:cheirar|encostar)|quase\\s+morr\\w*(?!\\s+de\\b)'
  + `|(?:fui|vou|parei|paro|foi|vai|leva)\\s+(?:parar\\s+)?(?:pr[oa]|n[oa]|ao)\\s+(?:hospital|ps\\b|pronto|upa\\b|emergencia)|pass(?:ei|ou)\\s+mal|${FAZ_MAL}`
  + '|mat(?:a|am|ou)\\s+(?:(?:a|o)\\s+)?(?:meus?|minhas?|el[ea])(?!\\s+(?:fome|vontade|saudade|sede))|me\\s+mat(?:a|am|ou)(?!\\s+de\\b)'
  + '|me\\s+(?:adoece|ataca|estufa|incha|coca|destroi|queima|fecha|arrebenta|derruba)\\w*|me\\s+da\\s+(?!(?:um|uma|o|a|os|as|\\d)\\b)\\w+'
const COM_INGREDIENTE = new RegExp(`\\b(?:${MEDICO}|${SINTOMA})\\b`)
// "Vai ovo? É que ela não pode", sem dia nem hora na oração: "não posso hoje, só amanhã" é da entrega.
const NAO_PODE_SOLTO = /\bnao\s+(?:\w+\s+)?(?:pode|posso|podem|podemos)\b(?!\s+(?:\w+\s+)?\w+[aeio]r\b)/
const TEMPO = /\b(?:hoje|amanha|agora|sabado|domingo|segunda|terca|quarta|quinta|sexta|dia|horas?|cedo|tarde|noite|semana|almoco|jantar|horario)\b/
const naoPodeSolto = (fala) => fala.split(/[.!?;\n]/).some((oracao) => NAO_PODE_SOLTO.test(oracao) && !TEMPO.test(oracao))

// "Passei mal com o camarão de vocês" é do pedido entregue (reclamação); "camarão me faz mal" é dela.
export const PASSOU_MAL_COM_O_PEDIDO = /\bpass(?:ei|ou|amos|aram) mal\b.*\b(?:de ?(?:voces|vcs)|dai|que (?:eu )?(?:pedi|comprei))\b/

// A alergia declarada. Mais larga que a regra que pinta a fila de vermelho (`restricaoForte`): vale a palavra de saúde na oração, salvo
// quando ela nega, conta que passou, fala do público ("pra quem é celíaco", "linha para alérgicos") ou pergunta sem dizer de quem é.
const ALERGIA = '\\b(?:alergi(?!st)\\w*|intoleranci\\w*|intolerantes?(?:\\s+(?:a|ao|aos|as|de|com)\\b|\\W*$)|[cs]eliac\\w*|aplv\\b|anafila\\w*'
  + `|restric(?:ao|oes)\\s+(?:a|ao|aos|as|de)\\s+${INGREDIENTE})`
const ALERGIA_NEGADA = new RegExp([
  `\\b(?:n+|n+a+o+|na+um|num|nunca|nem|jamais)\\s+(?:(?:tenho|temos|tem|sou|somos|e|eh|ha|possui|possuo|possuimos|seja|sao|existe)\\s+)?(?:(?:mais|nenhuma?|uma?|qualquer|tipo|de|a|essa)\\s+)*${ALERGIA}`,
  `\\b(?:sem|zero|nenhuma?|nada\\s+de)\\s+(?:(?:qualquer|nenhuma?|tipo|de)\\s+)*${ALERGIA}`,
  `\\b(?:ninguem|ngm)\\b.*${ALERGIA}`,
  `${ALERGIA}\\s*:?\\s*(?:nenhuma?|nao|n|zero|nada|nem)\\b(?!\\s+(?:pod|poss|com[eo]))`,
  `\\b(?:era|eram|tinha|tinham|superou|superei|superamos|curou|curei|perdeu|perdi)\\s+(?:(?:a|da|uma|muito|essa|aquela)\\s+)*${ALERGIA}`,
  `\\b(?:tive|teve|tivemos)\\s+(?:\\w+\\s+)?${ALERGIA}.*\\b(?:quando\\s+(?:era|bebe|crianca|pequen|nov)|na\\s+infancia|antigamente)`,
  // Nem de comida, nem de gente.
  `${ALERGIA}\\s+(?:a|ao|aos|as|de|do|da|com)\\s+(?:\\w+\\s+){0,2}?(?:poeira|po\\b|acaro|mofo|perfume|esmalte|penicilin|dipiron|antibiotic|remedi|medicament|picada|mosquito|inset|abelha|formiga|gat[oa]s?\\b|cachorr|pelos?\\b|polen|louca\\b|faxina|sabao|detergente|maquiage|cosmetic)(?!.*\\b${INGREDIENTE})`,
  `\\b(?:cachorr|cadel|gatinh|gat[oa]s?\\b|dog|pet\\b).*${ALERGIA}`,
  `\\bdescart\\w*\\s+(?:\\w+\\s+)?${ALERGIA}|${ALERGIA}.*\\b(?:descart\\w*|negativ\\w*|sumiu|acabou|sarou|curou|passou(?!\\s+mal))\\b`,
].join('|'))
const DO_PUBLICO = new RegExp('\\b(?:p|pra|para|pros?|pras?)\\s+(?:\\w+\\s+)?(?:quem|pessoas|clientes|gente|publico|alergi[ac]|alergicos|celiac|intoler)'
  + '|\\b(?:linha|opc(?:ao|oes)|cardapio|produtos?|tabela|indic\\w*|recomend\\w*|moda|todo\\s+mundo|(?:se|caso)\\s+(?:\\w+\\s+){0,2}(?:alguem|algum\\w*|tem|tiver|tenha|houver|for))\\b')
// Na pergunta, só com a pessoa dita: "sou alérgica a camarão o nhoque leva?", "tem algo pra minha filha que é celíaca?".
const DIZ_DE_QUEM = new RegExp(`\\b(?:sou|somos|estou|to|tou|tenho|temos|el[ea]s?|meus?|minhas?|noss[oa]s?)\\b.*${ALERGIA}`)
// "Tenho alergia de fila" usa a palavra sem falar de comida.
const DE_FILA = new RegExp('\\b(?:alergi|intoler)\\w*\\s+(?:a|ao|aos|as|de|com)\\s+(?:fila|demora|espera|atras\\w*|trabalho|trabalhar|segunda|acordar|academia|mentira|preguica|boleto'
  + '|(?:gente|homem|pessoa)\\s+(?:chat|fals|feia|mal|folgad|lerd|enrolad|ignorant|burr|ruim|grossa|mentiros|que)\\w*)', 'g')
const TEM_ALERGIA = new RegExp(ALERGIA)
const SO_MAIS_UMA = new RegExp(`^\\W*(?:(?:e|ou|nem)\\s+)?${ALERGIA}(?:\\s+(?:a|ao|aos|as|de|com)\\s+\\w+)?\\W*$`)
function falaDeAlergia(fala) {
  let negada = false
  const ditas = (fala.replace(DE_FILA, ' ').match(/[^.!?;,\n]+[.!?;,\n]*/g) ?? []).flatMap((frase) => frase.split(/\b(?:porque|pois|mas)\b/)).map((oracao) => {
    if (!TEM_ALERGIA.test(oracao)) return null
    // "Não temos alergia, intolerância, nada": o "não" vale para a lista.
    negada = ALERGIA_NEGADA.test(oracao) || (negada && SO_MAIS_UMA.test(oracao))
    if (negada) return null
    return DIZ_DE_QUEM.test(oracao) || (!oracao.includes('?') && !DO_PUBLICO.test(oracao)) ? 'pessoa' : 'pedido'
  })
  return ditas.find((dita) => dita === 'pessoa') ?? ditas.find(Boolean) ?? null
}

// A piada com doença ("meu colesterol que lute kkk") não passa desta conversa.
const RINDO = /\b(?:k[kj]+|rs+|(?:ha|he|hua|hue){2,}\w*)\b/
export function falaDeRestricao(fala) {
  const dita = porExtenso(fala)
  const deAlergia = falaDeAlergia(dita)
  if (deAlergia === 'pessoa') return deAlergia
  const temIngrediente = TEM_INGREDIENTE.test(dita)
  const naoPodeComer = NAO_PODE_COMER.test(dita)
  const fazMal = FAZ_MAL_A_ELA.test(dita) || (temIngrediente && (naoPodeComer || COM_INGREDIENTE.test(dita)))
  if ((fazMal || (DOENCA.test(dita) && !RINDO.test(dita))) && !PASSOU_MAL_COM_O_PEDIDO.test(dita)) return 'pessoa'
  return deAlergia || DOENCA.test(dita) || naoPodeComer || NAO_QUER.test(dita) || SEM.test(dita) || (temIngrediente && naoPodeSolto(dita)) ? 'pedido' : null
}

// Os nomes ditos na recusa, para o aviso dizer "Sem camarão". Frase que também pede ou pergunta ("quero a de camarão, queijo me faz mal")
// fica sem nome: o aviso geral é melhor do que o ingrediente errado.
export function ingredientesRecusados(fala) {
  const frases = (porExtenso(fala).match(/[^.!?;\n]+[.!?;\n]*/g) ?? []).map((frase) => frase.replace(/[^,]*\?/, ''))
  return frases.filter((frase) => falaDeRestricao(frase) && !PEDE.test(frase.replace(/\bnao\s+pode\w*/g, ''))).flatMap((frase) => frase.match(CADA_INGREDIENTE) ?? [])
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
// "Alguém tem alergia a camarão?" + "não" é boa notícia: ali o ingrediente não é o que a loja vai pôr.
const ALERGIA_A = new RegExp(`\\b(?:alergi|intoler|restri|problema)\\w*\\s+(?:a|ao|aos|as|de|com)\\s+${INGREDIENTE}(?:(?:\\s*,\\s*|\\s+)(?:(?:e|ou|a|ao|as|aos|de)\\s+)*${INGREDIENTE})*`, 'g')
const EITA = /^\W*(?:(?:vix[ie]|ixi|ih+|eita|ai|hum+|nossa|opa|poxa|oi|entao|olha|ah|ow)\b\W*)+/
const NEGOU = /\b(?:n+|n+a+o+|na+um|nops?|nem|nad\w+|nenhum\w*|ninguem)\b/
const SO_NAO = /^\W*(?:(?:(?:melhor|prefiro(?:\s+que)?)\s+)?(?:n+|n+a+o+|na+um|nops?|nem|jamais)\b(?!\s+(?:tem|ha|faz|vejo|sei)\b)|(?:melhor|prefiro)\s+(?:evitar|tirar)|(?:(?:melhor|prefiro|quero|pode ser)\s+)?sem\b(?!\s+(?:problema|pressa|crise|duvida|estresse))|deus\s+me\s+livre)|\bnao\W*$/
const DISPENSA = /\b(?:obrigad\w*|hoje|por enquanto|agora|so isso|ja (?:tenho|pedi)|caro|valeu|vlw)\b/
const NAO_PODE = /\bnao\s+(?:pod|poss|com[eo]|aguent|toler)/
const RESSALVA = /\b(?:so|apenas|somente|menos|tirando|fora|exceto)\b/
export const PARENTE = '(?:filh|mae|pai\\b|marid|espos|mulher|irma|sogr|vo\\b|vovo|avo|net[oa]|sobrinh|namorad|noiv|companheir|amig|colega|cunhad|ti[oa]\\b|prim[oa]|bebe|nenem|crianc|afilhad|pequen|menin|cacula)'
const TENHO = new RegExp(`\\b(?:(?:si+[mn]+|s+|aham|uhum|isso|tenh[ou]|temos|sou|eu)\\b|(?:minhas?|meus?|noss[oa]|[oa])\\s+${PARENTE})|^\\W*tem\\b|\\bproblema sim\\b`)
const PODE_TIRAR = /\b(?:si+[mn]+|s+|aham|uhum|isso|assim|sem|fora|(?:re)?tir[aeo]r?|incomoda|atrapalha|prefiro|precisa|deve|claro|confirm\w+|continua|sempre|por favor|pf\w*|pode|quero|exato|certo|mand[ae]|tod[ao]s|d[ao]s\s+(?:duas|dois|tres))\b(?!.*\b(?:taxa|frete|entrega)\b)/
const FICA_COM = /\bcom\b(?!\s+certeza)|\b(?:deix[ae](?!\s+(?:de\s+)?fora)|normal|complet[oa]|gosto|amo|ador\w+|pode\s+(?:por|colocar|botar))\b/
// "Quero a de camarão" e "2 tortas de frango" respondem com pedido, não com restrição.
const PEDE = /\d|[?]|\b(?:quero|queria|quer|mand[ae]|pode|ve|vou|vai|gost\w+|ador\w+|amo|uma?|dois|duas|tres|tortas?|marmitas?|caldos?|ainda)\b|^\s*(?:o|a|os|as)\s+(?:de|do|da)\b/
const soIngrediente = (fala) => fala.split(/[.!;,\n]+/).some((oracao) => TEM_INGREDIENTE.test(oracao) && !PEDE.test(oracao))

// 'pessoa' | 'pedido' | null, como em `falaDeRestricao`. `loja`: tudo o que a loja escreveu desde a fala anterior da cliente.
export function respostaDeRestricao(loja, fala) {
  const frases = porExtenso(loja).match(/[^.!?\n]+[.!?]*/g) ?? []
  const perguntas = frases.filter((frase, i) => frase.includes('?') || i === frases.length - 1)
  const dita = porExtenso(fala).replace(EITA, '')
  const item = soIngrediente(dita)
  const naoPode = NAO_PODE.test(dita)
  const deAlergia = perguntas.find((p) => DE_ALERGIA.test(p))
  if (deAlergia || perguntas.some((p) => TEM.test(p))) {
    const confirma = naoPode || (NEGOU.test(dita) ? RESSALVA.test(dita) && item : item || (TENHO.test(dita) && !PEDE.test(dita)))
    // "Tem alergia? Posso confirmar o pedido?" + "sim": na dúvida acende, mas só nesta conversa.
    if (confirma) return deAlergia && (item || (deAlergia.includes('?') && deAlergia === perguntas.at(-1))) ? 'pessoa' : 'pedido'
  }
  if (FICA_COM.test(dita)) return null
  if (perguntas.some((p) => TIRO.test(p))) {
    return !NEGOU.test(dita) && (item || PODE_TIRAR.test(dita) || /[👍👌✅]/u.test(dita)) ? 'pedido' : null
  }
  const nega = naoPode || (SO_NAO.test(dita) && !DISPENSA.test(dita))
  return nega && perguntas.some((p) => p.includes('?') && PONHO.test(p.replace(ALERGIA_A, ' '))) ? (naoPode ? 'pessoa' : 'pedido') : null
}
