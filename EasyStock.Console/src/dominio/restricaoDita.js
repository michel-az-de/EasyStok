// #4219: a restrição que a cliente já disse, para a faixa da conversa. A fila lê as três últimas falas; a faixa não esquece:
//  - a da pessoa ("tenho alergia a camarão", "camarão me faz mal") volta em outra conversa, ou depois de concluída e reaberta, com o
//    dia em que foi dita e sem prazo (decisão do dono, 01/01/2027);
//  - a do pedido ("sem ovo", "aqui a gente não come glúten") vale até a conversa ser concluída;
//  - a pergunta de ingrediente ("tem lactose?") segue com a fila e chega aqui por `motivo`.
// Na dúvida o aviso fica: aviso a mais incomoda, aviso a menos é risco à saúde.
import { avisoDeRestricao, falasDesdeReabertura, foraDeAlcance } from './atencao.js'
import { ALERGIA, SO_O_ITEM, citaIngrediente, falaDeRestricao, nomesDaRestricao, porExtenso } from './falaDeRestricao.js'
import { dataHora, diaMes, diasDeCalendarioEntre } from './formato.js'
import { deQuem, desfazer, desfeitaNaMesmaFala, nomeDe, semRecheio } from './restricaoDesfeita.js'
import { listaDeItens, normalizar, respostasALoja, rotulosDaLista } from './sinaisDoCliente.js'

const ler = (texto) => porExtenso(normalizar(texto))

// O nome pode vir na fala seguinte: "sou alérgica a" + "camarão", "tenho alergia a camarão" + "e a leite".
const EM_ABERTO = new RegExp(`${ALERGIA}(?:\\s+(?:a|ao|aos|as|de|com))?\\W*$`)
const CONTINUA = /^\W*(?:e|tambem)\s/
// A loja no meio não separa, a não ser que tenha perguntado outra coisa ("Qual sabor?" + "camarão").
const PERGUNTA_QUAL = /^\W*(?:e\s+)?(?:(?:a|de|do)\s+(?:que|q)|qua(?:l|is)(?:\s+(?:e\s+)?(?:a\s+)?(?:alergia|ingrediente))?)\W*$/
function falaSeguinte(falas, i) {
  const j = falas.findIndex((m, k) => k > i && m.dir === 'in')
  const separa = (m) => m.conversaId !== falas[i].conversaId || (m.dir === 'out' && m.texto.includes('?') && !PERGUNTA_QUAL.test(ler(m.texto)))
  return j < 0 || falas.slice(i + 1, j + 1).some(separa) ? '' : ler(falas[j].texto)
}
// `citar`: a faixa mostra a frase dela, porque os nomes não dizem tudo ou são de ingrediente que a fila não conhece.
function lerDita(mensagem, fala, forte, resposta, seguinte) {
  const segue = SO_O_ITEM.test(seguinte) && (EM_ABERTO.test(fala) || (CONTINUA.test(seguinte) && nomesDaRestricao(fala).certo))
  const lida = nomesDaRestricao(segue ? `${fala.replace(/\W*$/, '')} ${seguinte.replace(EM_ABERTO.test(fala) ? /^\W*(?:(?:e|eh|so)\s+)*/ : /^\W*/, '')}` : fala)
  const daResposta = resposta?.nomes ?? []
  const nomes = [...new Set([...daResposta, ...lida.nomes].map(nomeDe))]
  const certo = daResposta.length > 0 ? resposta.certo : lida.certo
  const citar = !certo || nomes.some((nome) => rotulosDaLista(normalizar(nome)).length === 0)
  const pergunta = resposta ? ler(resposta.loja.map((m) => m.texto).join('\n')) : ''
  const quem = deQuem(lida.declara || fala) ?? (resposta ? (/\b(?:voce|vc|sua|seu)\b/.test(pergunta) ? 'eu' : 'alguem') : null)
  return { mensagem, forte, nomes, citar, quem, certo, generica: lida.generica && !resposta, declara: lida.declara, loja: resposta?.loja ?? null }
}

// O que continua valendo, da mais antiga para a mais nova. `daVez`: as falas da conversa aberta desde a última reabertura.
function restricoesDitas(mensagens, daVez) {
  const falas = mensagens.filter((m) => m.texto && (m.dir === 'in' || m.dir === 'out'))
  const respostas = respostasALoja(falas)
  let ditas = []
  let ultima = null
  let loja = ''
  falas.forEach((mensagem, i) => {
    const fala = ler(mensagem.texto)
    // "Já passou" em outra conversa não responde à alergia dita nesta.
    if (mensagem.conversaId !== falas[i - 1]?.conversaId) { ultima = null; loja = '' }
    if (mensagem.dir === 'out') { loja += `${fala}\n`; return }
    ditas = desfazer(ditas, { fala, loja, ultima })
    const resposta = respostas.get(mensagem)
    const vale = desfeitaNaMesmaFala(fala) ? [] : [falaDeRestricao(fala), resposta?.vale]
    const forte = vale.includes('pessoa')
    const dita = forte || (daVez.has(mensagem) && vale.includes('pedido')) ? lerDita(mensagem, fala, forte, resposta, falaSeguinte(falas, i)) : null
    if (dita) ditas = [...ditas, dita]
    // Só risada não separa a declaração do "mentira" que vem depois.
    if (semRecheio(fala)) { ultima = dita; loja = '' }
  })
  return ditas
}

// As frases dela que dizem a restrição, inteiras: o que vem entre uma e outra pode mudar o sentido. "Sim" só faz sentido com a pergunta.
const diz = (parte) => falaDeRestricao(normalizar(parte)) !== null
const limpo = (texto) => texto.replace(/\s+/g, ' ').replace(/[\s.,;]+$/, '').trim()
const perguntaDa = (loja) => loja.map((m) => m.texto).join('\n').match(/[^.!?\n]+[?]/g)?.at(-1) ?? loja.at(-1).texto
function trechoDito({ mensagem: { texto }, loja }) {
  const frases = texto.match(/[^.!?;\n]+[.!?;\n]*/g) ?? []
  const primeira = frases.findIndex(diz)
  if (primeira < 0) return limpo(loja ? `${perguntaDa(loja)} ${texto}` : texto)
  const trecho = frases.slice(primeira, frases.findLastIndex((frase) => diz(frase) || citaIngrediente(ler(frase))) + 1).join('')
  if (trecho.length <= 90) return limpo(trecho)
  const oracoes = trecho.split(/(?<=,)/)
  return limpo(oracoes.slice(Math.max(0, oracoes.findIndex(diz))).join(''))
}
const cortar = (trecho) => (trecho.length > 200 ? `${trecho.slice(0, 199).trimEnd()}…` : trecho)
const comoFoiDito = (dita) => `“${dita.loja && !diz(dita.mensagem.texto) ? `${limpo(perguntaDa(dita.loja))} ` : ''}${dita.mensagem.texto.trim()}” (${dataHora(Date.parse(dita.mensagem.em))})`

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
  // "Tenho alergia" não diz nada de novo quando a mesma pessoa já disse a quê; nem o "sim" quando a fala seguinte deu o nome.
  const sobra = (dita) => dita.nomes.length === 0 && todas.some((outra) => outra.forte && outra.nomes.length > 0
    && ((dita.generica && (outra.quem ?? 'eu') === (dita.quem ?? 'eu')) || (dita.loja && outra.loja === dita.loja)))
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
    const trecho = cortar(trechoDito(dita))
    // "Tenho alergia a corante" e "aviso que sou alérgica a corante", da mesma pessoa, são uma só.
    if (!sobra(dita) && novos([`frase ${ler(trecho).replace(DECLARA, 'alergia')}`]).length > 0) juntar('frase', dita, [`“${trecho}”`])
  }

  deHoje.filter((dita) => !dita.citar).forEach((dita) => juntar('hoje', dita, novos(dita.nomes)))
  deHoje.filter((dita) => dita.citar).forEach(citar)
  if (linhas.size === 0 && motivo?.chave === 'restricao') {
    linhas.set('fila', motivo)
    novos(rotulosDaLista(normalizar(motivo.texto)))
  }
  deAntes.forEach((dita) => (dita.citar ? citar(dita) : juntar('antes', dita, novos(dita.nomes))))
  return [...linhas.values()].map(({ tipo, dia, itens, ditas, texto, detalhe }) => (tipo
    ? { texto: TEXTO_DA_LINHA[tipo](listaDeItens(itens), dia), detalhe: ditas.map(comoFoiDito).join('\n') } : { texto, detalhe }))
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
