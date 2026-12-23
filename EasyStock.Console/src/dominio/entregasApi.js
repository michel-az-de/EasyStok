// Entregas no modo API (F04). Regras puras sobre o que a API devolve: pedidos
// do KDS (S19, com endereço e aprovação da S12/S14) e viagens da S44. Nada de
// rede aqui; quem busca é `infra/api/entregasApi.js`.
import { faixaDeHorarios, minutosDoDia } from './entrega'
import { dataIsoNoFuso, horaCurta, lerReais, moeda, soDigitos, textoDosCentavos } from './formato'
import { normalizarBusca } from './respostas'

// Status que a gaveta pede ao KDS: aprovação manual, pronto e em rota.
export const STATUS_KDS_ENTREGAS = 'aguardando_aprovacao_baba,pronto,saiu_para_entrega'

// #1440: o dia inteiro do roteiro, do pedido que acabou de chegar ao que já foi entregue.
// Rascunho e cancelado não são entrega.
export const STATUS_KDS_DIA = [
  'aguardando_pagamento', 'aguardando_aprovacao_baba', 'aprovado_baba', 'aguardando', 'preparando', 'pronto',
  'saiu_para_entrega', 'entregue',
].join(',')

const ROTULO_SITUACAO = { Montando: 'Montando', EmRota: 'Em rota', Concluida: 'Concluída', Desfeita: 'Desfeita' }
export const rotuloSituacaoViagem = (situacao) => ROTULO_SITUACAO[situacao] ?? situacao

export const TIPOS_ENTREGADOR = [
  { valor: 'Motoboy', rotulo: 'Motoboy' },
  { valor: 'Plataforma', rotulo: 'Plataforma' },
  { valor: 'Proprio', rotulo: 'Próprio' },
]

// Lista única das empresas de entrega (D-13). `local` é o código do despacho de demonstração (`dominio/despacho.js`),
// que deriva a sua lista daqui; quem não tem `local` não existe lá.
export const EMPRESAS_ENTREGADOR = [
  { valor: 'Propria', local: 'propria', rotulo: 'Própria' },
  { valor: 'NoveNove', local: '99', rotulo: '99' },
  { valor: 'Lalamove', local: 'lalamove', rotulo: 'Lalamove' },
  { valor: 'Uber', rotulo: 'Uber' },
  { valor: 'Ifood', local: 'ifood', rotulo: 'iFood Entregas' },
  { valor: 'Outra', local: 'outra', rotulo: 'Outra' },
]

export const rotuloEmpresaEntregador = (valor) =>
  (valor ? EMPRESAS_ENTREGADOR.find((e) => e.valor === valor)?.rotulo ?? valor : null)

export const DIAS_DA_SEMANA = ['Domingo', 'Segunda', 'Terça', 'Quarta', 'Quinta', 'Sexta', 'Sábado']

const MOTIVOS_APROVACAO = { fora_de_area: 'Entrega fora da área' }
// #1474 (R7): recusar cancela, estorna e avisa o cliente num toque só; a tela pergunta antes.
// #1899: `pedido` já vem nomeado ("Comanda 12" ou "Pedido 76A32A4D", `nomeDoPedido().frase`).
export const confirmacaoDaRecusa = (pedido, nome) =>
  `Recusar ${pedido} de ${nome}? O pedido é cancelado, o pagamento volta ao cliente e ele recebe aviso.`

export const motivoDaAprovacao = (motivo) => (motivo ? MOTIVOS_APROVACAO[motivo] ?? motivo : 'Aprovação manual')

// Recarrega no `ready` (a API não tem replay) e a cada evento de pedido do SSE (S18).
export const recarregaEntregasCom = (evento) => evento === 'ready' || evento.startsWith('pedido.')

// #1577: entregadores, janelas e bloqueios são cadastro e quase não mudam; relê-los a cada evento de
// pedido eram 3 GETs a mais por recarga. Voltam quando a leitura é inteira (montagem, `ready`, ação
// que mexe no cadastro), quando o dia do roteiro mudou e, por garantia, quando a última leitura passa
// de 5 min: o cadastro pode ter sido mexido em outro aparelho, e o `ready` só vem a cada login.
export const VALIDADE_DO_CADASTRO_MS = 5 * 60000
export const releCadastroDeEntregas = ({ soOperacao, dia, cadastro, agora }) =>
  !soOperacao || !cadastro || cadastro.dia !== dia || agora - cadastro.lidoEm >= VALIDADE_DO_CADASTRO_MS

// #1434: sem pedidos e com erro, a primeira carga falhou; não fica "Carregando" para sempre.
export const situacaoDaLista = (pedidos, erro) => {
  if (pedidos !== null) return 'pronta'
  return erro ? 'falhou' : 'carregando'
}

// Divide em painéis. Pedido pronto que já está numa viagem montando não aparece
// de novo solto; viagens concluídas e desfeitas saem da tela do dia.
// #2276 (08·5): viagem montando sem pedido é do dia em que foi criada; a de outro dia some quando o dia vira.
// A referência é `hoje` (default: agora), não o dia escolhido na tela. `criadaEm` ausente ou inválido não esconde.
const diaDaCriacao = (criadaEm) => {
  const ms = Date.parse(criadaEm)
  return Number.isFinite(ms) ? dataIsoNoFuso(ms) : null
}
export function paineisDeEntregas(pedidos, viagens, hoje = dataIsoNoFuso(Date.now())) {
  const lista = pedidos ?? []
  const vs = viagens ?? []
  const deOutroDiaESemPedido = (v) => {
    const criada = diaDaCriacao(v.criadaEm)
    return v.paradas.length === 0 && criada !== null && criada !== hoje
  }
  const montando = vs.filter((v) => v.situacao === 'Montando' && !deOutroDiaESemPedido(v))
  const emViagem = new Set(montando.flatMap((v) => v.paradas.map((p) => p.pedidoId)))
  return {
    aprovacao: lista.filter((p) => p.status === 'aguardando_aprovacao_baba'),
    prontos: lista.filter((p) => p.status === 'pronto' && !emViagem.has(p.id)),
    montando,
    emRota: vs.filter((v) => v.situacao === 'EmRota'),
  }
}

// J2 (#1990), item 3: sem entregador cadastrado a viagem ficava parada. A escolha "Entrega própria
// (sem cadastro)" usa um entregador da casa com esse nome, cadastrado na primeira vez que se usa.
export const ENTREGA_PROPRIA = 'entrega-propria'
const NOME_ENTREGA_PROPRIA = 'Entrega própria'
export const CORPO_ENTREGA_PROPRIA = {
  nome: NOME_ENTREGA_PROPRIA, tipo: 'Proprio', empresa: 'Propria', telefone: null, veiculo: null, placa: null,
}
export const entregadorDaEntregaPropria = (entregadores) =>
  (entregadores ?? []).find((e) => normalizarBusca(e.nome) === normalizarBusca(NOME_ENTREGA_PROPRIA)) ?? null

export const opcoesDeEntregador = (entregadores) => [
  { valor: '', rotulo: 'Sem entregador' },
  ...(entregadores ?? []).map((e) => ({ valor: e.id, rotulo: e.nome })),
  ...(entregadorDaEntregaPropria(entregadores) ? [] : [{ valor: ENTREGA_PROPRIA, rotulo: `${NOME_ENTREGA_PROPRIA} (sem cadastro)` }]),
]

// RN-32: sem entregador resolvido, nenhum aviso sai. A API recusa; a tela avisa antes.
export function motivoDeSaida(viagem) {
  if (!viagem.entregadorId) return 'Escolha o entregador (ou "Entrega própria") antes de sair.'
  if (viagem.paradas.length === 0) return 'Ponha ao menos um pedido na viagem.'
  return null
}

const hora = (h) => (h.length === 5 ? `${h}:00` : h)
// Distância (km) e fator de rota. Reais NÃO passam por aqui: todo valor em dinheiro lê por `lerReais`.
const numero = (v) => Number(String(v).replace(',', '.'))

// S45: corpos no formato dos inputs da API (`JanelaEntregaInput`, `FreteZonaInput`, `BloqueioEntregaInput`).
export const corpoJanela = (f) => ({
  diaDaSemana: Number(f.diaDaSemana),
  horaInicio: hora(f.horaInicio),
  horaFim: hora(f.horaFim),
  capacidadeMaxima: Number(f.capacidadeMaxima),
  label: f.label.trim(),
})

export function corpoZona(f) {
  const porCep = f.cobertura === 'cep'
  return {
    label: f.label.trim(),
    valor: lerReais(f.valor) / 100,
    tempoEstimadoMinutos: Number(f.tempoEstimadoMinutos),
    ordem: Number(f.ordem),
    cepInicio: porCep ? soDigitos(f.cepInicio) : null,
    cepFim: porCep ? soDigitos(f.cepFim) : null,
    bairros: porCep ? null : f.bairros.split(',').map((b) => b.trim()).filter(Boolean),
  }
}

export const corpoBloqueio = (f) => ({
  data: f.data,
  motivo: f.motivo.trim(),
  janelaEspecificaId: f.janelaEspecificaId || null,
})

// #1440: o formulário de janela marca vários dias de uma vez; a API guarda uma janela por dia
// da semana, então sai um corpo por dia. Sem nome, a janela leva a própria faixa.
const diasOrdenados = (dias) => [...new Set((dias ?? []).map(Number))].sort((a, b) => a - b)

// #1776 (item 21): bloqueios de hoje a um ano, o mesmo limite que a API aceita na criação (o
// bloqueio além de 60 dias entrava e sumia da lista).
export const DIAS_BLOQUEIO = 365

// #1776 (item 20): mesmo teto da API (`JanelaEntrega.CapacidadeTeto`).
export const CAPACIDADE_TETO = 500

// #1776 (item 20): `janelas` e `propria` (id em edição) deixam a tela dizer antes da API que o
// horário cruza com outra janela do mesmo dia. Encostadas (12h a 14h e 14h a 16h) não cruzam.
export function erroDoFormularioJanela(f, janelas = [], propria = null) {
  const inicio = minutosDoDia(f.horaInicio)
  const fim = minutosDoDia(f.horaFim)
  if (inicio == null || fim == null) return 'Informe início e fim da janela.'
  if (fim <= inicio) return 'O fim da janela tem que vir depois do início.'
  const capacidade = Number(f.capacidadeMaxima)
  if (!Number.isInteger(capacidade) || capacidade < 1) return 'Capacidade tem que ser um número inteiro de 1 ou mais.'
  if (capacidade > CAPACIDADE_TETO) return `Uma janela aceita até ${CAPACIDADE_TETO} pedidos.`
  const dias = diasOrdenados(f.dias)
  if (dias.length === 0) return 'Escolha pelo menos um dia da semana.'
  // Como na API, nome e vagas de uma janela legada não exigem corrigir a sobreposição anterior.
  const original = (janelas ?? []).find((j) => j.id === propria)
  if (original && dias.length === 1 && dias[0] === original.diaDaSemana
    && inicio === minutosDoDia(String(original.horaInicio).slice(0, 5))
    && fim === minutosDoDia(String(original.horaFim).slice(0, 5))) return null
  const cruza = (janelas ?? []).find((j) => j.id !== propria && dias.includes(j.diaDaSemana)
    && minutosDoDia(String(j.horaInicio).slice(0, 5)) < fim && inicio < minutosDoDia(String(j.horaFim).slice(0, 5)))
  if (cruza) {
    const faixa = faixaDeHorarios(String(cruza.horaInicio).slice(0, 5), String(cruza.horaFim).slice(0, 5))
    return `Já existe a janela de ${DIAS_DA_SEMANA[cruza.diaDaSemana]} ${faixa}, que cruza com este horário.`
  }
  return null
}

export const corposJanela = (f) => {
  const label = f.label?.trim() || faixaDeHorarios(f.horaInicio, f.horaFim)
  return diasOrdenados(f.dias).map((diaDaSemana) => corpoJanela({ ...f, diaDaSemana, label }))
}

// Janela da API -> campos do formulário de edição (um dia só: cada janela é de um dia).
// #1776 (item 20): nome igual à própria faixa é o nome automático; vem vazio para acompanhar o
// horário novo (antes a janela editada de 12h para 13h seguia chamada "12h00 às 14h00").
export const camposDaJanela = (j) => {
  const horaInicio = String(j.horaInicio).slice(0, 5)
  const horaFim = String(j.horaFim).slice(0, 5)
  const label = j.label ?? ''
  return {
    dias: [j.diaDaSemana], horaInicio, horaFim, capacidadeMaxima: String(j.capacidadeMaxima),
    label: label === faixaDeHorarios(horaInicio, horaFim) ? '' : label,
  }
}

// #1776 (item 22): zona da API -> campos do formulário (o mesmo da criação).
export const camposDaZona = (z) => ({
  label: z.label ?? '',
  valor: z.valor == null ? '' : textoDosCentavos(Math.round(Number(z.valor) * 100)),
  tempoEstimadoMinutos: String(z.tempoEstimadoMinutos ?? ''),
  ordem: String(z.ordem ?? 0),
  cobertura: z.cepInicio ? 'cep' : 'bairros',
  cepInicio: z.cepInicio ?? '',
  cepFim: z.cepFim ?? '',
  bairros: (z.bairros ?? []).join(', '),
})

// #1776 (item 22): faixa de CEP ou bairro que outra zona ativa já cobre. Não bloqueia (a ordem
// decide qual vale), só avisa: "Centro" em duas zonas costuma ser engano.
export function avisoDeSobreposicao(f, zonas, propria = null) {
  const outras = (zonas ?? []).filter((z) => z.id !== propria && z.ativa)
  if (f.cobertura === 'cep') {
    const ini = Number(soDigitos(f.cepInicio))
    const fim = Number(soDigitos(f.cepFim))
    if (!ini || !fim) return null
    const z = outras.find((o) => o.cepInicio && Number(o.cepInicio) <= fim && ini <= Number(o.cepFim))
    return z ? `Esta faixa cruza com a zona ${z.label}. Vale a de menor ordem.` : null
  }
  const meus = new Set(String(f.bairros ?? '').split(',').map(normalizarBusca).filter(Boolean))
  for (const o of outras) {
    const repetido = (o.bairros ?? []).find((b) => meus.has(normalizarBusca(b)))
    if (repetido) return `${repetido} já está na zona ${o.label}. Vale a de menor ordem.`
  }
  return null
}

// I2.2 (#1651): frete por distância. A tela fala km e reais; a API (`FreteRaioInput`), metros e
// centavos. O endereço da cozinha não volta da API (só a coordenada fica gravada): em branco no
// formulário quer dizer "manter a cozinha atual".
const FAIXA_VAZIA = { ateKm: '', valor: '' }
const decimalBr = (n) => String(n).replace('.', ',')
const emMetros = (km) => Math.round(numero(km) * 1000)
const emCentavos = (valor) => lerReais(valor)
const preenchido = (v) => String(v ?? '').trim() !== ''
const faixasPreenchidas = (f) => (f.faixas ?? []).filter((x) => preenchido(x.ateKm) || preenchido(x.valor))

export function formularioDoFreteRaio(config) {
  if (!config?.configurado) return { cep: '', numero: '', raioKm: '', gratisKm: '0', fatorRota: '1,4', faixas: [{ ...FAIXA_VAZIA }] }
  const faixas = (config.faixas ?? []).map((x) => ({
    ateKm: decimalBr(x.ateMetros / 1000), valor: textoDosCentavos(x.valorCentavos),
  }))
  return {
    cep: '', numero: '',
    raioKm: decimalBr(config.raioMaxMetros / 1000),
    gratisKm: decimalBr(config.faixaGratisMetros / 1000),
    fatorRota: decimalBr(config.fatorRota),
    faixas: faixas.length ? faixas : [{ ...FAIXA_VAZIA }],
  }
}

// As mesmas regras do `ConfigurarFreteRaioUseCase`, ditas antes de chamar a API.
export function erroDoFormularioFreteRaio(f, cozinhaGravada) {
  const cep = soDigitos(f.cep)
  if (!cep && !preenchido(f.numero)) {
    if (!cozinhaGravada) return 'Informe o CEP e o número da cozinha.'
  } else {
    if (cep.length !== 8) return 'CEP da cozinha inválido. Informe os 8 dígitos.'
    if (!preenchido(f.numero)) return 'Informe o número do endereço da cozinha.'
  }
  const raio = emMetros(f.raioKm)
  if (!(raio > 0)) return 'O raio máximo deve ser maior que zero.'
  const gratis = emMetros(f.gratisKm)
  if (!(gratis >= 0 && gratis <= raio)) return 'A distância com frete grátis deve ficar entre zero e o raio máximo.'
  const fator = numero(f.fatorRota)
  if (!(fator >= 1 && fator <= 3)) return 'O fator de rota deve ficar entre 1 e 3.'

  let alcance = gratis
  for (const faixa of faixasPreenchidas(f)) {
    const ate = emMetros(faixa.ateKm)
    if (!(ate > 0)) return 'Informe até quantos km vai cada faixa.'
    if (!preenchido(faixa.valor) || !(emCentavos(faixa.valor) >= 0)) return 'Informe o valor de cada faixa.'
    if (ate <= gratis) return 'Cada faixa precisa começar depois da distância com frete grátis.'
    if (ate <= alcance) return 'As faixas devem estar em ordem crescente de distância, sem repetir.'
    alcance = ate
  }
  return alcance < raio ? 'As faixas precisam alcançar o raio máximo de entrega.' : null
}

export const corpoFreteRaio = (f) => ({
  cep: soDigitos(f.cep) || null,
  numero: String(f.numero ?? '').trim() || null,
  raioMaxMetros: emMetros(f.raioKm),
  faixaGratisMetros: emMetros(f.gratisKm),
  fatorRota: numero(f.fatorRota),
  faixas: faixasPreenchidas(f).map((x) => ({ ateMetros: emMetros(x.ateKm), valorCentavos: emCentavos(x.valor) })),
})

// #3545: desconto no primeiro pedido pelo site (`api/minha-vitrine/configuracao`). O formulário mostra só
// o que a API devolveu; vazio ou 0 desliga (a API limpa a data); ligado, a data é obrigatória.
export const formularioDoDesconto = (c) => ({
  percentual: c?.percentual == null ? '' : decimalBr(c.percentual),
  ate: c?.ate ? String(c.ate).slice(0, 10) : '',
})

// O percentual vale pelo TEXTO digitado: só dígitos, com até 2 casas depois de vírgula ou ponto. `Number`
// aceitaria "1.000" (1), "0x10" (16) e "1e1" (10); aqui isso é recusado antes de virar número.
const PERCENTUAL_VALIDO = /^\d{1,3}([.,]\d{1,2})?$/u
const percentualDigitado = (f) => String(f.percentual ?? '').trim()

export function erroDoFormularioDesconto(f, hoje = dataIsoNoFuso(Date.now())) {
  const texto = percentualDigitado(f)
  if (texto === '') return null
  if (!PERCENTUAL_VALIDO.test(texto)) return 'Use um número como 10 ou 7,5, com no máximo 2 casas.'
  const percentual = numero(texto)
  if (!(percentual >= 0 && percentual <= 100)) return 'O percentual deve ficar entre 0 e 100.'
  if (percentual > 0 && !preenchido(f.ate)) return 'Informe até que data vale o desconto.'
  if (percentual > 0 && f.ate < hoje) return 'Essa data já passou.'
  return null
}

// Sempre os dois campos: campo nulo a API não muda, e a data só sai junto com o percentual 0.
export const corpoDesconto = (f) => {
  const texto = percentualDigitado(f)
  const percentual = texto === '' ? 0 : numero(texto)
  return { descontoPrimeiroPedidoPercentual: percentual, descontoPrimeiroPedidoAte: percentual > 0 ? f.ate : null }
}

// #3561: estado do desconto para o cartão do Início. `null` enquanto a configuração carrega; a data vale no próprio dia.
const dataBr = (iso) => iso.split('-').reverse().join('/')
export function estadoDoDesconto(c, hoje = dataIsoNoFuso(Date.now())) {
  if (c == null) return null
  if (!(c.percentual > 0)) return { situacao: 'desligado', texto: 'Desligado' }
  const ate = c.ate ? String(c.ate).slice(0, 10) : ''
  const pct = decimalBr(c.percentual)
  if (!ate) return { situacao: 'ligado', texto: `Ligado: ${pct}% sem data limite` }
  if (ate < hoje) return { situacao: 'vencido', texto: `Venceu em ${dataBr(ate)}` }
  return { situacao: 'ligado', texto: `Ligado: ${pct}% até ${dataBr(ate)}` }
}

export const corpoTesteDeFrete = (f) => ({ cep: soDigitos(f.cep), numero: String(f.numero ?? '').trim() })

const emKm = (metros) =>
  `${(metros / 1000).toLocaleString('pt-BR', { minimumFractionDigits: 1, maximumFractionDigits: 1 })} km`

// Resultado do "Testar um endereço" (`FreteRaioTesteResult`) em texto de balcão.
export function resumoDoTesteDeFrete(r) {
  if (r.modo !== 'raio') return { tom: 'atencao', titulo: 'Vale a tabela de zonas', detalhe: r.motivo ?? '' }
  const rota = `${emKm(r.distanciaRotaMetros)} de rota${r.distanciaEstimada ? ' (estimada, sem rota medida)' : ''}`
  if (r.foraDeCobertura) return { tom: 'atencao', titulo: 'Fora do raio de entrega', detalhe: rota }
  // #1882: com a chave da Lalamove, o valor é a cotação de moto arredondada para cima no real.
  const origem = r.faixaId === 'lalamove' ? ' · cotação Lalamove de moto' : ''
  return { tom: 'ok', titulo: r.gratis ? 'Frete grátis' : `Frete de ${moeda(r.valorCentavos / 100)}`, detalhe: rota + origem }
}
// I9.2 (#1691): corrida pedida por fora (app da 99, da Lalamove, da Uber), anotada na viagem com o
// custo (`CorridaExternaBody` da API). Entregador próprio não é corrida externa.
export const EMPRESAS_DE_CORRIDA = EMPRESAS_ENTREGADOR.filter((e) => e.valor !== 'Propria')
export const CORRIDA_CUSTO_MAXIMO_CENTAVOS = 500000

export const empresaPadraoDaCorrida = (viagem, entregadores) => {
  const empresa = (entregadores ?? []).find((e) => e.id === viagem?.entregadorId)?.empresa
  return EMPRESAS_DE_CORRIDA.some((e) => e.valor === empresa) ? empresa : 'NoveNove'
}

// O custo lê como no caixa (`lerReais`): "18,90", "18.9", "R$ 18,90" e "1.234,56" valem o que dizem; o
// que não é número vira NaN e o formulário avisa.
export function erroDoFormularioCorrida(f) {
  const custo = lerReais(f.custo)
  if (Number.isNaN(custo)) return 'Informe o custo da corrida.'
  if (custo < 0) return 'O custo da corrida não pode ser negativo.'
  if (custo > CORRIDA_CUSTO_MAXIMO_CENTAVOS) return 'Custo acima de R$ 5.000,00. Confira o valor.'
  return null
}

export const corpoCorrida = (f) => ({
  provedor: f.empresa,
  custoCentavos: lerReais(f.custo),
  motorista: String(f.motorista ?? '').trim() || null,
})

export const formularioDaCorrida = (corrida) => ({
  empresa: corrida.provedor,
  custo: textoDosCentavos(corrida.custoCentavos),
  motorista: corrida.motorista ?? '',
})

// Viagem concluída sai do painel, mas a 99 muitas vezes só fecha o preço no fim: as concluídas do dia
// escolhido continuam à mão para anotar ou corrigir o custo.
export const viagensConcluidasNoDia = (viagens, dia) => (viagens ?? [])
  .filter((v) => v.situacao === 'Concluida' && v.concluidaEm && dataIsoNoFuso(Date.parse(v.concluidaEm)) === dia)

export const custoDasCorridas = (corridas) => (corridas ?? []).reduce((soma, c) => soma + (c.custoCentavos ?? 0), 0)

// #2162: corrida chamada pela API da Lalamove (`CorridaExternaResult` com `origem: 'Api'`). O status vem do
// provedor; a tela só mostra e oferece o que a Lalamove ainda aceita. #2168: cada status vira Selo (tom, ícone e
// texto, ADR-0063 D3) e uma das quatro etapas da linha do tempo.
const STATUS_CORRIDA = {
  Solicitando: { rotulo: 'Confirmando com a Lalamove', tom: 'neutro', icone: 'hourglass', etapa: 0 },
  ProcurandoMotorista: { rotulo: 'Procurando motorista', tom: 'alerta', icone: 'lupa', etapa: 1 },
  MotoristaACaminho: { rotulo: 'Motorista a caminho da cozinha', tom: 'marca', icone: 'moto', etapa: 2 },
  Coletada: { rotulo: 'Saiu para entrega', tom: 'marca', icone: 'package', etapa: 3 },
  Entregue: { rotulo: 'Entregue', tom: 'sucesso', icone: 'circle-check', etapa: 4 },
  Cancelada: { rotulo: 'Cancelada', tom: 'neutro', icone: 'circle-x', etapa: null },
  Rejeitada: { rotulo: 'Recusada pelos motoristas', tom: 'erro', icone: 'alerta', etapa: null },
  Expirada: { rotulo: 'Expirou sem motorista', tom: 'erro', icone: 'alerta', etapa: null },
  Falha: { rotulo: 'Não foi criada', tom: 'erro', icone: 'circle-x', etapa: null },
}
export const ETAPAS_CORRIDA = ['Motorista', 'A caminho', 'Coletou', 'Entregue']
export const VEICULOS_CORRIDA = [{ valor: 'Moto', rotulo: 'Moto' }, { valor: 'Carro', rotulo: 'Carro' }]
// Na Lalamove a gorjeta nova substitui a anterior e precisa ser maior (#2168): estes são totais, não acréscimos.
export const GORJETAS_CENTAVOS = [300, 500, 1000]
export const INTERVALO_CORRIDA_MS = 15000

export const corridaDaApi = (corrida) => corrida?.origem === 'Api'
export const statusDaCorrida = (corrida) =>
  STATUS_CORRIDA[corrida?.status] ?? { rotulo: corrida?.status ?? '', tom: 'neutro', icone: 'ajuda', etapa: null }
export const corridaEmCurso = (corridas) => (corridas ?? []).some((c) => corridaDaApi(c) && c.ativa)
export const corridaDaApiEmCurso = (corridas) => (corridas ?? []).find((c) => corridaDaApi(c) && c.ativa) ?? null

// "Chamar Lalamove" só faz sentido com a loja conectada, a viagem montando, um pedido só (uma parada por corrida,
// R7), o pedido pronto (R8, quando a tela sabe o status) e nenhuma corrida em curso. O motivo vira texto de apoio.
export function motivoSemChamada(viagem, corridas, conectada, pedido = null) {
  if (!conectada) return null
  if (viagem?.situacao !== 'Montando') return null
  if ((viagem.paradas ?? []).length !== 1) return 'A Lalamove leva um pedido por vez: deixe uma parada só nesta viagem para chamar.'
  if (corridaEmCurso(corridas)) return null
  if (pedido?.status && pedido.status !== 'pronto') return 'O pedido ainda não está pronto. Chame a Lalamove quando ele sair da cozinha.'
  return ''
}
export const podeChamarLalamove = (viagem, corridas, conectada, pedido) => motivoSemChamada(viagem, corridas, conectada, pedido) === ''

export const validadeDaCotacao = (cotacao, agoraMs) =>
  Math.max(0, Math.floor((Date.parse(cotacao?.expiraEm ?? '') - agoraMs) / 1000)) || 0
export const cotacaoVencida = (cotacao, agoraMs) => validadeDaCotacao(cotacao, agoraMs) === 0
// "4:05" de 245 s. Abaixo de um minuto a contagem ganha o tom de alerta na tela.
export const relogioDaCotacao = (segundos) => `${Math.floor(segundos / 60)}:${String(segundos % 60).padStart(2, '0')}`

export const distanciaDaCotacao = (cotacao) => (cotacao?.distanciaMetros
  ? `${(cotacao.distanciaMetros / 1000).toLocaleString('pt-BR', { maximumFractionDigits: 1 })} km` : null)
export const resumoDaCotacao = (cotacao) => [moeda(cotacao.valorCentavos / 100), distanciaDaCotacao(cotacao)].filter(Boolean).join(' · ')

export const motoristaDaCorrida = (corrida) => [corrida.motorista, corrida.motoristaPlaca].filter(Boolean).join(' · ')
export const iniciaisDoMotorista = (nome) => String(nome ?? '').trim().split(/\s+/).filter(Boolean)
  .slice(0, 2).map((p) => p[0].toUpperCase()).join('')

// Gorjetas que a Lalamove ainda aceita: só total maior que o já dado.
export const gorjetasDaCorrida = (corrida) => GORJETAS_CENTAVOS
  .map((centavos) => ({ centavos, disponivel: centavos > (corrida?.gorjetaCentavos ?? 0) }))

// O link de rastreio vem do provedor: só https vira link (javascript: ou http não entram no href).
export const linkDeRastreio = (corrida) => (/^https:\/\/\S+$/i.test(corrida?.linkRastreio ?? '') ? corrida.linkRastreio : null)

// O que a atendente ainda pode fazer, e por quê não, numa frase.
export function cancelamentoDaCorrida(corrida) {
  if (!corrida?.ativa) return null
  if (corrida.podeCancelar) {
    return corrida.cancelaSemCustoAte
      ? { pode: true, texto: `Cancela sem custo até ${horaCurta(corrida.cancelaSemCustoAte)}.` }
      : { pode: true, texto: null }
  }
  if (corrida.status === 'MotoristaACaminho' || corrida.status === 'Coletada') {
    return { pode: false, texto: 'Passou a janela sem custo: para cancelar agora, fale com o motorista ou com o suporte da Lalamove.' }
  }
  return null
}

export const resumoDaCorrida = (corrida) => [
  rotuloEmpresaEntregador(corrida.provedor), moeda(corrida.custoCentavos / 100), corrida.motorista, corrida.corrigidoEm ? 'corrigida' : null,
].filter(Boolean).join(' · ')