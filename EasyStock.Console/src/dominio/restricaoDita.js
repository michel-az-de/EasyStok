// #4219: a restrição que a cliente já disse, para a faixa da conversa. A fila lê as três últimas falas; a faixa não esquece:
//  - a da pessoa ("tenho alergia a camarão", "camarão me faz mal") volta em outra conversa, ou depois de concluída e reaberta, com o
//    dia em que foi dita e sem prazo (decisão do dono, 01/01/2027);
//  - a do pedido ("sem ovo", "aqui a gente não come glúten") vale até a conversa ser concluída;
//  - a pergunta de ingrediente ("tem lactose?") segue com a fila e chega aqui por `motivo`.
// Na dúvida o aviso fica: aviso a mais incomoda, aviso a menos é risco à saúde.
import { avisoDeRestricao, falasDesdeReabertura, foraDeAlcance } from './atencao.js'
import { INGREDIENTE, falaDeRestricao, ingredientesRecusados, porExtenso } from './falaDeRestricao.js'
import { dataHora, diaMes, diasDeCalendarioEntre } from './formato.js'
import { deQuem, desfazer, desfeitaNaMesmaFala, nomeDe, semRecheio } from './restricaoDesfeita.js'
import { itensDaRestricao, listaDeItens, normalizar, respostasALoja, rotulosDaLista } from './sinaisDoCliente.js'

// Os nomes do que ela evita. `citar`: eles não dizem tudo, e a faixa mostra a frase dela.
const TEM_INGREDIENTE = new RegExp(`\\b${INGREDIENTE}`)
const COMECA_COM_INGREDIENTE = new RegExp(`^${INGREDIENTE}`)
const A_QUE = /\b(?:alergi[ac]\w*|intoleran\w*|restric\w*)\s*(?:(?:\w+\s+)?(?:a|ao|aos|as|de|com)\s+|:\s*)([^.!?;\n]+)/
const CELIACA = /\b(?:celiac\w*|aplv\b)/
const LIGA = /\s*,\s*(?:(?:e|ou|nem|tambem)\s+)?|\s+(?:e|ou|nem)\s+(?:nem\s+)?/
const ARTIGO = /^(?:(?:a|o|as|os|ao|aos|de|do|da|com|qualquer|todo|toda|tambem|principalmente)\s+)+/
const CORTESIA = /^(?:ta|viu|ne|ok|obrigad|brigad|moc|amor|querid|por favor|pf|sim|nao|gente|hoje|amanha|agora|hein|beleza|isso|nada|el[ea]|eu|cert|vlw|valeu|bo[am]|grat|muit|q|que|\w+[aei]r)\b/
function nomesDe(fala, itens) {
  const lista = A_QUE.exec(fala)?.[1]
  // "O médico proibiu queijo": sem a lista logo depois da palavra de saúde, a frase dela diz melhor. "Sou celíaca" já diz tudo.
  if (!lista) {
    const soCeliaca = itens.length > 0 && !TEM_INGREDIENTE.test(fala) && CELIACA.test(fala) && !falaDeRestricao(fala.replace(CELIACA, ' '))
    return { nomes: [...new Set([...itens, ...ingredientesRecusados(fala).map(nomeDe)])], citar: !soCeliaca }
  }
  const nomes = []
  const partes = lista.split(LIGA).map((parte) => parte.trim().replace(ARTIGO, ''))
  let sobra = ''
  while (partes.length > 0) {
    const parte = partes.shift()
    const nome = COMECA_COM_INGREDIENTE.exec(parte)?.[0] ?? (/^\w+(?:\s\w+)?$/.test(parte) && !CORTESIA.test(parte) ? parte : '')
    if (nome) nomes.push(nomeDe(nome))
    if (!nome || nome.length < parte.length) { sobra = [parte.slice(nome.length), ...partes].join(' '); break }
  }
  return { nomes: [...new Set([...itens, ...nomes])], citar: nomes.length === 0 || TEM_INGREDIENTE.test(sobra) || nomes.some((nome) => rotulosDaLista(normalizar(nome)).length === 0) }
}

// O nome pode vir na fala seguinte ("sou alérgica a" + "camarão", ou "é a camarão" depois do "a quê?" da loja).
const EM_ABERTO = /\b(?:alergi[ac]|intoleran)\w*(?:\s+(?:a|ao|aos|as|de|com))?\W*$/
const SO_ITENS = new RegExp(`^\\W*(?:(?:e|eh|a|ao|so|principalmente)\\s+)*${INGREDIENTE}[^?]{0,40}$`)
function lerDita(mensagem, fala, forte, resposta, seguinte) {
  const emAberto = EM_ABERTO.test(fala) && seguinte ? normalizar(seguinte.texto) : ''
  const inteira = SO_ITENS.test(emAberto) ? `${fala.replace(/(?:\s+(?:a|ao|aos|as|de|com))?\W*$/, '')} a ${emAberto.replace(/^\W*(?:(?:e|eh|a|ao|so)\s+)*/, '')}` : fala
  const loja = resposta?.loja ?? []
  const itens = itensDaRestricao({ mensagens: [...loja, { ...mensagem, texto: inteira }] })
  return { mensagem, fala: inteira, forte, pergunta: loja.at(-1)?.texto ?? '', quem: deQuem(inteira), itens, ...nomesDe(inteira, itens) }
}

// O que continua valendo, da mais antiga para a mais nova. `daVez`: as falas da conversa aberta desde a última reabertura.
function restricoesDitas(mensagens, daVez) {
  const falas = mensagens.filter((m) => m.texto && (m.dir === 'in' || m.dir === 'out'))
  const respostas = respostasALoja(falas)
  let ditas = []
  let ultima = null
  let loja = ''
  falas.forEach((mensagem, i) => {
    const fala = porExtenso(normalizar(mensagem.texto))
    // "Já passou" em outra conversa não responde à alergia dita nesta.
    if (mensagem.conversaId !== falas[i - 1]?.conversaId) { ultima = null; loja = '' }
    if (mensagem.dir === 'out') { loja += `${fala}\n`; return }
    const { ditas: restam, resto } = desfazer(ditas, { fala, loja, ultima })
    const resposta = resto ? respostas.get(mensagem) : null
    const vale = desfeitaNaMesmaFala(resto) ? null : [falaDeRestricao(resto), resposta?.vale]
    const forte = vale?.includes('pessoa')
    const dita = forte || (daVez.has(mensagem) && vale?.includes('pedido'))
      ? lerDita(mensagem, resto, forte, resposta, falas.slice(i + 1).find((m) => m.dir === 'in')) : null
    ditas = dita ? [...restam, dita] : restam
    // Só risada não separa a declaração do "mentira" que vem depois.
    if (semRecheio(fala)) { ultima = dita; loja = '' }
  })
  return ditas
}

// A frase inteira que diz a restrição; comprida demais, começa na oração que a diz. "Sim" só faz sentido com a pergunta da loja.
const TAMANHO_DO_TRECHO = 90
const dizAlgo = (parte) => falaDeRestricao(normalizar(parte))
const cortar = (trecho) => (trecho.length > TAMANHO_DO_TRECHO ? `${trecho.slice(0, TAMANHO_DO_TRECHO - 1).trimEnd()}…` : trecho)
function trechoDito({ mensagem: { texto }, pergunta }) {
  const frases = (texto.match(/[^.!?;\n]+[!?]*/g) ?? []).map((parte) => parte.trim()).filter(Boolean)
  const frase = frases.find(dizAlgo)
  if (!frase) return cortar(pergunta ? `${pergunta.trim()} ${texto.trim()}` : texto.trim())
  if (frase.length <= TAMANHO_DO_TRECHO) return frase
  const inicio = frase.split(/(?<=,)\s*/).findIndex(dizAlgo)
  return cortar(inicio > 0 ? frase.split(/(?<=,)\s*/).slice(inicio).join(' ') : frase)
}
const comoFoiDito = (dita) => `“${dita.pergunta && !dizAlgo(dita.mensagem.texto) ? `${dita.pergunta.trim()} ` : ''}${dita.mensagem.texto.trim()}” (${dataHora(Date.parse(dita.mensagem.em))})`

// Uma linha por dia com os nomes que ainda não apareceram; o que os nomes não dizem por inteiro sai com a frase dela, uma vez só. O ano
// entra quando o dia já se repetiria.
const DIAS_SEM_ANO = 300
function linhasDeAntes(ditas, jaNaTela, hoje) {
  const linhas = new Map()
  for (const dita of ditas) {
    const em = Date.parse(dita.mensagem.em)
    const dia = diasDeCalendarioEntre(em, hoje) > DIAS_SEM_ANO ? dataHora(em).slice(0, 10) : diaMes(dita.mensagem.em)
    const nomes = (dita.nomes.length > 0 ? dita.nomes : [`sem nome, ${dita.quem}`]).filter((nome) => !jaNaTela.has(nome))
    if (nomes.length === 0) continue
    nomes.forEach((nome) => jaNaTela.add(nome))
    const frase = dita.citar ? trechoDito(dita) : ''
    const linha = linhas.get(dia + frase) ?? { dia, frase, nomes: [], detalhe: comoFoiDito(dita) }
    linha.nomes.push(...nomes)
    linhas.set(dia + frase, linha)
  }
  return [...linhas.values()].map(({ dia, frase, nomes, detalhe }) => ({
    texto: frase ? `Dito em ${dia}: “${frase}”. Confira os ingredientes` : `Sem ${listaDeItens(nomes)} (dito em ${dia}): confira os ingredientes`,
    detalhe,
  }))
}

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
  const agora = ditas.filter((dita) => daVez.has(dita.mensagem))
  // A alergia declarada vem primeiro.
  const ditos = [...new Set([...agora].sort((a, b) => Number(b.forte) - Number(a.forte)).flatMap((dita) => dita.itens))]
  // Sem nome nas falas firmes, vale a leitura da fila: a faixa não diz menos do que ela.
  const itens = ditos.length > 0 ? ditos : itensDaRestricao({ mensagens: [...daVez] })
  // Com nome na linha de hoje, o que ela não cobre ganha a própria linha.
  const semNome = itens.length > 0 ? agora.filter((dita) => dita.citar) : []
  return { agora, itens, antes: [...ditas.filter((dita) => !daVez.has(dita.mensagem)), ...semNome].reverse(), hoje: Date.parse(todas.at(-1)?.em) }
}

// As linhas da faixa: a de hoje e, embaixo, o que foi dito antes e a de hoje não cobre. `motivo` é o da fila.
export function linhasDeRestricao(leitura, motivo) {
  if (!leitura) return []
  const { agora, antes, hoje, itens } = leitura
  const daFila = motivo?.chave === 'restricao' ? motivo : null
  const atual = agora.length > 0 ? { ...avisoDeRestricao(listaDeItens(itens)), detalhe: [...agora].reverse().map(comoFoiDito).join('\n') } : daFila
  return [...(atual ? [{ texto: atual.texto, detalhe: atual.detalhe }] : []),
    ...linhasDeAntes(antes, new Set(atual ? itens : []), hoje)]
}

// Mesma pessoa: o mesmo contato no mesmo canal ou o mesmo cadastro. Número que trocou de dono tem outro cadastro confirmado: as
// conversas do dono antigo não contam, como no servidor. As mais novas primeiro; a própria conversa entra quando a tela não carregou
// o começo dela.
export function conversasDaPessoa(conversa, conversas = []) {
  if (!conversa || foraDeAlcance(conversa)) return []
  const mesmoContato = (c) => conversa.contato && c.contato === conversa.contato && c.canal === conversa.canal
  const outras = conversas.filter((c) => c.id !== conversa.id && (conversa.clienteId && c.clienteId ? c.clienteId === conversa.clienteId : mesmoContato(c)))
    .sort((a, b) => Date.parse(b.ultimaEm) - Date.parse(a.ultimaEm))
  return conversa.temAnteriores ? [conversa, ...outras] : outras
}
