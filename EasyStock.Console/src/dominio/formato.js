// Formatação. Funções puras, sem React e sem dependência de outra camada.

// Fuso da loja, explícito (F07, item 8): a hora da tela e o "hoje" não dependem do
// fuso da máquina de quem abre o console.
export const FUSO = 'America/Sao_Paulo'

// ---------------------------------------------------------------------------
// Dinheiro (#2080): ESTE módulo é o único que formata e lê reais no console. O guard
// `ferramentas/verificar-reais.mjs` reprova `currency`, `toFixed(2).replace` e leitor próprio fora
// daqui. O campo (`componentes/moedaNoCampo.js`) espelha só o texto sem "R$", porque `componentes`
// não importa `dominio`; `prova-2080-reais.mjs` garante que os dois escrevem igual.
// ---------------------------------------------------------------------------
const REAIS = new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL' })
const SINAL_NEGATIVO = '−'

// "R$ 1.234,56". Negativo leva um sinal só, o menos de verdade colado ao "R$" ("−R$ 3,00"), e o que
// arredonda para zero não leva sinal ("-R$ 0,00" não existe). Sem valor (nulo) mostra "Sem valor".
export const moeda = (v) => {
  if (v == null) return 'Sem valor' // #2792: sem travessão em texto de tela
  const texto = REAIS.format(Math.abs(v))
  return v < 0 && /[1-9]/.test(texto) ? SINAL_NEGATIVO + texto : texto
}

// #3254: tabela estreita. Reais cheios a partir de R$ 1 ("R$ 1.029"); abaixo disso com centavos, para R$ 0,40 não virar R$ 0.
const REAIS_CHEIOS = new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL', maximumFractionDigits: 0 })
export const moedaCheia = (v) => (v == null || Math.abs(v) < 1 ? moeda(v) : REAIS_CHEIOS.format(v))

// O mesmo valor quando ele chega em centavos (frete, corrida, fechamento).
export const moedaDosCentavos = (centavos) => moeda(centavos == null ? null : centavos / 100)

// "1.234,56" (sem o "R$"): o que o campo mostra quando o valor volta escrito por inteiro e o que
// os formulários guardam no rascunho. Relê igual por `lerMoeda`/`lerReais`.
export const textoDosCentavos = (centavos) => (centavos == null
  ? ''
  : (centavos / 100).toLocaleString('pt-BR', { minimumFractionDigits: 2, maximumFractionDigits: 2 }))

// #2258 (auditoria G1): sempre HH:MM com dois pontos, no fuso da loja. `toLocaleTimeString` troca o
// separador conforme o navegador e o sistema ("16.23" apareceu em Canais).
export const horaCurta = (iso) => {
  const ms = new Date(iso).getTime()
  if (Number.isNaN(ms)) return ''
  const { horas, minutos } = partesNoFuso(ms)
  return `${String(horas).padStart(2, '0')}:${String(minutos).padStart(2, '0')}`
}

const DIA_DA_SEMANA = { Sun: 0, Mon: 1, Tue: 2, Wed: 3, Thu: 4, Fri: 5, Sat: 6 }
const PARTES = new Intl.DateTimeFormat('en-US', {
  timeZone: FUSO, hourCycle: 'h23', weekday: 'short',
  year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit',
})

// Relógio de parede da loja: ano, mês, dia, hora, minuto e dia da semana (0 = domingo).
export function partesNoFuso(ms) {
  const p = Object.fromEntries(PARTES.formatToParts(new Date(ms)).map(({ type, value }) => [type, value]))
  return {
    ano: Number(p.year), mes: Number(p.month), dia: Number(p.day),
    horas: Number(p.hour), minutos: Number(p.minute), diaDaSemana: DIA_DA_SEMANA[p.weekday],
  }
}

// Inverso de `partesNoFuso` (#1563): relógio de parede da loja -> instante em ms. Hora digitada
// na tela é hora da loja; `new Date('2026-10-08T09:30')` e `setHours` leem no fuso do aparelho.
// Dia, hora e minuto fora da faixa transbordam (dia 32 vira o dia 1 do mês seguinte).
export function instanteNoFuso({ ano, mes, dia, horas = 0, minutos = 0 }) {
  const parede = Date.UTC(ano, mes - 1, dia, horas, minutos)
  let ms = parede
  // Duas passadas: a segunda acerta a virada de um eventual horário de verão.
  for (let i = 0; i < 2; i += 1) {
    const p = partesNoFuso(ms)
    ms -= Date.UTC(p.ano, p.mes - 1, p.dia, p.horas, p.minutos) - parede
  }
  return ms
}

// #1600: o dia e a hora de parede que o domínio calcula são os DA LOJA. `setHours` no lugar disto
// lê o fuso do aparelho: depois das 21 h de Brasília o UTC já é amanhã, e em Tóquio é amanhã desde
// o meio-dia. `ms` aceita instante em ms ou ISO; data inválida dá NaN, como o `setHours` dava
// (`partesNoFuso` lançaria e derrubaria a tela por um registro sem data).
export const noDiaDaLojaAs = (ms, horas = 0, minutos = 0) => {
  if (Number.isNaN(new Date(ms).getTime())) return NaN
  const { ano, mes, dia } = partesNoFuso(ms)
  return instanteNoFuso({ ano, mes, dia, horas, minutos })
}
export const inicioDoDiaNoFuso = (ms) => noDiaDaLojaAs(ms)
// Dias de calendário da loja entre dois instantes (0 = mesmo dia, 1 = ontem).
export const diasDeCalendarioEntre = (de, ate) => Math.round((inicioDoDiaNoFuso(ate) - inicioDoDiaNoFuso(de)) / 86400000)

// "2026-09-30" do dia da loja, não do UTC (depois das 21 h o UTC já é amanhã).
// Só os dígitos de um texto (telefone, CEP, CPF); nulo vira ''. Uma cópia só (#3767).
export const soDigitos = (valor) => String(valor ?? '').replace(/\D/g, '')

// O número como o campo o recebe: vírgula no decimal e sem ponto de milhar ("1500", "1,125"). `String(1.125)` escreveria
// "1.125", que também se lê como mil cento e vinte e cinco (#4129).
export const decimalBr = (n) => String(n).replace('.', ',')

export const dataIsoNoFuso = (ms) => {
  const { ano, mes, dia } = partesNoFuso(ms)
  return `${ano}-${String(mes).padStart(2, '0')}-${String(dia).padStart(2, '0')}`
}

export const somarDiasIso = (data, quantidade) =>
  new Date(new Date(`${data}T12:00:00Z`).getTime() + quantidade * 86400000).toISOString().slice(0, 10)

// Hora em mono sem dois-pontos ("12h30"), para o contexto do cartão do Balcão
// (seção 1, rodada 5) e o sininho. Mesma conta de `horaComH` em dominio/lembrete.js,
// exportada aqui porque os dois passam a precisar dela.
export const horaMono = (ms) => {
  const { horas, minutos } = partesNoFuso(ms)
  return `${horas}h${String(minutos).padStart(2, '0')}`
}

// #2185 (F27): nota, post-it e histórico no fuso da casa, o mesmo do balão ao lado (#1600). O aparelho da
// atendente pode estar em outro fuso.
export const diaMesHora = (iso) =>
  new Date(iso).toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit', timeZone: FUSO })

export const diaMes = (iso) =>
  new Date(iso).toLocaleDateString('pt-BR', { day: '2-digit', month: '2-digit', timeZone: FUSO })

export const dataHora = (ms) =>
  new Date(ms).toLocaleString('pt-BR', {
    day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', timeZone: FUSO,
  })

// "maio de 2026": mesmo formato de `cliente.desde` na ficha (rodada 10, item
// P1.4). Fonte única para quem precisar marcar desde quando o cadastro é
// cliente, em vez de cada chamador escrever a própria conta de mês por
// extenso.
export const mesPorExtenso = (ms) =>
  new Date(ms).toLocaleDateString('pt-BR', { month: 'long', year: 'numeric', timeZone: FUSO })

// "2026-11-01" -> "1 de novembro de 2026" (#2553, Q09): o leitor de tela lia a data ISO na legenda.
export const dataPorExtenso = (iso) =>
  new Date(`${iso}T12:00:00Z`).toLocaleDateString('pt-BR', { day: 'numeric', month: 'long', year: 'numeric', timeZone: 'UTC' })

export function haQuantoTempo(iso, agora) {
  const minutos = Math.floor((agora - new Date(iso).getTime()) / 60000)
  if (minutos < 1) return 'agora'
  if (minutos < 60) return minutos + ' min'
  const horas = Math.floor(minutos / 60)
  if (horas < 24) return horas + ' h'
  return Math.floor(horas / 24) + ' d'
}

// #2303: a idade de um aviso do sino, por extenso. Sem data válida devolve null: melhor não dizer do
// que inventar que é novo.
export function idadeDoAviso(iso, agora) {
  const instante = iso ? new Date(iso).getTime() : NaN
  if (Number.isNaN(instante)) return null
  const minutos = Math.floor((agora - instante) / 60000)
  if (minutos < 1) return 'agora'
  if (minutos < 60) return `há ${minutos} min`
  const horas = Math.floor(minutos / 60)
  if (horas < 24) return `há ${horas} h`
  const dias = Math.floor(horas / 24)
  return dias === 1 ? 'há 1 dia' : `há ${dias} dias`
}

// Rodada 2 · plural. "1 porções" é o tipo de descuido que faz a tela parecer
// rascunho, e aparece em toda contagem do painel de entregas.
export const plural = (n, singular, plural_) => n + ' ' + (n === 1 ? singular : plural_)
// Lista em português: vírgula entre os primeiros e "e" antes do último. Existe
// para nenhuma tela montar "a, b, c" e ler como fala de robô.
export function listaEmPortugues(itens) {
  if (itens.length === 0) return ''
  if (itens.length === 1) return itens[0]
  return `${itens.slice(0, -1).join(', ')} e ${itens.at(-1)}`
}

// ---------------------------------------------------------------------------
// Rodada 5 · passo zero da direção visual (seção 8). Formatos novos que o
// Balcão, a Ficha e a Cobrança vão usar. Tudo puro, tempo e texto chegam por
// parâmetro, ninguém aqui olha Date.now().
// ---------------------------------------------------------------------------

// Duração por extenso (seção 1): "agora", "8 min", "1 h 12", "23 h", "2 d".
// Minuto cru acima de 59 nunca mais aparece em lugar nenhum da tela.
export function duracao(ms) {
  const minutos = Math.max(0, Math.round(ms / 60000))
  if (minutos < 1) return 'agora'
  if (minutos < 60) return minutos + ' min'
  const horas = Math.floor(minutos / 60)
  if (horas < 24) {
    const resto = minutos % 60
    return resto > 0 ? `${horas} h ${resto}` : `${horas} h`
  }
  return Math.floor(horas / 24) + ' d'
}

// Moeda guardada em centavos por dentro (seção 4): a tela só vê o texto
// formatado, "R$ 1.234,56".
export const mascaraMoeda = (centavos) => moeda((centavos ?? 0) / 100)

// Acima disto o campo de moeda avisa em vez de aceitar (seção 4):
// "Valor alto demais" em --erro, no lugar do valor.
export const LIMITE_MOEDA_CENTAVOS = 9999999
export const moedaAltaDemais = (centavos) => (centavos ?? 0) > LIMITE_MOEDA_CENTAVOS

// Cola de "68,5", "68.50" ou "R$ 68,50": o último separador (vírgula ou
// ponto) é o decimal, o resto é parte inteira. Sem separador nenhum, o
// texto inteiro é reais cheios ("68" vira R$ 68,00).
// #1510: um só tipo de separador seguido de exatamente 3 dígitos é milhar
// ("R$ 1.500" é mil e quinhentos, não R$ 1,50), salvo parte inteira zero.
export function lerMoeda(texto) {
  const semSimbolo = String(texto ?? '').replace(/[^\d.,]/g, '')
  if (!semSimbolo) return 0
  const posSeparador = Math.max(semSimbolo.lastIndexOf(','), semSimbolo.lastIndexOf('.'))
  if (posSeparador === -1) return Math.round(Number(semSimbolo) * 100)
  const outroSeparador = semSimbolo[posSeparador] === ',' ? '.' : ','
  const ehMilhar = !semSimbolo.includes(outroSeparador)
    && /^\d{3}$/.test(semSimbolo.slice(posSeparador + 1))
    && /[1-9]/.test(semSimbolo.slice(0, posSeparador))
  if (ehMilhar) return Number(semSimbolo.replace(/[.,]/g, '')) * 100
  const inteiro = semSimbolo.slice(0, posSeparador).replace(/[.,]/g, '')
  const decimal = (semSimbolo.slice(posSeparador + 1).replace(/[.,]/g, '') + '00').slice(0, 2)
  return Number(inteiro || '0') * 100 + Number(decimal || '0')
}

// #2080: a leitura que os formulários validam (zona, faixa de frete, corrida, porção). É o `lerMoeda`
// acima, mais o que o campo já filtra antes: texto sem número ("", "abc") é NaN, para o formulário
// avisar em vez de gravar zero, e o menos é respeitado, para a regra de "não pode ser negativo"
// falar. Devolve centavos.
export function lerReais(texto) {
  const escrito = String(texto ?? '')
  if (!/\d/.test(escrito)) return NaN
  const centavos = lerMoeda(escrito)
  return centavos > 0 && /^[^\d]*-/.test(escrito) ? -centavos : centavos
}

// O rascunho de um formulário guarda o reais como o texto que a tela escreve; o `CampoReais` quer
// centavos (nulo = vazio). Esta é a ponte: `centavosDoTexto` lê, `textoDosCentavos` devolve.
export const centavosDoTexto = (texto) => {
  const centavos = lerReais(texto)
  return Number.isNaN(centavos) ? null : centavos
}

// Telefone (seção 2, cadastro rápido): celular "(11) 98765-4321", fixo
// "(11) 3456-7890". Guarda só dígitos por dentro, formata na leitura.
export function mascaraTelefone(valor) {
  const digitos = String(valor ?? '').replace(/\D/g, '').slice(0, 11)
  if (digitos.length <= 2) return digitos ? `(${digitos}` : ''
  const ddd = digitos.slice(0, 2)
  const resto = digitos.slice(2)
  if (resto.length <= 4) return `(${ddd}) ${resto}`
  const tamanhoLinha = digitos.length <= 10 ? 4 : 5
  return `(${ddd}) ${resto.slice(0, tamanhoLinha)}-${resto.slice(tamanhoLinha)}`
}

// Telefone E.164 do Brasil como a API devolve ("+5511987654321") na máscara da tela (#1430).
export const telefoneDoE164 = (e164) =>
  mascaraTelefone(String(e164 ?? '').replace(/\D/g, '').replace(/^55(?=\d{10,11}$)/, ''))

// CEP (seção 2): "05433-001".
export function mascaraCep(valor) {
  const digitos = String(valor ?? '').replace(/\D/g, '').slice(0, 8)
  return digitos.length <= 5 ? digitos : `${digitos.slice(0, 5)}-${digitos.slice(5)}`
}

// Faixa de CEP da zona de frete (#1474): "05500-000 a 05599-999", não os oito dígitos crus.
export const faixaDeCep = (inicio, fim) => `${mascaraCep(inicio)} a ${mascaraCep(fim)}`

// O complemento como se lê: só o número solto ganha "apto"; "ap 39", "bloco B" e "casa 2" já dizem o que são.
export function complementoNaTela(valor) {
  const texto = String(valor ?? '').trim()
  return /^\d+(?![\dºª°])/.test(texto) ? `apto ${texto}` : texto
}

// Endereço em string só, formato da massa: "Rua X, 412, apto 71, Bairro,
// CEP" (seção 2). `partesDoEndereco` separa para o cadastro rápido editar
// campo a campo; `enderecoDasPartes` junta de volta na mesma ordem.
// #1936: cidade e UF no fim ("São Paulo", "São Paulo - SP", "SP") não são bairro. A loja entrega só
// na própria cidade, então elas saem do texto antes de achar o bairro.
// #1991-3: e voltam em `cidade` e `uf` para o cadastro gravar (antes eram descartadas). São Paulo é SP.
const CIDADE_OU_UF = /^(s[aã]o paulo(\s*[-/]\s*sp)?|sp)$/i
const SO_UF = /^sp$/i
// #1989: endereço colado do WhatsApp. Hífen ou travessão entre espaços separa como a vírgula
// ("Rua Harmonia, 300 - Vila Madalena - 05435-000"); o hífen do CEP e o de nome próprio não têm
// espaço em volta. O CEP pode vir com o prefixo "CEP" ("CEP 05416-000", "CEP: 05416000").
export const SEPARADOR = /\s*,\s*|\s+[-–—]\s+/
const CEP_NO_FIM = /^(?:cep[:.]?\s*)?(\d{5}-?\d{3})$/i

export function partesDoEndereco(texto) {
  if (!texto) return { rua: '', numero: '', complemento: '', bairro: '', cep: '', cidade: '', uf: '' }
  const partes = texto.trim().split(SEPARADOR).filter(Boolean)
  const cep = CEP_NO_FIM.exec(partes.at(-1) ?? '')?.[1] ?? ''
  if (cep) partes.pop()
  let cidade = ''
  let uf = ''
  while (partes.length > 2 && CIDADE_OU_UF.test(partes.at(-1) ?? '')) {
    if (!SO_UF.test(partes.pop())) cidade = 'São Paulo'
    uf = 'SP'
  }
  const bairro = partes.pop() ?? ''
  const rua = partes.shift() ?? ''
  const numero = partes[0] && /^\d/.test(partes[0]) ? partes.shift() : ''
  return { rua, numero, complemento: partes.join(', '), bairro, cep, cidade, uf }
}

export const enderecoDasPartes = ({ rua, numero, complemento, bairro, cep }) =>
  [rua, numero, complemento, bairro, cep].filter(Boolean).join(', ')

// Rótulo do dia para o separador do fio da conversa (achado 8, pendência 18
// da banca 64): "Hoje", "Ontem" ou a data por extenso, sempre contra o dia de
// `agora` (o relógio simulado da tela), nunca o dia real da máquina. #1600: dia da loja.
export function rotuloDoDia(iso, agora) {
  const diffDias = diasDeCalendarioEntre(iso, agora)
  if (diffDias === 0) return 'Hoje'
  if (diffDias === 1) return 'Ontem'
  return new Date(iso).toLocaleDateString('pt-BR', { day: '2-digit', month: 'long', timeZone: FUSO })
}

// Data de calendário "2026-10-12" -> "seg, 12/10" (#1474). Só a data, sem hora nem fuso: o dia
// da semana sai da própria data em UTC, então nunca escorrega para o dia anterior.
const DIA_DA_SEMANA_CURTO = ['dom', 'seg', 'ter', 'qua', 'qui', 'sex', 'sáb']
export function dataCurtaComSemana(iso) {
  const [ano, mes, dia] = String(iso ?? '').slice(0, 10).split('-').map(Number)
  if (!ano || !mes || !dia) return iso ?? ''
  const semana = DIA_DA_SEMANA_CURTO[new Date(Date.UTC(ano, mes - 1, dia)).getUTCDay()]
  return `${semana}, ${String(dia).padStart(2, '0')}/${String(mes).padStart(2, '0')}`
}
