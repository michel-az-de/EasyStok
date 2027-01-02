// #4219: a restrição que a cliente já disse, para a faixa da conversa. A fila lê as três últimas falas; a faixa não esquece:
//  - a da pessoa ("tenho alergia a camarão", "camarão me faz mal") volta em outra conversa, ou depois de concluída e reaberta, com o
//    dia em que foi dita e sem prazo (decisão do dono, 01/01/2027);
//  - a do pedido ("sem ovo", "aqui a gente não come glúten") vale até a conversa ser concluída;
//  - a pergunta de ingrediente ("tem lactose?") segue com a fila e chega aqui por `motivo`.
// Na dúvida o aviso fica: aviso a mais incomoda, aviso a menos é risco à saúde.
import { avisoDeRestricao, falasDesdeReabertura, foraDeAlcance } from './atencao.js'
import { ALERGIA, INGREDIENTE, LISTA, NAO_E_SABOR, PARENTE, PERGUNTA_QUAL, SO_O_ITEM, TEM_PRATO, citados, citaIngrediente, disseNao, falaDeRestricao, nomesDaRestricao, ondeDiz, perguntaDeAlergia, perguntaDoPrato, perguntasDe, podeSerItem, podeSerOutraAlergia, porExtenso, soDeclara } from './falaDeRestricao.js'
import { dataHora, diaMes, diasDeCalendarioEntre } from './formato.js'
import { deQuem, desdiz, desfazer, desfeitaNaMesmaFala, nomeDe, semRecheio, soDizIsso, tiposDe } from './restricaoDesfeita.js'
import { listaDeItens, normalizar, respostasALoja, rotulosDaLista } from './sinaisDoCliente.js'

const ler = (texto) => porExtenso(normalizar(texto))

// O nome pode vir na fala seguinte: "sou alérgica a" + "camarão", "tenho alergia a camarão" + "e a leite". "Celíaca" e "APLV" já dizem a quê.
const EM_ABERTO = new RegExp(`(?!\\b(?:[cs]eliac|aplv))${ALERGIA}(?:\\s+(?:a|ao|aos|as|de|com))?\\W*$`)
const AH = '(?:(?:si+m+|ah+|opa|ops|ai|alias|esqueci|faltou)\\W+)'
const LEMBROU = new RegExp(`^\\W*${AH}+`)
const E_A = new RegExp(`^\\W*${AH}*(?:e|tambem)\\s+(?:a|ao|aos|as)\\s+${LISTA}(?:\\s+tambem)?\\W*$`)
const CONTINUA = new RegExp(`^\\W*${AH}*(?:e|tambem)\\s|\\btambem\\W*$`)
// "Castanha também não", "já que está anotando, amendoim também", "nem lactose, esqueci de falar".
const OUTRO_ITEM = new RegExp(`(?:^|[,:])\\W*(?:(?:e|evit\\w+)\\s+)*(${LISTA}\\s+tambem)(?:\\s+nao(?:\\s+(?:pos\\w+|pod\\w+|com\\w+|da))?)?\\W*$|^\\W*(?:e\\s+)?nem\\s+(${LISTA})(?:\\W+(?:esqueci|faltou)\\b.*)?\\W*$`)
function outroItem(fala) {
  const [, tambem, nem] = (citaIngrediente(fala) && OUTRO_ITEM.exec(fala)) || []
  return tambem ?? (nem ? `${nem} tambem` : fala)
}
// "Minha filha tem alergia a camarão" + "e meu filho a amendoim", "eu sou a camarão", "a outra a ovo", "e minha mãe leite".
const SO_ITENS = `(?=(?:${INGREDIENTE}|\\W|\\b(?:e|a|ao|tambem)\\b)+$)`
const MAIS_UM = new RegExp(`^(\\W*(?:(?:e|ja|tambem)\\s+)*(?:(?:(?:o|a|os|as)\\s+)?(?:outr[oa]\\s+)?(?:(?:meus?|minhas?|noss[oa]s?)\\s+)?${PARENTE}\\w*(?:\\s+del[ea]s?)?|[oa]\\s+outr[oa](?!\\s+com\\b)|eu|el[ea]))\\s+(?:(?:tambem|sou|tenho|tem|e|eh)\\s+)*(?:a|ao|aos|as|com)\\s+${SO_ITENS}`)
const MAIS_UM_SEM_A = new RegExp(`^(\\W*e\\s+(?:a\\s+|o\\s+)?(?:meus?|minhas?|noss[oa]s?)\\s+${PARENTE}\\w*)\\s+${SO_ITENS}`)
// "Não, é amendoim, não camarão", "na verdade é a amendoim": soma o nome certo. Só com item que a fila conhece: "não, é frango" é o prato.
const CORRIGE = new RegExp(`^\\W*(?:(?:nao|opa|ops|errei|desculp\\w*|era|to|tou|tava)\\W+)*(?:(?:nao|errei|mentira|brincadeira|brincando)\\W+(?:e|eh|era)|na\\s+verdade(?:\\s+(?:e|eh|era))?|qui[sz]\\s+dizer|quer\\s+dizer|digo)\\W+(?:(?:a|ao)\\s+)?(?=(${LISTA})(?:\\W+(?:e\\s+)?nao\\s+(?:e\\s+)?(?:(?:a|ao)\\s+)?${LISTA})?\\W*$)`)
// A fala que só se entende com a alergia dita logo antes.
function completar(fala, loja) {
  const perguntou = loja.includes('?')
  const corrigido = perguntou ? null : CORRIGE.exec(fala)
  if (corrigido && rotulosDaLista(corrigido[1]).length > 0) return fala.replace(CORRIGE, 'tenho alergia a ')
  // "E meu marido carne" é o prato dele.
  return (perguntou || !NAO_E_SABOR.test(fala) ? [MAIS_UM] : [MAIS_UM, MAIS_UM_SEM_A]).reduce((texto, padrao) => texto.replace(padrao, '$1 tem alergia a '), fala)
}
const SIM = /^\W*(?:(?:si+m+|s|isso|aham|uhum|exato|mesmo|tambem|tenho|sou|claro|com\s+certeza|certeza|infelizmente|muito|bastante)(?:\W+|$))+/
// O que não é sabor do cardápio soma também sozinho: "sou alérgica a camarão" + "amendoim".
const soma = (fala) => (CONTINUA.test(fala) || (NAO_E_SABOR.test(fala) && !disseNao(fala))) && SO_O_ITEM.test(fala.replace(LEMBROU, ''))
// A loja no meio não separa, a não ser que tenha perguntado outra coisa ("Qual sabor?" + "camarão").
function falaSeguinte(falas, i, cabem = 4) {
  const j = falas.findIndex((m, k) => k > i && m.dir === 'in')
  const entre = falas.slice(i + 1, j + 1)
  const perguntas = entre.flatMap((m) => (m.dir === 'out' ? perguntasDe(ler(m.texto)) : []))
  // "Sou alérgica", "a camarão?", "sim".
  const item = perguntas.findLast((pergunta) => SO_O_ITEM.test(pergunta))
  if (j < 0 || entre.some((m) => m.conversaId !== falas[i].conversaId)) return { texto: '', vindas: [] }
  const fala = outroItem(ler(falas[j].texto))
  // "Mais alguma coisa?" + "e amendoim" soma, e "a de frango?" + "leite". "Pode ter ovo?" + "sim, e leite" é do prato.
  const maisUm = soma(fala) && rotulosDaLista(fala).length > 0
  // "Pode ter ovo?" + "e a leite": o "a" é da alergia.
  const separa = (pergunta) => !(E_A.test(fala) && NAO_E_SABOR.test(fala)) && (!maisUm || NAO_E_SABOR.test(pergunta) || (perguntaDoPrato(pergunta) && !NAO_E_SABOR.test(fala)))
  if (perguntas.some((pergunta) => pergunta !== item && !PERGUNTA_QUAL.test(pergunta) && separa(pergunta))) return { texto: '', vindas: [] }
  // "A camarão?" + "sim", "também", "sim, e a leite".
  const resto = item && SIM.test(fala) ? fala.replace(SIM, '') : null
  if (resto === '' || (resto && SO_O_ITEM.test(resto))) return { texto: `${item.replace('?', '')} ${resto}`.trim(), vindas: [falas[j]] }
  // "E a leite", "e a ovo": cada uma soma à anterior.
  const mais = cabem > 0 && SO_O_ITEM.test(fala.replace(LEMBROU, '')) ? falaSeguinte(falas, j, cabem - 1) : null
  return mais && soma(ler(mais.texto)) ? { texto: `${falas[j].texto} ${mais.texto}`, vindas: [falas[j], ...mais.vindas] } : { texto: falas[j].texto, vindas: [falas[j]] }
}
// `citar`: a faixa mostra a frase dela, porque os nomes não dizem tudo ou são de ingrediente que a fila não conhece.
function lerDita(mensagem, fala, forte, resposta, depois) {
  const seguinte = outroItem(ler(depois))
  const aberta = EM_ABERTO.test(fala)
  // "Alguém tem alergia?", "sim", "a quê?", "ovo".
  const semNome = !aberta && resposta?.nomes.length === 0
  const segue = soma(seguinte) || (SO_O_ITEM.test(seguinte) && (aberta || semNome))
  const lida = nomesDaRestricao(segue && aberta ? `${fala.replace(/\W*$/, '')} ${seguinte.replace(/^\W*(?:(?:e|eh|so)\s+)*/, '')}` : fala)
  const outra = segue && !aberta ? nomesDaRestricao(seguinte.replace(LEMBROU, ''), true) : { nomes: [], certo: true }
  const daResposta = resposta?.nomes ?? []
  const nomes = [...new Set([...daResposta, ...lida.nomes, ...outra.nomes].map(nomeDe))]
  const certo = (daResposta.length > 0 ? resposta.certo : lida.certo || (semNome && segue)) && outra.certo
  const citar = !certo || nomes.some((nome) => rotulosDaLista(normalizar(nome)).length === 0)
  const pergunta = resposta ? ler(resposta.loja.map((m) => m.texto).join('\n')) : ''
  const quem = deQuem(lida.declara || fala) ?? (resposta ? (/\b(?:voce|vc|sua|seu)\b/.test(pergunta) && !/\b(?:alguem|casa|familia|voces|vcs|crianc\w*)\b/.test(pergunta) ? 'eu' : 'alguem') : null)
  // Entram na frase a palavra que a fila não conhece ("tenho alergia" + "pinoli") e o que soma ("camarão me faz mal" + "e ovo também").
  const entra = segue || ((aberta || semNome) && podeSerItem(seguinte) && !TEM_PRATO.test(seguinte))
  const liga = aberta || semNome ? ':' : ','
  const item = entra ? `${CONTINUA.test(seguinte) ? '' : liga} ${limpo(depois)}` : ''
  return { mensagem, forte, nomes, citar, quem, certo, item, somou: entra, generica: lida.generica && !resposta && !item, loja: resposta?.loja ?? null,
    tipos: tiposDe(`${lida.declara || fala} ${pergunta}`), estado: soDeclara(fala), sozinha: soDizIsso(fala) }
}

// "É alergia?" é do que ela acabou de escrever; "alguém tem alergia?", não.
const E_ALERGIA = /(?:^|[.!?\n])(?![^.!?\n]*\b(?:algu\w+|tem|voces?|vcs?|mais|outr\w+|qual|que)\b)[^.!?\n]*\b(?:alergi|intoler)\w*[^.!?\n]*[?]/
// "É", "sim, é alergia mesmo", "ela não é alérgica". Já "é, e sou diabética" e "sim, e a pinoli também" dizem mais.
const TODA_ALERGIA = new RegExp(ALERGIA, 'g')
const soConfirma = (fala) => !/\be\s+(?:a|ao|aos|as|de|com)\s+\w{3,}|\btambem\b/.test(fala) && falaDeRestricao(fala.replace(TODA_ALERGIA, ' ')) === null
// O que continua valendo, da mais antiga para a mais nova. `daVez`: as falas da conversa aberta desde a última reabertura.
function restricoesDitas(mensagens, daVez) {
  const falas = mensagens.filter((m) => m.texto && (m.dir === 'in' || m.dir === 'out'))
  const respostas = respostasALoja(falas)
  let ditas = []
  let ultima = null
  let loja = ''
  let trecho = ''
  let antes = []
  let perto = 0
  let citou = null
  const somadas = new Set()
  falas.forEach((mensagem, i) => {
    // "Já passou" em outra conversa não responde à alergia dita nesta.
    if (mensagem.conversaId !== falas[i - 1]?.conversaId) { ultima = null; loja = ''; trecho = ''; antes = []; perto = 0; citou = null }
    const escrita = ler(mensagem.texto)
    if (mensagem.dir === 'out') {
      loja += `${escrita}\n`
      trecho = `${falas[i - 1]?.dir === 'out' ? trecho : ''}${escrita}\n`
      // "Queijo à parte?" + "nem à parte, alergia".
      const pergunta = perguntasDe(mensagem.texto).findLast((frase) => citados(ler(frase)).length > 0 && !perguntaDeAlergia(ler(frase)))
      if (pergunta) citou = (citou ? emFrase(citou) : '') + limpo(pergunta)
      return
    }
    const fala = ultima?.estado ? completar(escrita, loja) : escrita
    const valiam = ditas
    // "Não" + "ops, tenho sim": volta o que ela tinha tirado.
    const volta = antes.length > 0 && desdiz(fala, loja)
    ditas = volta ? [...antes, ...ditas.filter((dita) => !antes.some((outra) => outra.mensagem === dita.mensagem))] : desfazer(ditas, { fala, loja, ultima, trecho })
    if (!volta && (ditas.length < valiam.length || ditas.some((dita, i) => dita !== valiam[i]))) antes = valiam
    const resposta = respostas.get(mensagem)
    const vale = desfeitaNaMesmaFala(fala) ? [] : [falaDeRestricao(fala), resposta?.vale]
    const forte = vale.includes('pessoa')
    const seguinte = falaSeguinte(falas, i)
    let dita = forte || (daVez.has(mensagem) && vale.includes('pedido')) ? lerDita(mensagem, fala, forte, resposta, seguinte.texto) : null
    if (dita?.somou) seguinte.vindas.forEach((vinda) => somadas.add(vinda))
    // "Tenho alergia a camarão" + "É alergia mesmo?" + "é" não diz nada de novo.
    const perguntas = perguntasDe(loja)
    const eAlergia = perguntas.some((pergunta) => E_ALERGIA.test(pergunta) && citados(pergunta).length === 0)
    if (dita?.forte && dita.nomes.length === 0 && ultima?.forte && ultima.nomes.length > 0 && eAlergia && soConfirma(fala)) dita = null
    // "Quero sem ovo" + "É alergia?" + "é"; "tem camarão na torta?" + "tenho alergia": o nome veio antes.
    if (dita?.forte && citou && (dita.nomes.length === 0 || (resposta && eAlergia))) {
      dita = { ...dita, nomes: [...new Set([...citados(ler(citou)).map(nomeDe), ...dita.nomes])], antes: citou, citar: true, certo: false, generica: false }
    }
    const doPrato = perguntas.some((pergunta) => !SO_O_ITEM.test(pergunta) && (NAO_E_SABOR.test(pergunta) || (!NAO_E_SABOR.test(fala) && perguntaDoPrato(pergunta))))
    if (!vale.some(Boolean) && !somadas.has(mensagem) && !doPrato) {
      // Depois de só "tenho alergia", também de outro dia ("a quê mesmo?"), qualquer ingrediente serve, e as duas falas viram uma.
      const ultimaForte = ditas.findLast((outra) => outra.forte)
      const semNome = ultimaForte?.nomes.length === 0
      if ((perto > 0 || (semNome && PERGUNTA_QUAL.test(perguntas.at(-1) ?? ''))) && podeSerOutraAlergia(fala, semNome)) {
        dita = { ...(semNome ? ultimaForte : lerDita(mensagem, fala, true, undefined, '')), mensagem, loja: null, item: '', antes: semNome ? trechoDito(ultimaForte) + ultimaForte.item : null,
          nomes: citados(fala).map(nomeDe), citar: true, certo: false, generica: false, estado: false, sozinha: false }
        if (semNome) ditas = ditas.filter((outra) => outra !== ultimaForte)
      }
    }
    perto = dita?.forte ? 4 : perto - 1
    if (dita) ditas = [...ditas, dita]
    // Só risada não separa a declaração do "mentira" que vem depois.
    if (semRecheio(fala)) {
      ultima = dita
      loja = ''
      const nomeia = citados(fala).length > 0 && (fala.includes('?') || vale.some(Boolean) || citaIngrediente(fala))
      citou = nomeia && !dita?.forte ? mensagem.texto : null
    }
  })
  return ditas
}

// As frases dela que dizem a restrição, inteiras: o que vem entre uma e outra pode mudar o sentido. "Sim" só faz sentido com a pergunta.
const diz = (parte) => falaDeRestricao(normalizar(parte)) !== null
const limpo = (texto) => texto.replace(/\s+/g, ' ').replace(/[\s.,;]+$/, '').trim()
const cita = new RegExp(INGREDIENTE)
function perguntaDa(loja) {
  const perguntas = perguntasDe(loja.map((m) => m.texto).join('\n'))
  return perguntas.findLast((frase) => perguntaDeAlergia(ler(frase))) ?? perguntas.at(-1) ?? loja.at(-1).texto
}
const emFrase = (texto) => (/[?!]$/.test(limpo(texto)) ? `${limpo(texto)} ` : `${limpo(texto)}. `)
function trechoDito({ mensagem: { texto }, loja }) {
  const frases = texto.match(/[^.!?;\n]+[.!?;\n]*/g) ?? []
  const comeca = frases.findIndex(diz)
  // "Tem camarão? Tenho alergia": sem a primeira frase, não se sabe a quê.
  const antes = frases.slice(comeca).some((frase) => cita.test(ler(frase))) ? -1 : frases.findLastIndex((frase, i) => i < comeca && cita.test(ler(frase)))
  const primeira = antes < 0 ? comeca : antes
  if (primeira < 0) return limpo(loja ? `${perguntaDa(loja)} ${texto}` : texto)
  // "A massa leva ovo, tem problema?" + "tem sim, sou alérgica".
  const falta = loja && !cita.test(ler(texto)) && cita.test(ler(perguntaDa(loja))) ? `${limpo(perguntaDa(loja))} ` : ''
  const trecho = falta + frases.slice(primeira, frases.findLastIndex((frase) => diz(frase) || citaIngrediente(ler(frase))) + 1).join('')
  if (trecho.length <= 90) return limpo(trecho)
  const oracoes = trecho.split(/(?<=,)/)
  return limpo(oracoes.slice(Math.max(0, oracoes.findIndex(diz))).join(''))
}
// A frase comprida é cortada em volta do que diz a restrição: "…a minha sobrinha que é alérgica a amendoim e queria ver…".
function cortar(trecho) {
  if (trecho.length <= 200) return trecho
  const onde = ondeDiz(normalizar(trecho))
  const comeco = onde > 120 ? trecho.indexOf(' ', onde - 60) + 1 : 0
  const fim = comeco + 198
  return `${comeco > 0 ? '…' : ''}${trecho.slice(comeco, fim).trimEnd()}${fim < trecho.length ? '…' : ''}`
}
const comoFoiDito = (dita) => `“${dita.antes ? emFrase(dita.antes) : ''}${dita.loja && !diz(dita.mensagem.texto) ? `${limpo(perguntaDa(dita.loja))} ` : ''}${dita.mensagem.texto.trim()}” (${dataHora(Date.parse(dita.mensagem.em))})`

// Passa por todas as falas: a tela guarda o resultado até elas mudarem. `anteriores` são as das outras conversas da pessoa e as
// mais antigas desta, com `conversaId` (useFalasAnteriores).
export function lerRestricoes(conversa, anteriores = []) {
  if (foraDeAlcance(conversa)) return null
  const desta = (conversa.mensagens ?? []).map((m) => ({ ...m, conversaId: conversa.id }))
  // A mesma mensagem pode vir pelas duas leituras.
  const todas = [...new Map([...anteriores, ...desta].map((m) => [m.id ?? m, m])).values()]
    .sort((a, b) => Date.parse(a.em) - Date.parse(b.em))
  const daVez = new Set(falasDesdeReabertura({ mensagens: todas.filter((m) => m.conversaId === conversa.id) }))
  const ditas = restricoesDitas(todas, daVez)
  // Nesta conversa, a alergia declarada antes do resto; das outras, a mais nova primeiro.
  const deHoje = ditas.filter((dita) => daVez.has(dita.mensagem)).sort((a, b) => Number(b.forte) - Number(a.forte))
  return { deHoje, deAntes: ditas.filter((dita) => !daVez.has(dita.mensagem)).reverse() }
}

// As linhas da faixa, uma por dia: a de hoje com os nomes, as frases de hoje que os nomes não dizem por inteiro e, embaixo, o que foi dito
// em outro dia. `motivo` é o da fila, que fica no lugar quando nada de hoje foi dito com firmeza. O ano entra quando o dia já se repetiria.
const DIAS_SEM_ANO = 300
// Só o começo fechado sai da comparação: "framboesa me dá alergia" e "amora me dá alergia" são duas.
const DECLARA = /^\W*(?:(?:e|ja|aviso|avisando|lembrando|lembra|so|olha|oi|bom|entao|que|logo|eu|tenho|sou|muita|muito|super)\W+)*(?:alergi|intoleran)\w*/
const TEXTO_DA_LINHA = {
  hoje: (itens) => avisoDeRestricao(itens).texto,
  antes: (itens, dia) => `Sem ${itens} (dito em ${dia}): confira os ingredientes`,
  frase: (itens, dia) => `Dito em ${dia}: ${itens}. Confira os ingredientes`,
}
export function linhasDeRestricao(leitura, motivo, agora = Date.now()) {
  if (!leitura) return []
  const { deHoje, deAntes } = leitura
  const diaDe = ({ mensagem: { em } }) => (diasDeCalendarioEntre(Date.parse(em), agora) > DIAS_SEM_ANO ? dataHora(Date.parse(em)).slice(0, 10) : diaMes(em))
  const todas = [...deHoje, ...deAntes]
  // "Tenho alergia" não diz nada de novo quando a mesma pessoa já disse a quê ("milho não dá, alergia" diz); nem o "sim" quando a fala
  // seguinte deu o nome.
  const sobra = (dita) => dita.nomes.length === 0 && todas.some((outra) => outra.forte && outra.nomes.length > 0
    && ((dita.generica && (outra.quem ?? 'eu') === (dita.quem ?? 'eu') && citados(ler(dita.mensagem.texto)).every((nome) => outra.nomes.includes(nomeDe(nome)))) || (dita.loja && outra.loja === dita.loja)))
  const naTela = new Set()
  const novos = (chaves) => chaves.filter((chave) => !naTela.has(chave) && naTela.add(chave))
  const linhas = new Map()
  const juntar = (tipo, dita, itens) => {
    const dia = diaDe(dita)
    const linha = linhas.get(`${tipo} ${dia}`) ?? { tipo, dia, itens: [], ditas: [] }
    linha.itens.push(...itens)
    linha.ditas.push(dita)
    if (linha.itens.length > 0) linhas.set(`${tipo} ${dia}`, linha)
  }
  const citar = (dita) => {
    const trecho = cortar((dita.antes ? emFrase(dita.antes) : '') + trechoDito(dita) + dita.item)
    // "Tenho alergia a corante" e "aviso que sou alérgica a corante", da mesma pessoa, são uma só.
    if (!sobra(dita) && novos([`frase ${ler(trecho).replace(DECLARA, 'alergia')}`]).length > 0) juntar('frase', dita, [`“${trecho}”`])
  }

  deHoje.filter((dita) => !dita.citar).forEach((dita) => juntar('hoje', dita, novos(dita.nomes)))
  deHoje.filter((dita) => dita.citar).forEach(citar)
  const daFila = motivo?.chave === 'restricao' ? rotulosDaLista(normalizar(motivo.texto)) : []
  if (linhas.size === 0 && motivo?.chave === 'restricao') {
    linhas.set('fila', motivo)
    novos(daFila)
  }
  deAntes.filter((dita) => !dita.citar).forEach((dita) => juntar('antes', dita, novos(dita.nomes)))
  deAntes.filter((dita) => dita.citar).forEach(citar)
  // A faixa nunca diz menos nomes do que a fila: "da outra vez veio sem lactose, quero igual, só tira a cebola".
  const escritos = [...linhas.values()].flatMap(({ texto, itens }) => rotulosDaLista(ler(texto ?? itens.join(', '))))
  const faltam = daFila.filter((nome) => !escritos.includes(nome))
  const [primeira] = linhas.values()
  if (primeira?.tipo === 'hoje') primeira.itens.push(...faltam)
  else if (faltam.length > 0) linhas.set('fila', avisoDeRestricao(listaDeItens(faltam)))
  return [...linhas.values()].map(({ tipo, dia, itens, ditas, texto, detalhe }) => (tipo
    ? { texto: TEXTO_DA_LINHA[tipo](listaDeItens(itens), dia), detalhe: ditas.map(comoFoiDito).join('; ') } : { texto, detalhe }))
}

// Mesma pessoa: o mesmo contato no mesmo canal ou o mesmo cadastro. Número que trocou de dono tem outro cadastro confirmado: as
// conversas do dono antigo não contam, como no servidor. Sem cadastro confirmado (em revisão, recusado ou desfeito) valem as do número,
// também as do dono antigo: na dúvida o aviso aparece, com o dia. As mais novas primeiro; a própria conversa entra quando a tela não
// carregou o começo dela.
export function conversasDaPessoa(conversa, conversas = []) {
  if (!conversa || foraDeAlcance(conversa)) return []
  const mesmoContato = (c) => conversa.contato && c.contato === conversa.contato && c.canal === conversa.canal
  const outras = conversas.filter((c) => c.id !== conversa.id && (conversa.clienteId && c.clienteId ? c.clienteId === conversa.clienteId : mesmoContato(c)))
    .sort((a, b) => Date.parse(b.ultimaEm) - Date.parse(a.ultimaEm))
  return conversa.temAnteriores ? [conversa, ...outras] : outras
}
