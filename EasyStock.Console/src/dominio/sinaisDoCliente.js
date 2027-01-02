// Leitura das falas do cliente para a triagem humana: intenção, restrição alimentar e o que só a equipe resolve.
// Puro, sem rede.

import { soFalaDoDiaADia } from './falaDoDiaADia.js'
import { pedidoEncerrado } from './pedido.js'
import { disseNao, falaDeRestricao, ingredientesRecusados, perguntaDeAlergia, porExtenso, queixaDoPedido, respostaCorrigida, respostaDepoisDaAlergia, respostaDeRestricao, VAI_VER } from './falaDeRestricao.js'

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

export const normalizar = (texto) => texto.toLowerCase().normalize('NFD').replace(/[̀-ͯ]/g, '')

// Decisão do dono, 22/09/2026: composição ou restrição vai sempre para a dona.
// Lista de palavra por ingrediente não fecha (sempre falta uma),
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
  'graca', 'vergonha', 'nocao', 'essa', 'esse', 'nenhuma', 'nenhum', 'mais', 'troco', 'querer', 'estresse', 'stress', 'correria', 'compromisso',
  'internet', 'sinal',
])
// "Fica sem graça sem vocês" não é recusa.
const PADRAO_SEM_ALGO = /(?<!\bsem\s+graca\s+)\bsem\s+(\w+)/g
// #1613: "meu neto não pode comer ovo", "ela não come carne": restrição dita
// pelo verbo, sem alergia nem "sem X". Texto já vem normalizado (sem acento).
const PADRAO_NAO_PODE_COMER = /\bnao\s+(pode|posso|podem|podemos|consigo|consegue)\s+(comer|beber|tomar|ingerir|consumir)\b|\bnao\s+(come|como|comem|consome|consumo|tolera|tolero)\b/
const pareceComposicao = (texto) => {
  if (PADRAO_COMPOSICAO.test(texto)) return true
  if (PADRAO_NAO_PODE_COMER.test(texto)) return true
  // #4219: cada "sem" da fala, não só o primeiro ("sem pressa, mas sem xuxu").
  return [...porExtenso(texto).matchAll(PADRAO_SEM_ALGO)].some(([, palavra]) => !PALAVRAS_SEM_SEM_RESTRICAO.has(palavra))
}

// RN-38: reclamação de pedido entregue nunca é restrição alimentar, mesmo
// quando a frase de fechamento do cliente cai no padrão de composição ("sem
// drama", "sem mais essa" batem o mesmo "sem X" de "sem cebola"). Checada
// antes de `pareceComposicao`, de propósito: "chegou virada", "estava
// estragada" e "pode devolver o valor" (fala da entrevista, áudio 07) valem
// mais que um "sem" solto no fim da frase.
const PISTAS = [
  // Radical, não palavra fechada: "vegana" não é "vegano", e a cliente escreve
  // como fala. Restrição que escapa por causa de uma letra é restrição que o
  // atendimento responde sem ver, que é justamente o que não pode acontecer.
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
const pareceReclamacaoDeProduto = (texto) => PISTAS_RECLAMACAO_DE_PRODUTO.some((p) => texto.includes(p))
  || /\bchegou (as )?\d{1,2}h/.test(texto)

const ultimaDoCliente = (conversa) => [...conversa.mensagens].reverse().find((m) => m.dir === 'in')

// Entre as últimas falas do cliente, acha a que de fato carrega a pista de
// reclamação. Nem sempre é a mais recente: "chegou virada" pode vir duas
// mensagens antes de um "sem drama" de fechamento. A ocorrência (dominio/
// ocorrencia.js) precisa do relato de verdade no histórico, não da última
// frase de qualquer jeito.
const mensagemComPista = (conversa, teste, quantas = 3) => [...conversa.mensagens]
  .filter((m) => m.dir === 'in').slice(-quantas).find((m) => teste(normalizar(m.texto))) ?? null

const ultimasDoCliente = (conversa, quantas = 3) => conversa.mensagens.filter((m) => m.dir === 'in').slice(-quantas)
// As últimas falas do cliente, juntas: o item pedido pode estar duas mensagens atrás.
const falaRecenteDoCliente = (conversa, quantas) => ultimasDoCliente(conversa, quantas).map((m) => normalizar(m.texto)).join(' ')

// #4219: o que cada fala responde à loja sobre alergia ou ingrediente ("Alguém tem alergia?" + "oi" + "minha filha, camarão"). A pergunta
// vale até a loja escrever de novo (o "ok" não encerra a que ela ainda não respondeu); `antes` é o que a cliente já respondeu a ela.
const SO_CUMPRIMENTO = /^\W*(?:(?:oi+|ola|opa|bom dia|boa tarde|boa noite|h+u*m+|entao)\W*)*$/
export function respostasALoja(mensagens) {
  const respostas = new Map()
  // Uma pergunta por conversa: a do WhatsApp segue de pé enquanto a cliente escreve também pelo site.
  const perguntas = new Map()
  const ditas = new Map()
  for (const mensagem of mensagens) {
    if (!mensagem.texto || (mensagem.dir !== 'in' && mensagem.dir !== 'out')) continue
    const { conversaId, dir } = mensagem
    if (dir === 'out') {
      const aberta = perguntas.get(conversaId)
      if (aberta && (!aberta.respondida || (!aberta.antes && !mensagem.texto.includes('?')))) aberta.loja.push(mensagem)
      else perguntas.set(conversaId, { loja: [mensagem], antes: null, respondida: false, dita: ditas.get(conversaId) ?? '', negada: mensagem.texto.includes('?') ? null : aberta?.negada })
      continue
    }
    const pergunta = perguntas.get(conversaId)
    const fala = normalizar(mensagem.texto)
    ditas.set(conversaId, fala)
    if (!pergunta) continue
    pergunta.respondida = true
    const escrita = (daLoja) => daLoja.map((m) => normalizar(m.texto)).join('\n')
    const loja = escrita(pergunta.loja)
    const daPergunta = respostaDeRestricao(loja, fala, pergunta.antes) ?? (pergunta.dita && !pergunta.antes ? respostaDepoisDaAlergia(loja, fala, pergunta.dita) : null)
    // "Alguém tem alergia?" + "não" + "ok!" + "lembrei, minha sogra tem, a camarão".
    const corrigida = daPergunta || !pergunta.negada ? null : respostaCorrigida(escrita(pergunta.negada), fala)
    const resposta = daPergunta ?? corrigida
    // "Sim, camarão" e "uma pessoa" valem como a frase inteira para a pergunta seguinte ("mais alguém?", "a quê?").
    if (resposta?.vale === 'pessoa' || (resposta && perguntaDeAlergia(loja))) ditas.set(conversaId, ['tenho alergia', ...resposta.nomes].join(' a '))
    if (resposta) respostas.set(mensagem, { ...resposta, loja: corrigida ? pergunta.negada : pergunta.loja })
    if (resposta) pergunta.antes = 'sim'
    else if (!SO_CUMPRIMENTO.test(fala) && !VAI_VER.test(fala)) pergunta.antes = disseNao(fala) ? 'nao' : pergunta.antes ?? 'outra'
    if (pergunta.antes === 'nao') pergunta.negada = pergunta.loja
  }
  return respostas
}

// #3381: o que evitar, dito pela cliente, para o aviso dizer "Sem lactose" em vez de só "Restrição alimentar". Sem item, null.
const ROTULO_DO_ITEM = {
  gluten: 'glúten', celiac: 'glúten', laticinio: 'laticínio', crustace: 'crustáceo', camaro: 'camarão', camara: 'camarão',
  castanha: 'castanha', noz: 'nozes', noze: 'nozes', frutos: 'frutos do mar', ovo: 'ovo', peixe: 'peixe', aplv: 'leite',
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
export const LISTA = `(${ARTIGO}${NOME}(?:${SEPARADOR}${ARTIGO}${NOME})*)`
// O item pode vir na fala seguinte ao gatilho ("sou alérgica a" + "camarão"); a lista, não (revisão da PR #3448).
const LISTA_DEPOIS = '(?:\\.\\s+)?' + LISTA
const PODE = '\\bnao\\s+(?:pode|posso|podem|podemos|consigo|consegue)\\s+'
const VERBO = '(?:comer|beber|tomar|ingerir|consumir|ter|nada\\s+com|com)\\s+'
const COME = '\\bnao\\s+(?:come|como|comem|consome|consumo|tolera|tolero)\\s+'
const PAREI = '\\b(?:parei\\s+(?:com|de\\s+comer|de\\s+tomar)|cortei)\\s+'
const PADRAO_FORTE = new RegExp('\\b(?:alergi\\w*|alergic\\w*|intoleran\\w*)\\s+(?:a|ao|aos|as|de)?\\s*' + LISTA_DEPOIS
  + '|' + PODE + VERBO + LISTA_DEPOIS + '|' + PODE + LISTA + '|' + COME + LISTA + '|' + PAREI + LISTA
  + '|\\b(celiac|aplv)\\w*', 'g')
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
export const RISO = 'k[kj]+|rs|a?(?:ha|he|hi|hu|rs|ks|sk|ka){2,}[hks]?|(?:hue){2,}|[ashu]{6,}'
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
  return /^(?:celiac|aplv)$/.test(lista) ? [lista] : (lista.match(NOME_SOLTO) ?? [])
})
const rotuloDoItem = (nome) => {
  const chave = Object.keys(ROTULO_DO_ITEM).find((k) => nome.startsWith(k))
  return chave ? ROTULO_DO_ITEM[chave] : nome.replace(/s$/, '')
}
export const rotulosDaLista = (lista) => (lista.match(NOME_SOLTO) ?? []).map(rotuloDoItem)
// #4219: o nome que não vem depois de "alergia" nem de "sem": na resposta à loja, ou na pergunta dela quando a resposta é só "sim", e na
// recusa ("camarão me faz mal"). Com um ingrediente fora da lista na frase, nenhum: "Sem camarão" esconderia o queijo.
function nomesSoltos({ mensagens = [] }) {
  const respostas = respostasALoja(mensagens)
  return mensagens.filter((m) => m.dir === 'in').flatMap((m) => {
    const nomes = respostas.get(m)?.nomes ?? ingredientesRecusados(normalizar(m.texto))
    return nomes.every((nome) => nome.match(NOME_SOLTO)) ? nomes : []
  })
}
function itensDaRestricao(conversa) {
  // Todas as falas do cliente recebidas (o chamador já corta na reabertura): "alérgica a camarão" lá atrás ainda vale.
  const texto = porExtenso(textoDoCliente(conversa))
  const ditos = [PADRAO_FORTE, PADRAO_FRACO].map((padrao) => nomesDitos(texto, padrao)).find((nomes) => nomes.length > 0)
  return [...new Set((ditos ?? nomesSoltos(conversa)).map(rotuloDoItem))]
}
// Até 2 itens inteiros: a parte essencial da barra ("Sem camarão e amendoim") cabe numa linha (#3386).
const nomeDosItens = (rotulos) => (rotulos.length <= 2 ? rotulos.join(' e ')
  : `${rotulos[0]}, ${rotulos[1]} e mais ${rotulos.length - 2}`)
export const itemDaRestricao = (conversa) => nomeDosItens(itensDaRestricao(conversa)) || null
// Todos, sem resumir: "camarão, leite e ovo" (a faixa da conversa tem lugar).
export const listaDeItens = (rotulos) => [rotulos.slice(0, -1).join(', '), rotulos.at(-1)].filter(Boolean).join(' e ')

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

// Situações que pedem a dona, além de restrição e saldo:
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
    texto: 'Quer falar com uma pessoa, responda você',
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

// Vagas da janela pela ocupação MEDIDA, que chega de fora (dominio/entrega.js
// conta dos pedidos reais). O `ocupadas` do catálogo é número fixo que não
// conversa com as conversas, e era ele que fazia o rascunho oferecer janela que
// o painel mostrava cheia.
//
// Janela que a ficha não deixa escolher vale zero aqui, seja por lotação, seja
// por ter passado do corte: o seletor de janela precisa dar a mesma
// resposta. Sem medida nenhuma a casa não promete vaga.

// #4161: a conversa inteira, da cliente, da loja e dos avisos do sistema, é só cumprimento e cobrança ("Ainda sem resposta?"). Foto, áudio, botão
// e assunto de e-mail ninguém leu aqui, e mensagem antiga que a tela não carregou também não: com eles, ou com a conversa comprida, o aviso fica.
const soFalasDoDiaADia = (conversa, todas) => todas.length <= 20 && !(conversa.temAnteriores && !conversa.anterioresEsgotadas)
  && todas.every((m) => !m.tipoConteudo && !m.midia && !m.assunto && soFalaDoDiaADia(porExtenso(normalizar(m.texto ?? ''))))

// `todas` são as mensagens da conversa, quando `conversa` traz só um pedaço delas (as ainda sem resposta).
export function classificarIntencao(conversa, todas = conversa.mensagens) {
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
  // #4219: fala a fala, o que ela recusa ("camarão me faz mal") e o que confirma à loja ("Quer sem cebola?" + "sim").
  const evita = () => {
    const ultimas = ultimasDoCliente(conversa)
    // A pergunta da loja está logo antes: ler a conversa toda pesaria na fila.
    const respostas = respostasALoja(todas.slice(Math.max(0, todas.indexOf(ultimas[0]) - 10)))
    return ultimas.some((m) => respostas.has(m) || falaDeRestricao(normalizar(m.texto)))
  }
  if ((pareceComposicao(texto) || GATILHO_SEM_PISTA.test(texto) || evita()) && !soFalasDoDiaADia(conversa, todas)) {
    return { intencao: INTENCOES.RESTRICAO, trecho: ultima.texto, reclamacaoDeProduto: false }
  }
  const achada = PISTAS.find(([, pistas]) => pistas.some((p) => texto.includes(normalizar(p))))
  // #1613: restrição (por pista) antes do pedido especial: "sou celíaca, posso
  // retirar aí?" tem dois assuntos, e o que fere a cliente é o alimento.
  if (achada?.[0] === INTENCOES.RESTRICAO) {
    return { intencao: INTENCOES.RESTRICAO, trecho: ultima.texto, reclamacaoDeProduto: false }
  }
  // #4219: "passei mal com a torta que pedi" é reclamação, lida fala a fala e só quando ela não disse nada do que não pode comer.
  const queixa = mensagemComPista(conversa, queixaDoPedido)
  if (queixa) return { intencao: INTENCOES.ELOGIO_OU_QUEIXA, trecho: queixa.texto, reclamacaoDeProduto: true }
  const pedido = pedidoParaDona(conversa)
  if (pedido) {
    return {
      intencao: INTENCOES.PEDIDO_ESPECIAL, trecho: ultima.texto, reclamacaoDeProduto: false, pedidoParaDona: pedido,
    }
  }
  return { intencao: achada ? achada[0] : INTENCOES.OUTRO, trecho: ultima.texto, reclamacaoDeProduto: false }
}

// #1606: o que as falas do cliente pedem da dona, sem precisar de catálogo. O
// Balcão (dominio/atencao.js) passa só as mensagens ainda sem resposta e usa
// isto para subir a conversa mesmo quando a passagem não foi gravada. Saldo e
// área ficam de fora de propósito: dependem do catálogo e já viram passagem.
const PISTAS_DE_PAGAMENTO_FEITO = ['paguei', 'comprovante', 'mandei o pix', 'fiz o pix', 'transferi']
const INTENCOES_SOBRE_O_PEDIDO = [INTENCOES.ACOMPANHAR.chave, INTENCOES.PERGUNTA_ENTREGA.chave]

// `semRestricao`: o que ela pede além da restrição, que vem antes do pedido para a dona.
export function sinalDoCliente(conversa, todas = conversa.mensagens, semRestricao = false) {
  const leitura = classificarIntencao(conversa, todas)
  const { intencao, reclamacaoDeProduto } = leitura
  const texto = falaRecenteDoCliente(conversa)
  // `classificarIntencao` já olhou: só vem preenchido quando nem reclamação
  // nem restrição ganharam, que é a mesma precedência daqui.
  const restricao = intencao.chave === INTENCOES.RESTRICAO.chave
  const pedido = leitura.pedidoParaDona ?? (restricao && semRestricao ? pedidoParaDona(conversa) : null)
  let paraDona = null
  if (reclamacaoDeProduto) paraDona = 'devolucao'
  else if (restricao && !semRestricao) paraDona = 'restricao'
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
