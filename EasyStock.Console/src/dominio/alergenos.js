// Sugestão de alérgenos no editor do prato (#3508). Sem IA: palavra nos ingredientes e ficha técnica do
// produto. Nada aqui grava: cada termo só entra no campo quando a pessoa clica, e só vale ao salvar.
//
// Vocabulário: RDC Anvisa nº 727/2022, Anexo III (18 itens de alimentos que causam alergias alimentares),
// conferido no AnvisaLegis em 29/11/2026:
// https://anvisalegis.datalegis.net/action/ActionDatalegis.php?acao=abrirTextoAto&tipo=RDC&numeroAto=00000727&seqAto=002&valorAno=2022&orgao=RDC/DC/ANVISA/MS&cod_menu=1696&cod_modulo=134
// Lactose não está no Anexo III (a norma trata dela à parte, em "CONTÉM LACTOSE"): não é alérgeno.
// `etiqueta` é o código da lista fechada da ficha técnica e da etiqueta (ProdutoFichaTecnicaValidator),
// que não muda de nome: `lactose` é como aquela lista marca o leite.
export const LIMITE_ALERGENOS = 200 // CardapioItem.Alergenos

// `acha` procura nos ingredientes; `declara` (quando é mais estrito) lê o texto do campo de alérgenos.
export const ALERGENOS_RDC = [
  { item: 1, chave: 'trigo', termo: 'trigo', etiqueta: 'gluten', acha: /\b(trigo|triguilho)\b/, declara: /\btrigo\b/ },
  { item: 1, chave: 'centeio', termo: 'centeio', etiqueta: 'gluten', acha: /\bcenteio\b/ },
  { item: 1, chave: 'cevada', termo: 'cevada', etiqueta: 'gluten', acha: /\bcevada\b/ },
  { item: 1, chave: 'aveia', termo: 'aveia', etiqueta: 'gluten', acha: /\baveia\b/ },
  { item: 2, chave: 'crustaceos', termo: 'crustáceos', etiqueta: 'crustaceos', acha: /\b(crustaceos?|camarao|camaroes|lagostas?|lagostins?|lagostim|caranguejos?|siris?)\b/ },
  { item: 3, chave: 'ovos', termo: 'ovos', etiqueta: 'ovo', acha: /\b(ovos?|gemas?|claras?)\b/ },
  { item: 4, chave: 'peixes', termo: 'peixes', etiqueta: 'peixe', acha: /\b(peixes?|bacalhau|atum|salmao|tilapia|sardinhas?|anchovas?|aliche|merluza|pescada|robalo|truta|cacao|tambaqui|pirarucu|abadejo|badejo|linguado|corvina|tainha|cavala|cavalinha|manjuba|garoupa|cherne|surubim|traira|hadoque|pintado|(file|posta|lombo) de dourado)\b/ },
  { item: 5, chave: 'amendoim', termo: 'amendoim', etiqueta: 'amendoim', acha: /\bamendo(im|ins)\b/ },
  { item: 6, chave: 'soja', termo: 'soja', etiqueta: 'soja', acha: /\b(soja|shoyu|shoyo|tofu|misso|edamame)\b/, declara: /\bsoja\b/ },
  { item: 7, chave: 'leite', termo: 'leite', etiqueta: 'lactose', acha: /\b(leites?|queijos?|parmesao|mussarela|mucarela|requeijao|catupiry|ricota|provolone|gorgonzola|cheddar|coalho|coalhada|manteiga|iogurte|nata|chantill?[yi]|mascarpone|lactose|whey|caseina|caseinato|mozarela|mozzarella|muzarela|cheese|ghee|brie|camembert|burrata)\b/, declara: /\bleites?\b/ },
  { item: 8, chave: 'amendoa', termo: 'amêndoa', etiqueta: 'castanhas', acha: /\bamendoas?\b/ },
  { item: 9, chave: 'avela', termo: 'avelã', etiqueta: 'castanhas', acha: /\bavelas?\b/ },
  { item: 10, chave: 'caju', termo: 'castanha-de-caju', etiqueta: 'castanhas', acha: /\bcastanhas? (de |do )?caju\b/ },
  { item: 11, chave: 'para', termo: 'castanha-do-pará', etiqueta: 'castanhas', acha: /\bcastanhas? d[eo] (para|brasil)\b/ },
  { item: 12, chave: 'macadamia', termo: 'macadâmia', etiqueta: 'castanhas', acha: /\bmacadamias?\b/ },
  { item: 13, chave: 'nozes', termo: 'nozes', etiqueta: 'castanhas', acha: /\b(noz|nozes)\b(?! pecan)/ },
  { item: 14, chave: 'pecan', termo: 'pecã', etiqueta: 'castanhas', acha: /\bpecans?\b/ },
  { item: 15, chave: 'pistache', termo: 'pistache', etiqueta: 'castanhas', acha: /\bpistaches?\b/ },
  { item: 16, chave: 'pinoli', termo: 'pinoli', etiqueta: 'castanhas', acha: /\b(pinolis?|pinholes?|snoubar)\b/ },
  { item: 17, chave: 'castanhas', termo: 'castanhas', etiqueta: 'castanhas', acha: /\bcastanhas?\b(?! (de |do )?(caju|para|brasil)\b)/ },
  { item: 18, chave: 'latex', termo: 'látex natural', etiqueta: 'outros', acha: /\blatex\b/ },
]

// "cacao" sem acento é cacau no contexto de chocolate; "cação", com acento, segue peixe (#3510).
const CACAU_SEM_ACENTO = /((?<![a-zà-ú])(?:nibs|manteiga|liquor|p[oó]|chocolate)[ -]+(?:de[ -]+)?|\d ?% ?(?:de )?)cacao(?![a-zà-ú])|(?<![a-zà-ú])cacao(?=[ -]+(?:em[ -]+)?p[oó](?![a-zà-ú]))/g

const normalizar = (texto) => String(texto ?? '').normalize('NFC').toLowerCase()
  // Antes de tirar o acento: "peças" não é pecã e "cação" não é cacau.
  .replace(/pecãs?(?![a-zà-ú])/g, 'pecan')
  .replace(CACAU_SEM_ACENTO, '$1cacau')
  .normalize('NFD').replace(/[̀-ͯ]/g, '').replace(/[-–]/g, ' ').replace(/[ \t]+/g, ' ')

// Nome que engana: o que vale é a base ("leite de coco" é coco, "farinha de arroz" é arroz).
const TROCAS = [
  [/\b(cervejas?|passas|uvas?(?: passas?)?|mostarda) claras?\b/g, '$1'],
  [/\b(sem|zero|livre de|isent[oa]s? de) lactose\b/g, ''],
  [/\btrigo sarraceno\b/g, 'sarraceno'],
  [/\b(noz|nozes) moscada\b/g, 'moscada'],
  [/\b(leite|manteiga|queijo) vegetal\b/g, 'vegetal'],
  [/\b(leite|manteiga)( condensado| em po)? de (?=(coco|arroz|amendoas?|amendoim|castanhas?|soja|aveia|cacau|karite)\b)/g, ''],
  // Só farinha e macarrão trocam de base: pão e biscoito "de" outra coisa costumam levar trigo junto.
  [/\b(farinhas?|macarrao) de (?=(arroz|mandioca|milho|fuba|grao de bico|amendoas?|coco|linhaca|aveia|centeio|cevada|soja|castanhas?|batata|tapioca|polvilho)\b)/g, ''],
  [/\bmassas? de (?=tomate\b)/g, ''],
  // Pão de queijo é de polvilho: fica o queijo, e os ovos vêm do preparo.
  [/\b(pao|paes) de (?=queijo\b)/g, ''],
  [/\bfarinha d['’ ]?agua\b/g, 'mandioca'],
]
const semEnganos = (texto) => TROCAS.reduce((t, [de, para]) => t.replace(de, para), texto)

// Preparo que costuma esconder alérgeno: vira selo "provável" e, nos casos comuns, um aviso escrito.
// `bruto`: lê o texto antes das trocas.
const PREPAROS = [
  { acha: /\bpesto\b/, sugere: ['leite'], aviso: 'Pesto costuma levar queijo e castanha, noz ou pinoli. Confira qual no rótulo.' },
  { acha: /\b(empanad[oa]s?|a milanesa)\b/, sugere: ['trigo', 'ovos'], aviso: 'Empanado costuma levar farinha de trigo e ovo, às vezes leite. Confira no rótulo.' },
  { acha: /\b(molho branco|bechamel)\b/, sugere: ['leite', 'trigo'], aviso: 'Molho branco costuma levar leite e farinha de trigo. Confira no rótulo.' },
  { acha: /\b(pao|paes) de queijo\b/, sugere: ['ovos'], bruto: true },
  { acha: /\b(pastel|pasteis)\b/, sugere: ['trigo'], aviso: 'Pastel costuma levar massa de farinha de trigo, às vezes ovo. Confira no rótulo.' },
  { acha: /\b(quibes?|kibes?)\b/, sugere: ['trigo'], aviso: 'Quibe costuma levar trigo. Confira no rótulo.' },
  ...[['Coxinha', /\bcoxinhas?\b/], ['Bolo', /\bbolos?\b/], ['Torta', /\btortas?\b/], ['Panqueca', /\bpanquecas?\b/], ['Crepe', /\bcrepes?\b/],
    ['Croissant', /\bcroissants?\b/], ['Brownie', /\bbrownies?\b/], ['Cookie', /\bcookies?\b/]]
    .map(([nome, acha]) => ({ acha, sugere: ['trigo', 'ovos', 'leite'], aviso: `${nome} costuma levar farinha de trigo, ovo e leite. Confira no rótulo.` })),
  { acha: /\bfrutos do mar\b/, sugere: ['crustaceos', 'peixes'], aviso: 'Frutos do mar podem levar camarão ou outro crustáceo e peixe. Confira quais no rótulo.' },
  { acha: /\bmaionese\b/, sugere: ['ovos'] },
  { acha: /\b(shoyu|shoyo)\b/, sugere: ['trigo'] },
  { acha: /\b(molho ingles|kani)\b/, sugere: ['peixes'] },
  { acha: /\bpacoca\b/, sugere: ['amendoim'] },
  { acha: /\b(malte|cerveja)\b/, sugere: ['cevada'] },
  // Farinha, massa e pão sem a base escrita costumam ser de trigo.
  { acha: /\b(farinhas?|paes|pao|massas?|macarrao|espaguete|talharim|lasanha|nhoque|ravioli|canelone|pizza|biscoitos?|bolachas?|torradas?|croutons?|semolina|semola|panko)\b/, sugere: ['trigo'] },
]

const ESPECIES = [[/\b(camarao|camaroes)\b/, 'camarão'], [/\blagostas?\b/, 'lagosta'], [/\b(lagostim|lagostins)\b/, 'lagostim'], [/\bcaranguejos?\b/, 'caranguejo'], [/\bsiris?\b/, 'siri']]

// A RDC pede o nome da espécie do crustáceo junto.
function termoNoPrato(alergeno, texto) {
  if (alergeno.chave !== 'crustaceos') return alergeno.termo
  const especies = ESPECIES.filter(([acha]) => acha.test(texto)).map(([, nome]) => nome)
  return especies.length ? `${alergeno.termo} (${especies.join(', ')})` : alergeno.termo
}

export function sugerirPelosIngredientes(ingredientes) {
  const bruto = normalizar(ingredientes)
  const texto = semEnganos(bruto)
  const preparos = PREPAROS.filter((p) => p.acha.test(p.bruto ? bruto : texto))
  const sugestoes = ALERGENOS_RDC.flatMap((a) => {
    const escrito = a.acha.test(texto)
    if (!escrito && !preparos.some((p) => p.sugere.includes(a.chave))) return []
    return [{ chave: a.chave, termo: termoNoPrato(a, texto), provavel: !escrito }]
  })
  return { sugestoes, avisos: preparos.flatMap((p) => p.aviso ?? []) }
}

const MARCADORES = /\b(nao contem|nao tem|nao leva|pode conter|contem|mas|com|sem|nenhum|nenhuma|livre|isent[oa]s?|zero|nao)\b/
const NEGA = /^(nao|sem|nenhum|livre|isent|zero)/
const RESSALVA = /\b(nao|sem|nenhum|nenhuma|livre|isent[oa]s?|zero|pode conter|tracos|talvez)\b/

// Só o que o texto afirma: "sem leite" e "não contém glúten" não declaram nada. Na dúvida, não declara,
// e o pior caso é um aviso de divergência a mais.
function afirmado(texto) {
  return semEnganos(normalizar(texto)).split(/[.;!?\n]/).map((frase) => {
    const [inicio, ...resto] = frase.split(MARCADORES)
    let valido = inicio
    for (let i = 0; i < resto.length; i += 2) if (!NEGA.test(resto[i])) valido += ` ${resto[i + 1]}`
    return valido
  }).join(' . ')
}

function alergenosDeclarados(texto) {
  const lido = afirmado(texto)
  const chaves = new Set(ALERGENOS_RDC.filter((a) => (a.declara ?? a.acha).test(lido)).map((a) => a.chave))
  if (/\bgluten\b/.test(lido)) chaves.add('gluten')
  return { chaves, contem: (trecho) => lido.includes(normalizar(trecho)) }
}

// "Pode conter" e "traços" avisam contaminação, não declaram o alérgeno. A ressalva vai até o fim da frase
// ou até ela voltar a afirmar com "contém".
const declaradosSemRessalva = (texto) => alergenosDeclarados(String(texto ?? '').replace(/(pode\s+conter|tra[cç]os)(?:(?!\bcont[eé]m\b)[^.;!?\n])*/gi, ''))

// Cada código da ficha técnica no vocabulário do cardápio.
const DA_FICHA = {
  gluten: { chave: 'gluten', termo: 'glúten', nota: 'Glúten não diz o cereal: escreva também trigo, centeio, cevada ou aveia.' },
  lactose: { chave: 'leite', termo: 'leite', nota: 'A ficha marca lactose. Lactose não é alérgeno: o alérgeno é o leite. Confira.' },
  ovo: { chave: 'ovos', termo: 'ovos' },
  soja: { chave: 'soja', termo: 'soja' },
  amendoim: { chave: 'amendoim', termo: 'amendoim' },
  castanhas: { chave: 'castanhas', termo: 'castanhas', nota: 'Diga qual castanha: de caju, do Pará, nozes, amêndoa ou outra.' },
  peixe: { chave: 'peixes', termo: 'peixes' },
  crustaceos: { chave: 'crustaceos', termo: 'crustáceos', nota: 'Diga também qual crustáceo: camarão, lagosta, caranguejo ou siri.' },
}

// Código desconhecido aparece como veio: esconder seria pior. Uma entrada por chave, que identifica o selo.
const itensDaFicha = (ficha) => (ficha?.alergenos ?? []).flatMap((codigo) => {
  if (codigo === 'outros') return ficha.outros ? [{ codigo, chave: 'outros', termo: ficha.outros }] : []
  return [{ codigo, ...(DA_FICHA[codigo] ?? { chave: codigo, termo: codigo }) }]
}).filter((item, i, itens) => itens.findIndex((outro) => outro.chave === item.chave) === i)

const declarado = (declarados, item) => declarados.chaves.has(item.chave) || (!DA_FICHA[item.codigo] && item.codigo != null && declarados.contem(item.termo))

// `AtributosJson` do produto (ProdutoFichaTecnica). Ilegível ou ausente: sem ficha.
export function lerFichaDeAlergenos(atributosJson) {
  let bruto
  try { bruto = JSON.parse(atributosJson || 'null') } catch { return null }
  if (!bruto || typeof bruto !== 'object') return null
  // O servidor lê as chaves sem diferenciar maiúsculas.
  const ler = (nome) => Object.entries(bruto).find(([chave]) => chave.toLowerCase() === nome)?.[1]
  const lista = ler('alergenos')
  const outros = ler('alergenos_outros')
  return {
    alergenos: Array.isArray(lista) ? lista.filter((v) => typeof v === 'string' && v.trim()) : [],
    outros: typeof outros === 'string' ? outros.trim() : '',
  }
}

// O que a ficha marca e o texto não diz, e o contrário. Ficha sem nada marcado não é comparada.
export function divergenciaDaFicha(ficha, texto) {
  if (!ficha?.alergenos.length) return null
  const declarados = alergenosDeclarados(texto)
  const certos = declaradosSemRessalva(texto)
  const cobre = (item) => declarado(certos, item) || ALERGENOS_RDC.some((a) => a.etiqueta === item.codigo && item.codigo !== 'outros' && certos.chaves.has(a.chave))
  const faltamNoTexto = itensDaFicha(ficha).filter((item) => !cobre(item)).map((item) => item.termo)
  const outros = normalizar(ficha.outros)
  const doTexto = [...ALERGENOS_RDC, { chave: 'gluten', termo: 'glúten', etiqueta: 'gluten' }]
  const faltamNaFicha = doTexto
    .filter((a) => declarados.chaves.has(a.chave) && !ficha.alergenos.includes(a.etiqueta) && !outros.includes(normalizar(a.termo)))
    .map((a) => a.termo)
  return faltamNoTexto.length || faltamNaFicha.length ? { faltamNoTexto, faltamNaFicha } : null
}

// Só acrescenta no fim: o que a pessoa escreveu fica como está. Depois de "sem", "não" ou "pode conter",
// emendar com vírgula inverteria ou enfraqueceria a frase, então abre outra, sem o "e" ou a vírgula que
// ficou solto no fim (#3510). Só o "pode conter" ainda sem lista é completado pelo termo, que fica como
// ressalva e não vira "contém". `null`: não cabe.
export function acrescentarAlergeno(atual, termo) {
  const base = String(atual ?? '').trimEnd()
  const ultima = normalizar(base.split(/[.;!?\n]/).at(-1))
  let novo
  if (!base) novo = termo.charAt(0).toUpperCase() + termo.slice(1)
  else if (/[.;!?]$/.test(base)) novo = `${base} Contém ${termo}`
  else if (/\bpode\s+conter\s*:?$/i.test(base)) novo = `${base} ${termo}`
  else if (RESSALVA.test(ultima)) novo = `${base.replace(/(\s+e|\s*[,:])+$/i, '')}. Contém ${termo}`
  else if (/([,:]|(^|\s)(e|cont[eé]m))$/i.test(base)) novo = `${base} ${termo}`
  else novo = `${base}, ${termo}`
  return novo.length <= LIMITE_ALERGENOS ? novo : null
}

// "glúten" e "castanhas" são genéricos: com o cereal ou a castanha afirmados no texto, o selo da ficha
// sobra. E ele fica se os ingredientes pedem o próprio termo ("castanhas" sem
// qualificar é o item 17 da RDC).
const GENERICOS = ['gluten', 'castanhas']

// Os selos do editor: a ficha primeiro, depois os ingredientes, sem repetir.
export function montarSugestoes({ ingredientes, texto, ficha }) {
  const declarados = alergenosDeclarados(texto)
  const pelosIngredientes = sugerirPelosIngredientes(ingredientes).sugestoes
  const certos = declaradosSemRessalva(texto)
  const sobra = (item) => GENERICOS.includes(item.codigo) && !declarados.chaves.has(item.chave)
    && !pelosIngredientes.some((s) => s.chave === item.chave)
    && ALERGENOS_RDC.some((a) => a.etiqueta === item.codigo && certos.chaves.has(a.chave))
  const daFicha = itensDaFicha(ficha).filter((item) => !sobra(item)).map((item) => {
    // Os ingredientes dizem a espécie do crustáceo, que a ficha não guarda.
    const especie = item.chave === 'crustaceos' && pelosIngredientes.find((s) => s.chave === item.chave && s.termo !== item.termo)
    return { ...item, ...(especie ? { termo: especie.termo, nota: undefined } : {}), origem: 'ficha' }
  })
  const demais = pelosIngredientes
    .filter((s) => !daFicha.some((item) => item.chave === s.chave))
    .map((s) => ({ chave: s.chave, termo: s.termo, origem: s.provavel ? 'provavel' : 'ingredientes' }))
  return [...daFicha, ...demais].map(({ codigo, ...selo }) => ({
    ...selo,
    noCampo: declarado(certos, { ...selo, codigo }),
    cabe: acrescentarAlergeno(texto, selo.termo) != null,
  }))
}
