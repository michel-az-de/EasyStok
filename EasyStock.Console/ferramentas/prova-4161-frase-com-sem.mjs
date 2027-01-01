// #4161: na dúvida, "sem X" acende a restrição alimentar, porque ingrediente não fecha em lista. Estas frases do dia a dia usam "sem" e não
// falam de comida: acesas, pediam para conferir os ingredientes de quem só queria uma resposta. Só deixam de acender quando tudo o que a cliente
// escreveu na conversa aberta é do dia a dia: palavra que o Console não conhece é dúvida, e para quem disse "não posso com camarão" o "Ainda sem
// resposta?" é a cobrança disso.
import assert from 'node:assert/strict'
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
// "> texto" é resposta da casa; "---" é a conversa reaberta.
const conversa = (falas) => ({
  id: 'c1', estado: 'Aberto', cliente: { tags: [] },
  mensagens: falas.map((fala, i) => ({
    id: `m${i}`, dir: fala.startsWith('> ') || fala === '---' ? 'out' : 'in', texto: fala === '---' ? null : fala.replace(/^> /, ''),
    reabertura: fala === '---', em: agora - (falas.length - i) * 60_000,
  })),
})
const aviso = (falas) => {
  const c = conversa(falas)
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
  'Estou sem notícias', 'Sem notícia ainda', 'Sem novidades?', 'Sem respostas até agora', 'Ficou sem registro', 'Não achei, sem registros',
  'Sem considerar o frete, quanto fica?', 'Sem prejuízo', 'Sem prejuízos', 'Sem dúvidas', 'Estava sem wi-fi', 'Estou sem wifi', 'Fiquei sem bateria',
  'Estava sem celular', 'Entrega sem frete?', 'Sem desconto?', 'Chega sem atraso?', 'Chega sem demora?', 'Sem estresse', 'Sem stress',
  'Pode mandar sem talher', 'Sem talheres, por favor', 'Não precisa, sem sacola', 'Sem sacolas',
  // Duas na mesma fala: todas precisam ser do dia a dia.
  'Sem pressa, sem estresse', 'Deixa sem troco, sem talher', 'Sem problema, pode vir sem sacola', ['Ainda sem resposta?', 'Estou sem tempo'],
  ['Quero duas lasanhas', '> Anotado', 'É pra hoje', 'Ainda sem resposta?'],
], false), [], 'acenderam sem falar de comida')

assert.deepEqual(erradas([
  'Pode ser sem cebola?', 'Sem lactose', 'Quero a lasanha sem queijo', 'Pode fazer sem xuxu?',
  // A triagem junta as últimas falas: a frase do dia a dia não esconde o ingrediente dito antes ou depois dela.
  ['Ainda sem resposta?', 'Pode ser sem xuxu?'], ['Pode ser sem xuxu?', 'Ainda sem resposta?'], 'Sem pressa, mas sem xuxu', 'Pode ser sem xuxu, sem pressa', 'Estou sem tempo. Quero sem xuxu',
  // Nem o que foi dito na mesma frase, sem "sem".
  'Fiquei sem entender se a massa leva ovo', 'Perguntei se vai pimenta e fiquei sem resposta', 'Fiquei sem entender por que veio camarão, pedi pra tirar',
  'Sem considerar que não posso com camarão',
  ...['cebola', 'pimentão', 'coentro', 'azeitona', 'salsinha', 'cheiro verde'].map((item) => [`Tem ${item}?`, 'Ainda sem resposta?']),
  // Palavras que ficam fora da lista de propósito: numa frase de verdade, a comida vem junto.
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
  ...['Não', 'N', 'Naum', 'Num', 'Nem', 'Nunca', 'Nada de', 'Nenhum', 'Nenhuma', 'Jamais', 'Ninguém pede', 'Ngm pede', 'Zero', 'Menos'].map((r) => `${r} lasanha de camarão`),
  'Lasanha de camarão é difícil pra mim', 'Lasanha de camarão me dá trabalho', 'Lasanha de camarão me deu trabalho', 'Nhoque de queijo sempre me faz voltar', 'Nhoque de queijo me fez voltar', 'Moro na rua das Flores e camarão me dá problema', 'Queria tirar uma dúvida, não posso com queijo',
  // O que ninguém leu, ou o Console não entende.
  'Áudio', 'Arquivo', 'xpto', '🦐🚫', 'креветки',
]
const MEIOS = [[], ['Queria uma lasanha', 'É pra hoje'], ['Pedi na semana passada e adorei', '> Que bom!'], ['> Anotado', 'Chegou fria ontem', '> Desculpe']]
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
  ...['Não posso', 'Essa não é pra mim', 'Não quero essa', 'Não quero este', 'Não posso de jeito nenhum', 'Não posso nem ver', 'Não posso mesmo', 'Isso é um problema', 'Isso me dá uma coisa']
    .map((recusa) => ['> A lasanha é de camarão', recusa]),
].flatMap((antes) => DA_ISSUE.map((cobranca) => [...antes, cobranca])).filter((c) => !aviso(c)).map((c) => c.join(' / ')), [], 'a cobrança calou a resposta a uma pergunta da loja')

assert.ok(aviso(['> A lasanha é de camarão', 'Ainda sem resposta?', 'Não posso']), 'a recusa no fim da conversa calou')

// Nenhuma comida nem mal-estar entra no vocabulário do dia a dia: cada um, sozinho na conversa, segura o aviso.
const COMIDAS = `abacate abacaxi abóbora abobrinha acarajé acelga açafrão açaí açúcar adoçante agrião aipim aipo alcachofra alcaparra alecrim alface alga alho ameixa
amêndoa amêndoas amendoim amora anchova anis arroz aspargo atum aveia avelã azeite azeitona bacalhau bacon banana batata baunilha berinjela beterraba bicarbonato bife
biscoito bolacha bolo brócolis búfala cacau cachaça café caju caldo camarão cana canela canjica capim caqui caranguejo cardamomo carne carneiro caseína castanha caviar
cebola cebolinha cenoura centeio cereja cerveja cevada chá champignon charque chester chicória chocolate chouriço chuchu clara coalhada coco coentro cogumelo cogumelos
colorau cominho condimento conservante corante cordeiro costela couve cravo creme croissant curry cúrcuma damasco dendê embutido ervas ervilha escarola espinafre farinha
farofa fava feijão fermento fígado figo frango frios fritura fubá gelatina gema gengibre gergelim ghee girassol glutamato glúten goiaba gorgonzola gordura granola grão
gruyère hambúrguer hortelã inhame iogurte jaca jambu jiló kani kefir ketchup kiwi lactose lagosta laranja leite lentilha levedura limão linguiça linhaça lula maçã
macadâmia macarrão maionese malte mamão mandioca manga manjericão manteiga maracujá margarina marisco massa mel melado melancia melão merluza mexilhão milho missô molho
morango mortadela mostarda muçarela nata noz nozes nutella óleo orégano ostra ovo ovos palmito panceta pão páprica parmesão passas pato peixe pepino pera peru pêssego
picanha picles pimenta pimentão pinhão pistache polenta polvilho polvo porco presunto proteína provolone queijo quiabo quinoa rabanete recheio requeijão ricota romã rúcula sal
salame salmão salsa salsão salsicha salsinha sardinha semolina semente shimeji shitake shoyu siri soja soro sorvete sulfito tahine tapioca temperos tilápia tofu tomate
tomilho toucinho trigo truta tucupi uva vatapá vinagre vinho vitela whey wasabi xarope xilitol`.split(/\s+/)
const MAL_ESTAR = `mal ruim doente alérgica alergia intolerância enjoo vômito vomitei diarreia coceira empolada inchada garganta dor barriga estômago azia refluxo gastrite
enxaqueca intestino médico médica nutricionista hospital remédio dieta jejum promessa quaresma vegana vegetariano kosher halal diabética hipertensa pressão grávida amamentando
cirurgia exame proibido proibida evito evitar cortei parei detesto odeio nojo pavor ar sangue pele crise perigo risco medo cuidado morro mata fora livre exceto tira tirar
coloca põe leva contém possui comer come beber toma gosto restrição sensível reação anafilático choque`.split(/\s+/)
const semAcento = (texto) => texto.toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '')
assert.deepEqual([...COMIDAS, ...MAL_ESTAR].filter((palavra) => soFalaDoDiaADia(semAcento(palavra))), [], 'comida ou mal-estar no vocabulário do dia a dia')
assert.deepEqual(COMIDAS.flatMap((comida) => [[`Tem ${comida}?`, 'Ainda sem resposta?'], [`${comida} eu não posso`, 'Queria uma lasanha', 'É pra hoje', 'Sem previsão?']])
  .filter((c) => !aviso(c)).map((c) => c.join(' / ')), [], 'a cobrança calou uma comida')

const inicio = performance.now()
assert.equal(soFalaDoDiaADia(`${'a'.repeat(40_000)}b`), false)
assert.ok(performance.now() - inicio < 1000, 'palavra enorme trava a lista de conversas')

// A conversa comum de pedido, que é onde o aviso sobrava.
assert.deepEqual(cobrancas([
  'Quero duas lasanhas de queijo', 'Quero 2 lasanhas de frango e 1 de berinjela', 'Quero uma de frango com requeijão', 'Manda dois de queijo', 'Quero duas de frango', 'Quero outra de frango',
  'Vocês abrem que horas?', 'Um nhoque ao sugo, por favor', 'Tem nhoque?', 'Tem entrega no Centro?',
  'Tem desconto na primeira compra?', 'Tem vaga na entrega das 12h?', 'Posso retirar na loja?', 'Vou retirar a lasanha às 18h', 'Queria tirar uma dúvida', 'Não consigo pagar',
  'Não posso esperar muito', 'Não posso agora', 'Não quero mais', 'Vai demorar?', 'Vai hoje?', 'A entrega vai até que horas?', 'Nada de resposta', 'Nada de retorno',
  'Queria trocar a forma de pagamento', 'Meu pedido ainda não veio', 'Tem como entregar na segunda?', 'Oiii, boa noiteee', 'kkkkk obrigada 🙏🏽', 'Moro na rua das Acácias, 120, apto 31',
  'Meu nome é Ana Lima', 'Me chamo João', 'Paguei no Pix, segue o comprovante', 'Foto', 'O motoboy não achou o prédio', 'Cadê minha lasanha?', 'Já faz uma hora que pedi',
  'Não entendi essa taxa', 'O site não carrega: https://casadababa.com.br/pedido', 'Mandei mensagem ontem e ninguém respondeu',
], [[], ['É pra hoje', 'Meu nome é Ana']]).filter((c) => aviso(c)).map((c) => c.join(' / ')), [], 'a conversa comum acendeu')

// O pedido passado não conta: a conversa foi reaberta depois dele (#1600).
assert.deepEqual(DA_ISSUE.filter((cobranca) => aviso(['Sou alérgica a camarão', '> Anotado', '---', cobranca])), [], 'a conversa anterior acendeu')

console.log('prova-4161-frase-com-sem: ok')
