// #4219: a restrição que a cliente já disse, para a faixa da conversa. A fila lê as três últimas falas; a faixa não esquece:
//  - a alergia declarada ("tenho alergia a camarão", "minha filha é celíaca") é da pessoa: em outra conversa, ou depois de
//    concluída e reaberta, volta com o dia em que foi dita, sem prazo (decisão do dono, 01/01/2027);
//  - o que se evita neste pedido ("sem ovo", "aqui a gente não come glúten") vale até a conversa ser concluída;
//  - a pergunta de ingrediente ("tem lactose?") segue com a fila e chega aqui por `motivo`.
// Na dúvida o aviso fica: aviso a mais incomoda, aviso a menos é risco à saúde.
import { avisoDeRestricao, falasDesdeReabertura, foraDeAlcance } from './atencao.js'
import { dataHora, diaMes, diasDeCalendarioEntre } from './formato.js'
import { LISTA, RISO, falaDeRestricao, itensDaRestricao, nomeDosItens, normalizar, restricaoForte, rotulosDaLista } from './sinaisDoCliente.js'

const SAUDE = '(?:alergi|intoler|celiac)\\w*'
const FALA_DE_SAUDE = new RegExp(SAUDE)
// "Tenho alergia de fila" usa a palavra sem falar de comida.
const DE_FILA = new RegExp(`\\b${SAUDE}\\s+(?:a|ao|de|com)\\s+(?:fila|demora|espera|atras\\w*|gente|trabalho|segunda|acordar|academia|mentira)\\b`)

// De quem é: "eu não tenho alergia" não desfaz a da filha, nem o contrário.
const OUTRA_PESSOA = /\b(?:el[ea]s?|(?:meus?|minhas?)\s+(?!alergi|intoler)\w+)\b/
const MINHA = '\\bminhas?\\s+(?:alergi|intoler)'
const DECLARO = new RegExp(`\\b(?:tenho|temos|sou|somos|estou|to|tou)\\s+(?:\\w+\\s+)?${SAUDE}|${MINHA}|^\\W*${SAUDE}`)
const NEGO = new RegExp(`\\b(?:tenho|temos|sou|somos|posso|podemos|voltei)\\b|${MINHA}`)

// Logo depois da declaração, a frase curta desfaz ("mentira", "já passou"). Solta, dias depois, ela é de outro assunto.
const RECHEIO = new RegExp(`\\b(?:${RISO}|e|era|foi|to|tou|estou|ta|mas|ah|opa|ja|isso|ela|ele|hoje|agora|viu|gente|moca)\\b`, 'g')
const BRINCOU = /^(?:mentira+|brincadeir\w*|brinks|brincando|zoando|zuando|zoeira|zuera|so que nao|sqn|engano|me enganei|falei errado)$/
const PASSOU = /^(?:passou|sarou|sarei|curou|curei|superou|superei|melhorou|(?:nao|n) (?:tenho|tem|sou) mais(?: nao)?)$/
// A qualquer tempo, só a que nomeia a alergia ou o ingrediente, e nunca em pergunta.
const A_QUE = `(?:\\s+(?:a|ao|aos|as|de|com)\\s+(?:${LISTA}|(\\w+)))?`
const CONSUMIR = '(?:comer|beber|tomar)'
const DESMENTE = [
  `\\b(?:nao|n)\\s+(?:tenho|temos|tem|sou|somos|e)\\s+(?:(?:mais|nenhuma)\\s+)*${SAUDE}${A_QUE}`,
  `\\b${SAUDE}${A_QUE}\\s+(?:ja\\s+)?(?:passou|sumiu|acabou|curou|sarou)\\b`,
  `^(?!.*\\b(?:nao|n|nem|nunca)\\b).*\\b(?:(?:ja|agora)\\s+(?:posso|podemos|pode)\\s+(?:${CONSUMIR}\\s+)?|liberou\\s+|voltei\\s+a\\s+${CONSUMIR}\\s+)${LISTA}`,
].map((padrao) => new RegExp(padrao))

function desfazer(ditas, oracao) {
  const achado = oracao.includes('?') ? null : DESMENTE.map((padrao) => padrao.exec(oracao)).find(Boolean)
  if (!achado) return ditas
  const [trecho, lista, palavra] = achado
  const itens = lista ? rotulosDaLista(lista) : trecho.includes('celiac') ? ['glúten'] : []
  const outroNome = /^(?:nada|isso|nenhum\w*)$/.test(palavra ?? 'nada') ? null : palavra
  const ate = oracao.slice(0, achado.index + trecho.length)
  const quem = NEGO.test(ate) ? 'ela' : OUTRA_PESSOA.test(ate) || /\b(?:tem|e)\b/.test(trecho) ? 'outra' : null
  return ditas.flatMap((dita) => {
    if (outroNome) return dita.itens.length === 0 && dita.fala.includes(outroNome) ? [] : [dita]
    if (itens.length === 0) return dita.quem && (!quem || dita.quem === quem) ? [] : [dita]
    if (quem && dita.quem && dita.quem !== quem) return [dita]
    const sobram = dita.itens.filter((item) => !itens.includes(item))
    return sobram.length === dita.itens.length ? [dita] : sobram.length > 0 ? [{ ...dita, itens: sobram }] : []
  })
}

// O item pode vir na fala seguinte ("sou alérgica a" + "camarão", ou "é a camarão" depois do "a quê?" da loja).
const EM_ABERTO = new RegExp(`\\b${SAUDE}(?:\\s+(?:a|ao|aos|as|de|com))?\\W*$`)
const SO_ITENS = new RegExp(`^\\W*(?:(?:e|eh|so|principalmente)\\s+)*${LISTA}[^\\w?]*$`)
function lerDita(mensagem, fala, seguinte, forte) {
  const itens = itensDaRestricao({ mensagens: [mensagem] })
  const continua = itens.length === 0 && seguinte && EM_ABERTO.test(fala) ? SO_ITENS.exec(normalizar(seguinte.texto)) : null
  const oracao = fala.split(/[.!?;,\n]+/).find((parte) => FALA_DE_SAUDE.test(parte)) ?? fala
  return {
    mensagem, fala, forte, quem: OUTRA_PESSOA.test(oracao) ? 'outra' : DECLARO.test(oracao) ? 'ela' : null,
    itens: continua ? rotulosDaLista(continua[1]) : itens,
  }
}

// O que continua valendo, da mais antiga para a mais nova. `daVez`: as falas da conversa aberta desde a última reabertura.
function restricoesDitas(mensagens, daVez) {
  const falas = mensagens.filter((m) => m.texto && (m.dir === 'in' || m.dir === 'out'))
  let ditas = []
  let ultima = null
  let loja = ''
  falas.forEach((mensagem, i) => {
    const fala = normalizar(mensagem.texto)
    // "Já passou" em outra conversa não responde à alergia dita nesta.
    if (mensagem.conversaId !== falas[i - 1]?.conversaId) { ultima = null; loja = '' }
    if (mensagem.dir === 'out') { loja += `${fala} `; return }
    const curta = (fala.replace(RECHEIO, ' ').match(/\w+/g) ?? []).join(' ')
    if (BRINCOU.test(curta) || (PASSOU.test(curta) && (!loja || FALA_DE_SAUDE.test(loja)))) ditas = ditas.filter((dita) => dita !== ultima)
    // "Não tenho alergia, é intolerância a camarão" nega o nome, não o risco.
    else if (!falaDeRestricao(fala)) ditas = fala.split(/(?<=[.!?;,\n])/).reduce(desfazer, ditas)
    const forte = restricaoForte({ mensagens: [mensagem] })
    const vale = (forte || (daVez.has(mensagem) && falaDeRestricao(fala))) && !DE_FILA.test(fala)
    const dita = vale ? lerDita(mensagem, fala, falas.slice(i + 1).find((m) => m.dir === 'in'), forte) : null
    if (dita) ditas.push(dita)
    // Só risada não separa a declaração do "mentira" que vem depois.
    if (curta) { ultima = dita; loja = '' }
  })
  return ditas
}

const TAMANHO_DO_TRECHO = 90
function trechoDito({ texto }) {
  const partes = texto.split(/[.!?;,\n]+/).map((parte) => parte.trim()).filter(Boolean)
  const trecho = partes.find((parte) => restricaoForte({ mensagens: [{ dir: 'in', texto: parte }] })) ?? texto.trim()
  return trecho.length > TAMANHO_DO_TRECHO ? `${trecho.slice(0, TAMANHO_DO_TRECHO - 1).trimEnd()}…` : trecho
}
const comoFoiDito = ({ mensagem }) => `“${trechoDito(mensagem)}” (${dataHora(Date.parse(mensagem.em))})`

// Uma linha por dia com os itens que ainda não apareceram; alergia fora da lista de itens ("a corante") sai com a frase da
// cliente, uma vez só. O ano entra quando o dia já se repetiria.
const NOMEIA = new RegExp(`${SAUDE}\\s+(?:a|ao|aos|as|de|com)\\s+(\\w+)`)
const DIAS_SEM_ANO = 300
function linhasDeAntes(ditas, jaNaTela, hoje) {
  const linhas = new Map()
  for (const dita of ditas) {
    const em = Date.parse(dita.mensagem.em)
    const dia = diasDeCalendarioEntre(em, hoje) > DIAS_SEM_ANO ? dataHora(em).slice(0, 10) : diaMes(dita.mensagem.em)
    const frase = dita.itens.length === 0 ? trechoDito(dita.mensagem) : ''
    const itens = (frase ? [NOMEIA.exec(dita.fala)?.[1] ?? SAUDE] : dita.itens).filter((nome) => !jaNaTela.has(nome))
    if (itens.length === 0) continue
    itens.forEach((nome) => jaNaTela.add(nome))
    const linha = linhas.get(dia + frase) ?? { dia, frase, itens: [], detalhe: comoFoiDito(dita) }
    linha.itens.push(...itens)
    linhas.set(dia + frase, linha)
  }
  return [...linhas.values()].map(({ dia, frase, itens, detalhe }) => ({
    texto: frase ? `Dito em ${dia}: “${frase}”. Confira os ingredientes` : `Sem ${nomeDosItens(itens)} (dito em ${dia}): confira os ingredientes`,
    detalhe,
  }))
}

// Com mais de dois itens a faixa só dá o nome dos dois primeiros: a alergia declarada, depois "não pode" e por fim "sem ovo".
const ordemDoNome = ({ forte, fala }) => (forte ? 0 : /\bsem\b/.test(fala) ? 2 : 1)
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
  const ditos = [...new Set([...agora].sort((a, b) => ordemDoNome(a) - ordemDoNome(b)).flatMap((dita) => dita.itens))]
  // Sem item nas falas firmes, vale a leitura da fila: a faixa não diz menos do que ela.
  const itens = ditos.length > 0 ? ditos : itensDaRestricao({ mensagens: [...daVez] })
  // Com item na linha de hoje, a alergia fora da lista ganha a própria linha.
  const semNome = itens.length > 0 ? agora.filter((dita) => dita.itens.length === 0 && NOMEIA.test(dita.fala)) : []
  return { agora, itens, antes: [...ditas.filter((dita) => !daVez.has(dita.mensagem)), ...semNome].reverse(), hoje: Date.parse(todas.at(-1)?.em) }
}

// As linhas da faixa: a de hoje e, embaixo, o que foi dito antes e a de hoje não cobre. `motivo` é o da fila.
export function linhasDeRestricao(leitura, motivo) {
  if (!leitura) return []
  const { agora, antes, hoje, itens } = leitura
  const daFila = motivo?.chave === 'restricao' ? motivo : null
  const atual = agora.length > 0 ? { detalhe: comoFoiDito(agora.at(-1)), ...avisoDeRestricao(nomeDosItens(itens)) } : daFila
  return [...(atual ? [{ texto: atual.texto, detalhe: atual.detalhe }] : []),
    ...linhasDeAntes(antes, new Set(atual ? itens : []), hoje)]
}

// Mesma pessoa: o mesmo contato no mesmo canal (também em revisão ou com outro cadastro) ou o mesmo cadastro. As mais novas
// primeiro; a própria conversa entra quando a tela não carregou o começo dela.
const CONVERSAS_LIDAS = 20
export function conversasDaPessoa(conversa, conversas = []) {
  if (!conversa || foraDeAlcance(conversa)) return []
  const outras = conversas.filter((c) => c.id !== conversa.id && ((conversa.contato && c.contato === conversa.contato && c.canal === conversa.canal)
    || (conversa.clienteId && c.clienteId === conversa.clienteId)))
    .sort((a, b) => Date.parse(b.ultimaEm) - Date.parse(a.ultimaEm)).slice(0, CONVERSAS_LIDAS)
  return conversa.temAnteriores ? [conversa, ...outras] : outras
}
