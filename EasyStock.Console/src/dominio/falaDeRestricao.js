// #4219: o que UMA fala da cliente conta sobre comida que alguém não pode ou não quer. Folha do domínio: recebe o texto já sem acento e
// em minúscula. Na dúvida, conta: aviso a mais incomoda, a menos fere. Responde de quem é a restrição:
//  'pessoa': alergia, doença, sintoma, ordem médica ("o médico proibiu queijo") e "sou vegetariana", dela ou de quem vai comer. Vale em outra conversa;
//  'pedido': o que ela não quer naquela comida ("s/ cebola", "aqui a gente não come carne"). Vale até a conversa ser concluída.

// "Passei mal de rir", "fiquei vermelha de vergonha", "faz mal se eu buscar mais tarde?": é jeito de dizer, não é saúde.
const JEITO_DE_DIZER = new RegExp('\\bmal\\s+(?=acostumad)'
  + '|\\b(?:pass(?:o|a|ei|ou|amos)\\s+mal|inch\\w+|vermelh\\w*|doente|enjoad\\w|mal|ruim|derrub\\w+)\\s+de\\s+(?:tanto\\s+(?:que\\s+)?com(?:er|i|emos)\\b|(?:tao\\s+)?chei[oa]\\b|(?:(?:tant|muit)[oa]\\s+)?(?:rir|risada|esper\\w+|raiva|vergonha|orgulho|sono|vontade|saudades?|emocao|alegria)\\b)'
  + '|(?<=(?:^|[^\\w\\s])\\s*|\\b(?:nao|nem|que|e|mas|ou|entao|oi|gente|moc[ao])\\s+)faz\\s+mal\\s+(?=(?:se\\s+(?:\\w+\\s+){0,2}?(?:ped|busc|peg|pass|troc|mud|pag|deix|atras)|(?:ped|busc|peg|pass|troc|mud|pag|deix|atras)\\w*r\\b|(?:se\\s+)?(?:\\w+\\s+)?com(?:er|o)\\s.*\\b(?:amanha|depois|dormid\\w+|requentad\\w+|fri[oa]|gelad\\w+|vencid\\w+)\\b))|\\bnao\\s+faz\\s+mal\\b(?=(?:\\s+(?:ne|nao|viu|certo|(?:pra|a)\\s+ninguem))*\\W*(?:[,.!]|$))'
  + '|\\bplacas?\\s+d[aoe]\\s+(?:carro|moto|uber|veiculo|entregador)', 'g')
// "s/ cebola", "sem-cebola", "sem *cebola*", "ñ posso c/ camarão", "castanha tb". "S/n" e "s/ número" são de endereço.
export const porExtenso = (fala) => fala.replace(/[*_~]/g, '').replace(/[^\S\n]{2,}/g, ' ').replace(/\bs\s?\/\s*(?!num)(?=\w{3})|\bsem-(?=\w)/g, 'sem ')
  .replace(/\bc\s?\/\s*(?=\w{3})/g, 'com ').replace(/\b(?:n+|na+um|num|nun)\s+(?=(?:\w+\s+)?(?:pod|poss|com[eo]\b|consi?g|toler)|(?:(?:me|se|lhe)\s+)?(?:faz|ca(?:i|em)\b|d(?:ou|a|ao)\b|gost[oa]|coloc|poe\b|ponh|bot[ae]|quer))/g, 'nao ')
  .replace(/\btb[mn]?\b/g, 'tambem').replace(/\bq\b/g, 'que').replace(/\bposo\b(?=\s+com)/g, 'posso').replace(/\bm(?:u?t+[oa]*|uito{2,})\b/g, 'muito')
  .replace(/\bqn?do?\b/g, 'quando').replace(/\binx(?=[aeo])/g, 'inch').replace(/\b(?:[ei]n?)to[lr]e?[lr](?=an|ac|en)/g, 'intoler')
  .replace(/\bhal+(?=er?[gj])/g, 'al').replace(/\bal+ergu?i?a(?=s?\b)/g, 'alergia').replace(JEITO_DE_DIZER, '')

// Lista fechada de propósito: com um destes, o aviso fica até o fim da conversa. "Sem" e palavra de fora da lista continua acendendo
// nas três últimas falas, como sempre (`pareceComposicao`).
const EXATOS = 'abacate|acai|acelga|acerola|acucar|aipim|alface|alho|aliche|ameixa|amora|anchova|arroz|atum|avela|aveia|azeite|bacon|banana|batata|cacau|cafe|caju|canela|caqui|caranguejo|carne|caseina|centeio|cereja|chia|cevada|chocolate|chuchu|xuxu|coco|coentro|cominho'
  + '|couve|creme|curry|doce|ervilha|feijao|figado|figo|framboesa|frango|frutose|funghi|goiaba|fritura|gengibre|gordura|hortela|inhame|iogurte|jaca|jilo|kiwi|lactose|lagosta|laranja|leite|lentilha|limao|linhaca|louro|lula|maca|macadamia|mamao|mandioca|manga|manteiga|maracuja|mel|melancia|melao|merluza|mexerica|mexilhao|milho|molho|morango|mortadela'
  + '|nata|niquel|noz|nozes|oleo|oregano|ostra|ovo|palmito|parmesao|passas|peixe|pepino|pera(?!\\s+(?:ai|la)\\b)|peru|pessego|pesto|picles|pimenta|pimentao|pinhao|pistache|pitaya|polvo|porco|quiabo|quinoa|ricota|rucula|sal|salame|salmao|salsa|salsinha|sardinha'
  + '|siri|sodio|soja|tamara|tangerina|tapioca|tempero|tilapia|tofu|tomate|tomilho|trigo|uva|vagem|vinagre|vinho'
const RADICAIS = 'abacax|abobor|abobrinh|acafr|alcaparr|alcool|amendo|aspartam|azeiton|bacalhau|berinjel|beterrab|brocol|cafein|calabres|camar[ao]|castanh|catupir|cebol|cenour'
  + '|champi[gn]|cheddar|cheiro verde|cogumel|conservant|corant|crustace|embutid|espinafr|farinha|frutos? do mar|gergeli|glutamat|glute[nm]|gorgonzol|grao de bico|laticini'
  + '|linguic|maionese|manjeric|margarin|marisc|mostard|mu[csz]+arel|presunt|provolon|queij|repolh|requeij|salsich|shimej|shitak|shoyu|sulfit|tartrazin'
export const INGREDIENTE = `\\b(?:(?:${EXATOS})(?:s|es)?\\b|(?:${RADICAIS})\\w*)`
// Entre o gatilho e o ingrediente: "sem nenhum camarão", "não posso nada de leite". "Sem o de camarão" é o prato que faltou.
const ATE_O_INGREDIENTE = `\\s+(?:(?!(?:o|a|os|as)\\s+(?:de|do|da|com)\\s)(?:o|a|os|as|um|uma|de|do|da|dos|das|com|mais|muit[oa]|tant[oa]|nada|nem|nunca|nenhum\\w*|qualquer|ess[ae]s?|est[ae]s?|aquel[ae]s?|comer|ver|ter|sentir|cheiro|gosto|pedaco|chegar|perto)\\s+){0,5}(?!(?:o|a|os|as)\\s+(?:de|do|da|com)\\s)${INGREDIENTE}`
const TEM_INGREDIENTE = new RegExp(INGREDIENTE)
// "Vai querer o nhoque de frango?" + "não": o que ela não quer é o prato.
const PRATO = '(?:tortas?|marmitas?|caldos?|molhos?|nhoques?|lasanhas?|risotos?|moranga|escondidinhos?|empad\\w+|bobo|e?strogonof\\w*|panquecas?|quiches?|saladas?|sopas?|massas?|pratos?|combos?|kits?|porc(?:ao|oes)|recheios?|sabor(?:es)?|coxinhas?|bolinh[ao]s?|canjas?|salgad\\w+|past(?:el|eis)|pizzas?|croquetes?|esfih\\w+|quibes?|lanches?|sanduiches?)'
const CADA_INGREDIENTE = new RegExp(INGREDIENTE, 'g')
const SEM = new RegExp(`\\b(?:sem|zero|livre\\s+de)${ATE_O_INGREDIENTE}`)
// "A coxinha veio sem catupiry" é reclamação e "vem com molho ou sem molho?" é dúvida: seguem só na regra solta.
const PEDE_SEM = new RegExp(`(?<!\\b(?:veio|vieram|chegou|chegaram|recebi|recebemos|(?:entreg|mand)aram)\\s+(?:\\w+\\s+){0,2}?)(?<!\\b(?:est|t)avam?\\s+(?!sem\\s+comer\\b))(?<!\\bou\\s+(?=[^?]*[?](?!.*\\bsem\\b)))${SEM.source}`)

// A palavra basta: ninguém pede marmita falando de gastrite por outro motivo.
const DOENCA = new RegExp('\\b(?:diabet|gastrit|refluxo|ulcera|crohn|colite|esofagit|diverticul|pancreatit|hepatit|cirros|esteatos|nefrit|retocolit|renal\\b|hemodialis|hipertens|colesterol|glicose|glicemi|hipoglic|insulin|triglic|bariatric'
  + '|anemi[ac]|(?:hip(?:o|er))?tireoid|arritmi|(?:sou|problemas?|doenca|insuficiencia|dieta)\\s+cardiac|cardiopat|(?<!quase\\s+)(?:tive|teve|sofr\\w+)\\s+(?:um\\s+)?(?:infarto|avc)\\b(?!.*\\b(?:preco|valor|susto|k{2,}|rs+)\\b)|intestino (?:irrit|pres)|prisao de ventre|hernia de hiato|galactosemi|frutosemi|favismo|fenilceton|histamin|pylori|urticari|epipen|glote\\b|quimio|transplantad|imunossuprim|imunodeprim|(?:trat\\w+|tenho|tem|com|contra)\\s+(?:um\\s+|o\\s+)?cancer\\b|anticoagul|acido urico|pressao (?:\\w+ )?(?:alta|baixa)\\b|pedras? n[ao]s? (?:rim|rins|vesicula)|risco de vida)')

// Quem mais come: "minha filha", "uma convidada", "o menino".
export const PARENTE = '(?:filh|mae|pai\\b|marid|espos|mulher|irma|sogr|vo\\b|vovo|avo|net[oa]|sobrinh|namorad|noiv|companheir|amig|colega|cunhad|ti[oa]\\b|prim[oa]|bebe|nenem|crianc|afilhad|pequen|menin|cacula|convidad|nora\\b|genro|entead|madrast|padrast|madrinh|padrinh|geme[oa]|vizinh|hospede|funcionari|aniversariant|homenagead)'
// "Sou vegetariana" não é alergia, mas também não passa com o pedido.
const NAO_COME_BICHO = new RegExp(`(?<!\\bnao\\s)\\b(?:sou|somos|virei|viramos|el[ea]s?\\s+(?:e|eh|sao)|${PARENTE}\\w*\\s+(?:e|eh|sao|virou|viraram))\\s+(?!(?:nao|quase)\\b)(?:\\w+\\s+){0,2}?(?:vegan|vegetarian)`)

const PODE = 'nao\\s+(?:\\w+\\s+)?(?:pode|posso|podem|podemos|podendo|consigo|consegue|devo|deve)'
const COMER = '(?:comer|beber|tomar|ingerir|consumir|provar|cheirar|encostar)'
const MUITO = '(?:(?:muito|super|bem|tao|sempre|extremamente)\\s+)?'
const FAZ_MAL = `f(?:az|azem|ez|izeram)\\s+${MUITO}mal`
// Do que mais se "não pode com" e se "passa mal": nada disso se come.
const NAO_E_COMIDA = '(?:(?:iss?o|isto|ess[ae]s?|est[ae]s?|voces?|vcs?|el[ae]s?|gente|tant[oa]s?|demora|espera|fila|barulho|calor|frio|fome|saudades?|vontade|preco|valor|frete|conta|cart(?:ao|oes)|pix|dinheiro|boleto|link|site|app|aplicativo|celular|tecnologia|internet|carro|moto)\\b)'
const COM_COMIDA = `\\s+com\\s+(?!(?:(?:o|a|os|as)\\s+)?${NAO_E_COMIDA})`
// Com um ingrediente na fala é da pessoa ("não posso comer queijo"); sem ele, só desta conversa ("não consigo comer tudo isso").
const NAO_PODE_COMER = new RegExp(`\\b${PODE}(?:\\s+(?:(?:mais|nem|nunca|ainda|muito)\\s+)*${COMER}\\b(?!\\s+(?:agora|hoje)\\b(?!\\s+(?:nada\\s+)?(?:\\w+\\s+)?${INGREDIENTE}))|(?:\\s+(?:mais|nada))*${COM_COMIDA})`)
// "Não coloca o molho, pode vir separado" e "não gosto de molho pronto" são do jeito de servir e de fazer.
const A_PARTE = `(?!\\w*\\s+(?:pront|industrial|congelad|enlatad|comprad)\\w*)(?!\\w*(?:\\s+(?!${INGREDIENTE})\\w+){0,3}?(?:\\s+|,\\s*(?=(?:pode|mand[ae]|vem|traz|deix[ae]|prefiro|quero)\\b))(?:(?!${INGREDIENTE})\\w+\\s+){0,6}?(?:separad\\w+|a\\s+parte)\\b)`
const TA = '(?:\\W+(?:de\\s+jeito\\s+nenhum|nunca|jamais|nao|ta|ok|viu|hein|por\\s+favor|pf\\w*))'
const NAO_QUER = new RegExp([
  `\\bnao\\s+(?:suporto|aguento|(?:\\w+\\s+)?(?:come|como|comem|comemos|consome|consumo))${ATE_O_INGREDIENTE}`,
  `\\bninguem\\s+(?:\\w+\\s+){0,3}?(?:come(?!\\s+tant)|gosta|bebe|toma|suporta)(?!.{0,80}?\\b(?:mais|tanto)\\b[^,.;!?]{0,40}?(?<!\\b(?:acho|sei|creio|parece|espero|entao|ja|por)\\s)\\b(?:que|quanto|como)\\s+(?:eu|nos|a\\s+gente)\\b)${ATE_O_INGREDIENTE}`,
  `\\b(?:evit(?:o|a|ar|amos|ando)|cortei|parei\\s+(?:de|com)|odei(?:o|a|am)|detest(?:o|a|am)|tirando|(?<!\\b(?:veio|vieram|cheg\\w+|entreg(?:ou|aram)|receb\\w+|troux\\w+)\\s+)(?:tudo|qualquer\\s+\\w+|tod[oa]s?)\\s+menos|nao\\s+(?:quero|queria|quer)\\s+(?:nada\\s+)?com)${ATE_O_INGREDIENTE}`,
  `(?<!\\b(?:tem|sobrou|veio|falta|faltou)\\s)\\bnada${ATE_O_INGREDIENTE}`,
  // "Camarão eu não como". "Camarão eu não como muito" e "hoje" não recusam.
  `${INGREDIENTE}\\s+(?:(?:eu|aqui|em\\s+casa|a\\s+gente|el[ea])\\s+)*nao\\s+(?:com[eo]|comemos|consum[oe]|suport[oa]|(?<!\\b${PRATO}\\s+(?:de|do|da|com)\\s[^,.;!?\\n]*)gost[oa])(?:${TA}|\\W+obrigad\\w*)*\\W*$`,
  // "Gergelim fora", "lactose zero", "porco não", "amendoim e castanha, nada disso".
  `${INGREDIENTE}(?:\\s+(?:fora(?!\\s+d[aeo]\\s+(?:geladeira|freezer|horario|area|estoque|validade|casa|prazo|cardapio))|zero)\\b|\\s+nao(?:(?!.*[?])|${TA}+)\\W*$|.*\\bnada\\s+d(?:isso|ess[ea]s)\\b)`,
  // "Tira a cebola", "não esquece de tirar a cebola", "não coloca cebola", "não gosto de azeitona". "Não gosto da de frango" e "tira de queijo e coloca
  // de frango" são do prato.
  `(?<!\\b(?:nao(?:\\s+precisa)?|esqueci|lembrei|vou|fui|ia)\\s+(?:de\\s+)?)\\btir(?:a|e|ar|em)(?!\\s+(?:(?:mais|so)\\s+)?(?:uma?|dois|duas|\\d+|de)\\b)${ATE_O_INGREDIENTE}${A_PARTE}(?!\\s+d[oa]\\s+(?:freezer|forno|geladeira|congelador|fogo|pote|embalagem|pacote|saco|saquinho|caixa|caixinha))`,
  `\\bretir[ae]${ATE_O_INGREDIENTE}(?!.*(?:[?]|\\b(?:hoje|amanha|loja|balcao|horas?|\\d+\\s*h)\\b))|(?:^|[.!;,\\n])\\s*(?:pode(?:m|ria)?\\s+)?retir(?:a|e|ar)\\s+(?:[oa]s?\\s+)?${INGREDIENTE}(?!.*[?]\\s*\\w|[^.!;,\\n]*\\b(?:hoje|amanha|loja|balcao|horas?|\\d+\\s*h)\\b)`,
  // "Vem com azeitona? Dá pra tirar?"
  `${INGREDIENTE}[^.!;?]*[?]\\W*(?:(?:se|e|ai|entao|da|tem|pode|podem|consegue\\w*|vier|vir|ser|tiver|for|sim|pede|como|pra|para|por|favor|eu|queria|quero|gostaria|de|voces?|vcs?)\\W+){0,8}(?:tir(?:a|ar|em)|sem)(?=\\W*$|\\s+(?:pf\\w*|por\\s+favor|pra\\s+(?:mim|el[ea])|el[ea]s?|isso|sim)\\b)`,
  `\\bnao\\s+(?:(?:precisa|quero\\s+que|pode|e\\s+pra|eh\\s+pra)\\s+)?(?:coloc\\w+|poe|por|ponh\\w+|bot(?:a|e|ar|em)|us(?:a|e|ar|em)|gost(?:o|a|am|amos)|mand(?:a|e|em|ar)(?!\\s+(?:(?:[oa]s?|mais|uma?|ess[ea]|ainda|so)\\s+)*(?:de\\b|${PRATO}))(?!.*\\b(?:hoje|amanha|ainda|agora|antes|fri[oa]s?)\\b))(?!\\s+d[oa]s?\\s+de\\s)${ATE_O_INGREDIENTE}${A_PARTE}`,
  // Passa com o tempo: fica nesta conversa.
  '\\b(?:gravid|gestant|amament)',
].join('|'))
// Diz o risco sem precisar do nome do ingrediente.
const FAZ_MAL_A_ELA = new RegExp([
  `\\b${PODE}${ATE_O_INGREDIENTE}`,
  // "Amendoim não posso", "se tiver soja minha filha não pode".
  `${INGREDIENTE}\\s+(?:tambem\\s+)?(?:(?:el[ea]s?|eu|a\\s+gente|(?:a\\s+|o\\s+)?(?:meu|minha)\\s+\\w+)\\s+)?(?:tambem\\s+)?nao\\s+(?:posso|pode|podem|podemos)\\b(?!\\s+\\w+[aei]r\\b)(?!\\s+(?:hoje|amanha|agora|sabado|domingo|segunda|terca|quarta|quinta|sexta)\\b)`,
  `\\bnao\\s+(?:tolero|tolera|digiro|digere)${ATE_O_INGREDIENTE}`,
  `\\bproibi(?:d[oa]s?|ram|u)\\s+(?:de\\s+)?${COMER}\\b`,
  `\\bpass(?:o|a|am|amos|ar)\\s+${MUITO}mal\\b(?!\\s+d[eo]\\s)(?!\\s+com\\s+(?:(?:o|a|os|as)\\s+)?${NAO_E_COMIDA})`,
  `(?<!\\bo que )\\b(?:me|te|lhe|nos)\\s+${FAZ_MAL}\\b|\\b${FAZ_MAL}\\s+(?:pra|pro|para|a|ao)\\s+(?:mim|ele|ela|minha|meu|gente)\\b`,
  `\\bnao\\s+(?:(?:me|lhe)\\s+)?(?:cai|caem|faz|fazem)\\s+${MUITO}bem\\b|\\bnao\\s+me\\s+dou\\s+(?:${MUITO}bem${COM_COMIDA}|com\\s+(?:(?:o|a|os|as)\\s+)?${INGREDIENTE})|\\bnao\\s+se\\s+d(?:a|ao)\\s+${MUITO}bem\\s+com\\s+(?:(?:o|a|os|as)\\s+)?${INGREDIENTE}`,
  `(?<!\\b(?:nao|nem)\\s)\\b(?:tenho|temos|(?:el[ea]|${PARENTE}\\w*)\\s+tem)\\s+(?:\\w+\\s+){0,2}?problemas?\\s+(?:\\w+\\s+){0,2}?com\\s+(?:(?:o|a|os|as)\\s+)?${INGREDIENTE}`,
  `${INGREDIENTE}\\s+(?:(?:e|eh)\\s+(?:\\w+\\s+)?(?:perigos\\w+|venen\\w+|fatal|mortal)\\s+(?:p|pra|para|pro|a|ao)\\b|(?:p|pra|para|pro)\\s+(?:\\w+\\s+){1,3}(?:e|eh)\\s+(?:\\w+\\s+)?(?:perigos\\w+|venen\\w+|fatal|mortal)\\b)`,
  '\\bme\\s+cai(?:em)?\\s+mal\\b|\\bsensi(?:vel|veis|bilidade)\\s+(?:a|ao|aos|as)\\b',
].join('|'))
// Só com um ingrediente na mesma fala: "minha médica adorou" e "entrega no hospital" não falam de comida. "O médico liberou a carne" é o contrário.
const MEDICO = '(?:orde(?:m|ns)|recomendac\\w+|orientac\\w+|indicac\\w+|prescric\\w+)\\s+(?:d[oa]\\s+)?(?:medic[oa]s?|nutri\\w*|gastro\\w*)|(?:o|a|meu|minha|um|uma|d[oa]|pel[oa])\\s+(?:medic[oa]|dra?|doto|doutora?|nutri\\w*|pediatra|gastro(?!nom)\\w*|cardio\\w*|endocrin\\w*|dermat\\w*|ginec\\w*|alergist\\w*)(?!(?:\\s+(?!(?:so|nao|nem|ainda)\\b)\\w+){0,3}\\s+liber(?:ou|aram)\\b(?!.*\\b(?:so|somente|apenas|menos|sem)\\b))'
// O que só conta com o ingrediente fora do nome do prato: "minha médica amou a torta de frango", "a reação dele com a lasanha de queijo".
const DE_LONGE = `${MEDICO}|reac(?:ao|oes)|intern(?:ad[oa]|ou|aram|ei)\\b(?=.*\\b(?:causa|culpa|depois|quando|pq|porque|com(?:i|er|eu))\\b)|(?:e|eh|da)\\s+(?:caso\\s+de\\s+(?:upa|hospital)|upa)\\b|me\\s+mat(?:a|am|ou)(?!\\s+de\\b)|t(?:ive|eve)\\s+(?:que|de)\\s+ir\\s+(?:pr[oa]|n[oa]|ao)\\s+(?:medico|hospital|ps|pronto|upa|emergencia)\\b|(?:fui|vou|parei|paro|foi|vai|lev(?:a|ou|aram)|me\\s+mand(?:aram|ou)|(?<=${INGREDIENTE}\\s+(?:\\w+\\s+)?)me\\s+mand\\w+)\\s+(?:parar\\s+)?(?:pr[oa]|n[oa]|ao)\\s+(?:hospital(?!\\s+(?:das|sant[ao]|sao)\\b(?!.*\\b(?:causa|culpa|depois|quando|pq|porque|com(?:i|er|eu))\\b))|ps\\b|pronto|upa\\b|emergencia)`
const ME_DEU = 'me\\s+d(?:a|ao|eu)\\s+(?:(?:uma?|muit[oa]|tant[oa]|ate|sempre)\\s+)*'
// "Fico mal com camarão", "fica doente se comer ovo", "quando como queijo fico ruim". "Fica ruim com queijo?" é do prato.
const FICA_MAL = `(?:fi(?:c[oa]|quei|cou)|[ms]e\\s+sent(?:i|e|iu)|me\\s+sinto)\\s+${MUITO}(?:mal|ruim|doente)`
const FICOU_MAL = `(?:${FICA_MAL}(?<!ruim)|fi(?:co|quei)\\s+${MUITO}ruim)`
const QUANDO_COME = '(?:se|quando|(?:vez(?:es)?|sempre|depois|dia|hoje|ontem|assim|logo)\\s+que)\\s+(?:(?:eu|el[ea])\\s+)?com(?:o|er?|i|eu)\\s+'
const DEU_RUIM = `${ME_DEU}(?:ruim|problemas?|negocio(?!\\s+(?:de|bom)\\b)|(?<=\\bum\\s+|${INGREDIENTE}\\s+me\\s+d(?:a|ao|eu)\\s+)troco(?!\\s+(?:p|pra|para|de|em|errad\\w|a\\s+m\\w+)\\b))\\b`
// "Meu forno me deu problema, como esquento a lasanha de frango?"
const DE_USAR = 'banco|forno|fogao|fogareiro|microondas|geladeira|freezer'
const DA_LOJA = '(?:entreg\\w*|pag\\w+|pedi\\w*|motoboy|enderec\\w*|sistema|site|app|aplicativo|link|pix|cart(?:ao|oes)|boleto|troco|comanda|retirad\\w*|busc\\w+|peg\\w+|quer\\w*|compr\\w+|receb\\w+|cheg\\w+|abri\\w*|ir|sair|casa|carro|moto|forno|freezer|geladeira|microondas|internet|celular|telefone)\\b'
const SINTOMA = `ige\\b|(?:boca|lingua|garganta)\\s+(?:\\w+\\s+){0,2}?dormente|proibi(?!tiv)\\w*(?!\\s+(?:de\\s+\\w+r\\b|estacion|entr|parar|ser\\b))|vet(?:ou|ad\\w*)|enxaqueca|palpitac\\w*|taquicardi\\w*|falta de ar|sem ar|(?:(?:nao|sem)\\s+cons[ei]g\\w+|dificuldade\\s+\\w+|dificil)\\s+respirar|desmai\\w+(?!\\s+(?:de\\s+(?:\\w+\\s+)?(?:fome|sono|calor|vontade|rir)|(?:com|quando)\\s+(?:\\w+\\s+){0,2}?(?:vi|preco|valor|tamanho))\\b)|brotoej\\w*|convuls\\w+|me\\s+sufoco|sufoc(?!o\\b)\\w+(?!\\s+(?:de|com)\\s+(?:\\w+\\s+)?(?:trabalh|servic|coisa|calor))|calombos?|verg(?:ao|oes)\\b|erupc\\w*|intoxic\\w*`
  + '|coceira|coc(?:ando|ar|ei|ou)\\b|me\\s+deix(?:a|ou)\\s+(?:\\w+\\s+){0,2}?(?:vermelh|empol(?!g)|inchad|mal\\b|ruim|enjoad|doente|estufad|internad)\\w*|(?:boca|lingua|garganta|pele|corpo|rosto|pescoco)\\s+(?:\\w+\\s+)?(?:coc(?:a|ou)|ard(?:e|eu)|queima|formiga)\\b|aftas?|asma|irritac\\w*|rinite|labios?|inch(?:o|ou|ei|ar?|am|ad\\w*|ac\\w*)\\b(?!\\s+n[oa]\\s+(?:freezer|geladeira|forno|microondas))|estuf\\w*|empachad\\w*'
  + '|(?:em)?pipoca(?:d\\w+|ndo)|empol(?!g)\\w*|empipo(?:c|qu)\\w*|placas?|boca formig\\w*|(?:fico|fiquei|(?:el[ea]|filh[oa]|pele|rosto|corpo|pescoco|cara|bracos?|boca)\\s+(?:\\w+\\s+){0,2}?fic(?:a|ou))\\s+(?:\\w+\\s+){0,2}?vermelh\\w*|fic(?:a|ou)\\s+(?:\\w+\\s+)?vermelh\\w+\\s+(?:quando|se|com|de|depois|toda)|nem\\s+(?:cheirar|encostar)|quase\\s+morr\\w*(?!\\s+de\\b)'
  + `|pass(?:ei|ou)\\s+mal|${FAZ_MAL}|(?:${FICOU_MAL}\\s+com\\s+|${FICA_MAL}\\s+${QUANDO_COME})(?:[oa]s?\\s+)?${INGREDIENTE}|${QUANDO_COME}(?:\\w+\\s+){1,4}?${FICA_MAL}\\b|com(?:i|eu)\\b[^.!?\\n]*\\W${FICOU_MAL}`
  + '|mat(?:a|am|ou)\\s+(?:(?:a|o)\\s+)?(?:meus?|minhas?|el[ea])(?!\\s+(?:fome|vontade|saudade|sede))'
  + `|me\\s+(?!destroi\\w*\\s+a\\s+dieta)(?:adoece|ataca|estufa|incha|coca|destroi|queima|arrebenta|derruba)\\w*|(?:me\\s+)?fech(?:a|ou)\\s+(?:(?:a|o|minha|meu)\\s+)*(?:garganta|glote|peito|traqueia|tod[oa])\\b|${ME_DEU}(?:gastura|piriri|caganeira|reverterio|reac\\w+|queima\\w*|bolinhas?(?!\\s+d[eo]\\b)|mal\\s+estar|ansia|agonia|fraqueza)|(?:se|quando)\\s+(?:(?:eu|el[ea])\\s+)?(?:com[eo]r?|prov\\w+|encost\\w+|tom[aeo]r?|beb[eo]r?)\\b.*\\bmorr[eo]\\b(?!\\s+d[eo]\\b)`
  // "O site me deu problema, quero 2 de frango" não é da comida: aqui ela vem colada.
  + `|(?<!\\b(?:site|sistema|app|aplicativo|link|pix|cartao|internet|celular|${DE_USAR})\\s+(?:\\w+\\s+){0,3}?)${DEU_RUIM}\\W+(?:(?:seri[oa]|feio|grande|horrivel|danad[oa])\\W+)?(?:(?:com|com(?:er|i|o|endo)|depois|quando|sempre|toda|por|porque|pq|se|n[oa]\\s+(?:pele|corpo|barriga|estomago|digestao|garganta))\\W+(?:(?!${DA_LOJA})\\w+\\W+){0,5}?|(?:e|eh|sao|foi|era)\\s+(?:(?:o|a|os|as|com|comer)\\s+)*)?${INGREDIENTE}`
  + `|${INGREDIENTE}(?:\\s+(?:(?!${DA_LOJA})\\w+\\s+){0,5}?|[?]\\W*(?:\\w+\\W+)?|\\W+(?:(?:iss?o|ess[ea]s?|ele|ela|coisas?|tudo|tod[oa]s|sempre|tambem|e|ate|as|vezes|ja|so|que|quando|se|eu|com[eo]r?|qualquer)\\W+)*)${DEU_RUIM}(?!\\s+(?:aqui\\s+)?(?:n[oa]|com|ao|em|pra|para|p)\\s+(?:(?:o|a|os|as|eu|meu|minha)\\s+)?${DA_LOJA})`
  // Com estas, conta também o nome do prato: "teve reação com a torta de amendoim", "a gastro mandou cortar molho de tomate".
  + '|t(?:eve|ive|em|enho)\\s+(?:uma?\\s+)?reac(?:ao|oes)(?!\\s+(?:(?:tao|muito|super|bem|a|mais)\\s+)*(?:otim|boa|melhor|lind|engracad|maravilh|incrivel|positiv|feliz|fof|de\\s+(?:choro|alegria|surpresa)|n[oa]\\s+(?:post|insta|story|grupo|foto|video))\\w*)|parar\\s+(?:pr[oa]|n[oa]|ao)\\s+(?:hospital|ps|pronto\\s+socorro|upa|emergencia)\\W+(?:com|por|porque|pq|depois|de|foi)'
  + `|${INGREDIENTE}.*\\b(?:fui|parar|parei|parou)\\s+(?:pr[oa]|n[oa]|ao)\\s+(?:hospital|ps|pronto\\s+socorro|upa|emergencia)`
  + `|(?:${MEDICO})\\s+(?:\\w+\\s+){0,2}?(?:mand\\w+|ped\\w+|diss\\w+|fal\\w+)\\s+(?:(?:eu|ele|ela|pra|para|que)\\s+)*(?:(?:cort|evit(?!\\w*\\s+sair)|tir|par)\\w+|ficar\\s+longe)`
// "Comi camarão na casa da minha sogra e me deu ruim": de longe, só numa fala que não é do pedido nem do site.
const PASSOU_RUIM = new RegExp(`(?<!\\b(?:${DE_USAR})\\s+(?:\\w+\\s+){0,3}?)\\b${DEU_RUIM}`)
const DO_PEDIDO = /\b(?:entreg|pag|ped[ie]|motoboy|enderec|sistema|site|app|aplicativo|link|pix|cart(?:ao|oes)|boleto|comanda|busc|quer|compr|receb|cheg|escolh|clic|aparec|internet|celular|telefone|cancel|atras|consegu|guard)\w*/
const deuRuim = (fala) => PASSOU_RUIM.test(fala) && !DO_PEDIDO.test(fala)
const COM_INGREDIENTE = new RegExp(`\\b(?:${SINTOMA})\\b|\\bcom(?:i|eu|emos|o|er)\\s+(?:\\w+\\s+){0,3}?${INGREDIENTE}\\W+(?:\\w+\\W+){0,3}?deu\\s+(?:ruim|problema|merda)\\b(?!\\s+(?:n[oa]|com)\\s+(?:\\w+\\s+)?${DA_LOJA})`)
// "Passei mal hoje, não vou buscar a lasanha de queijo": no nome do prato, o ingrediente só conta com a oração ligando um ao outro ("passei mal com a torta
// de camarão", "me deixou empolada a lasanha de queijo") ou com a culpa dita ("passei mal, acho que foi a torta de camarão").
const LIGA = /\b(?:(?<!\b(?:to|tou|estou|ta|esta|acordei)\s)com|por(?!\s+(?:favor|isso)\b)|pq|porque|depois|quando|se|sempre|toda|me(?!\s+(?:ve|mand|entreg|cancel|guard|separ|lig|avis|traz|diz|fal|envi|reserv)\w*)|lhe|cort\w+|evit\w+|tir\w+|par(?:ar|e|ei|ou)|longe|proib\w+|vet\w+)\b/
const FOI_O_PRATO = new RegExp(`\\b(?:foi|foram|culpa|causa)\\s+(?:\\w+\\s+){0,2}?${PRATO}`)
const sintoma = (fala) => COM_INGREDIENTE.test(fala) && (comeu(fala) || FOI_O_PRATO.test(fala)
  || oracoesDe(fala).some((oracao) => COM_INGREDIENTE.test(oracao) && TEM_INGREDIENTE.test(oracao) && LIGA.test(oracao)))
const DE_LONGE_COM_INGREDIENTE = new RegExp(`\\b(?:${DE_LONGE})\\b`)
// "Tive que ir no médico, pode entregar o camarão amanhã?": esse camarão é o da entrega.
const foraDaEntrega = (fala) => oracoesDe(fala).filter((oracao) => !/\b(?:entreg|retir|busc)/.test(oracao)).join('')
// O mal-estar também é de quem está doente hoje: "to com dor de garganta, tem caldo de frango?" é pedido, não restrição. Ligado ao que se
// comeu ("fiquei de cama depois do camarão"), conta mesmo assim.
const MAL_ESTAR = /\b(?:soro|azia|colicas?|diarrei\w*|gases|enjoos?|nausea\w*|vomit\w*|tontura|mal\s+estar|dor(?:es)?\s+(?:de|no|na)|garganta|estomago|intestino|barriga(?!\s+cheia)|banheiro|(?<!\bsem\s+)crises?|rins?|(?:do|no|ao|meu|problemas?\s+de)\s+figado|figado\s+(?:\w+\s+)?(?:ruim|gord\w+|inchad\w+|inflamad\w+|doente)|remedio|choque|de cama)\b/
const DO_QUE_COMEU = new RegExp(`\\b(?:com(?:o|a|i|e|er|ia|eu|endo)|beb(?:o|a|i|e|er|eu|endo)|prov(?:o|ei|ou)|tom(?:o|ei|ou))\\s+(?:\\w+\\s+){0,3}?${INGREDIENTE}`
  + `|${INGREDIENTE}\\s+(?:\\w+\\s+){0,2}?(?:me|lhe|causa|provoca|ataca|inch(?:a|ou)|fech(?:a|ou)|empol(?!g)\\w+)\\b|\\b(?:causa|depois)\\s+d[eoa]s?\\s+(?:\\w+\\s+){0,3}?${INGREDIENTE}`)
const comeu = (fala) => DO_QUE_COMEU.test(fala) || TEM_INGREDIENTE.test(fala.replace(PRATO_DE, ' '))
const DOENTE_HOJE = /\b(?:gripad|resfriad|gripe\b|virose|ressaca)\w*|\b(?:to|tou|estou|ta|esta|estamos|acordei|amanheci)\s+(?:\w+\s+){0,3}?(?:dor|dores|colicas?|enjoos?|enjoad\w+|nausea\w*|diarrei\w*|garganta|azia|vomit\w*|tontura|barriga|estomago|de cama|crises?)\b/
const DEU = /\b(?:me|lhe)\s+d(?:a|ao|eu)\b/
const malDoQueComeu = (fala) => MAL_ESTAR.test(fala) && (DEU.test(fala) || DO_QUE_COMEU.test(fala) || (comeu(fala) && !DOENTE_HOJE.test(fala)))
// "Vai ovo? É que ela não pode", sem dia nem hora na oração: "não posso hoje, só amanhã" é da entrega.
const NAO_PODE_SOLTO = /\bnao\s+(?:\w+\s+)?(?:pode|posso|podem|podemos)\b(?!\s+(?:\w+\s+)?\w+[aeio]r\b)/
const TEMPO = /\b(?:hoje|amanha|agora|sabado|domingo|segunda|terca|quarta|quinta|sexta|dia|horas?|cedo|tarde|noite|semana|almoco|jantar|horario)\b/
const naoPodeSolto = (fala) => fala.split(/[.!?;\n]/).some((oracao) => NAO_PODE_SOLTO.test(oracao) && !TEMPO.test(oracao))


// A alergia declarada: a palavra de saúde basta. Só não conta a oração que, INTEIRA, diz que não tem, que passou ou que é de outra coisa
// (remédio, pó, gato). São formas fechadas: com uma palavra a mais ("sou alérgica não coloca camarão") ela conta.
const DE_COMIDA = `(?:\\s+alimentar\\w*|(?=(?:\\s+(?:aqui|em|na|no|casa|familia|la)){1,4}\\s*:\\s*${INGREDIENTE})|(?=\\s*(?::|\\s(?:a|ao|aos|as|de|com)\\s)\\s*${INGREDIENTE}))`
export const ALERGIA = `\\b(?:(?:hiper|super)?al+(?:er?|r)[gj]i(?!st)\\w*|alegri?c[ao]s?\\b|intoler(?:an|ac|en)\\w*|[cs]eliac\\w*|aplv\\b|anafila\\w*|restric(?:ao|oes)${DE_COMIDA}|(?<=\\b(?:tenho|temos)\\s+(?:\\w+\\s+)?)restric(?:ao|oes)(?!\\s+(?:d[aeo]s?|n[oa]s?|pra|para|com)\\b))`
const TEM_ALERGIA = new RegExp(ALERGIA)
// "Passei mal com o camarão de vocês" é do pedido entregue (reclamação). Só essa oração: o resto da fala continua dizendo a restrição.
const PASSOU_MAL = /\bpass(?:ei|ou|amos|aram) mal\s+(?:(?!(?:e\s+(?![oa]s?\b)|mas|quer(?:ia|o))\b)\w+\s+){0,8}?(?:de ?(?:voces|vcs)|dai(?!\s+(?:eu\s+)?(?:nao|nunca|parei|evit\w+|fui|fiquei)\b)|que (?:eu )?(?:pedi|comprei))\b/
const eQueixa = (oracao) => PASSOU_MAL.test(oracao) && !TEM_ALERGIA.test(oracao) && !NAO_PODE_COMER.test(oracao) && !oracao.includes('?')
export const queixaDoPedido = (fala) => oracoesDe(fala).some(eQueixa)
function semQueixa(fala) {
  const resto = oracoesDe(fala).filter((oracao) => !eQueixa(oracao)).join('')
  // "Passei mal com a lasanha que pedi, tem lactose?": ela desconfia do ingrediente.
  return !queixaDoPedido(fala) || (resto.includes('?') && TEM_INGREDIENTE.test(resto)) ? fala : resto
}
const QUEM = '(?:(?:eu|nos|a gente|aqui|la|em casa|na familia|da familia|todo mundo|tod[oa]s?|el[ea]s?|(?:(?:o|a|os|as)\\s+)?(?:meus?|minhas?|noss[oa]s?)\\s+\\w+'
  + '|(?:to|tou|tava|estava|era|foi)\\s+(?:zoando|zuando|brincando|brincadeira|mentira)|k[kj]+|rs+|gracas a deus|felizmente|que eu (?:saiba|sei)|na verdade|acho que|ent?ao|olha|ah|oi|bom|mas|e|ja|tambem|ainda|sim|nao|n|por aqui)\\s+){0,9}'
const FIM = '(?:\\s+(?:nao|n|viu|ta|ne|aqui|la|em casa|na familia|da familia|por aqui|gracas a deus|felizmente|amem|obrigad\\w*|brigad\\w*|valeu|vlw|gente|moc[ao]|amor|querid\\w*|que eu (?:saiba|sei)|conhecidas?'
  + '|alimentar\\w*|nenhum\\w?|alguma|ainda|tambem|mesmo|sim|ok|beleza|blz|k+|rs+))*\\W*$'
export const LISTA = `(?:(?:o|a|os|as)\\s+)?${INGREDIENTE}(?:\\s+(?:(?:e|ou|nem|a|ao|as|aos|de)\\s+)*${INGREDIENTE})*`
const A_ALGO = `(?:\\s+(?:a|ao|aos|as|de|com)\\s+(?:nada|(?:(?:nenhum\\w?|qualquer|outr[ao]s?)\\s+)*(?:alimento|comida|coisa|ingrediente)s?|isso|${LISTA}))?`
const DETERMINA = '(?:(?:mais|nenhum\\w?|uma?|qualquer|tipo|de|a|essa|esse|muita|problemas?|historico|casos?|com)\\s+)*'
const E_OUTRA = `(?:\\s+(?:ou|nem|e(?!\\s+${ALERGIA}${A_ALGO}\\W*$))\\s+(?:${ALERGIA}|restric\\w+|doenca|nada)${A_ALGO})*`
// "Refiz os exames e não sou celíaca", "descobri que não tenho alergia", "o médico falou que…".
const SOUBE = '(?:(?:(?:re)?fiz|repeti)\\s+(?:(?:o|os|uns|um|novos?|todos)\\s+)*(?:exames?|testes?)\\s+(?:(?:de\\s+novo|novamente)\\s+)?e\\s+(?:deu\\s+que\\s+)?|(?:descobri|vi|soube|(?:(?:o|a|meu|minha)\\s+)?(?:medic[oa]|exame|teste)\\s+(?:disse|falou|deu|mostrou))\\s+(?:que|q)\\s+)?'
const fechada = (...formas) => new RegExp(formas.map((forma) => `^\\W*${QUEM}${forma}${FIM}`).join('|'))
const ANTES = '(?:antes|antigamente|na infancia|quando\\s+(?:era\\s+)?(?:bebe|crianca|pequen\\w*|(?:mais\\s+)?nov[oa]))'
const NAO_TEM = fechada(
  `${SOUBE}(?:n+|n+a+o+|na+um|num|nunca|jamais|nem|ninguem|ngm)\\s+${QUEM}(?:(?:tenho|temos|tem|tive|tivemos|teve|ha|existe|possu\\w+)\\s+)${DETERMINA}${ALERGIA}${A_ALGO}(?:\\s+(?:e|ou|nem)\\s+(?:${ALERGIA}|restric\\w+|nada)${A_ALGO})*`,
  `${SOUBE}(?:n+|n+a+o+|na+um|num|nunca|nem|ninguem|ngm)\\s+${QUEM}(?:(?:sou|somos|sao|e|eh|seja)\\s+)?${DETERMINA}${ALERGIA}${A_ALGO}${E_OUTRA}`,
  `(?:(?:e|somos|familia)\\s+)*(?:sem|zero|nenhum\\w?|nada\\s+de)\\s+${DETERMINA}${ALERGIA}${A_ALGO}${E_OUTRA}`,
  `(?:(?:tenho|temos|sou|somos|tem|de|sobre|quanto|a|alguma)\\s+)*${ALERGIA}${A_ALGO}\\s*:?\\s*(?:(?:eu|a gente|aqui)\\s+)?(?:n|nao|nenhum\\w?|zero|nada|ninguem)(?:\\s+(?:tenho|temos|tem|sou|somos|e|ha))?`,
  // "Minha filha teve alergia com camarão" é reação, e conta; "tinha" e "tive na infância" são do passado.
  `(?:era|eram|tinha|tinham)\\s+${DETERMINA}${ALERGIA}${A_ALGO}(?:\\s+${ANTES})?`,
  `(?:tive|teve|tivemos)\\s+${DETERMINA}${ALERGIA}${A_ALGO}\\s+${ANTES}`,
)
// "Não tenho mais alergia", "a alergia passou", "sarei da alergia": nem declara nem deixa de pé o que foi dito (`restricaoDesfeita`).
const SARAR = '(?:passou|sumiu|acabou|curou|sarou|(?:deu|foi)\\s+(?:negativ\\w+|descartad\\w+))'
const NAO_TENHO_MAIS = fechada(`(?:n|nao|nunca)\\s+(?:tenho|temos|tem|sou|somos|e|eh)\\s+mais\\s+(?:(?:a|essa|aquela|minha|de)\\s+)*${ALERGIA}${A_ALGO}`)
const ACABOU = fechada(
  `(?:(?:a|minha|essa|aquela)\\s+)*${ALERGIA}${A_ALGO}(?:\\s+(?:del[ae]|d[oa]s?\\s+\\w+(?:\\s+\\w+)?))?\\s+(?:ja\\s+)?${SARAR}`,
  `(?:(?:me|se)\\s+)?(?:sarei|sarou|curei|curou|superei|superou|livrei|livrou|(?:estou|to|fiquei|ficou|esta)\\s+(?:livre|curad[oa]))\\s+(?:(?:da|de|a|minha|dessa|essa)\\s+)*${ALERGIA}${A_ALGO}`,
)
// "Tenho alergia a camarão" + "já passou": acabou a alergia. Com mais alguma coisa na fala ("tá com falta de ar") ou "tô com alergia", passou foi a crise.
const SO_TEM = fechada(`(?:(?:ola|opa|boa|dia|tarde|noite|tudo|bem|so|avisando|que)\\s+)*${QUEM}(?:(?:tenho|temos|tem|sou|somos|e|eh)\\s+)?${DETERMINA}${ALERGIA}${A_ALGO}`)
export const soDeclara = (fala) => SO_TEM.test(fala.replace(/[^\w\s]+/g, ' '))
// "Ainda não sarei da alergia", "a alergia passou não": continua.
const AINDA_NAO = /\b(?:n+|nao|nem|nunca|ainda)\b/
export const alergiaPassou = (oracao) => ACABOU.test(oracao)
export const alergiaAcabou = (oracao) => NAO_TENHO_MAIS.test(oracao) || (ACABOU.test(oracao) && !AINDA_NAO.test(oracao))
// Depois do "não": "…, nem intolerância a lactose", "…, intolerância". Já "alergia não, intolerância a lactose" diz o que ela tem.
const SO_MAIS_UMA = new RegExp(`^\\W*(?:(?:ou|nem)\\s+${ALERGIA}(?:\\s+(?:a|ao|aos|as|de|com)\\s+\\w+)?|${ALERGIA}(?:\\s+(?:a|de|com)\\s+(?:nada|nenhum\\w*(?:\\s+\\w+)?))?)\\W*$`)
const OUTRA_COISA = 'poeira|po\\b|acaro|mofo|perfume|esmalte|penicilin|dipiron|antibiotic|remedi|medicament|picada|mosquito|inset|abelha|formiga|gat[oa]s?\\b|cachorr|pelos?\\b|polen|louca\\b|faxina|sabao|detergente|maquiage|cosmetic'
const OUTRAS_COISAS = new RegExp(`(?:\\be\\s+)?\\b(?:(?:a|ao|aos|as|de|do|da)\\s+)?(?:${OUTRA_COISA})\\w*(?:\\s+d[eoa]\\s+(?!${INGREDIENTE})\\w+)?(?:\\s+e\\b)?`, 'g')
const DE_OUTRA_COISA = new RegExp(`\\b(?:cachorr|cadel|gatinh|gat[oa]s?\\b|dog|pet\\b).*${ALERGIA}|${ALERGIA}\\s+(?:a|ao|aos|as|de|do|da|com)\\s+(?:\\w+\\s+){0,2}?(?:${OUTRA_COISA}`
  + '|fila|demora|espera|atras\\w*|trabalh|segunda|acordar|academia|mentira|preguica|boleto'
  + '|(?:gente|homem|pessoa)\\s+(?:chat|fals|feia|mal|folgad|lerd|enrolad|ignorant|burr|ruim|grossa|mentiros|que\\b))')
const DO_PUBLICO = new RegExp('\\b(?:p|pra|para|pros?|pras?)\\s+(?:\\w+\\s+)?(?:quem|pessoas|clientes|gente|publico|alergi[ac]|alergicos|celiac|intoler)'
  + '|\\b(?:linha|opc(?:ao|oes)|cardapio|produtos?|tabela|indic\\w*|recomend\\w*|moda|todo\\s+mundo|(?:se|caso)\\s+(?:\\w+\\s+){0,2}(?:alguem|algum\\w*|tem|tiver|tenha|houver|for))\\b')
// Na pergunta, só com a pessoa dita: "sou alérgica a camarão o nhoque leva?", "a Sofia é alérgica, tem problema?", "é pra minha filha".
const DIZ_DE_QUEM = new RegExp(`\\b(?:sou|somos|estou|to|tou|tenho|temos|el[ea]s?|meus?|minhas?|noss[oa]s?|em casa|${PARENTE}\\w*)\\b.*${ALERGIA}`
  + `|\\b[oa]\\s+\\w{3,}\\s+(?:e|eh|tem|ta|esta)\\s+(?:(?:muito|super|bem)\\s+)?${ALERGIA}`)
const PRA_ALGUEM = new RegExp(`\\b(?:p|pra|para|pro|com)\\s+(?:mim|(?:(?:o|a)\\s+)?(?:meu|minha|noss[oa])s?\\s+${PARENTE})`)
// Depois do "não": "só camarão", "minha filha tem (a leite)", "minha filha, camarão", "a leite eu tenho", "agora é camarão".
const EXCECAO = new RegExp([
  `^\\W*(?:e\\s+)?(?:so|somente|apenas|menos|exceto|fora|tirando|a nao ser)\\s+(?:(?:a|ao|o|os|as|com|mesmo|e)\\s+)*(?:${INGREDIENTE}|eu(?=\\W*$|\\s+(?:tenho|sou|mesm[oa]|aqui)\\b)|(?:(?:minhas?|meus?|noss[oa]|uma?)\\s+)*${PARENTE})`,
  // "Só o Pedro", "só a Nina a ovo", "quem tem é o João". "Só a entrega" e "só o pix" são de outra coisa.
  `^(?!.*[?])\\W*(?:e\\s+)?(?:so|somente|apenas|menos|exceto|tirando|quem\\s+(?:tem|e)\\s+(?:e|eh))\\s+[oa]\\s+(?!${INGREDIENTE}|(?:${PRATO}|entrega|pix|endereco|cardapio|valor|preco|frete|taxa|horario|link|nome|numero|pagamento|conta|loja|pedido|resto|outr[oa]|que|mesm[oa]|quantidade|tamanho|data|hora|chave|cartao|troco|comprovante|cliente|pessoal)\\b)\\w{3,}(?:\\s+(?:(?:que|sim)\\s+)*(?:tem|e|eh))?(?:\\s+(?:a|ao|aos|as|com)\\s+${INGREDIENTE}.*)?\\W*$`,
  // "O Pedro tem (a ovo)", "é minha filha". "A Julia tem uma dúvida" e "e minha filha também não" ficam de fora.
  `^(?!.*[?])\\W*(?:e\\s+)?[oa]s?\\s+(?!${INGREDIENTE}|(?:entrega|loja|festa|moca|comida|hora|casa|rua|conta|eu|ja|so|la|ai|vc|nem)\\b)\\w{2,}\\s+(?:(?:que|sim|tambem|ja)\\s+)*(?:tem|e|eh)(?:\\s+(?:sim|tambem))?(?:\\s+(?:a|ao|aos|as|com)\\s+${INGREDIENTE}.*)?\\W*$`,
  `^\\W*(?:(?:e|eh|so|sim|a|o|com)\\s+)+(?:minhas?|meus?|noss[oa]s?)\\s+${PARENTE}\\w*(?:\\s+(?:que\\s+(?:tem|e|eh)|mais\\s+\\w+|cacula|mesmo|sim))*\\W*$`,
  `${PARENTE}\\w*\\s+(?:(?:que|sim|tambem|ja|ainda)\\s+)*(?:tem|e|eh|sim)(?:\\s+(?:sim|tambem))?(?:\\s+(?:a|ao|aos|as|com)\\s+.*)?\\W*$`,
  `${PARENTE}\\w*\\W+(?:(?:a|ao|e|eh|com)\\s+)*${INGREDIENTE}`,
  `\\b(?:tudo|qualquer\\s+\\w+|tod[oa]s?)\\s+menos\\s+(?:(?:o|a|os|as)\\s+)?${INGREDIENTE}`,
  `^\\W*(?:e\\s+)?(?:a|ao|aos|as)\\s+${INGREDIENTE}\\s+(?:(?:eu|el[ea])\\s+)?(?:sim|tenho|tem|sou|e)\\b`,
  `^(?!.*[?])\\W*(?:(?:e|agora|hoje|na\\s+verdade)\\s+)*(?:e|eh|sou|tenho|tem|sim|era|qui[sz]\\s+dizer|quer\\s+dizer|digo)\\s+(?:(?:so|somente|apenas)\\s+)?(?:(?:a|ao|aos|as)\\s+)?${LISTA}${FIM}`,
].join('|'))
// As orações da fala, cada uma com a pontuação dela.
export const oracoesDe = (fala) => (fala.match(/[^.!?;,\n]+[.!?;,\n]*/g) ?? [])
  .flatMap((frase) => frase.split(/\b(?:porque|pois|mas|porem|so que)\b/)).filter((oracao) => /\w/.test(oracao))
// As perguntas do texto, uma por uma. Procurar já pelo "?" volta a cada letra do texto que não tem nenhum.
export const perguntasDe = (texto) => (texto.match(/[^.!?\n]+[.!?]?/g) ?? []).filter((frase) => frase.endsWith('?'))
export const naoTemAlergia = (oracao) => NAO_TEM.test(oracao)
const negaAlergia = (oracao) => NAO_TEM.test(oracao) || alergiaAcabou(oracao)

const eDeOutraCoisa = (oracao) => TEM_ALERGIA.test(oracao) && DE_OUTRA_COISA.test(oracao) && !TEM_INGREDIENTE.test(oracao)

// Cada oração com o que diz de alergia: 'pessoa', 'pedido' (a do público, ou só perguntada), 'nega' ou null.
function dizDaAlergia(oracao, negou, fala) {
  if (!TEM_ALERGIA.test(oracao)) return negou && EXCECAO.test(oracao) ? 'pessoa' : null
  // "Já tinha alergia a camarão, agora é a ovo também": valem as duas.
  const somou = /\btinha/.test(oracao) && /\btambem\b/.test(fala)
  if ((negaAlergia(oracao) && !somou) || (negou && SO_MAIS_UMA.test(oracao))) return 'nega'
  if (eDeOutraCoisa(oracao)) return null
  return DIZ_DE_QUEM.test(oracao) || PRA_ALGUEM.test(fala) || (!oracao.includes('?') && !DO_PUBLICO.test(oracao)) ? 'pessoa' : 'pedido'
}
function lerAlergia(fala) {
  let negou = false
  let segue = false
  return oracoesDe(fala).map((oracao) => {
    // "Tenho alergia a dipirona, e também a funghi", "… a poeira, mofo e camarão".
    const resto = segue ? oracao.replace(OUTRAS_COISAS, ' ') : oracao
    const diz = segue && SO_O_ITEM.test(resto) ? 'pessoa' : dizDaAlergia(oracao, negou, fala)
    segue = eDeOutraCoisa(oracao) || (segue && !/\w/.test(resto))
    negou ||= diz === 'nega'
    return { oracao, diz }
  })
}

// "Meu colesterol que lute kkk" é piada e não passa desta conversa; "sou diabética rs" é dela.
const RINDO = /\b(?:k[kj]+|rs+|(?:ha|he|hua|hue){2,}\w*)\b/
// "Assim eu passo mal kkkk", "essa lasanha de queijo me mata kkk".
const BRINCA = /\bpass(?:o|a|ar)\s+(?:(?:muito|ate)\s+)?mal\b|\bme\s+mata/
const brinca = (fala) => RINDO.test(fala) && BRINCA.test(fala) && !TEM_INGREDIENTE.test(fala.replace(PRATO_DE, ' '))
const E_DE_ALGUEM = new RegExp(`\\b(?:sou|tenho|temos|(?:el[ea]|${PARENTE}\\w*)\\s+(?:e|eh|tem|ta|esta))\\b`)
export function falaDeRestricao(fala) {
  const inteira = porExtenso(fala)
  const lidas = lerAlergia(inteira)
  const alergias = lidas.map(({ diz }) => diz)
  if (alergias.includes('pessoa')) return 'pessoa'
  // "Não tenho alergia a camarão não" não recusa o camarão.
  const dita = semQueixa(lidas.some(({ diz }) => diz === 'nega') ? lidas.filter(({ diz }) => diz !== 'nega').map(({ oracao }) => oracao).join('') : inteira)
  const naoPodeComer = NAO_PODE_COMER.test(dita)
  // "Não tenho alergia a glúten, mas não posso comer".
  const temIngrediente = TEM_INGREDIENTE.test(naoPodeComer ? inteira : dita)
  const doenca = DOENCA.test(dita)
  const fazMal = !brinca(dita) && (FAZ_MAL_A_ELA.test(dita) || (temIngrediente && (naoPodeComer || sintoma(dita) || deuRuim(dita) || malDoQueComeu(dita))) || (DE_LONGE_COM_INGREDIENTE.test(dita) && comeu(foraDaEntrega(dita))))
  if (fazMal || NAO_COME_BICHO.test(dita) || (doenca && (!RINDO.test(dita) || E_DE_ALGUEM.test(dita)))) return 'pessoa'
  return alergias.includes('pedido') || doenca || naoPodeComer || NAO_QUER.test(dita) || PEDE_SEM.test(dita) || (temIngrediente && naoPodeSolto(dita)) ? 'pedido' : null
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
export const SO_O_ITEM = new RegExp(`^(?!.*\\b[oa]s?\\s+de\\s)\\W*(?:(?:e|eh|so|somente|apenas|principalmente|tambem|sou|tenho|agora|a|ao|as|aos|de)\\s+)*(${LISTA})${FIM}`)
const DIZ_TUDO = new RegExp(`(?:${ALERGIA}(?:\\s+(?:alimentar\\w*|forte|grave|sever[ao]|seri[ao]))*\\s*:?\\s*(?:(?:e|eh|so|a|ao|aos|as|de|com)\\s+)*(?:proteinas?\\s+d[oa]s?\\s+)?`
  + `|\\b(?:sem|zero)\\s+(?:nada\\s+de\\s+)?|\\bnao\\s+(?:pod\\w+|poss\\w+|com[eo]\\w*|consom\\w+|toler\\w+)\\s+(?:${COMER}\\s+)?(?:nada\\s+)?(?:(?:de|com)\\s+)?)`
  + `(${LISTA})\\b(?!\\s+(?:(?:e|ou|nem|mais|com|alem)\\b|tambem\\s+\\w))`)
const DIETA = /\b([cs]eliac\w*|aplv)\b(?!\s+(?:(?:e|ou|nem|mais|com)\b|tambem\s+\w))/
const SO_DIZ_QUE_TEM = fechada(`(?:(?:tenho|temos|tem|sou|somos|e|eh|estou|to|lembra|que)\\s+)*${DETERMINA}${ALERGIA}(?:\\W+lembra\\w*)?`)
const TEM_PARENTE = new RegExp(`\\b${PARENTE}`)
export const citaIngrediente = (frase) => TEM_INGREDIENTE.test(frase) && !PEDE.test(frase)
// "…a camarão, pinoli": a palavra solta depois da lista pode ser mais um item.
const CORTESIA = new RegExp(`^(?:\\s+(?:(?:por\\s+)?(?:favor|gentileza)|pf\\w*|cuidado|atencao|nao\\s+(?:coloc\\w+|por|us[ae]r?|bot[ae]\\w*|posso|pode)|muito|bom|boa|dia|tarde|noite|oi|ola|tudo|bem|certo|desde|ja))*${FIM}`)
export const podeSerItem = (oracao) => /^\W*(?:\w+\W+){0,2}\w+\W*$/.test(oracao) && ![PEDE, AFIRMA, SO_EU, DE_ALGUEM, OUTRO_ASSUNTO].some((padrao) => padrao.test(oracao)) && !CORTESIA.test(` ${oracao}`)
// "…, tudo que vem do mar", "…, meu marido a kiwi": a lista continua, e os nomes não dizem tudo.
const TEM_MAIS = new RegExp(`\\b(?:tudo\\s+(?:que|d[eoa]s?|com|q)|tod[oa]s?\\s+(?:os?|as?|tipos?)|qualquer|etc|derivad\\w+|ess[ae]s\\s+coisas|parecid\\w+|similar\\w*|mar|em\\s+geral|trac(?:os|inhos)|contamina\\w*|nada\\s+(?:d[eoa]s?|com|que))\\b|\\b${PARENTE}\\w*\\s+(?:(?:tambem\\s+)?nao|a|ao|aos|as|de|com)\\s+\\w{3,}`)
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
    } else if (diz !== 'nega' && (citaIngrediente(oracao) || (continua && podeSerItem(oracao)) || (declara.length > 0 && TEM_MAIS.test(oracao)))) certo = false
    if (lista || item) nomes.push(...nomesEm((lista ?? item)[0]))
    if (restringe || item) declara.push(oracao)
    continua = restringe || item !== null || (respondendo && diz !== 'nega')
  }
  return { nomes: [...new Set(nomes)], certo: certo && !emAberto && nomes.length > 0, generica: generica && nomes.length === 0, declara: declara.join(' ') }
}

// A resposta curta só diz algo com a pergunta da loja logo antes. São três, e em cada uma a resposta quer dizer uma coisa:
//  tem?   "Alguém tem alergia?", "algo que faz mal?", "problema com camarão?": evita quem diz "sim", "minha filha", "camarão";
//  tiro?  "Quer sem cebola?", "tem algo que eu deva tirar?": "sim", "pode", "cebola";
//  ponho? "Vai com pimenta?", "pode comer glúten?", "tudo bem ter leite?": "não", "melhor evitar", "ele não pode".
// "Algo que não possa?" e "tem algum alimento que vocês não podem comer?" perguntam o mesmo.
const DE_ALERGIA = /\b(?:alergi|intoler|celiac|diabet|aplv|restri[cs](?!\w*\s+(?:de|no|na|pra|para)\s+(?:horario|entrega|acesso|endereco|data|dia))|(?:algo|algum\w*(?!\s+(?:dia|data|hora|horario))|coisa|comida|alimento|ingrediente)\b[^.!?\n]*\bnao\s+(?:pod\w+|poss\w+)(?:\s+comer)?\s*[?])/
const TEM = new RegExp(`\\bnao\\s+(?:come|comem|(?:pode|podem)(?:\\s+${COMER}|\\s*[?]|(?:\\s+com)?${ATE_O_INGREDIENTE}))`
  + `|\\bproibid|\\bevit(?:a|ar|am)\\b(?!\\s+(?:\\w+\\s+){0,2}?(?:filas?|atras\\w*|demora|espera|trocas?|confus\\w*|erros?|problemas?|taxa|frete)\\b)|\\b(?:faz|fazem|passam?)\\s+mal\\b|(?<!\\b(?:tivemos|tive|houve)\\s+(?:um\\s+)?)\\bproblemas?\\s+(?:\\w+\\s+){0,5}?${INGREDIENTE}|\\b${INGREDIENTE}.*\\bproblema\\b`)
// "Hoje estamos sem camarão" é falta do prato, e "vai retirar o frango hoje?" é a retirada na loja.
const TIRO = new RegExp(`(?<!\\b(?:estamos|ficamos|estou|esta|ta|tamos|to)\\s+(?:hoje\\s+)?)\\b(?:sem|fora)${ATE_O_INGREDIENTE}|${INGREDIENTE}\\s+fora\\b|^(?!.*\\bretir\\w+.*\\b(?:hoje|amanha|agora|aqui|loja|balcao|pessoalmente|horas?|\\d+\\s*h)\\b)(?=.*\\b(?:(?:re)?tir(?:o|a|ar|e|amos)|incomoda|atrapalha)\\b)(?=.*\\b(?:${INGREDIENTE}|algum\\w*|algo\\b))`)
// "Quer o molho separado?" + "não": ela quer o molho, junto.
const COMO_VEM = new RegExp(`${INGREDIENTE}\\s+(?:(?:vai|vem|fica|bem|mais)\\s+)*(?:separad|a\\s+parte|extra|a\\s+mais|quente|fri[oa]|congelad|gelad|assad|pront|inteir|fatiad|picad|ralad)`)
const PONHO = new RegExp(`\\b(?:coloc\\w+|ponho|por|bot[ao]r?|us(?:o|ar|amos)|com|ter|tem|tiver|leva|vai|quer|aceita|come|comem|comer|pode|podem|v?ir|mand\\w+)\\s+(?:(?:um|uma|pouco|pouquinho|o|a|os|as|de|com|ter|ser|no|na|muit[oa])\\s+){0,4}${INGREDIENTE}|(?<!\\bde\\s+)${INGREDIENTE}\\W+(?:(?:(?:el[ea]s?|voces?|vcs?)\\s+)?podem?\\s*[?]|(?:(?:ja|esta|ta)\\s+)*liberad(?!.*\\b(?:retir|entreg|busc)))`)
// "Com queijo ou requeijão?", "troco por mussarela?", "você pediu com queijo, certo?": o "não" é da escolha, não do ingrediente.
const DE_ESCOLHA = /\b(?:troc\w+|mais|pediu|confirm\w+|certo|interesse|prefer\w+|kits?|combos?|vinho|cervejas?|refri\w*|(?<!\bcome\w*\s(?:\w+\s){0,3})ou)\b/
export const TEM_PRATO = new RegExp(`\\b${PRATO}\\b`)
// "A torta de frango", "o de camarão", "quer de queijo ou de frango?": o ingrediente ali é o nome do prato.
const PRATO_DE = new RegExp(`\\b(?:${PRATO}\\s+(?:de|do|da|com|ao|a)|(?:[oa]s?|uma?|\\d+|dois|duas|tres|quatro|cinco|seis|quer|querer|ser|prefere|ou)\\s+de)\\s+${INGREDIENTE}(?:\\s+(?:e|com)\\s+${INGREDIENTE})*`, 'g')
// O que a fala cita fora do nome do prato.
export const citados = (fala) => fala.replace(PRATO_DE, ' ').match(CADA_INGREDIENTE) ?? []
// "Pode ser com caldo de camarão?" + "melhor evitar", "ele quer o nhoque de camarão?" + "ele não pode": ali é o ingrediente.
const DO_PRATO = new RegExp(`\\b${PRATO}\\s+(?:de|do|da|com)\\s+`, 'g')
// "Alguém tem alergia a camarão?" + "não" é boa notícia: ali o ingrediente não é o que a loja vai pôr.
const ALERGIA_A = new RegExp(`\\b(?:alergi|intoler|restri|problema)\\w*\\s+(?:a|ao|aos|as|de|com)\\s+${INGREDIENTE}(?:(?:\\s*,\\s*|\\s+)(?:(?:e|ou|a|ao|as|aos|de)\\s+)*${INGREDIENTE})*`, 'g')
const LEVA = new RegExp(`\\b(?:leva|vai|tem|contem|usamos)\\b.*\\b${INGREDIENTE}`)
const ELA_NAO_PODE = new RegExp(`\\b(?:el[ea]s?|a gente|${PARENTE}\\w*)\\s+nao\\s+(?:pod|com[eo])`)
const EITA = /^\W*(?:(?:vix[ie]|ixi|ih+|eita|ai|hum+|nossa|opa|poxa|oi|entao|olha|ah|ow|na\s+verdade)\b\W*)+/
const NEGOU = /\b(?:n+|n+a+o+|na+um|nops?|nem|nad\w+|nenhum\w*|ninguem)\b/
const SO_ESSE_NAO = new RegExp(`^\\W*${INGREDIENTE}\\s+(?:n|nao)\\W*$`)
const SO_NAO = /^\W*(?:(?:(?:melhor|prefiro(?:\s+que)?)\s+)?(?:n+|n+a+o+|na+um|nops?|nem|jamais)\b(?!\W+(?:tem|ha|faz|vejo|sei|entendi|vi|recebi|sao|tenho\s+(?:prefer\w+|duvida))\b)|(?:melhor|prefiro)\s+(?:evitar|tirar)|(?:(?:melhor|prefiro|quero|pode ser)\s+)?sem\b(?!\s+(?:problema|pressa|crise|duvida|estresse))|deus\s+me\s+livre)|\bnao\W*$/
const DISPENSA = /\b(?:obrigad\w*|hoje|amanha|por enquanto|agora|so isso|ja (?:tenho|pedi)|caro|valeu|vlw|precis\w+)\b/
// "Quer de queijo ou de frango?" + "não, quero de carne" é escolha de prato.
const ESCOLHEU = /(?<!\bnao\s)\b(?:quero|queria|prefiro|pode\s+ser|mand[ae]|me\s+ve)\s+(?:a|o|de|do|da|uma?|com|\d+)\b/
const NAO_PODE = /\bnao\s+(?:pod|poss|com[eo]|aguent|toler)/
const PODE_TIRAR = /\b(?:si+[mn]+|s+|aham|uhum|isso|assim|sem|fora|(?:re)?tir[aeo]r?|incomoda|atrapalha|prefiro|precisa|deve|claro|confirm\w+|continua|sempre|por favor|pf\w*|pode|quero|exato|certo|mand[ae]|tod[ao]s|d[ao]s\s+(?:duas|dois|tres))\b(?!.*\b(?:taxa|frete|entrega)\b)/
const FICA_COM = /\bcom\b(?!\s+certeza)|\b(?:deix[ae](?!\s+(?:de\s+)?fora)|normal|complet[oa]|gosto|amo|ador\w+|pode\s+(?:por|colocar|botar))\b/
const soIngrediente = (fala) => fala.split(/[.!;,\n]+/).some((oracao) => citaIngrediente(oracao) && !TEM_PRATO.test(oracao))

// "Sim", "tenho", "eu", "camarão", "minha filha de 3 anos". "Tenho uma dúvida" e "minha filha adora" são de outro assunto.
const AFIRMA = new RegExp(`^\\W*(?:(?:eu|aqui|a gente|em casa|tod[oa]s|infelizmente|pior que|tambem)\\s+)*(?:(?:infelizmente|claro|bastante|muit[oa]|tambem)(?=\\W*$|\\s+(?:que\\s+)?sim\\b)|(?:problema\\s+)?si+[mn]+|s+|aham|uhum|isso|com\\s+certeza|temos|tenh[ou](?!\\s+(?:(?:uma?|outra)\\s+)?(?:que|de|interesse|duvida|pergunta))`
  + `|sou(?=\\W*$|\\s+(?:sim|(?:a|ao|aos|as)\\s+${INGREDIENTE})\\b)|tem(?=\\W*$|\\s+(?:sim|uma?|a)\\b))\\b`)
const SO_EU = /^\W*(?:(?:so|sou|sim|e)\s+)*eu(?:\s+(?:sim|tenho|sou|tambem|mesm[oa]|e\b.*))?\W*$/
const DE_ALGUEM = new RegExp(`\\b(?:el[ea]s?|${PARENTE}\\w*)\\b`)
const OUTRO_ASSUNTO = /^\W*(?:(?:e|eh|vai\s+ser|sera|p|pra|para|pr[oa]s?|um|uma|o|a|no|na|do|da)\s+)*(?:aniversarios?|festa|almoco|jantar|natal|ceia|evento|casamento|batizad\w+|churrasco|presente|surpresa)\b|\b(?:casa|rua|avenida|av|apto|apartamento|bloco|portaria)\s+(?:d[aoe]s?\b|\d)|\b(?:com[eo]\w*|ador\w+|gost\w+|quer\w*|am[ao]|busc\w+|peg\w+|pag\w+|pass\w+|cheg\w+|receb\w+|mor[ao]\w*|lig\w+|fal\w+|pedi\w*)\b/
// "Alergia não, intolerância", "alergia não, mas passo mal": é o que ela tem.
const ALERGIA_NAO = new RegExp(`^\\W*${ALERGIA}\\s+(?:n|nao)\\W*$`)
// "É", "exato", "é grave": à pergunta de alergia, é sim.
const E_SIM = /^\W*(?:(?:e|eh|isso|pior\s+que|bem|muito|bastante)\s+)*(?:e|eh|exat\w+|positivo|corret\w+|certo|verdade|grave|seri[ao]|serissim\w+|demais|de\s+verdade)(?:\s+(?:sim|isso|mesmo|viu|moca|k+))*\W*$/
// "Ninguém tem alergia, né?" + "é": aí o sim é não.
const NEGADA = /\b(?:sem|ninguem|nenhum\w*|nao\s+tem)\b/
// "Acho que sim", "lá em casa tem", "claro que tenho".
const ACABA_EM_SIM = /\b(?:si+[mn]+|tem|tenho|temos)(?:\s+(?:viu|ne|k+|rs+))*\W*$/
// "Alguém tem alergia?" + "nada de camarão", "leite não dá".
const RECUSA_O_ITEM = new RegExp(`^\\W*(?:(?:mas|ja|so|agora|porem)\\s+)*(?:(?:nada|nenhum\\w*)\\s+(?:de\\s+|com\\s+)?${INGREDIENTE}|${LISTA}\\s+(?:(?:n|nao)\\b(?!\\s+(?:tenh\\w*|tem|faz|sei|precis\\w*)\\b)|nem\\s+pensar|jamais|nunca))`)
// "Ovo pode, leite não": o que ela solta diz que o resto é recusa.
const SOLTA = /\b(?:podem?|com[eo]|tudo\s+bem|tranquil\w+|ok)\b/
const soltou = (oracoes) => oracoes.some((oracao) => SOLTA.test(oracao) && TEM_INGREDIENTE.test(oracao) && !NEGOU.test(oracao))
const recusas = (oracoes, pergunta) => (!TEM_INGREDIENTE.test(pergunta) || soltou(oracoes) ? oracoes.filter((oracao) => RECUSA_O_ITEM.test(oracao)) : [])
// "Vou ver aqui", "deixa eu perguntar", "já te falo": a resposta ainda vem, e o "ok" da loja no meio não encerra a pergunta.
export const VAI_VER = /\b(?:vou|deixa?|deixe)\s+(?:(?:eu|so|te|aqui)\s+)*(?:ver|perguntar|confirmar|checar|verificar|consultar)\b|\b(?:pera\w*|(?:um|so\s+um)\s+(?:moment\w+|minut\w+|segund\w+|instant\w+)|ja\s+(?:te\s+)?(?:falo|digo|aviso|respondo|confirmo))\b/
// O que responde outra coisa. "Uma pessoa", "a mais nova", "às vezes" não estão aqui (`respostaIncerta`).
const MUDOU_DE_ASSUNTO = /\b(?:ok\w*|oi+|ola|bom|boa|dia|obrigad\w*|obg\w*|brigad\w*|valeu|vlw|blz|beleza|show|otim\w+|perfeit\w+|combinad\w+|fechad\w+|certinho|pix|cartao|dinheiro|troco|debito|credito|endereco|numero|cep|entreg\w*|retir\w*|amanha|hoje|agora|horas?|h|sabado|domingo|\w+\s+feira|(?:na|pra)\s+(?:segunda|terca|quarta|quinta|sexta)|aniversario|isso|tudo|liberad\w*|tranquil\w*|livres?|sem|zero|zerad\w+|negativ\w+|nunca(?!\s+com[ei]\b)|jamais|nope|normal|imagina|gracas|deus|ame[mn]|tchau|bei?j\w*|ate|apto|portaria|porteiro|viagem|comprovante|nome|grandes?|medi[ao]s?|pequen[ao]s?|talher\w*|fome|boletos?|precos?|valor|quanto|cardapio|menu|fotos?|desculp\w*|calma|pera\w*|moment\w*|minut\w*|confirm\w+|pronto|segue|aqui\s+esta|feliz)\b/
const IDADE = /\b(?:(?:de|com|tem)\s+)?\d+\s+(?:an\w+|mes(?:es)?)\b|\b(?:de|com|tem)\s+\d+\W*$/g
const QUANTOS = /\b(?:uma?|dois|duas|tres|quatro|\d+)(?=\W*$|\s+(?:pessoas?|criancas?|convidad\w+|d[aoe]s\s|pouc\w+|pouquinh\w+|mont\w+|filh\w+))/g
const RISADA = /\b(?:k{2,}|rs+|(?:ha|he){2,}\w*)\b/g
const ESQUECI = /\b(?:esqueci|faltou)\s+(?:de\s+)?(?:fal|diz|avis|cont)\w+/g
// "Não" + "tenho sim, camarão", "minha filha, camarão", "lembrei, minha sogra tem, a camarão": ela se corrigiu.
const CORRIGE = '^\\W*(?:(?:ah|ops|opa|nao|mentira|verdade|na|alias|eu|desculp\\w*|errei|lembrei|esqueci|pera\\w*|mas|e|a|o|aqui)\\W+)*'
const TENHO_SIM = new RegExp(`${CORRIGE}(?:(?:tenho|temos|tem|sou)\\s+sim|(?<=\\b(?:ops|opa|mentira|verdade|alias|desculp\\w*|errei|lembrei|esqueci)\\W+(?:eu\\s+)?)(?:tenho|temos|tem|sou)(?!\\s+\\w))\\b`)
const ALGUEM_TEM = new RegExp(`${CORRIGE}(?:(?:minhas?|meus?)\\s+)?${PARENTE}\\w*(?:\\s*[,:]|\\s+(?:tambem|tem|e|eh|ao?)\\b)(?:\\W+(?:tambem|tem|e|eh|sim|so|aos?|as?)\\b)*\\W+${INGREDIENTE}`)
const SO_ISSO = /^(?:\W|\b(?:viu|ne|sim|uma|moca|gente|desculp\w*|esqueci|lembrei|errei|k+|rs+)\b)*$/
// "Você tem alergia a ovo?" + "não" + "a leite". "A camarão", sem a loja ter dito ingrediente, pode ser o prato.
const SO_OUTRO = new RegExp(`^\\W*(?:e\\s+)?(?:(?:aos?|as?)\\s+${LISTA}|${LISTA}\\s+sim)\\W*$`)
function seCorrige(fala, pergunta) {
  const dita = fala.replace(IDADE, ' ').replace(ESQUECI, ' ')
  if (SO_OUTRO.test(dita) && (TEM_INGREDIENTE.test(pergunta) || NAO_E_SABOR.test(dita))) return true
  const resto = dita.replace(TENHO_SIM, '')
  if (PEDE.test(resto) || OUTRO_ASSUNTO.test(resto)) return false
  return TEM_INGREDIENTE.test(dita) ? resto !== dita || ALGUEM_TEM.test(dita) : resto !== dita && SO_ISSO.test(resto)
}
function confirmaAlergia(dita, antes, pergunta) {
  let negou = antes === 'nao'
  const eSim = !NEGADA.test(pergunta)
  return (eSim && !negou && /👍/u.test(dita)) || (negou && seCorrige(dita, pergunta)) || oracoesDe(dita.replace(IDADE, ' ')).some((oracao, i, oracoes) => {
    if (EXCECAO.test(oracao)) return true
    if (NEGOU.test(oracao)) {
      negou = true
      return recusas(oracoes, pergunta).includes(oracao)
    }
    if (negou) return antes !== 'nao' && (SO_O_ITEM.test(oracao) || ALGUEM_TEM.test(oracao) || FAZ_MAL_A_ELA.test(oracao) || (TEM_ALERGIA.test(oracao) && ALERGIA_NAO.test(oracoes[i - 1] ?? '')))
    return AFIRMA.test(oracao) || (eSim && E_SIM.test(oracao)) || SO_EU.test(oracao) || soIngrediente(oracao) || (ACABA_EM_SIM.test(oracao) && !PEDE.test(oracao))
      || (DE_ALGUEM.test(oracao) && !OUTRO_ASSUNTO.test(oracao) && !PEDE.test(oracao.replace(/\buma?\s+(?=\w)/g, '')))
  })
}
// "Alguém tem alergia?" + "uma pessoa", "às vezes", "nunca comi": nem sim nem não. Na dúvida entra a frase, só nesta conversa, ou sem prazo se
// ela diz um ingrediente.
function respostaIncerta(pergunta, dita) {
  const semRiso = dita.replace(RISADA, ' ').replace(IDADE, ' ')
  const resto = semRiso.replace(QUANTOS, ' ').replace(/\bnao\s+sei\b/, ' ')
  const mudou = [NEGOU, PEDE, OUTRO_ASSUNTO, MUDOU_DE_ASSUNTO, VAI_VER, TEM_PRATO].some((padrao) => padrao.test(resto))
  if (mudou || !/[a-z]/.test(semRiso) || (NEGADA.test(pergunta) && E_SIM.test(dita))) return null
  return { vale: TEM_INGREDIENTE.test(resto) ? 'pessoa' : 'pedido', nomes: [], certo: false }
}
const NAO_SO = /\b(?:principal\w*|especial\w*|sobretudo|inclusive|tambem|mais|dois|duas|ambos|tod[oa]s)\b/
const LIBERA = /\b(?:podem?|com[eo]|sim|tudo\s+bem|tranquil\w+|ok)\b/
// Os nomes são os dela; só com "sim", ou sem nenhum, valem também os da pergunta. O que ela nega ou pede fica de fora. `certo` como em
// `nomesDaRestricao`: "sim, camarão e jabuticaba" e "Tem alergia a camarão ou lichia?" + "sim" saem com a frase.
function nomesDaResposta(pergunta, dita) {
  const nega = (oracao) => NEGOU.test(oracao) && !NAO_PODE.test(oracao)
  const oracoes = oracoesDe(dita.replace(/\b(?:quero|queria|quer|mand[ae]|vou|vai)\b[^]*/, ''))
  // "Alguém tem alergia?" + "peixe pode, camarão não": sai a frase, com o que ela solta e o que recusa.
  if (recusas(oracoes, pergunta).length > 0) return { nomes: oracoes.flatMap(nomesEm), certo: false }
  const dela = oracoes.filter((oracao) => !nega(oracao)).flatMap(nomesEm)
  if (dela.length === 0 && oracoes.some((oracao) => nega(oracao) && TEM_INGREDIENTE.test(oracao))) return { nomes: [], certo: false }
  // "Alergia a glúten, leite ou ovo?" + "sim, ovo": só o ovo. "Alergia a camarão?" + "sim, e a leite": os dois.
  const daPergunta = nomesEm(pergunta)
  const daLoja = dela.length === 0 || NAO_SO.test(dita) || (AFIRMA.test(dita) && !dela.every((nome) => daPergunta.includes(nome))) ? daPergunta : []
  return {
    nomes: [...new Set([...daLoja, ...dela])],
    certo: (dela.length === 0 || nomesDaRestricao(dita, true).certo) && (daLoja.length === 0 || nomesDaRestricao(pergunta.replace(/\bcom\s+ou\s+(?=sem\b)/, '')).certo),
  }
}

const SO_O_SABOR = new RegExp(`^\\W*(?:(?:(?:a\\s+)?(?:de|do|da)|o|com|quero|vou\\s+querer|pode\\s+ser|vai\\s+ser|uma?|dois|duas|\\d+|e)\\W+)*${INGREDIENTE}(?:\\W+(?:(?:e|de|com|outr[oa]|uma?)\\W+)*${INGREDIENTE})*\\W*$`)
const QUAL_SABOR = /\b(?:sabor\w*|recheio|vai\s+querer|(?:qual|quais|o\s+que)\s+(?:\w+\s+){0,2}?(?:quer\w*|prefer\w*))\b(?!.*\b(?:evit|tir|retir)\w*)/
// Estes nunca são sabor: "lactose", ali, responde à alergia. "Doce de leite", "leite ninho" e "alho e óleo" são.
export const NAO_E_SABOR = /(?<!\b(?:doces?|pudim|pao|paes|bolos?)\s+de\s+)\b(?:lactose|gluten|leite(?!\s+(?:ninho|condensado|moca|de\s+coco)\b)|ovos?|trigo|soja|amendoi\w*|castanh\w*|noz(?:es)?|amendoas?|avela\w*|gergelim|mostarda|pimenta\w*|cebol\w*|alho(?!\s+e\s+oleo\b)|coentro|glutamato|corantes?|conservantes?)\b/
// "Qual sabor?", "vai querer a de frango?": a resposta é do prato.
export const perguntaDoPrato = (frase) => QUAL_SABOR.test(frase) || TEM_PRATO.test(frase) || TEM_INGREDIENTE.test(frase)
// O que a fala responde à loja: `vale` como em `falaDeRestricao`, os nomes e se são `certo`s. `loja`: tudo o que ela escreveu desde a fala anterior da
// cliente. `antes`: o que a cliente já respondeu a isso ('sim', 'nao', 'outra' coisa); aí só a pergunta de alergia segue de pé.
export function respostaDeRestricao(loja, fala, antes = null) {
  const frases = porExtenso(loja).match(/[^.!?\n]+[.!?]*/g) ?? []
  const perguntas = frases.filter((frase, i) => frase.includes('?') || i === frases.length - 1)
  const dita = porExtenso(fala).replace(EITA, '')
  const naoPode = NAO_PODE.test(dita)
  const ultima = perguntas.findLast((p) => p.includes('?'))
  // "Alguma alergia? E qual sabor?" + "frango".
  const escolheu = ultima && QUAL_SABOR.test(ultima) && !DE_ALERGIA.test(ultima) && SO_O_SABOR.test(dita) && !NAO_E_SABOR.test(dita)
  const deAlergia = escolheu ? undefined : perguntas.findLast((p) => DE_ALERGIA.test(p))
  const doQueFazMal = deAlergia ?? perguntas.findLast((p) => TEM.test(p))
  if (doQueFazMal && ((naoPode && (antes !== 'nao' || TEM_INGREDIENTE.test(dita))) || confirmaAlergia(dita, antes, doQueFazMal))) {
    // "Tem alergia? Posso confirmar o pedido?" + "sim": na dúvida acende, mas só nesta conversa.
    const respondeAEla = soIngrediente(dita) || deAlergia === ultima
    const daPessoa = deAlergia && respondeAEla && (antes !== 'outra' || /\b(?:tenho|temos|sou|tem\s+(?:sim|uma?|[oa]))\b/.test(dita) || DE_ALGUEM.test(dita))
    return { vale: daPessoa ? 'pessoa' : 'pedido', ...nomesDaResposta(deAlergia?.slice(deAlergia.search(DE_ALERGIA)) ?? doQueFazMal, dita) }
  }
  const incerta = !antes && deAlergia && deAlergia === ultima ? respostaIncerta(deAlergia, dita) : null
  if (incerta) return incerta
  if (antes || FICA_COM.test(dita)) return null
  // "Leva leite?", "Leva sim, creme de leite", "ah, então não posso".
  const contou = naoPodeSolto(dita) ? perguntas.find((p) => !p.includes('?') && LEVA.test(p)) : null
  if (contou) return { vale: 'pedido', nomes: nomesEm(contou), certo: false }
  const negou = () => oracoesDe(dita).some(negaAlergia)
  const tiro = perguntas.map((p) => p.replace(PRATO_DE, ' ')).find((p) => TIRO.test(p))
  if (tiro) {
    return !NEGOU.test(dita) && (soIngrediente(dita) || PODE_TIRAR.test(dita) || /[👍👌✅]/u.test(dita)) && !negou() ? { vale: 'pedido', ...nomesDaResposta(tiro, dita) } : null
  }
  // "Pode ter ovo?" + "ovo não, leite sim". Já "camarão não, queijo" escolhe o sabor.
  const soEsse = LIBERA.test(dita.replace(/\bpode\s+ser\b/, ' ')) && oracoesDe(dita).some((oracao) => SO_ESSE_NAO.test(oracao))
  if ((!naoPode && ((!SO_NAO.test(dita) && !soEsse) || DISPENSA.test(dita) || ESCOLHEU.test(dita))) || negou()) return null
  const ponho = perguntas.filter((p) => p.includes('?')).map((p) => p.replace(ALERGIA_A, ' '))
    .map((p) => (ELA_NAO_PODE.test(dita) || /\bevit/.test(dita) || /\bus(?:o|ar|amos)\b/.test(p) ? p.replace(DO_PRATO, '') : p.replace(PRATO_DE, ' '))).find((p) => PONHO.test(p) && !COMO_VEM.test(p) && (naoPode || /\bsem\b/.test(dita) || !DE_ESCOLHA.test(p)))
  return ponho ? { vale: naoPode ? 'pessoa' : 'pedido', nomes: [dita, ponho].map(nomesEm).find((nomes) => nomes.length > 0) ?? [], certo: false } : null
}
// Logo depois da alergia dita, "alguém mais?", "mais alguma?" e "só camarão?" ainda perguntam dela. "Mais alguma coisa?" e "só isso?" são do pedido.
const AINDA_DELA = new RegExp(`^\\W*(?:(?:ok|certo|anotad\\w+|entendi|ta|bom|beleza|blz|ah|perfeito|obrigad\\w*|combinado)\\W+)*(?=.*\\b(?:alguem|algum\\w?|outr[ao]|so|somente|apenas)\\b)(?:\\b(?:tem|ha|seria|sao|e|eh|alguem|algum\\w?|mais|outr[ao]|so|somente|apenas|pessoa|a|ao|as|aos|de|com|da|na|familia|casa|ou|voces?|vcs?|el[ea]|mesmo|ne|entao|em\\s+geral)\\b\\W*|${INGREDIENTE}\\W*)+$`)
const E_VOCE = /^\W*e\s+(?:voces?|vcs?)\W*$/
// "A quê?", "qual ingrediente?"; "quem?", "quem tem?".
export const PERGUNTA_QUAL = /^\W*(?:(?:e|certo|ok|entendi|anotado|voce|vc|el[ea]|tem|eh|sua|seu|alergi\w*|intoleran\w*)\W+)*(?:(?:a|ao|de|do|com)\s+)?(?:que|q|oque|qua(?:l|is))(?:[\s,]+(?:e|eh|seria|sao|seriam|a|o|as|os|sua|essa|alergias?|intolerancias?|restric(?:ao|oes)|ingredientes?|alimentos?|itens|item|comidas?|exatamente|mesmo|especificamente|por|favor|amor|querid[ao]|eu|voce|vc|el[ea]|nao|devo|posso|preciso|pode|comer|evitar|tirar|te|lhe|faz(?:em)?|mal))*\W*$/
const QUEM_TEM = /^\W*(?:e\s+)?quem(?:[\s,]+(?:e|eh|seria|tem|sao|ai|el[ea]|sua|seu|amor))*\W*$/
// `dita`: o que ela falou antes da pergunta. Só soma a resposta que diz quem ou o quê. "Só arroz ou arroz e feijão?" não é da alergia a camarão.
export function respostaDepoisDaAlergia(loja, fala, dita) {
  const comeco = (texto) => nomesEm(porExtenso(texto)).map((nome) => nome.slice(0, 3))
  const ditos = comeco(dita)
  const eDela = (frase) => (AINDA_DELA.test(frase) && (!TEM_INGREDIENTE.test(frase) || comeco(frase).some((nome) => ditos.includes(nome))))
    || (E_VOCE.test(frase) && !PEDE.test(dita)) || PERGUNTA_QUAL.test(frase) || QUEM_TEM.test(frase)
  const pergunta = porExtenso(loja).replace(/[^.!?\n]+[.!?]?/g, (frase) => (frase.endsWith('?') && eDela(frase) ? frase.replace('?', ' com alergia?') : frase))
  if (pergunta === porExtenso(loja) || falaDeRestricao(dita) !== 'pessoa' || !(TEM_INGREDIENTE.test(fala) || DE_ALGUEM.test(fala))) return null
  return respostaDeRestricao(pergunta, fala)
}
// O "não" à pergunta da alergia, desdito depois de a loja responder.
export function respostaCorrigida(loja, fala) {
  const dita = porExtenso(fala)
  const pergunta = perguntasDe(porExtenso(loja)).findLast((frase) => DE_ALERGIA.test(frase))
  return pergunta && seCorrige(dita, pergunta) ? { vale: 'pessoa', ...nomesDaResposta(pergunta.slice(pergunta.search(DE_ALERGIA)), dita) } : null
}
export const disseNao = (fala) => NEGOU.test(porExtenso(fala))
// "Leite e derivados", "ah, esqueci do leite", "tomate também", logo depois da alergia dita: na dúvida, entra a frase. Pedido, pergunta e "com leite"
// não. `semNome`: ela disse só "tenho alergia", e qualquer ingrediente que venha serve.
const NAO_LEMBRA = /\bcom\b(?!\s+certeza)|\b(?:com[oe]|tom[oa]|beb[oe])\b/
const NEGA_ALGO = /\bn(?:ao)?\b(?!\s+esque)/
const TAMBEM = /\btambem\b/
const cabeNaAlergia = (fora, fala, semNome) => NAO_E_SABOR.test(fora) || ((semNome || /^\W*e\b/.test(fala) || TAMBEM.test(fala)) && TEM_INGREDIENTE.test(fora))
export const podeSerOutraAlergia = (fala, semNome) => cabeNaAlergia(fala.replace(PRATO_DE, ' '), fala, semNome) && !oracoesDe(fala).some(negaAlergia)
  && (TAMBEM.test(fala) || !NEGA_ALGO.test(fala)) && ![PEDE, OUTRO_ASSUNTO, NAO_LEMBRA, COMO_VEM].some((padrao) => padrao.test(fala.replace(ESQUECI, ' ').replace(/\bum\s+pouco\b|[\s,]+(?:ta|viu|ok|ne|certo)\s*[?]\s*$/g, '')))

// "Você ainda tem alergia a camarão?", "vi aqui que você tem alergia a camarão, certo?": só a resposta a elas desliga o aviso de outro dia
// (`restricaoDesfeita`). "Tem mais alguma?" e "é só camarão?" não entram.
const AINDA_TEM = new RegExp(`^\\W*(?:(?:oi+|ola|bom dia|boa tarde|boa noite|ah|e|entao|so|me|diz|confirma\\w*|por favor)\\W+)*(?:\\w{3,}(?:\\s*,\\s*|\\s+(?=(?:voce|vc)\\b)))?(?:(?:(?:voce|vc|el[ea]|(?:[oa]\\s+)?(?:sua|seu)\\s+\\w+|[oa]\\s+\\w+)\\s+)?`
  + `(?:ainda|continua\\w*|segue)\\s+(?:(?:tem|e|eh|esta|ta|com|sendo|tendo|a|essa|aquela|sua)\\s+)*${ALERGIA}${A_ALGO}|(?:(?:a|sua|essa)\\s+)*${ALERGIA}${A_ALGO}\\s+(?:ainda\\s+)?(?:continua|segue|persiste|existe)`
  + `|(?=.*\\b(?:voce|vc)\\b)(?:(?:vi|vimos|consta|anot\\w+|lembro|lembrei|aqui|no|cadastro|sistema|que|q|da|na|ultima|outra|outro|vez|dia|voce|vc|me|disse|falou|contou|avisou|comentou|tinha|dito|falado)\\W+)+(?:tem|e|eh|tinha|era)\\s+${ALERGIA}\\s+(?:a|ao|aos|as|de|com)\\s+${LISTA})`
  + `(?:\\W+(?:ne|certo|correto|isso|ainda|tem|e|eh|continua))*(?:\\s*,\\s*(?!${INGREDIENTE})\\w{3,})?\\W*$`)
export const perguntaSeAinda = (frase) => frase.includes('?') && AINDA_TEM.test(frase)
// "Agora posso comer camarão", "voltei a comer ovo", "o médico liberou leite e ovo". "Leite de soja" e "sem ovo" não entram.
const LISTA_E = `(?:[oa]s?\\s+)?${INGREDIENTE}(?:\\s+(?:e|ou)\\s+(?:[oa]s?\\s+)?${INGREDIENTE})*(?:\\s+(?:normal\\w*|de\\s+novo|sim|ja|agora))*`
// "Pode mandar a de camarão" é o prato de outra pessoa; "pode mandar com camarão" é do dela.
const PODE_COM = `podem?\\s+(?:(?:coloc\\w+|por|bot\\w+|deixar)(?:\\s+(?:com|sim|normal\\w*))*|(?:mand\\w+|vir|ir)(?:\\s+(?:sim|normal\\w*))*\\s+com)\\s+${LISTA_E}`
const RESPONDE_QUE_LIBERA = fechada(`(?:${PODE_COM}|podem?\\s+(?:mand\\w+|coloc\\w+|por|bot\\w+)(?:\\s+(?:sim|normal\\w*|tudo))*|(?:eu\\s+)?(?:como|posso\\s+comer)\\s+(?:de\\s+)?tudo(?:\\s+(?:normal\\w*|agora|ja|de\\s+novo))*)`)
const LIBEROU = fechada(
  `(?:(?:ja|agora)\\s+)+${QUEM}(?:posso|pode|podemos)\\s+(?:voltar\\s+a\\s+)?(?:${COMER}\\s+)?${LISTA_E}`,
  `volt(?:ei|ou|amos)\\s+a\\s+${COMER}\\s+${LISTA_E}`,
  `(?:(?:o|a|meu|minha)\\s+)*(?:medic[oa]|dra?|doutora?|pediatra|nutri\\w*|alergista|gastro\\w*)\\s+(?:(?:ja|me)\\s+)*liberou\\s+(?:${COMER}\\s+)?${LISTA_E}`,
)
// "Sem cebola" + "pensando bem, pode pôr cebola": só desfaz o que era deste pedido.
const PODE_VOLTAR = fechada(`(?:pensando\\s+(?:bem|melhor)\\s+)?${PODE_COM}`)
export const respondeQueLibera = (oracao) => RESPONDE_QUE_LIBERA.test(oracao) && !AINDA_NAO.test(oracao)
export const voltouAtras = (oracao) => !oracao.includes('?') && PODE_VOLTAR.test(oracao) && !AINDA_NAO.test(oracao)
export const liberou = (oracao) => LIBEROU.test(oracao) && !AINDA_NAO.test(oracao)
export const perguntaDeAlergia = (frase) => frase.includes('?') && DE_ALERGIA.test(frase)

// Onde a fala começa a dizer a restrição, para o corte da frase comprida não parar antes dela (`restricaoDita`).
export function ondeDiz(fala) {
  const onde = [TEM_ALERGIA, DOENCA, FAZ_MAL_A_ELA, NAO_PODE_COMER, COM_INGREDIENTE, NAO_QUER, SEM, TEM_INGREDIENTE].map((padrao) => fala.search(padrao)).find((i) => i >= 0)
  return onde ?? 0
}
