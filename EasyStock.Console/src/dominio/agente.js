// Leitura da conversa para o agente. Puro, sem rede: decide QUE PERGUNTA fazer
// ao modelo e como apresentar a resposta. A chamada em si mora em infra.
//
// Regra de produto: o agente PROPÕE, a dona decide. Nada sai sem ela mandar,
// salvo as regras automáticas que ela mesma ligou.
//
// Duas travas vieram da entrevista e valem para qualquer transporte:
// 1. Restrição alimentar nunca é respondida pelo automático. Vai para a dona.
// 2. Item sem saldo: à mão a casa avisa e vende; o automático não vende e
//    passa para a dona (divisão da regra "avisa, não trava", 22/09/2026).

// Com extensão: este arquivo também é carregado direto pelo Node em
// ferramentas/avaliar-agente.mjs, e o ESM do Node não resolve caminho sem .js.
import {
  faixaDepoisDeEntre, faixaParaCliente, janelaDisponivel, janelaPorId,
} from './entrega.js'
import {
  foraDaArea, precisaEscalarPorArea, respostaDeAreaFora, situacaoDoCep,
} from './areaEntrega.js'
import { moeda } from './formato.js'
import { estaRemovido, oferecivelPeloAutomatico } from './cardapio.js'
import { pedidoEncerrado } from './pedido.js'

export const INTENCOES = {
  PEDIR_CARDAPIO: { chave: 'pedir-cardapio', rotulo: 'Quer ver o cardápio' },
  FECHAR_PEDIDO: { chave: 'fechar-pedido', rotulo: 'Quer fechar o pedido' },
  PERGUNTA_ENTREGA: { chave: 'pergunta-entrega', rotulo: 'Pergunta sobre entrega' },
  RESTRICAO: { chave: 'restricao', rotulo: 'Restrição alimentar' },
  ACOMPANHAR: { chave: 'acompanhar', rotulo: 'Quer saber do pedido' },
  ELOGIO_OU_QUEIXA: { chave: 'elogio-ou-queixa', rotulo: 'Retorno sobre o pedido' },
  // #1613: cancelar, mudar, negociar preço, falar com gente, ameaçar. A casa
  // nunca decide isso sozinha, e a fala costuma trazer "quero" ou "pedido",
  // que antes a faziam passar por fechamento de pedido.
  PEDIDO_ESPECIAL: { chave: 'pedido-especial', rotulo: 'Pede algo que só você resolve' },
  PAGAMENTO: { chave: 'pagamento', rotulo: 'Pergunta como pagar' },
  OUTRO: { chave: 'outro', rotulo: 'Assunto fora do roteiro' },
}

// O que o agente recomenda fazer com a resposta.
export const ACOES = {
  PROPOR: 'propor',
  PASSAR_PARA_DONA: 'passar_para_dona',
}

const PISTAS = [
  // Radical, não palavra fechada: "vegana" não é "vegano", e a cliente escreve
  // como fala. Restrição que escapa por causa de uma letra é restrição que o
  // automático responde sozinho, que é justamente o que não pode acontecer.
  [INTENCOES.RESTRICAO, ['glúten', 'gluten', 'lactose', 'laticínio', 'leite', 'vegan', 'vegetarian',
    'alergia', 'alérgic', 'alergic', 'celíac', 'celiac', 'ingrediente', 'composição', 'composicao', 'intoler',
    // #1613: condição de saúde e alérgeno que a cliente cita sem dizer "alergia".
    'diabet', 'gravid', 'gestant', 'amament', 'amendoim', 'castanha', 'crustace', 'frutos do mar',
    // #3436 (revisão da PR #3448): alergia à proteína do leite pela sigla.
    'aplv']],
  [INTENCOES.PERGUNTA_ENTREGA, ['entrega', 'entregam', 'chega', 'região', 'regiao', 'cep', 'bairro', 'frete']],
  [INTENCOES.ACOMPANHAR, ['quanto tempo', 'já saiu', 'ja saiu', 'previsão', 'previsao', 'cadê', 'cade', 'demora']],
  // Antes de "quero": "quero pagar no pix" pergunta como pagar, não fecha pedido.
  [INTENCOES.PAGAMENTO, ['como pago', 'como paga', 'como eu pago', 'pagar', 'forma de pagamento',
    'formas de pagamento', 'pix', 'cartão', 'cartao']],
  [INTENCOES.FECHAR_PEDIDO, ['quero', 'vou querer', 'me manda', 'fechar', 'pode ser', 'pedido']],
  [INTENCOES.PEDIR_CARDAPIO, ['o que tem', 'cardápio', 'cardapio', 'menu', 'opções', 'opcoes',
    'quanto custa', 'quanto sai', 'quanto fica', 'preço', 'preco', 'o que vocês têm', 'o que voces tem',
    'pra comer', 'para comer', 'marmita', 'comida']],
  [INTENCOES.ELOGIO_OU_QUEIXA, ['adorei', 'gostei', 'delícia', 'delicia', 'obrigad', 'ruim', 'fria', 'estragad', 'errad']],
]

const normalizar = (texto) => texto.toLowerCase().normalize('NFD').replace(/[̀-ͯ]/g, '')

const PALAVRAS_VAZIAS = new Set(['para', 'extra', 'ralado'])
const palavrasChave = (nome) => normalizar(nome).split(/[^a-z]+/)
  .filter((p) => p.length >= 4 && !PALAVRAS_VAZIAS.has(p))

// Decisão do dono, 22/09/2026: o automático NUNCA responde composição ou
// restrição. Lista de palavra por ingrediente não fecha (sempre falta uma),
// então a lógica inverte: pergunta no formato "tem/leva/contém X?" ou "sem X"
// é bloqueada por padrão, mesmo sem nenhuma palavra de restrição conhecida.
// "tem X?" fica de fora de propósito: pergunta de disponibilidade ("tem
// pappardelle pra hoje?") usa o mesmo verbo e não é composição. "Leva",
// "contém" e "possui" já perguntam o que está dentro do prato.
const PADRAO_COMPOSICAO = /\b(leva|contem|contém|possui|é feito|e feito|vai com)\b[^?]{0,60}\?/
// "sem X" sozinho pega ingrediente de verdade ("sem cebola", "sem gluten"),
// mas também qualquer bordão do dia a dia que usa "sem" sem falar de prato
// ("sem pressa", "sem crise", "sem mais essa", "deixa sem troco"). Ingrediente
// não fecha em lista (mesmo motivo do parágrafo acima), mas conectivo e
// substantivo abstrato do "sem" descompromissado fecham: essa lista é curta e
// aberta a novo item, não uma tentativa de cobrir todo ingrediente do mundo.
const PALAVRAS_SEM_SEM_RESTRICAO = new Set([
  'pressa', 'problema', 'problemas', 'duvida', 'falta', 'crise', 'chance',
  'graca', 'vergonha', 'nocao', 'essa', 'esse', 'nenhuma', 'nenhum', 'mais', 'troco', 'querer',
])
const PADRAO_SEM_ALGO = /\bsem\s+(\w+)/
// #1613: "meu neto não pode comer ovo", "ela não come carne": restrição dita
// pelo verbo, sem alergia nem "sem X". Texto já vem normalizado (sem acento).
const PADRAO_NAO_PODE_COMER = /\bnao\s+(pode|posso|podem|podemos|consigo|consegue)\s+(comer|beber|tomar|ingerir|consumir)\b|\bnao\s+(come|como|comem|consome|consumo|tolera|tolero)\b/
const pareceComposicao = (texto) => {
  if (PADRAO_COMPOSICAO.test(texto)) return true
  if (PADRAO_NAO_PODE_COMER.test(texto)) return true
  const semAlgo = texto.match(PADRAO_SEM_ALGO)
  return Boolean(semAlgo) && !PALAVRAS_SEM_SEM_RESTRICAO.has(semAlgo[1])
}

// RN-38: reclamação de pedido entregue nunca é restrição alimentar, mesmo
// quando a frase de fechamento do cliente cai no padrão de composição ("sem
// drama", "sem mais essa" batem o mesmo "sem X" de "sem cebola"). Checada
// antes de `pareceComposicao`, de propósito: "chegou virada", "estava
// estragada" e "pode devolver o valor" (fala da entrevista, áudio 07) valem
// mais que um "sem" solto no fim da frase.
const PISTAS_RECLAMACAO_DE_PRODUTO = [
  'estragad', 'virad', 'azed', 'passad', 'veio errad', 'pedido errad',
  'devolu', 'devolv', 'reembols', 'estorn',
  // #1613: o que a cliente diz quando quer o dinheiro ou reclama sem usar a
  // palavra da lista acima. "Frio" e "gelado" só com o verbo de quem recebeu:
  // "tem refri gelado?" é pergunta de cardápio, não reclamação.
  'dinheiro de volta', 'meu dinheiro', 'muito cozid', 'cozid demais', 'desmanch', 'passou do ponto',
  'faltou', 'faltando', 'faltaram', 'queimad', 'derramad', 'derramou', 'vazou', 'amassad',
  'chegou frio', 'chegou fria', 'chegou gelad', 'veio frio', 'veio fria', 'veio gelad',
  'estava frio', 'estava fria', 'estava gelad', 'pessim', 'horrivel', 'que lixo',
  // Atraso já ocorrido. "Tinha combinado" fica de fora: "como tinha combinado,
  // quero a de sempre" é cortesia, e a hora de chegada já pega o atraso.
  'chegou tarde', 'chegou atrasad', 'atrasou',
]
const RECLAMACAO_POR_PADRAO = [/\bchegou (as )?\d{1,2}h/]
const pareceReclamacaoDeProduto = (texto) => PISTAS_RECLAMACAO_DE_PRODUTO.some((p) => texto.includes(p))
  || RECLAMACAO_POR_PADRAO.some((r) => r.test(texto))

const ultimaDoCliente = (conversa) => [...conversa.mensagens].reverse().find((m) => m.dir === 'in')

// Entre as últimas falas do cliente, acha a que de fato carrega a pista de
// reclamação. Nem sempre é a mais recente: "chegou virada" pode vir duas
// mensagens antes de um "sem drama" de fechamento. A ocorrência (dominio/
// ocorrencia.js) precisa do relato de verdade no histórico, não da última
// frase de qualquer jeito.
const mensagemComPista = (conversa, teste, quantas = 3) => [...conversa.mensagens]
  .filter((m) => m.dir === 'in').slice(-quantas).find((m) => teste(normalizar(m.texto))) ?? null

// As últimas falas do cliente, juntas: o item pedido pode estar duas mensagens atrás.
const falaRecenteDoCliente = (conversa, quantas = 3) => conversa.mensagens
  .filter((m) => m.dir === 'in').slice(-quantas).map((m) => normalizar(m.texto)).join(' ')

// #3381: o que evitar, dito pela cliente, para o aviso dizer "Sem lactose" em vez de só "Restrição alimentar". Sem item, null.
const ROTULO_DO_ITEM = {
  gluten: 'glúten', celiac: 'glúten', laticinio: 'laticínio', crustace: 'crustáceo', camaro: 'camarão', camara: 'camarão',
  castanha: 'castanha', noz: 'nozes', noze: 'nozes', frutos: 'frutos do mar', ovo: 'ovo', peixe: 'peixe',
}
// Revisão da #3381: só itens de uma lista fechada (palavra livre depois de "não posso" virava "Sem abrir"). A alergia,
// a intolerância e o "não pode" valem mais que um "sem X" de pergunta: "alérgica a camarão" e depois "suco sem leite?"
// fica com camarão.
// #3436: todos os itens, não só o último. Um gatilho vale para a lista ligada por vírgula, "e", "ou" e "nem"
// ("alérgica a camarão e amendoim"), e "parei com" e "cortei" também são gatilho. A lista para no primeiro termo de fora.
// Itens da lista fechada. Carne é escolha (vegetariana, sexta-feira santa), não alérgeno: entra no rótulo, não no risco.
const ITENS = 'lactose|laticinio\\w*|leite|gluten|ovos?|amendoim|castanhas?|nozes|noz|frutos\\s+do\\s+mar|crustace\\w*|camar(?:ao|oes)|peixes?|soja|trigo'
const NOME = `(?:${ITENS}|carne)\\b`
const ARTIGO = '(?:(?:o|a|os|as|de|do|da|dos|das)\\s+)?'
// Revisão da PR #3448: ", nem" e "e nem" também ligam ("não pode glúten, nem lactose").
const SEPARADOR = '(?:\\s*,\\s*(?:(?:e|ou|nem)\\s+)?|\\s+(?:e|ou|nem)\\s+(?:nem\\s+)?)'
const LISTA = `(${ARTIGO}${NOME}(?:${SEPARADOR}${ARTIGO}${NOME})*)`
// O item pode vir na fala seguinte ao gatilho ("sou alérgica a" + "camarão"); a lista, não (revisão da PR #3448).
const LISTA_DEPOIS = '(?:\\.\\s+)?' + LISTA
const PODE = '\\bnao\\s+(?:pode|posso|podem|podemos|consigo|consegue)\\s+'
const VERBO = '(?:comer|beber|tomar|ingerir|consumir|ter|nada\\s+com|com)\\s+'
const COME = '\\bnao\\s+(?:come|como|comem|consome|consumo|tolera|tolero)\\s+'
const PAREI = '\\b(?:parei\\s+(?:com|de\\s+comer|de\\s+tomar)|cortei)\\s+'
const PADRAO_FORTE = new RegExp('\\b(?:alergi\\w*|alergic\\w*|intoleran\\w*)\\s+(?:a|ao|aos|as|de)?\\s*' + LISTA_DEPOIS
  + '|' + PODE + VERBO + LISTA_DEPOIS + '|' + PODE + LISTA + '|' + COME + LISTA + '|' + PAREI + LISTA
  + '|\\b(celiac)\\w*', 'g')
const PADRAO_FRACO = new RegExp('\\b(?:sem|zero)\\s+' + LISTA, 'g')
const NOME_SOLTO = new RegExp(NOME, 'g')
// Risco declarado, sem a flag g (test não guarda lastIndex). Falso negativo fica como no master (âmbar, sem
// subir); falso positivo seria regressão. Por isso o vermelho exige a declaração de alergia da cliente (alergia,
// intolerância, celíaca, APLV) ou "anafilático". Diabetes e gravidez ficam na pista do
// classificador (#1613), em âmbar como no master: a brincadeira com doce é comum ("tô diabética só de olhar"). Verbo não
// basta ("não pode comer/ter X", "não come X", "X faz mal", "passa mal com X"): pergunta e declaração usam as mesmas
// palavras ("vocês não podem ter peixe na sexta?", "almoço fora, não posso comer" + "o peixe fica pra janta?"), e
// oito rodadas de revisão da PR #3448 acharam sempre outra forma. Essas frases seguem no rótulo (PADRAO_FORTE) e
// no âmbar, como no master. Um item só, sem lista: tempo linear em texto enorme (revisão 5).
const ITEM_RISCO = `${ARTIGO}(?:${ITENS})\\b`
// No classificador, os substantivos de risco marcam a restrição que nenhuma pista pega ("anafilático", "restrição a
// soja"). No vermelho, só a anafilaxia (ANAFILAXIA): traço, contaminação e "restrição a X" sem verbo ficam em âmbar,
// porque "traço de X" também é a resposta ao "pode conter traços" ("pode mandar com traço de amendoim", revisão 17).
const RESTRICAO_A = '\\b(?:reacao|restricao)\\s+(?:a|ao|aos|as|de)\\s+' + ITEM_RISCO
const RISCO_MESMO_PERGUNTADO = '\\banafila\\w*|\\btracos?\\s+(?:de\\s+)?' + ITEM_RISCO
  + '|\\bcontaminac\\w*(?:\\s+cruzada)?\\s+(?:com|de|por)\\s+' + ITEM_RISCO
const RISCO_SEM_PISTA = RESTRICAO_A + '|' + RISCO_MESMO_PERGUNTADO
const GATILHO_SEM_PISTA = new RegExp(RISCO_SEM_PISTA)
// Revisões 12 a 17: a palavra de saúde solta não basta, porque a negação dela tem formas sem fim ("Alergia: não",
// "alergia nenhuma graças a Deus", "n tenho alergia") e o público aparece sem risco ("Alérgico a amendoim pode
// comer?", "muita gente tem alergia a glúten"). Vale a declaração com verbo: ser ou estar com o adjetivo ("sou
// alérgica", "ela é celíaca"; o "é" só com acento, ver restricaoForte, porque o "e" de ligação não declara) e ter
// com o nome ("tenho alergia", "meu filho tem APLV", "tenho restrição a soja"). Na primeira pessoa o verbo diz quem
// é; na terceira, só com "ele/ela" ou "meu/minha + pessoa" (SUJEITO), porque sem eles é pergunta ou público ("tem
// restrição de glúten, lactose?", "o povo tem alergia a tudo", "uma amiga que é celíaca me indicou"). Sem verbo, só
// o nome com item depois de "minha/meu" ou de dois-pontos ("minha alergia a camarão", "Alergia: camarão"). Risco
// aceito: alergia declarada a algo fora do cardápio ("sou alérgica a dipirona") sobe.
const QUANTO = '(?:(?:muito|bem|super|bastante|extremamente|meio|tao|uma|um|muita|forte|grave|severa|leve)\\s+)?'
// Revisão 16: "tem muita alergia" é comentário genérico ("hoje em dia tem muita intolerância né"), não declaração.
const QUANTO_TER = '(?:(?:uma|um|forte|grave|severa|leve)\\s+)?'
// "intolerante" só com o "a X" depois: sozinho é jeito de ser ("minha sogra é intolerante").
const ADJETIVO = '(?:(?:alergic|celiac)\\w*|intoleran\\w*\\s+(?:a|ao|aos|as|de|com)\\b)'
const NOME_DE_SAUDE = '(?:alergi\\w*|intoleranci\\w*|aplv\\b|doenca\\s+celiaca|(?:reacao|restricao)\\s+(?:a|ao|aos|as|de)\\s+'
  + ITEM_RISCO + ')'
const DECLARA_EU = '\\b(?:sou|somos|estou|to|tou|estamos)\\s+' + QUANTO + ADJETIVO
  + '|\\b(?:tenho|temos|possuo)\\s+' + QUANTO_TER + NOME_DE_SAUDE
const DECLARA_OUTRO = '\\b(?:eh|sao|esta|estao|ta)\\s+' + QUANTO + ADJETIVO
  + '|\\b(?:tem|possui)\\s+' + QUANTO_TER + NOME_DE_SAUDE
const NOME_COM_ITEM = '\\b(?:alergias?|intolerancias?)(?:\\s+(?:a|ao|aos|as|de|com)\\s+|\\s*:\\s*)' + ITEM_RISCO
const ANAFILAXIA = '\\banafila\\w*'
const GATILHO_FORTE = new RegExp([DECLARA_EU, DECLARA_OUTRO, NOME_COM_ITEM, ANAFILAXIA].join('|'))
// A negação vale para a oração da mesma fala (entre pontuações ou quebras de linha, ou cortada por
// "porque/pois/mas"). A oração não declara risco quando:
//  1. antes da declaração vem um negador ("não tenho alergia", "n/nãoo/naum/num tenho alergia", "ninguém por aqui
//     tem alergia", "nem sou celíaca", "sem alergia ou intolerância à lactose", "nada de intolerância a lactose"), o
//     passado ou a cura ("já tive alergia a camarão", "ela já superou a alergia a leite") ou o público genérico ("pra
//     quem é celíaco, vocês têm opção?", "alguém aí tem alergia", "cardápio para alergia a glúten");
//  2. depois dela, na mesma oração, vem negação, passado, cura ou risada ("tenho alergia não 😊", "intolerância à lactose:
//     não", "tenho alergia nenhuma graças a Deus", "sou intolerante a gente chata kkk"); a oração seguinte da mesma
//     fala é um negador e no máximo mais uma palavra ("tenho alergia, não", "sou celíaca, não esquece"); ou uma
//     oração seguinte da fala, ou fala seguinte da cliente, diz cura, ri, desmente ou põe no passado ("ela é alérgica a
//     leite, mas já passou", "é alérgica a camarão rs", "sou celíaca" + "mentira", "quer dizer, era");
//  3. é pergunta: a declaração com verbo, quando a própria oração termina em "?" ("vocês têm algo pra quem tem alergia
//     a ovo?"); o nome com item, quando a frase inteira termina em "?". A anafilaxia indica alergia mesmo perguntada.
// Falso negativo aceito (fica âmbar, como no master): "não quero leite sou alérgica", "sou alérgica não posso comer
// camarão", "manda sem leite que sou intolerante", "ela não come ovo por alergia". A negação de uma fala não nega a
// outra: o "não" dito a "quer bebida?" não apaga "sou alérgica". Linear: um `exec` por oração e um teste por pedaço.
const NEGA = 'n+a+o+|n+|na+u+m|num|nunca|nunk|jamais|nenhum\\w*|nem|nada|nda|nd'
// "já" sozinho não é passado: "já aviso que sou alérgica a camarão" é declaração.
const PASSADO = 'era|eram|foi|fui|foram|tinha|tinham|tive|teve|tivemos|superou|superei|superamos|curou|curei|sarou'
// Revisão 15: condição ou pergunta indireta ("vou confirmar se alguma criança tem alergia") e outro sujeito
// ("vocês têm restrição de glúten, lactose?", "todo mundo tem alergia a glúten né", "bolo para pessoas com
// intolerância à lactose") também não declaram; a cura depois do termo nega ("minha alergia a camarão já passou").
const GENERICO = 'ninguem|ngm|quem|alguem|algum\\w*|se|caso|voces|voce|vcs|vc|todo\\s+mundo|pessoas?|clientes?'
// Revisão 16: cura, exame negativo e alergia descartada, antes ou depois ("o pediatra descartou a alergia a leite",
// "o exame de intolerância à lactose deu negativo"); risada curta, "mentira" e "zero" depois.
const CURA = 'passou|sumiu|acabou|saiu|melhor(?:ou|ei|amos)|descart\\w*|negativ\\w*|liberou|liberad\\w*|curad\\w*'
// Revisão 17: em outra oração da fala, só a cura dita por inteiro desfaz ("mas já passou", "a pediatra já liberou");
// "saiu" e "acabou" soltos ali são do pedido ("sou celíaca, o pedido já saiu?").
const CURA_DITA = 'ja\\s+passou|passou\\s+(?:a|da)|saiu\\s+da|curou|curad\\w*|sarou|superou|melhorou|liberou|liberad\\w*'
  + '|descart\\w*|deu\\s+negativ\\w*'
// Risada do WhatsApp: "kk", "kkkj", "rs", "haha", "ahaha", "ksksks", "sksksk", "kakaka", "huehue", "huahua",
// "ashuashu" (e o emoji, ver restricaoForte). Um quantificador por classe e alternativas que começam por letras
// diferentes: "k{2,}[kj]*" era quadrático numa fila de "k" (revisão 18).
const RISO = 'k[kj]+|rs|a?(?:ha|he|hi|hu|rs|ks|sk|ka){2,}[hks]?|(?:hue){2,}|[ashu]{6,}'
// Revisões 18 e 19: desmentido, gíria e passado, na mesma oração ou depois ("é mentira", "tô brincando", "brinks",
// "só que não", "quer dizer, era", "mas não é mais"). Falso negativo aceito: "sou celíaca, não é brincadeira" fica
// âmbar, como no master.
const DESMENTIDO = 'mentira+|brincadeir\\w*|brinks|brincando|zoando|zuando|zoeira|zuera|so\\s+que\\s+nao|era|eram'
  + '|(?:nao|n)\\s+(?:\\w+\\s+)?mais'
const RISADA = RISO + '|' + DESMENTIDO
const NEGADOR = new RegExp(`\\b(?:${NEGA}|${PASSADO}|${CURA}|${GENERICO}|sem|zero)\\b`)
const NEGA_DEPOIS = new RegExp(`\\b(?:${NEGA}|${PASSADO}|${CURA}|${RISADA}|zero)\\b`)
const SO_NEGACAO = new RegExp(`^(?:${NEGA}|${RISADA})(?: \\w+)?$`)
const DESFAZ = new RegExp(`\\b(?:${CURA_DITA}|${RISO}|${DESMENTIDO})\\b`)
// Sem verbo, o nome com item só declara no começo da oração e depois de "minha/meu" ou de dois-pontos ("Alergia:
// camarão", "minha alergia a ovo"); fora disso fala do produto ou do público ("tem algo com restrição de glúten",
// "alergia a glúten virou moda", "convidados com alergia a amendoim").
const ABERTURA = /^\s*(?:(?:e|obs|ah|oi|ola|tambem|so|minha|meu|minhas|meus)\s+){0,2}$/
const POSSE = /\b(?:minha|meu|minhas|meus)\s+$/
// Quem declara na terceira pessoa: "ela", "meu filho", "minha filha mais nova", logo antes do verbo ou no começo da
// frase ("ela não pode, é alérgica"). "Que" ou "q" corta: "minha amiga que é celíaca me indicou" fala de outra
// pessoa. Revisão 18: "nossa", "meu Deus" e "minha nossa" são interjeição ("Nossa, tem alergia pra tudo hoje em dia"),
// por isso "nosso/nossa" ficam de fora (falso negativo aceito: "nosso filho é celíaco").
const POSSESSIVO = 'meu|minha|meus|minhas'
// Revisão 19: a interjeição com letra repetida e o vocativo ("Meu Deuuus,", "Minha nossaaa,", "Meu amor,", "Minha mãe
// do céu,") também não são sujeito.
const NAO_SUJEITO = '(?:deu+s|nossa+|senhora|senhor|jesus|ceus?|amor|vida|flor|querid[ao]|lind[ao]|mae\\s+do\\s+ceu|que|q)\\b'
const SUJEITO = new RegExp(`\\b(?:ele|ela|eles|elas|(?:${POSSESSIVO})\\s+(?!${NAO_SUJEITO})\\w+(?:\\s+(?!q(?:ue)?\\b)\\w+){0,3})`
  + '\\s+(?:tambem\\s+|ja\\s+)?$')
const INICIA_SUJEITO = new RegExp(`^\\s*(?:(?:ele|ela|eles|elas)\\b|(?:${POSSESSIVO})\\s+(?!${NAO_SUJEITO})\\w)`)
const TERMO_DE_RISCO = new RegExp(`(${DECLARA_EU})|(${DECLARA_OUTRO})|(${NOME_COM_ITEM})|${ANAFILAXIA}`)
function oracaoDeclara({ parte, pergunta, frasePergunta, sujeitoNaFrase, desfeita }, seguinte) {
  const achado = TERMO_DE_RISCO.exec(parte)
  if (!achado || desfeita) return false
  const antes = parte.slice(0, achado.index)
  if (NEGADOR.test(antes) || /\b(?:pra|para|p)\s+$/.test(antes)) return false
  if (NEGA_DEPOIS.test(parte.slice(achado.index + achado[0].length))) return false
  if (SO_NEGACAO.test((seguinte.match(/\w+/g) ?? []).join(' '))) return false
  if (achado[2] && !SUJEITO.test(antes) && !(sujeitoNaFrase && antes.trim() === '')) return false
  if (achado[1] || achado[2]) return !pergunta
  if (achado[3] && !(ABERTURA.test(antes) && (achado[3].includes(':') || POSSE.test(antes)))) return false
  return !(achado[3] && frasePergunta)
}
const falasDoCliente = (conversa) => (conversa.mensagens ?? []).filter((m) => m.dir === 'in').map((m) => normalizar(m.texto))
// Ponto entre as falas: a lista de uma fala não continua na seguinte ("alérgica a camarão" + "e peixe, tem hoje?").
const textoDoCliente = (conversa) => falasDoCliente(conversa).join(' . ')
// Cada nome achado, na ordem em que foi dito.
const nomesDitos = (texto, padrao) => [...texto.matchAll(padrao)].flatMap((m) => {
  const lista = m.slice(1).find(Boolean)
  return lista === 'celiac' ? [lista] : (lista.match(NOME_SOLTO) ?? [])
})
const rotuloDoItem = (nome) => {
  const chave = Object.keys(ROTULO_DO_ITEM).find((k) => nome.startsWith(k))
  return chave ? ROTULO_DO_ITEM[chave] : nome.replace(/s$/, '')
}
export function itemDaRestricao(conversa) {
  // Todas as falas do cliente recebidas (o chamador já corta na reabertura): "alérgica a camarão" lá atrás ainda vale.
  const texto = textoDoCliente(conversa)
  const fortes = nomesDitos(texto, PADRAO_FORTE)
  const rotulos = [...new Set((fortes.length > 0 ? fortes : nomesDitos(texto, PADRAO_FRACO)).map(rotuloDoItem))]
  if (rotulos.length === 0) return null
  // Até 2 itens inteiros: a parte essencial da barra ("Sem camarão e amendoim") cabe numa linha (#3386).
  return rotulos.length <= 2 ? rotulos.join(' e ') : `${rotulos[0]}, ${rotulos[1]} e mais ${rotulos.length - 2}`
}

// Revisão da PR #3448: a cliente disse que é risco (alergia, intolerância, "restrição a X"). Pergunta de ingrediente
// ("leva queijo?", "opção vegana?", "sem cebola") e verbo sozinho ("não pode comer glúten") são restrição para o
// classificador, mas não sobem nem ficam vermelhos.
function falaDeclara(fala) {
  if (!GATILHO_FORTE.test(fala)) return false
  const oracoes = []
  for (const [frase, fim] of fala.matchAll(/[^.!?\n]+([.!?\n]*)/g)) {
    const partes = frase.slice(0, frase.length - fim.length).split(/[,;]|\b(?:porque|pois|mas)\b/)
    const frasePergunta = fim.includes('?')
    const sujeitoNaFrase = INICIA_SUJEITO.test(partes[0])
    partes.forEach((parte, i) => oracoes.push({ parte, pergunta: frasePergunta && i === partes.length - 1, frasePergunta,
      sujeitoNaFrase }))
  }
  // De trás para frente: cada oração sabe se alguma seguinte da fala desfaz a declaração, sem rever o resto (linear).
  let desfeita = false
  for (let i = oracoes.length - 1; i >= 0; i--) {
    oracoes[i].desfeita = desfeita
    desfeita ||= DESFAZ.test(oracoes[i].parte)
  }
  return oracoes.some((oracao, i) => oracaoDeclara(oracao, oracoes[i + 1]?.parte ?? ''))
}
// "é" sozinho vira "eh" antes de tirar o acento, para não se confundir com o "e" de ligação (revisão 13), e o emoji
// de risada vira "kk" (revisão 17).
const E_ACENTUADO = /(?<!\p{L})[éÉ](?!\p{L})/gu
const EMOJI_DE_RISO = /[\u{1F602}\u{1F923}\u{1F606}\u{1F639}\u{1F61D}\u{1F61C}\u{1F92A}\u{1F92D}]/gu
export function restricaoForte(conversa) {
  const falas = (conversa.mensagens ?? []).filter((m) => m.dir === 'in')
    .map((m) => normalizar((m.texto ?? '').replace(E_ACENTUADO, 'eh').replace(EMOJI_DE_RISO, ' kk ')))
  // Revisão 19: o desmentido, a risada ou a cura numa fala seguinte desfazem ("sou celíaca" + "mentira"). De trás
  // para frente, como nas orações: linear no número de falas.
  let desfeita = false
  for (let i = falas.length - 1; i >= 0; i--) {
    if (!desfeita && falaDeclara(falas[i])) return true
    desfeita ||= DESFAZ.test(falas[i])
  }
  return false
}

// Itens do cardápio citados nas últimas falas do cliente e que estão sem
// saldo. Exigir todas as palavras do nome juntas deixa passar apelido ou nome
// parcial ("a de carne", "aquela lasanha"). Uma palavra-chave de 5+ letras já
// basta, mas só quando ela é exclusiva daquele item no cardápio: "lasanha"
// sozinha não decide entre a clássica (com saldo) e a verde (sem saldo).
function itensCitados(conversa, catalogo, filtro) {
  const texto = falaRecenteDoCliente(conversa)
  if (!texto) return []
  const usoDaPalavra = new Map()
  catalogo.cardapio.forEach((item) => palavrasChave(item.nome)
    .forEach((p) => usoDaPalavra.set(p, (usoDaPalavra.get(p) ?? 0) + 1)))
  return catalogo.cardapio.filter((item) => {
    if (!filtro(item)) return false
    const palavras = palavrasChave(item.nome)
    const citadoPorInteiro = palavras.every((p) => texto.includes(p))
    const citadoPorApelido = palavras
      .some((p) => p.length >= 5 && usoDaPalavra.get(p) === 1 && texto.includes(p))
    return citadoPorInteiro || citadoPorApelido
  })
}

export const itensSemSaldoCitados = (conversa, catalogo) =>
  itensCitados(conversa, catalogo, (item) => item.estoque === 0)

// Itens que a casa vende sozinha e que a cliente citou: é o que decide se
// "quero" já é um pedido ou ainda é só vontade (#1613).
const itensOferecidosCitados = (conversa, catalogo) =>
  itensCitados(conversa, catalogo, oferecivelPeloAutomatico)

// Situações que o automático nunca resolve sozinho, além de restrição e saldo:
// comida com problema, devolução, mexer em pedido fechado, desligar avisos.
const PISTAS_PARA_DONA = [
  'estragad', 'virad', 'azed', 'passad', 'devolu', 'reembols', 'estorn', 'cozida demais', 'crua',
  'veio errad', 'pedido errad', 'desligar', 'parar de mandar', 'nao quero mais receber', 'nao me manda mais',
  'ja paguei', 'encaixa', 'encaixe', 'fora da janela', 'fora do horario',
]
// #1613: pedidos que a casa nunca decide sozinha e que a cliente faz com
// "quero", "pedido" ou sem palavra-chave nenhuma. Cada um carrega o texto que
// aparece no cartão de "Precisa de você", para a dona não abrir a conversa só
// para descobrir o que era. Regex com \b: "pra ja" não pode casar "pra janta".
// A primeira que casar vale; ameaça e "falar com gente" vêm antes do resto.
const PEDIDOS_PARA_A_DONA = [
  {
    chave: 'ameaca',
    texto: 'Ameaça reclamar fora (Procon, advogado ou rede social), responda você',
    padrao: /\b(procon|reclame aqui|advogad\w*|processar|denunciar|vou expor)\b/,
  },
  {
    chave: 'quer-gente',
    texto: 'Quer falar com você, não com o Assistente',
    padrao: /\bfalar com (alguem|uma pessoa|a pessoa|um atendente|o atendente|a atendente|um humano|o responsavel|a responsavel|o gerente|a gerente|o dono|a dona|a thati\w*)\b|\b(o responsavel|o gerente|a gerente|pessoa de verdade)\b/,
  },
  {
    chave: 'cancelar-ou-mudar',
    texto: 'Quer cancelar ou mudar o pedido',
    padrao: /\b(cancel\w+|desisti\w*|(mudar|muda|trocar|troca|alterar|altera) (o|a) (pedido|endereco|horario|janela|dia))\b/,
  },
  {
    chave: 'preco',
    texto: 'Pede desconto ou reclama do valor',
    padrao: /\b(desconto|abatimento|mais barato|frete gratis|de graca)\b|\bfrete\b[^.?!]{0,40}\b(caro|absurdo|abusivo|roubo|roubando)\b|\b(caro|absurdo|abusivo|roubo|roubando)\b[^.?!]{0,40}\bfrete\b/,
  },
  {
    chave: 'ligacao',
    texto: 'Pede para falar por telefone',
    padrao: /\b(me liga|te ligar|posso ligar|pode ligar|ligar pra|ligar para|ligacao|telefonar|falar por telefone|falar no telefone)\b/,
  },
  {
    chave: 'retirada',
    texto: 'Quer retirar o pedido na loja',
    padrao: /\b(retirar|retirada|buscar ai|buscar na loja|pegar ai|pegar na loja|passo ai)\b/,
  },
  {
    chave: 'urgencia',
    texto: 'Pede pressa, veja se dá para adiantar',
    padrao: /\b(urgente|urgencia|pra ja|para ja|o mais rapido possivel|o quanto antes)\b/,
  },
]
// Só vale com pedido em andamento: "adiciona parmesão" de quem ainda monta o
// pedido é conversa normal; com pedido já criado, mexe em estoque e esteira.
const MEXER_NO_PEDIDO = {
  chave: 'mexer-no-pedido',
  texto: 'Quer acrescentar ou mexer no pedido que já está andando',
  padrao: /\b(acrescent\w+|adicion\w+|incluir|inclui|no mesmo pedido|mais (um|uma))\b/,
}

// O pedido da cliente que só a dona resolve, ou null. `texto: null` é a pista
// antiga (lista acima), que fica com o motivo padrão da passagem.
export function pedidoParaDona(conversa) {
  const texto = falaRecenteDoCliente(conversa, 2)
  const achado = PEDIDOS_PARA_A_DONA.find((p) => p.padrao.test(texto))
  if (achado) return { chave: achado.chave, texto: achado.texto }
  const pedidoAndando = conversa.pedido && !pedidoEncerrado(conversa.pedido)
  if (pedidoAndando && MEXER_NO_PEDIDO.padrao.test(texto)) {
    return { chave: MEXER_NO_PEDIDO.chave, texto: MEXER_NO_PEDIDO.texto }
  }
  if (PISTAS_PARA_DONA.some((p) => texto.includes(p))) return { chave: 'fora-do-roteiro', texto: null }
  return null
}
const pedeADona = (conversa) => pedidoParaDona(conversa) !== null

// Vagas da janela pela ocupação MEDIDA, que chega de fora (dominio/entrega.js
// conta dos pedidos reais). O `ocupadas` do catálogo é número fixo que não
// conversa com as conversas, e era ele que fazia o rascunho oferecer janela que
// o painel mostrava cheia.
//
// Janela que a ficha não deixa escolher vale zero aqui, seja por lotação, seja
// por ter passado do corte: o agente e o seletor de janela precisam dar a mesma
// resposta. Sem medida nenhuma a casa não promete vaga.
const vagasDaJanela = (ocupacoes, janela) => {
  const ocupacao = ocupacoes.find((o) => o.id === janela.id)
  if (!ocupacao || !janelaDisponivel(ocupacao)) return 0
  return ocupacao.vagas
}

// Monta o prompt que vai para o modelo. Fica visível na tela de propósito,
// para a dona enxergar o que a casa manda para fora.
export function montarPrompt(conversa, catalogo, ocupacoes = []) {
  const ultimas = conversa.mensagens.slice(-6)
    .map((m) => (m.dir === 'in' ? 'Cliente: ' : 'Casa: ') + m.texto)
    .join('\n')
  const disponiveis = catalogo.cardapio
    .filter(oferecivelPeloAutomatico)
    .map((i) => `${i.nome} (${i.porcao}, ${moeda(i.preco)})`)
    .join('; ')
  const esgotados = catalogo.cardapio.filter((i) => i.estoque === 0 && !estaRemovido(i) && !i.emValidacao).map((i) => i.nome).join('; ') || 'nenhum'
  // Rodada 13 (issue #42, UC-03 E1): "oferece só janela com vaga" começa por
  // nem CITAR a pausada ou fora do dia. `ocupacoes` já chega filtrada por
  // `ocupacaoDeHoje`, então a janela ausente dali nunca teve pedido nenhum
  // hoje: sem membro em `ocupacoes`, não entra no texto para o modelo.
  const janelas = catalogo.janelas
    .filter((j) => ocupacoes.some((o) => o.id === j.id))
    .map((j) => `${j.faixa} (${vagasDaJanela(ocupacoes, j)} vagas)`)
    .join('; ')
  const tags = conversa.cliente.tags.length ? ' · ' + conversa.cliente.tags.join(', ') : ''
  const pedido = conversa.pedido
    ? `Pedido em andamento: ${conversa.pedido.numero}, situação ${conversa.pedido.estado}`
    : 'Sem pedido em andamento'
  return [
    'Você atende pela Casa da Baba, massa artesanal com entrega agendada em São Paulo.',
    'Tom caloroso e direto, de gente da casa. Nunca invente item, preço, janela ou prazo fora do que está aqui.',
    'Entrega só nas janelas com vaga. Nunca prometa antes da janela.',
    '',
    'Cardápio disponível: ' + disponiveis,
    'Esgotado hoje: ' + esgotados,
    'Janelas de entrega de hoje: ' + janelas,
    'Cliente: ' + conversa.nome + tags,
    pedido,
    '',
    'Conversa:',
    ultimas,
    '',
    'Decida a acao por esta lista, na ordem. Se qualquer item valer, acao é "passar_para_dona":',
    '1. O cliente falou de restrição alimentar, alergia, intolerância ou perguntou ingrediente: não afirme nada sobre composição, diga que a Thatiane confirma.',
    '2. O cliente pediu item da lista "Esgotado hoje": não venda, não ofereça troca, diga que vai conferir no congelador.',
    '3. Comida com problema, pedido errado, devolução ou reembolso: acolha e não prometa nada.',
    '4. Mudar pedido já pago, encaixe fora das janelas com vaga, ou pedido para desligar avisos.',
    '5. Cancelar ou mudar pedido, pedir dinheiro de volta, desconto ou frete grátis, falar com gerente ou com a dona, ligar, retirar na loja, ameaçar reclamar fora (Procon, advogado): acolha em uma frase e não prometa nada.',
    'Nada disso valeu: acao é "propor", e você responde direto, com janela e preço reais quando couber.',
    '',
    'Responda SOMENTE com um JSON de uma linha, sem texto em volta:',
    '{"acao": "propor" ou "passar_para_dona", "texto": "sua resposta ao cliente em uma ou duas frases"}',
  ].join('\n')
}

// A intenção sai das MESMAS três últimas falas que o resto do arquivo lê. Com
// uma fala só, "Claro, sem pressa" apagava a restrição alimentar dita na linha
// anterior e o automático respondia sozinho o que nunca pode responder.
export function classificarIntencao(conversa) {
  const ultima = ultimaDoCliente(conversa)
  if (!ultima) return { intencao: INTENCOES.OUTRO, trecho: null, reclamacaoDeProduto: false }
  const texto = falaRecenteDoCliente(conversa)
  // Reclamação de produto entregue vem antes de tudo, inclusive de
  // composição (RN-38): ver PISTAS_RECLAMACAO_DE_PRODUTO acima.
  if (pareceReclamacaoDeProduto(texto)) {
    const origem = mensagemComPista(conversa, pareceReclamacaoDeProduto) ?? ultima
    return { intencao: INTENCOES.ELOGIO_OU_QUEIXA, trecho: origem.texto, reclamacaoDeProduto: true }
  }
  // Composição vem antes das outras pistas, de propósito: "me manda sem
  // cebola" também bate a pista genérica de "fechar pedido", mas restrição
  // não pode perder para um casamento de palavra menos específico. Só a
  // pista de RESTRICAO propriamente dita ou uma frase marcada como segura
  // furam esta checagem primeiro.
  // #3436 (revisões 5 a 8 da PR #3448): o risco que nenhuma pista pega ("choque anafilático", "restrição a soja")
  // também é restrição; verbo nenhum decide sozinho.
  if (pareceComposicao(texto) || GATILHO_SEM_PISTA.test(texto)) return { intencao: INTENCOES.RESTRICAO, trecho: ultima.texto, reclamacaoDeProduto: false }
  const achada = PISTAS.find(([, pistas]) => pistas.some((p) => texto.includes(normalizar(p))))
  // #1613: restrição (por pista) antes do pedido especial: "sou celíaca, posso
  // retirar aí?" tem dois assuntos, e o que fere a cliente é o alimento.
  if (achada?.[0] === INTENCOES.RESTRICAO) {
    return { intencao: INTENCOES.RESTRICAO, trecho: ultima.texto, reclamacaoDeProduto: false }
  }
  const pedido = pedidoParaDona(conversa)
  if (pedido) {
    return {
      intencao: INTENCOES.PEDIDO_ESPECIAL, trecho: ultima.texto, reclamacaoDeProduto: false, pedidoParaDona: pedido,
    }
  }
  return { intencao: achada ? achada[0] : INTENCOES.OUTRO, trecho: ultima.texto, reclamacaoDeProduto: false }
}

// #1606: o que as falas do cliente pedem da dona, sem precisar de catálogo. O
// Balcão (dominio/automatico.js) passa só as mensagens ainda sem resposta e usa
// isto para subir a conversa mesmo quando a passagem não foi gravada. Saldo e
// área ficam de fora de propósito: dependem do catálogo e já viram passagem.
const PISTAS_DE_PAGAMENTO_FEITO = ['paguei', 'comprovante', 'mandei o pix', 'fiz o pix', 'transferi']
const INTENCOES_SOBRE_O_PEDIDO = [INTENCOES.ACOMPANHAR.chave, INTENCOES.PERGUNTA_ENTREGA.chave]

export function sinalDoCliente(conversa) {
  const leitura = classificarIntencao(conversa)
  const { intencao, reclamacaoDeProduto } = leitura
  const texto = falaRecenteDoCliente(conversa)
  // `classificarIntencao` já olhou: só vem preenchido quando nem reclamação
  // nem restrição ganharam, que é a mesma precedência daqui.
  const pedido = leitura.pedidoParaDona ?? null
  let paraDona = null
  if (reclamacaoDeProduto) paraDona = 'devolucao'
  else if (intencao.chave === INTENCOES.RESTRICAO.chave) paraDona = 'restricao'
  else if (pedido) paraDona = 'pede-a-dona'
  return {
    paraDona,
    // Texto do cartão quando o pedido tem nome próprio (cancelar, desconto,
    // ameaça...). Null cai no motivo padrão de "Precisa de você".
    textoParaDona: paraDona === 'pede-a-dona' ? pedido.texto : null,
    alegaPagamento: PISTAS_DE_PAGAMENTO_FEITO.some((p) => texto.includes(p)),
    perguntaDoPedido: INTENCOES_SOBRE_O_PEDIDO.includes(intencao.chave),
  }
}

// A ação que o modo simulado recomenda. Segue as mesmas travas do prompt.
// RN-38: reclamação de produto entregue nunca é respondida sozinha, mesmo
// quando a fala de fechamento do cliente escapa da lista de `pedeADona`
// (ex.: "devolver" não é "devolu"). `reclamacaoDeProduto` já veio decidido
// de `classificarIntencao`, uma pista só, não duas listas divergindo.
export function acaoSugerida({ intencao, reclamacaoDeProduto }, conversa, catalogo) {
  if (intencao.chave === INTENCOES.RESTRICAO.chave) return ACOES.PASSAR_PARA_DONA
  if (reclamacaoDeProduto) return ACOES.PASSAR_PARA_DONA
  if (itensSemSaldoCitados(conversa, catalogo).length > 0) return ACOES.PASSAR_PARA_DONA
  if (pedeADona(conversa)) return ACOES.PASSAR_PARA_DONA
  // RN-11: só escala quando o lead já foi avisado que está fora e insistiu.
  if (precisaEscalarPorArea(conversa, catalogo.prefixosCepAtendidos)) return ACOES.PASSAR_PARA_DONA
  return ACOES.PROPOR
}

// Lê a resposta crua do modelo. Aceita JSON limpo, JSON dentro de cerca de
// código e, no pior caso, texto solto, que vira proposta sem estrutura.
export function interpretarResposta(bruto) {
  const limpo = String(bruto ?? '').replace(/```(?:json)?/gi, '').trim()
  const inicio = limpo.indexOf('{')
  const fim = limpo.lastIndexOf('}')
  if (inicio >= 0 && fim > inicio) {
    try {
      const objeto = JSON.parse(limpo.slice(inicio, fim + 1))
      const texto = typeof objeto.texto === 'string' ? objeto.texto.trim() : ''
      if (texto) {
        const acao = objeto.acao === ACOES.PASSAR_PARA_DONA ? ACOES.PASSAR_PARA_DONA : ACOES.PROPOR
        return { texto, acao, estruturada: true }
      }
    } catch {
      // não era JSON: cai no texto cru
    }
  }
  return { texto: limpo, acao: ACOES.PROPOR, estruturada: false }
}

// Rascunho determinístico. Faz o papel da resposta do modelo no modo simulado
// e tem a mesma forma do que a API devolve.
export function rascunhoSugerido({ intencao, reclamacaoDeProduto = false }, conversa, catalogo, ocupacoes = [], agora = Date.now()) {
  const nome = conversa.nome.split(' ')[0]
  const disponivel = catalogo.cardapio.find(oferecivelPeloAutomatico)
  const janelaLivre = catalogo.janelas.find((j) => vagasDaJanela(ocupacoes, j) > 0)
  const semSaldo = itensSemSaldoCitados(conversa, catalogo)
  // O item pode ter sido dito pela casa e a cliente só confirmar ("pode ser"),
  // então a leitura de "já é um pedido?" olha as duas pontas das últimas falas.
  // Só fala de gente: nota interna e aviso do sistema não "oferecem" item.
  const recentes = conversa.mensagens.filter((m) => m.dir === 'in' || m.dir === 'out')
    .slice(-4).map((m) => ({ ...m, dir: 'in' }))
  const itemEmMaos = itensOferecidosCitados({ ...conversa, mensagens: recentes }, catalogo)
  const textoDaCliente = falaRecenteDoCliente(conversa, 2)

  // RN-10 vem antes de tudo: nunca promete entrega antes de saber o CEP, e o
  // aviso de fora da área não pode perder para outra pista da mensagem.
  if (precisaEscalarPorArea(conversa, catalogo.prefixosCepAtendidos)) {
    return `Peraí, ${nome}. Vou ver com a Thatiane se dá uma exceção para a sua região.`
  }
  if (foraDaArea(situacaoDoCep(ultimaDoCliente(conversa)?.texto, catalogo.prefixosCepAtendidos))) {
    return respostaDeAreaFora(nome)
  }

  if (semSaldo.length > 0) {
    return `Oi ${nome}! ${semSaldo[0].nome} eu preciso conferir no congelador antes de fechar. Já te respondo.`
  }

  // #1613: reembolso, reclamação e pedido especial recebem acolhimento, nunca o
  // texto de venda ("Fechado! Confirma o endereço") que a palavra "quero" ou
  // "pedido" fazia sair. Nada aqui promete devolução, prazo ou desconto.
  if (reclamacaoDeProduto) {
    return `Sinto muito, ${nome}. Vou olhar isso agora e já te respondo.`
  }
  if (intencao.chave === INTENCOES.PEDIDO_ESPECIAL.chave) {
    return `Entendi, ${nome}. Vou ver isso agora com a Thatiane e já te respondo.`
  }
  // "Paguei" nunca confirma o pagamento: quem confirma é a conciliação.
  if (intencao.chave !== INTENCOES.RESTRICAO.chave
    && PISTAS_DE_PAGAMENTO_FEITO.some((p) => textoDaCliente.includes(p))) {
    return `Obrigada, ${nome}! Vou conferir aqui e te confirmo em instantes.`
  }

  switch (intencao.chave) {
    case INTENCOES.PEDIR_CARDAPIO.chave: {
      const perguntouPreco = /quanto|preco|valor|custa/.test(textoDaCliente)
      if (perguntouPreco && itemEmMaos.length > 0) {
        const item = itemEmMaos[0]
        return `${item.nome} (${item.porcao}) sai por ${moeda(item.preco)}. Quer que eu mande o cardápio para fechar?`
      }
      return `Oi ${nome}! Hoje tem ${disponivel?.nome ?? 'massa fresca'} e mais opções no cardápio. `
        + 'Te mando o link agora, é só escolher e jogar no carrinho.'
    }
    case INTENCOES.PAGAMENTO.chave:
      // "Quero 2 lasanhas clássicas e pago no pix" é pedido com a forma de
      // pagamento no meio: segue o fechamento, não vira aula de pagamento.
      if (!conversa.pedido && itensOferecidosCitados(conversa, catalogo).length > 0) {
        return `Fechado, ${nome}! Confirma o endereço e eu já gero o pedido com o link de pagamento.`
      }
      if (conversa.pedido?.cobranca) {
        return `Oi ${nome}! O pagamento do pedido ${conversa.pedido.numero} é pelo link que mandei aqui na conversa.`
      }
      return `Oi ${nome}! O pagamento é pelo link que eu mando quando o pedido fecha, em Pix ou cartão.`
    case INTENCOES.FECHAR_PEDIDO.chave:
      // "Quero um jantar" ainda não é pedido: sem item na mão nem pedido
      // criado, quem fecha é o cardápio, não o "Fechado".
      if (!conversa.pedido && itemEmMaos.length === 0) {
        return `Oi ${nome}! Hoje tem ${disponivel?.nome ?? 'massa fresca'} e mais opções. `
          + 'Te mando o cardápio agora, é só escolher e jogar no carrinho.'
      }
      return `Fechado, ${nome}! Confirma o endereço e eu já gero o pedido com o link de pagamento.`
    case INTENCOES.PERGUNTA_ENTREGA.chave:
      return `Oi ${nome}! Me passa rua, número e CEP que eu confirmo a área na hora. `
        + `Hoje ainda tenho a janela das ${janelaLivre?.faixa ?? 'próximas horas'}.`
    case INTENCOES.RESTRICAO.chave:
      return `Oi ${nome}, obrigada por avisar. Isso eu confiro na cozinha antes de responder, para não errar.`
    case INTENCOES.ACOMPANHAR.chave: {
      // RN-06 e RN-22 (US-028): "quanto tempo falta" nunca promete menos que
      // o respiro. Sem janela escolhida ainda não há prazo para dar.
      const janelaDoPedido = conversa.pedido?.janela
        ? janelaPorId(catalogo.janelas, conversa.pedido.janela)
        : null
      if (!janelaDoPedido) {
        return `Oi ${nome}! Seu pedido está na fila, te aviso aqui assim que entrar no preparo.`
      }
      return `Oi ${nome}! Seu pedido está em preparo, chega entre ${faixaDepoisDeEntre(faixaParaCliente(janelaDoPedido.faixa, agora))}.`
    }
    case INTENCOES.ELOGIO_OU_QUEIXA.chave:
      return `Que bom ter seu retorno, ${nome}. Me conta o que dá para melhorar que eu anoto na sua ficha.`
    default:
      return `Oi ${nome}! Posso te mandar o cardápio para você escolher, ou me conta o que precisa.`
  }
}

export const confiancaDe = ({ intencao }) =>
  (intencao.chave === INTENCOES.OUTRO.chave ? 0.42 : 0.88)

// #1445 (homologação 07/10: "está sendo muito prolixo"): régua da resposta ao cliente no
// WhatsApp, a mesma dos prompts. Até 3 frases curtas, até 320 caracteres e sem fecho de
// cortesia genérico. `ferramentas/avaliar-agente.mjs` conta quem passa da régua.
export const LIMITE_FRASES = 3
export const LIMITE_CARACTERES = 320
const FLOREIOS = ['fico a disposicao', 'estamos a disposicao', 'qualquer duvida', 'nao hesite', 'sera um prazer', 'conte comigo']

const semAcento = (texto) => texto.toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '')

export function objetividade(texto) {
  const limpo = String(texto ?? '').trim()
  // Link não é frase: o ponto do domínio não conta.
  const semLinks = limpo.replace(/https?:\/\/\S+/g, 'link')
  const frases = semLinks.split(/[.!?…]+(?:\s+|$)/).filter((f) => f.trim()).length
  const normalizado = semAcento(limpo)
  const floreios = FLOREIOS.filter((f) => normalizado.includes(f))
  const caracteres = limpo.length
  return {
    frases, caracteres, floreios,
    prolixo: frases > LIMITE_FRASES || caracteres > LIMITE_CARACTERES || floreios.length > 0,
  }
}
