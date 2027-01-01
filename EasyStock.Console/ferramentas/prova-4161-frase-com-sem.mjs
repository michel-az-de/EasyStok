// #4161: na dúvida, "sem X" acende a restrição alimentar, porque ingrediente não fecha em lista. Estas frases do dia a dia usam "sem" e não
// falam de comida: acesas, pediam para conferir os ingredientes de quem só queria uma resposta. Só deixam de acender quando tudo o que se disse na
// conversa aberta, pela cliente e pela loja, é frase conhecida do dia a dia. O resto é dúvida, e para quem disse "não posso com camarão" o "Ainda
// sem resposta?" é a cobrança disso.
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'
registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
})
const { INTENCOES, classificarIntencao } = await import('../src/dominio/sinaisDoCliente.js')
const { restricaoSemResposta, sinalUrgente } = await import('../src/dominio/atencao.js')
const { soFalaDoDiaADia } = await import('../src/dominio/falaDoDiaADia.js')

const agora = Date.parse('2026-12-30T12:00:00-03:00')
// "> texto" é resposta da casa; "# texto" é aviso do sistema; "---" é a conversa reaberta; objeto é a mensagem como ela vem da API.
const conversa = (falas, resto) => ({
  id: 'c1', estado: 'Aberto', cliente: { tags: [] }, ...resto,
  mensagens: falas.map((fala, i) => ({
    ...(typeof fala === 'object' ? { dir: 'in', ...fala } : {
      dir: fala.startsWith('> ') ? 'out' : /^(?:# |---$)/.test(fala) ? 'sistema' : 'in', texto: fala === '---' ? null : fala.replace(/^[>#] /, ''),
      reabertura: fala === '---',
    }),
    id: `m${i}`, em: agora - (falas.length - i) * 60_000,
  })),
})
const aviso = (falas, resto) => {
  const c = conversa(falas, resto)
  const sinal = sinalUrgente(c, agora)
  return sinal?.chave === 'restricao' ? { texto: sinal.texto, tom: sinal.tom, sobe: restricaoSemResposta(c) } : null
}
const juntas = (grupos) => grupos.map((g) => [g].flat())
const erradas = (grupos, esperado) => juntas(grupos).filter((falas) => {
  const naTriagem = classificarIntencao(conversa(falas)).intencao === INTENCOES.RESTRICAO
  return naTriagem !== esperado || (aviso(falas) !== null) !== esperado
}).map((falas) => falas.join(' / '))

const DA_ISSUE = [
  'Ainda sem resposta?', 'Estou sem retorno', 'Sem novidade do meu pedido?', 'Fiquei sem entender', 'Estou sem dinheiro agora', 'Tô sem internet',
  'Estou sem carro, vocês entregam?', 'Sem previsão?', 'Estou sem tempo',
]
assert.deepEqual(erradas([
  ...DA_ISSUE,
  // As parecidas, uma frase por palavra da lista.
  'Estou sem notícias', 'Sem notícia ainda', 'Sem novidades?', 'Sem respostas até agora', 'Ficou sem registro', 'Sem registros',
  'Sem considerar o frete, quanto fica?', 'Sem prejuízo', 'Sem prejuízos', 'Sem dúvidas', 'Estava sem wi-fi', 'Estou sem wifi', 'Fiquei sem bateria',
  'Estava sem celular', 'Entrega sem frete?', 'Sem desconto?', 'Chega sem atraso?', 'Chega sem demora?', 'Sem estresse', 'Sem stress',
  'Pode mandar sem talher', 'Sem talheres, por favor', 'Não precisa, sem sacola', 'Sem sacolas',
  // Duas na mesma fala.
  'Sem pressa, sem estresse', 'Deixa sem troco, sem talher', 'Sem problema, pode vir sem sacola', ['Ainda sem resposta?', 'Estou sem tempo'],
  ['Quero duas lasanhas', '> Anotado', 'É pra hoje', 'Ainda sem resposta?'],
], false), [], 'acenderam sem falar de comida')

assert.deepEqual(erradas([
  'Pode ser sem cebola?', 'Sem lactose', 'Quero a lasanha sem queijo', 'Pode fazer sem xuxu?',
  // A triagem junta as últimas falas: a frase do dia a dia não esconde o ingrediente dito antes ou depois dela.
  ['Ainda sem resposta?', 'Pode ser sem xuxu?'], ['Pode ser sem xuxu?', 'Ainda sem resposta?'], 'Pode ser sem xuxu, sem pressa', 'Estou sem tempo. Quero sem xuxu',
  // Nem o que foi dito na mesma frase, sem "sem".
  'Fiquei sem entender se a massa leva ovo', 'Perguntei se vai pimenta e fiquei sem resposta', 'Fiquei sem entender por que veio camarão, pedi pra tirar',
  'Sem considerar que não posso com camarão',
  ...['cebola', 'pimentão', 'coentro', 'azeitona', 'salsinha', 'cheiro verde'].map((item) => [`Tem ${item}?`, 'Ainda sem resposta?']),
  // Frases que ficam fora da lista de propósito: a comida vem junto.
  'Pode ser sem grana padano?', 'Ela fica sem conseguir comer bolo', 'Sem contar que passo mal com queijo', 'Veio queijo sem avisar',
  'Dá pra tirar o queijo sem custo?', 'Tirar o queijo fica sem taxa?', 'Quero sem sinal de queijo, por favor', 'Ainda sem confirmação se vai queijo',
], true), [], 'apagaram um ingrediente')

// O que a cliente disse antes continua valendo quando ela cobra, mesmo fora das três últimas falas e mesmo já respondido.
const camarao = 'Sem camarão: confira os ingredientes'
const ANTES = [
  ['Sou alérgica a camarão', { texto: camarao, tom: 'perigo', sobe: true }],
  ['Sou celíaca', { texto: 'Sem glúten: confira os ingredientes', tom: 'perigo', sobe: true }],
  ['Não posso com camarão', { texto: camarao, tom: 'aviso', sobe: false }],
  ['Minha filha não pode ovo', { texto: 'Sem ovo: confira os ingredientes', tom: 'aviso', sobe: false }],
  ['Tira o camarão por favor', { tom: 'aviso', sobe: false }],
  ['Pode ser sem xuxu?', { tom: 'aviso', sobe: false }],
  ['A lasanha leva cogumelo?', { tom: 'aviso', sobe: false }],
]
for (const [fala, esperado] of ANTES) {
  for (const cobranca of DA_ISSUE) {
    for (const meio of [[], ['Queria uma lasanha', 'É pra hoje'], ['> Vou ver e já respondo'], ['> Vou ver', 'Queria uma lasanha', '> Certo', 'É pra hoje']]) {
      const falas = [fala, ...meio, cobranca]
      const visto = aviso(falas)
      assert.ok(visto, `a cobrança apagou a restrição: ${falas.join(' / ')}`)
      assert.deepEqual({ ...visto, ...(esperado.texto ? {} : { texto: undefined }) }, { texto: undefined, ...esperado }, falas.join(' / '))
    }
  }
}
// Comida fora de qualquer lista, dita de qualquer jeito.
const COM_QUALQUER_COMIDA = [
  'Tenho restrição a queijo', 'Tenho reação com queijo', 'Cuidado com a contaminação por queijo', 'Estou de dieta, queijo nem pensar',
  'Não posso com queijo', 'Não posso açúcar', 'Ela não pode ter queijo', 'Não quero queijo', 'Não coloca queijo', 'Não coloque queijo', 'Não ponha queijo',
  'Não põe queijo', 'Não bota queijo', 'Não gosto de queijo', 'Nada de queijo', 'Passo mal com queijo', 'Queijo me faz muito mal', 'Queijo já me fez mal',
  'Queijo me cai mal', 'Tira o queijo por favor', 'Retira o queijo por favor', 'Troca o queijo por molho', 'Evito queijo', 'Cortei queijo', 'Odeio queijo',
  'Detesto queijo', 'Parei com queijo', 'Queria saber se a massa leva queijo', 'Queria saber se as massas levam queijo', 'Queria saber o que contém', 'A massa possui queijo', 'Veio queijo',
  'O molho vem com queijo', 'A massa é feita com queijo', 'Tem queijo na lasanha?', 'Tem queijo dentro?', 'Tem queijo junto?', 'Vai queijo?',
  'Vai grão de bico?', 'Fiquei sem entender se é de queijo',
  // Os da terceira revisão da PR 4211, que uma lista de jeitos de falar deixava passar.
  'Queijo me dá falta de ar', 'Não posso mais comer queijo', 'O médico proibiu queijo', 'Aqui em casa não comemos porco', 'Queijo eu não posso.',
  'Não pode conter amêndoa', 'Não  posso  com  queijo', 'Com queijo ela para no hospital', 'Queijo, Deus me livre', 'Queijo é problema aqui', 'Queijo? Nem pensar',
  // Com uma ressalva, o nome do prato também é dúvida.
  'Não quero lasanha de camarão', 'Nhoque de queijo me dá problema', 'Lasanha de camarão é um problema', 'Lasanha de queijo não é pra mim', 'Nem nhoque', 'Nem lasanha', 'Não posso com nhoque',
  ...['Não', 'N', 'Naum', 'Num', 'Nem', 'Nunca', 'Nada de', 'Nenhum', 'Nenhuma', 'Jamais', 'Ninguém pede', 'Ngm pede', 'Zero', 'Menos'].map((r) => `${r} lasanha`), 'Nem marmita', 'Nem kit', 'Nem porção', 'Nem pote',
  'Lasanha de camarão é difícil pra mim', 'Lasanha de camarão me dá trabalho', 'Lasanha de camarão me deu trabalho', 'Nhoque de queijo sempre me faz voltar', 'Nhoque de queijo me fez voltar', 'Moro na rua das Flores e camarão me dá problema', 'Queria tirar uma dúvida, não posso com queijo',
  // O que ninguém leu, ou o Console não entende.
  'Áudio', 'Foto', 'Arquivo', 'xpto', '🦐🚫', 'креветки', 'Essa aí 👎', 'Essa aí 🙅',
  // Os da quarta revisão: o nome do prato, o da rua e o da pessoa escondiam a comida que vinha junto.
  'Quero o nhoque com bacon. Dá pra fazer sem?', 'Entrega na Vila Mariana tira o queijo por favor', 'Moro na rua das Flores sem queijo por favor', 'Meu nome é Ana e queijo não',
  'A última lasanha de camarão acabou comigo', 'Minha filha só pode lasanha de legumes', 'Tem cará?',
  // Sem dizer o quê, com palavras que o Console conhece.
  'Dá pra fazer sem?', 'Pode ser sem', 'Quero sem, por favor', 'Minha filha não pode algumas coisas', 'Minha filha não pode', 'Tem uma que eu não posso', 'Não me dou bem com essa',
  'Minha filha não se dá bem com essa', 'Essa eu não posso', 'Nunca pude com essa', 'Não tem nenhuma que ela possa', 'Não consigo com essa', 'Minha filha não consegue com essa', 'Essa eu não quero',
  'Não queremos essa', 'Não dá pra mim', 'Não vai dar pra mim', 'Essa não rola pra mim', 'Essa eu não como', 'Não como dessa', 'Ela não usa', 'Ele não aceita', 'Tem uma que ela não',
  'Com isso não', 'Vem com isso?', 'Pode retirar isso?', 'Ela tem umas coisas', 'Só posso nhoque', 'Sou chata com comida', 'Tenho problema com isso',
  'Não pode mandar com essa', 'Não pode fazer com essa', 'Não pode trazer nenhuma dessas', 'Não pode usar essa', 'Não pode passar nessa', 'Não posso receber com essa',
  'Não posso chegar perto dessa', 'Minha filha não pode pedir tudo', 'Só posso pedir esse',
]
const semAcento = (texto) => texto.toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '')
const MEIOS = [[], ['Queria uma lasanha', 'É pra hoje'], ['> Recebemos sua mensagem. A equipe da loja responde por aqui.', 'Oi, boa noite'], ['> Anotado', 'Ainda não chegou', '> Desculpe']]
// Meio de conversa com palavra desconhecida seguraria o aviso sozinho, e a fala que interessa passaria sem ser testada.
assert.deepEqual([...MEIOS.flat(), ...DA_ISSUE].filter((fala) => !soFalaDoDiaADia(semAcento(fala.replace(/^> /, '')))), [], 'o meio da conversa não é do dia a dia')
const cobrancas = (falas, meios = MEIOS) => falas.flatMap((fala) => meios.flatMap((meio) => DA_ISSUE.map((cobranca) => [fala, ...meio, cobranca])))
const caladas = (falas, tom, sobe) => cobrancas(falas).filter((c) => { const visto = aviso(c); return visto?.tom !== tom || visto.sobe !== sobe }).map((c) => c.join(' / '))
assert.deepEqual(caladas(COM_QUALQUER_COMIDA, 'aviso', false), [], 'a cobrança calou a restrição a uma comida de fora da lista')
assert.deepEqual(caladas(['Mostarda me dá choque anafilático', 'Sou alérgica a camarão'], 'perigo', true), [], 'a cobrança tirou a alergia do topo da fila')
// Quem só usou palavra do dia a dia para recusar o que a loja disse.
assert.deepEqual([
  ['> Você tem alguma restrição alimentar?', 'Tenho sim'], ['> Tem alergia a alguma coisa?', 'Sim'], ['> Essa vai com camarão, tudo bem?', 'Não'], ['> Pode comer camarão?', 'Não'],
  ['> A lasanha é de camarão', 'Isso eu não posso'], ['> A lasanha é de camarão', 'Isso me dá problema'], ['> A lasanha é de camarão', 'Tenho problema com isso'], ['> A lasanha é de camarão', 'Não me dou com isso'],
  ['> A lasanha é de camarão', 'Não quero nada disso'], ['> A lasanha é de camarão', 'Não como'], ['> A lasanha é de camarão', 'Ela não pode com essa'], ['> O molho leva queijo', 'Certo'],
  ['> A massa contém ovo', 'Ok'], ['> Ela possui ovo', 'Ok'], ['> É feita com ovo', 'Ok'], ['> Vem com queijo', 'Ok'],
  // A loja também fala de qualquer jeito.
  ['> Quer sem cebola?', 'Sim'], ['> Tem camarão, pode ser?', 'Não'], ['> Pode ser com camarão?', '👎'], ['> A lasanha é de camarão', 'Não me dou bem com isso'], ['> Hoje só de camarão', 'Essa não'],
  ...['Não posso', 'Essa não é pra mim', 'Não quero essa', 'Não quero este', 'Não posso de jeito nenhum', 'Não posso nem ver', 'Não posso mesmo', 'Isso é um problema', 'Isso me dá uma coisa']
    .map((recusa) => ['> A lasanha é de camarão', recusa]),
].flatMap((antes) => DA_ISSUE.map((cobranca) => [...antes, cobranca])).filter((c) => !aviso(c)).map((c) => c.join(' / ')), [], 'a cobrança calou a resposta a uma pergunta da loja')

assert.ok(aviso(['> A lasanha é de camarão', 'Ainda sem resposta?', 'Não posso']), 'a recusa no fim da conversa calou')

// Os da quinta revisão da PR 4211: recusa e dúvida feitas só de palavra que todo pedido tem. Lista de palavras deixava passar; de frases, não.
const SO_PALAVRA_COMUM = [
  'Só posso', 'Pode tirar', 'Com isso', 'Tem isso?', 'Nem pensar', 'A lasanha não', 'Da lasanha não', 'Minha filha pode essa?', 'Qual delas eu posso?', 'Minha filha pode lasanha?', ['Ela pode nhoque?', 'Estou sem retorno'], ['> Sua filha pode lasanha?', 'Não'],
  ['> Todos podem de tudo?', 'Nem tudo'], ['> Quer nhoque?', 'Não'], ['> Pode ser lasanha?', 'Não'], ['> Tem lasanha hoje', 'Não'], ['> Tem nhoque hoje', 'Não me faz bem'],
  'Nhoque? Nem pensar', 'Nhoque? Não!', 'Lasanha? Jamais', 'Nhoque... não', ['Nhoque', 'Não'], 'Pode retirar o nhoque do kit?', 'Retira o nhoque, por favor', 'Retiro o nhoque',
  'Troca o nhoque por outra', 'Não me faz bem', 'A última não me fez bem', 'Da última vez não me caiu bem', 'Não passei bem depois da última', 'Não me dei bem com essa',
  'Essa não é boa pra minha filha', 'Esse não é permitido pra minha filha', 'Da última vez minha filha foi pra urgência', 'Nãoo posso com essa', 'Não queroo essa', 'Nada de lasanhaa',
  'Nuncaa posso essa', 'Minha filha sóó pode essa', 'No posso com essa', 'Com isso aí não', 'É só isso que minha filha pode', 'Ela pode só isso', 'Isso aí não', 'Isso mesmo não me faz bem',
  'Da última vez 😷', 'Da última vez 🤢', '🍝 não', 'Lasanha 👎', '🥜🚫', 'Lasanha pra mim não dá, obg', 'Vem com passa?', 'O que tem na lasanha?', 'Do que é feito o nhoque?', 'O nhoque vai com o quê?',
  'Vocês fazem tudo junto?', 'É tudo feito no mesmo lugar?', 'Vai tudo no mesmo forno?', 'Tem opção pra quem não pode?', 'Nao posso c/ gluten', ['> Alguma restrição?', 'Sim'],
  ['Quero o kit sem nhoque', '> Certo'], ['Pode ser sem lasanha', '> Anotado'], ['> Quer o kit sem nhoque?', 'Sim'], ['> Mando sem lasanha então?', 'Isso mesmo'], 'Quero o kit s/ nhoque',
  'Fiquei sem entender se ela pode', 'Ainda sem resposta se minha filha pode lasanha', 'Estou sem resposta sobre o que tem na lasanha', 'É pra criança de um ano, pode?', 'Não tem nenhuma que dê pra ela?',
  'Minha filha não aceita essa', 'Nunca mais peço essa', 'Nhoque eu passo, obrigada', 'Só essa', 'Não manda dessa', 'E a lasanha foi mal', 'Preciso de atendimento urgente', 'Estou esperando um bebê',
]
assert.deepEqual(SO_PALAVRA_COMUM.flatMap((antes) => MEIOS.flatMap((meio) => DA_ISSUE.map((cobranca) => [antes, meio, cobranca].flat())))
  .filter((c) => !aviso(c)).map((c) => c.join(' / ')), [], 'a cobrança calou uma recusa dita com palavras comuns')
// Já respondida, a cobrança vem sozinha entre as pendentes, e o que foi dito antes continua contando.
assert.deepEqual(DA_ISSUE.filter((cobranca) => !aviso(['Não posso com camarão, mas sem pressa', '> Certo', cobranca])), [], 'a cobrança calou a restrição já respondida')
// O nome do prato só é conversa de pedido dentro do pedido.
const PRATOS = ['lasanha', 'lasanhas', 'nhoque', 'nhoques', 'marmita', 'marmitas', 'kit', 'kits']
const RECUSAS = [
  (p) => p, (p) => `${p} não`, (p) => `não quero ${p}`, (p) => `não quero uma ${p}`, (p) => `não posso ${p}`, (p) => `não posso pedir ${p}`, (p) => `sem ${p}`, (p) => `estou sem ${p}`, (p) => `quero sem ${p}`,
  (p) => `nada de ${p}`, (p) => `nem ${p}`, (p) => `só ${p}`, (p) => `só posso ${p}`, (p) => `só quero ${p}`, (p) => `tira a ${p}`, (p) => `pode tirar a ${p}`, (p) => `não como ${p}`, (p) => `como ${p}`,
  (p) => `a ${p} não pode`, (p) => `a ${p} me faz mal`, (p) => `quero uma ${p} mas não essa`, (p) => `tem ${p}? não`, (p) => `quero ${p}, não posso`, (p) => `pode ser ${p}?`, (p) => `posso ${p}?`,
]
assert.deepEqual(PRATOS.flatMap((prato) => RECUSAS.map((recusa) => [recusa(prato), 'Ainda sem resposta?'])).filter((c) => !aviso(c)).map((c) => c.join(' / ')), [], 'a cobrança calou a recusa de um prato')
// O que a tela não leu também é dúvida: foto, áudio, figurinha, assunto de e-mail e a parte antiga da conversa que ainda não foi carregada.
for (const mudo of [
  { texto: null, midia: { mime: 'image/jpeg' } }, { texto: 'Oi, boa noite', midia: { mime: 'image/jpeg' } }, { dir: 'out', texto: null, midia: { mime: 'audio/ogg' } }, { texto: null }, { texto: '' },
  { texto: 'Oi, boa noite', assunto: 'Alergia a camarão' },
]) {
  for (const cobranca of DA_ISSUE) assert.ok(aviso([mudo, cobranca]) && aviso([mudo, cobranca, '> Certo']), `a cobrança calou o que ninguém leu: ${JSON.stringify(mudo)} / ${cobranca}`)
}
assert.ok(aviso(['Ainda sem resposta?'], { temAnteriores: true }), 'a cobrança calou sem a conversa toda na tela')
assert.equal(aviso(['Ainda sem resposta?'], { temAnteriores: true, anterioresEsgotadas: true }), null, 'com a conversa toda na tela a cobrança acendeu')
// Conversa comprida: a primeira fala conta como a última. Fala comprida é dúvida.
assert.ok(aviso(['Não posso com camarão', ...Array.from({ length: 60 }, (_, i) => i % 2 ? '> Certo' : 'Ainda nada'), 'Ainda sem resposta?']), 'a conversa comprida calou a restrição do começo')
assert.ok(aviso(['oi '.repeat(300), 'Ainda sem resposta?']), 'a fala comprida virou fala do dia a dia')

// Comida e mal-estar ficam fora das frases do dia a dia: cada um, sozinho na conversa, segura o aviso.
const COMIDAS = `abacate abacaxi abóbora abobrinha acarajé acelga açafrão açaí açúcar adoçante agrião aipim aipo alcachofra alcaparra alecrim alface alga alho ameixa
amêndoa amêndoas amendoim amora anchova anis arroz aspargo atum aveia avelã azeite azeitona bacalhau bacon banana batata baunilha berinjela beterraba bicarbonato bife
biscoito bolacha bolo brócolis búfala cacau cachaça café caju caldo camarão cana canela canjica capim caqui cará caranguejo cardamomo carne carneiro caseína castanha caviar
cebola cebolinha cenoura centeio cereja cerveja cevada chá champignon charque chester chicória chocolate chouriço chuchu clara coalhada coco coentro cogumelo cogumelos
colorau cominho condimento conservante corante cordeiro costela couve cravo creme croissant curry cúrcuma damasco dendê embutido ervas ervilha escarola espinafre farinha
farofa fava feijão fermento fígado figo frango frios fritura fubá gelatina gema gengibre gergelim ghee girassol glutamato glúten goiaba gorgonzola gordura granola grão
gruyère hambúrguer hortelã inhame iogurte jaca jambu jiló kani kefir ketchup kiwi lactose lagosta laranja leite lentilha levedura limão linguiça linhaça lula maçã
macadâmia macarrão maionese malte mamão mandioca manga manjericão manteiga maracujá margarina marisco massa mel melado melancia melão merluza mexilhão milho missô molho
morango mortadela mostarda muçarela nata noz nozes nutella óleo orégano ostra ovo ovos palmito panceta pão páprica parmesão passas pato peixe pepino pera peru pêssego
picanha picles pimenta pimentão pinhão pistache polenta polvilho polvo porco presunto proteína provolone queijo quiabo quinoa rabanete recheio requeijão ricota romã rúcula sal
salame salmão salsa salsão salsicha salsinha sardinha semolina semente shimeji shitake shoyu siri soja soro sorvete sulfito tahine tapioca temperos tilápia tofu tomate
tomilho toucinho trigo truta tucupi uva vatapá vinagre vinho vitela whey wasabi xarope xilitol`.split(/\s+/)
const MAL_ESTAR = `isso isto aquilo disso nisso coisa coisas mal ruim doente alérgica alergia intolerância enjoo vômito vomitei diarreia coceira empolada inchada garganta dor barriga estômago azia refluxo gastrite
enxaqueca intestino médico médica nutricionista hospital remédio dieta jejum promessa quaresma vegana vegetariano kosher halal diabética hipertensa pressão grávida amamentando
cirurgia exame proibido proibida evito evitar cortei parei detesto odeio nojo pavor ar sangue pele crise perigo risco medo cuidado morro mata fora livre exceto tira tirar
coloca põe leva levar levou contém possui comer come comida beber toma gosto restrição sensível reação anafilático choque problema áudio foto`.split(/\s+/)
// Nem dentro de frase, salvo nestas: "sem problema", "quanto tempo leva", "já te confirmo isso por aqui".
const NA_LISTA = new Set(readFileSync(new URL('../src/dominio/falaDoDiaADia.js', import.meta.url), 'utf8').split('`')[1].split(/[^a-z]+/))
assert.ok(NA_LISTA.has('resposta') && NA_LISTA.size > 200, 'a prova não achou a lista de frases no arquivo')
const PESSOAS = 'filha filho filhas filhos mae pai marido esposa neta neto avo irma irmao sogra crianca bebe ela ele elas eles dela dele'
const DUVIDOSAS = 'como sim nao so nada sem bem jamais pode posso essa esse essas esses dessa desse nenhuma nenhum tudo outra segundo ultima tirar troca'
assert.deepEqual([...COMIDAS, ...MAL_ESTAR].map(semAcento).filter((palavra) => NA_LISTA.has(palavra)).sort(), ['isso', 'leva', 'problema'], 'comida ou mal-estar na lista do dia a dia')
assert.deepEqual(PESSOAS.split(' ').filter((palavra) => NA_LISTA.has(palavra)), [], 'pessoa na lista do dia a dia')
assert.deepEqual([...COMIDAS, ...MAL_ESTAR, ...PESSOAS.split(' '), ...DUVIDOSAS.split(' ')].filter((palavra) => soFalaDoDiaADia(semAcento(palavra))), [], 'palavra solta que recusa virou fala do dia a dia')
assert.deepEqual(COMIDAS.flatMap((comida) => [[`Tem ${comida}?`, 'Ainda sem resposta?'], [`${comida} eu não posso`, 'Queria uma lasanha', 'É pra hoje', 'Sem previsão?']])
  .filter((c) => !aviso(c)).map((c) => c.join(' / ')), [], 'a cobrança calou uma comida')

for (const trecho of ['a', 'ha', 'isso ', 'nao ', 'sem ', 'sem. ', 'posso ', 'nao posso   ', 'so como ']) {
  const inicio = performance.now()
  soFalaDoDiaADia(`${trecho.repeat(Math.ceil(40_000 / trecho.length))}b`)
  assert.ok(performance.now() - inicio < 500, `"${trecho}" repetido trava a lista de conversas`)
}

// A conversa comum de pedido, que é onde o aviso sobrava.
const acesas = (falas) => cobrancas(falas, [[], ['É pra hoje', '> Certo']]).filter((c) => aviso(c)).map((c) => c.join(' / '))
assert.deepEqual(acesas([
  'Oi, quero fazer um pedido', 'Quero duas lasanhas', 'Um nhoque, por favor', 'Quero 2 lasanhas e 1 nhoque pra sábado', 'Tem nhoque?', 'Cadê minha lasanha?', 'Ainda não chegou. Cadê minha lasanha?',
  'Vocês abrem que horas?', 'Que horas chega?', 'Vocês entregam hoje?', 'Dá pra entregar amanhã?', 'Quanto fica com a entrega?', 'Qual o endereço da loja?', 'Posso retirar na loja?', 'Vou buscar às 18h', 'Quanto tempo leva?',
  'Não consigo pagar', 'Não posso esperar muito', 'Não dá pra esperar', 'Não consigo abrir o link', 'O site não carrega: https://casadababa.com.br/cardapio', 'O link não abre', 'Já paguei', 'Paguei no Pix, segue o comprovante',
  'Nada de resposta', 'Nada da entrega ainda', 'Meu pedido ainda não veio', 'Já faz uma hora que pedi', 'Mandei mensagem ontem e ninguém respondeu', 'Alguém pode me ajudar?', 'Oi, tem alguém aí?', 'Oiii, boa noiteee',
  'kkkkk obrigada 🙏🏽', 'Oi, tudo bem?', 'Vou buscar às 18:30',
  // Quem cobra a resposta costuma dizer mais do que a cobrança.
  'Estou aguardando um retorno', 'Aguardo resposta', 'Vocês não respondem', 'Alguma novidade?', 'Preciso de uma resposta', 'Quero falar com um atendente', 'Me responde, por favor', 'Estou sem resposta há dias',
  'Estou sem notícia da entrega', 'Fiquei sem entender o valor', 'Estou sem tempo de ir buscar', 'Sem previsão de quando chega?',
  '> Como posso te ajudar?', '> Vou verificar e já te retorno', '> Seu pedido saiu para entrega',
  // O que a loja manda sozinha vem em quase toda conversa, e o aviso do sistema não é fala de ninguém.
  '> Oi! Seja bem-vindo(a) à Casa da Baba 🍝 Dá uma olhada no nosso cardápio: https://casadababa.com.br/cardapio\n\nSó um instante que já te ajudo!',
  '> Recebemos sua mensagem. A equipe da loja responde por aqui.', '> Vou encaminhar sua mensagem para a equipe conferir e responder por aqui.',
  '> Só um instante, já te confirmo isso por aqui.', '> O link de pagamento venceu de novo, mas seu pedido continua guardado. Em instantes alguém da equipe te manda um novo link ou combina o pagamento por aqui.',
  '# Encerrada à noite: sem mensagem há mais de 24 h. Uma nova mensagem do cliente abre outra conversa.',
]), [], 'a conversa comum acendeu')
// O recheio, a rua, o nome e a recusa sem dizer o quê seguem como sempre foram: acendem.
const COMO_ANTES = ['Quero duas lasanhas de queijo', 'Moro na rua das Acácias, 120', 'Meu nome é Ana Lima', 'Não quero mais', 'Não posso agora']
assert.equal(acesas(COMO_ANTES).length, COMO_ANTES.length * 2 * DA_ISSUE.length, 'uma frase que o Console não conhece deixou de ser dúvida')

// O pedido passado não conta: a conversa foi reaberta depois dele (#1600).
for (const antes of ['Sou alérgica a camarão', { texto: null, midia: { mime: 'image/jpeg' } }]) {
  assert.deepEqual(DA_ISSUE.filter((cobranca) => aviso([antes, '> Anotado', '---', cobranca])), [], 'a conversa anterior acendeu')
}

console.log('prova-4161-frase-com-sem: ok')
