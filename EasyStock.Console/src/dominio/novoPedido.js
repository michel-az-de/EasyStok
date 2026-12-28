// #3537: regras do Novo pedido em tela cheia. Puras: a tela exibe e a aplicação lê e grava.
import { janelaDoId } from './agendaDeEntrega'
import { CAMPOS_CLIENTE, documentoNaTela, reconferirCadastroCliente, telefoneNaTela } from './cadastros'
import { erroDoCelular } from './celularDoPedido'
import { falhaDeEscrita, falhaDeLeitura } from './falha'
import { linhaDoEndereco } from './fichaCliente'
import { MEIOS_NA_ENTREGA, MEIO_PIX_DIRETO, MOTIVO_BAIXA_SEM_APROVACAO, baixaEsperaAprovacao } from './cobranca'
import { saldoApi } from './pagamento'
import { disponivelHoje, estaRemovido, itemPorSku, itensAtivos, skuDaPorcao } from './cardapio'
import { nomeExibido } from './nomeDoContato'

// Cliente (CL) é quem tem pedido que vale; o resto é Lead (LD). Sem `ehCliente` na resposta, conta os pedidos.
export const seloDoCadastro = (cliente) => ((cliente?.ehCliente ?? cliente?.orderCount > 0) ? 'CL' : 'LD')

// Opção do combo (formato de `BuscaComSugestoes`). A lista de clientes não traz bairro: vai o endereço.
export const opcaoDoCliente = (cliente) => ({
  id: cliente.id,
  rotulo: `${seloDoCadastro(cliente)} · ${nomeExibido(cliente)}`,
  descricao: [telefoneNaTela(cliente.telefone), cliente.endereco].filter(Boolean).join(' · '),
  item: cliente,
})

const aparado = (valor) => String(valor ?? '').trim()
const COMO_NA_TELA = { telefone: telefoneNaTela, documento: documentoNaTela }

// O PATCH do cliente troca o cadastro inteiro. `visto` é o detalhe que a tela carregou, `tela` o que ela mostra e
// `detalhe` o relido antes de salvar: só o campo mudado na tela passa por cima dele. `null` = nada a salvar.
export function mesclarCadastro({ visto, tela, detalhe }) {
  const mudados = Object.keys(CAMPOS_CLIENTE).filter((campo) => {
    const ler = COMO_NA_TELA[campo] ?? aparado
    return campo in tela && ler(tela[campo]) !== ler(visto[campo])
  })
  if (mudados.length === 0) return null
  const dados = { ...visto, ...Object.fromEntries(mudados.map((campo) => [campo, tela[campo]])) }
  return reconferirCadastroCliente({ dados, inicial: visto }, detalhe).dados
}

// Cadastro que não salvou barra o pedido: ele sairia com o dado antigo. `gravando`: falhou a gravação, e não a
// leitura antes dela; só a gravação sem resposta pode ter sido feita, e repeti-la grava o mesmo dado (#4124).
export const motivoDoCadastroNaoSalvo = (erro, gravando = true) => (erro?.codigo === 'CLIENTE_ALTERADO'
  ? 'O cadastro mudou em outro lugar. Confira os dados e registre de novo.'
  : gravando ? falhaDeEscrita('O cadastro não foi salvo.', erro, { comChave: true }) : falhaDeLeitura('O cadastro não foi salvo.', erro))

// Endereço do pedido: a escolha feita (`null` = digitado) enquanto estiver no cadastro; senão o padrão salvo.
export function escolhaDeEndereco(enderecos, escolha) {
  if (escolha === null || enderecos.some((e) => e.id === escolha)) return escolha
  return enderecos.find((e) => e.padrao)?.id ?? null
}
export function textoDoEnderecoSalvo(endereco) {
  const { principal, detalhe } = linhaDoEndereco(endereco)
  return [principal, detalhe].filter(Boolean).join(' · ')
}

// A data é a da janela escolhida, sem pedir de novo; o filtro "Ver janelas do dia" manda enquanto preenchido.
export const dataNoCampo = (filtro, janela) => filtro || (janelaDoId(janela)?.data ?? '')

// Digitando o ano, o campo emite 0002, 0020 e 0202: só outra data de ano inteiro desfaz a escolha.
const DATA_COMPLETA = /^20\d{2}-\d{2}-\d{2}$/
export const dataLimpaAJanela = (data, janela) => Boolean(janela) && DATA_COMPLETA.test(data) && data !== janelaDoId(janela)?.data

// #3572: a lista lida para os itens e o dia atuais (`chave`) sem a janela escolhida a desfaz. Erro (inclui loja sem
// vitrine), recarga em voo, lista dos itens antigos e outro dia (ou data parcial) digitado não desfazem.
export const janelaSaiuDaLista = ({ escolhida, janelas, lendo, erro, lidaPara, chave, dataBusca }) => Boolean(escolhida)
  && !lendo && !erro && Array.isArray(janelas) && lidaPara === chave
  && (!dataBusca || dataBusca === janelaDoId(escolhida)?.data)
  && !janelas.some((j) => j.id === escolhida)

export const SEM_CELULAR = 'A cliente não será avisada: falta o celular'
export const SEM_CELULAR_NO_CADASTRO = 'O recibo não sai: falta o celular no cadastro da cliente'
const pagaPorLink = (meio) => !MEIOS_NA_ENTREGA.has(meio) && meio !== MEIO_PIX_DIRETO

// Por onde o cliente é avisado. Link online: o resumo sai com o pedido (`enviarAoCliente`). Demais: o recibo é
// pedido à parte, depois de gerar ou, no Pago agora, depois da baixa, e a API só o aceita com o celular do cadastro
// (o número do WhatsApp da conversa, sozinho, é recusado com `sem_celular`). Sem nenhum dos dois, nada sai.
export function avisoAoCliente({ avisar, telefone = null, canal = null, telefoneCanal = null, meio = null, pagoAgora = false }) {
  const nada = { enviarAoCliente: false, recibo: null, motivo: null }
  if (!avisar) return nada
  if (erroDoCelular(telefone) && !(canal === 'WhatsApp' && telefoneCanal)) return { ...nada, motivo: SEM_CELULAR }
  if (!pagoAgora && pagaPorLink(meio)) return { ...nada, enviarAoCliente: true }
  if (erroDoCelular(telefone)) return { ...nada, motivo: SEM_CELULAR_NO_CADASTRO }
  return { ...nada, recibo: pagoAgora ? 'depois_de_pagar' : 'depois_de_gerar' }
}

// #3537 F6c: o celular que vale para o aviso é o que o cadastro terá quando o pedido sair: o digitado nesta tela é salvo
// antes de gerar (`antesDeGerar`), portanto antes de qualquer envio. Sem digitação, o da conversa ou o do cadastro lido.
export function conversaComCelularDaTela(conversa, { visto = null, tela = null } = {}) {
  const digitou = Boolean(visto && tela) && telefoneNaTela(tela.telefone) !== telefoneNaTela(visto.telefone)
  const telefone = digitou
    ? (erroDoCelular(tela.telefone) ? null : tela.telefone)
    : conversa.cliente?.telefone || visto?.telefone || null
  return { ...conversa, cliente: { ...conversa.cliente, telefone } }
}

// Pago agora nasce "na entrega": sem link e sem a observação de dinheiro e troco. A baixa vem em seguida, com a forma
// que a equipe escolheu em "Como recebeu"; este meio só decide como o pedido é gerado.
export const meioDoPedido = (meio, pagoAgora) => (pagoAgora ? 'maquininha' : meio ?? null)

// O que fazer antes de cada tentativa de baixa (a primeira e as repetições), com o pedido relido da API. Só
// `registrar` lança, e só o saldo: pagamento que a resposta perdida escondeu aparece aqui como `pago`.
export function passoDoPagoAgora(pedido) {
  if (!pedido?.pedidoId || typeof pedido.totalApi !== 'number') {
    return { acao: 'conferir', motivo: 'Não deu para conferir os pagamentos do pedido. Nada foi lançado agora; tente de novo.' }
  }
  if (pedido.statusApi === 'cancelado') return { acao: 'parar', motivo: 'O pedido foi cancelado. Nenhum pagamento foi lançado.' }
  if (pedido.statusDesconhecido) return { acao: 'parar', motivo: 'Situação do pedido desconhecida. Confira em Pedidos antes de receber.' }
  const valor = saldoApi(pedido)
  if (valor === 0) return { acao: 'pago' }
  if (baixaEsperaAprovacao(pedido)) return { acao: 'parar', motivo: MOTIVO_BAIXA_SEM_APROVACAO }
  return { acao: 'registrar', valor }
}

// #3537 F4s: destino na cozinha pela regra atual. Entra na produção o pedido pago agora e o pagamento na entrega
// para hoje ou amanhã; o resto fica na agenda, aguardando pagamento (o pix por link só conta depois de pago).
// #3537 F6d: na entrega (o Pago agora é gerado assim) para hoje ou amanhã, a API põe na fila já na geração, com ou
// sem a baixa. Com 2 dias ou mais há sinal e a baixa pendente não afirma destino (`a_confirmar`); a baixa parada
// também não. `requerAprovacao` troca a produção pela espera da aprovação, fora da cozinha.
export function destinoNaCozinha({ pagoAgora = false, baixaPendente = false, baixaParada = false, requerAprovacao = false, meio = null, janela = null, hoje, amanha }) {
  const data = janelaDoId(janela)?.data ?? null
  const naGeracao = (pagoAgora || MEIOS_NA_ENTREGA.has(meio)) && (data === hoje || data === amanha)
  if (requerAprovacao && (naGeracao || (pagoAgora && !baixaPendente))) return 'aprovacao'
  if (naGeracao && !baixaParada) return 'producao'
  if (baixaPendente) return 'a_confirmar'
  return pagoAgora ? 'producao' : 'agenda'
}

// #3537 F5: o recibo ao cliente segue a resposta da API. Cada situação diz o que saiu; nada aqui afirma envio que a API
// não confirmou, e a repetição fica por conta da API (ela não reenvia o que já saiu).
const SITUACAO_DO_RECIBO = {
  enviado: (pdf) => (pdf ? 'Recibo enviado ao cliente pelo WhatsApp, com o PDF.' : 'Recibo enviado ao cliente pelo WhatsApp, em texto. O PDF não saiu.'),
  na_fila: () => 'Recibo na fila de avisos: a janela de 24 h está fechada. Sai em instantes.',
  ja_enviado: () => 'O recibo já tinha sido enviado. Nada foi repetido.',
  em_andamento: () => 'O recibo ainda está em envio. Aguarde antes de tentar de novo.',
  incerto: () => 'Não dá para confirmar se o recibo saiu. Não foi repetido para não duplicar; confira a conversa.',
}
export const textoDoRecibo = (resposta) => (SITUACAO_DO_RECIBO[resposta?.situacao]?.(resposta?.pdfEnviado)
  ?? 'A situação do recibo não foi reconhecida. Confira a conversa antes de tentar de novo.')

const RECUSA_DO_RECIBO = {
  sem_celular: 'A cliente não tem celular cadastrado. O recibo não saiu.',
  cliente_bloqueado: 'A cliente está bloqueada para aviso. O recibo não saiu.',
  whatsapp_revogado: 'A cliente revogou o WhatsApp. O recibo não saiu.',
  pedido_cancelado: 'O pedido foi cancelado. O recibo não saiu.',
  celular_de_outro_cliente: 'Este celular pertence a outra cliente. O recibo não saiu.',
  pagamento_pendente: 'O pagamento ainda está pendente. Receba antes de enviar o recibo.',
  canal_indisponivel: 'O WhatsApp está fora do ar. O recibo não saiu; tente de novo depois.',
}
export const textoDaRecusaDoRecibo = (erro) => RECUSA_DO_RECIBO[erro?.codigo]
  ?? (erro?.status ? `O recibo não saiu: ${erro.message ?? 'tente de novo.'}` : 'Não foi possível confirmar se o recibo saiu. Confira a conversa antes de tentar de novo.')

// #3537 F5: comanda aberta do cliente que ainda vale. Vencida e sem edição fica de fora do aviso; sem itens também.
export const comandasAbertas = (comandas, agora) => (comandas ?? []).filter((c) => (c.selecao?.length ?? 0) > 0
  && (c.podeEditar || Date.parse(c.expiraEm) > agora))

// Linhas da comanda no formato do pedido da janela: prato simples = cardapioItemId; porção = sku~variação.
export const linhasDaComanda = (comanda) => (comanda?.selecao ?? []).map((i) => ({
  sku: i.variacaoId ? skuDaPorcao(i.cardapioItemId, i.variacaoId) : i.cardapioItemId,
  qtd: i.qtd,
  obs: i.observacao ?? '',
}))

// Só entra o que o cardápio da tela tem igual e vende hoje: o prato sem porções ou a mesma porção. Prato que saiu, porção
// que saiu ou que não veio na linha e o que está desligado hoje vão para `fora`, com o nome da API: nada some calado nem
// vira outra porção.
// #3537 F8c: "1 item", "2 itens".
export const textoDasUnidades = (linhas) => {
  const qtd = linhas.reduce((soma, l) => soma + l.qtd, 0)
  return `${qtd} ${qtd === 1 ? 'item' : 'itens'}`
}

// #3537 F8c: valor da linha pelo preço do cardápio, o mesmo que a faixa soma antes da simulação. Prato ou porção que o
// cardápio não tem com este sku fica sem valor: mostraria o preço de outra porção.
export const valorNoCardapio = (cardapio, linha) => {
  const item = itemPorSku(cardapio, linha.sku)
  return item?.sku === linha.sku && typeof item.preco === 'number' ? item.preco * linha.qtd : null
}

export function separarLinhasDaComanda(comanda, cardapio) {
  const ativos = itensAtivos(cardapio)
  const dentro = []
  const fora = []
  linhasDaComanda(comanda).forEach((linha, i) => {
    const item = itemPorSku(ativos, linha.sku)
    const igual = item?.sku === linha.sku && !item.porcoes?.length
    if (igual && disponivelHoje(item)) dentro.push(linha)
    else fora.push({ nome: comanda.selecao[i].nome, qtd: linha.qtd, obs: linha.obs, indisponivel: igual })
  })
  return { dentro, fora }
}

const listaDeLinhas = (linhas) => linhas.map((l) => `${l.qtd}× ${l.nome}${l.obs ? ` (${l.obs})` : ''}`).join(', ')

export function textoDasLinhasDeFora(fora) {
  const semIgual = fora.filter((l) => !l.indisponivel)
  const deHoje = fora.filter((l) => l.indisponivel)
  return [
    semIgual.length > 0 && `Ficou de fora da comanda, sem prato ou porção igual no cardápio: ${listaDeLinhas(semIgual)}.`,
    deHoje.length > 0 && `Ficou de fora da comanda, fora do cardápio de hoje: ${listaDeLinhas(deHoje)}.`,
    semIgual.length > 0 ? 'Confira com a cliente e some pelo cardápio.' : 'Confira com a cliente.',
  ].filter(Boolean).join(' ')
}

// #3537 F6c: usar a comanda leva a montagem até o que ela pede, nunca além: o que já está no pedido (janela reaberta,
// rascunho restaurado) não entra de novo. A conta é por prato e porção, casando antes a mesma observação.
export function repartirComanda(linhas, noPedido, cardapio = []) {
  const livres = (noPedido ?? []).map((l) => ({ sku: l.sku, obs: l.obs ?? '', qtd: l.qtd }))
  const falta = linhas.map((l) => l.qtd)
  const abater = (casa) => linhas.forEach((linha, i) => {
    for (const livre of livres.filter((l) => l.sku === linha.sku && casa(l, linha))) {
      const usado = Math.min(falta[i], livre.qtd)
      falta[i] -= usado
      livre.qtd -= usado
    }
  })
  abater((livre, linha) => livre.obs === linha.obs)
  const semAMesmaObs = [...falta]
  abater(() => true)
  const jaEstavam = linhas.flatMap((linha, i) => (falta[i] < linha.qtd
    ? [{ ...linha, qtd: linha.qtd - falta[i], nome: itemPorSku(cardapio, linha.sku)?.nome ?? linha.sku }] : []))
  const outraObs = falta.some((qtd, i) => qtd < semAMesmaObs[i])
  return {
    somar: linhas.flatMap((linha, i) => (falta[i] > 0 ? [{ ...linha, qtd: falta[i] }] : [])),
    aviso: jaEstavam.length === 0 ? null
      : `Já estava no pedido e não entrou de novo: ${listaDeLinhas(jaEstavam)}.${outraObs ? ' Confira a observação no pedido.' : ''}`,
  }
}

// #3537 F6c: a regra do cardápio (desligado hoje não se vende) vale para o que já está na montagem: prato ou porção que
// saiu ou foi desligado barra o Registrar, com o nome na tela. Sem cardápio carregado, nada é acusado.
export const nomesForaDeHoje = (itens, cardapio) => (cardapio?.length ? itens : []).flatMap(({ sku }) => {
  const item = itemPorSku(cardapio, sku)
  return item?.sku === sku && !estaRemovido(item) && disponivelHoje(item) ? [] : [item?.nome ?? sku]
})

// #3537 F6b: o descarte que a API da #3538 recusa. 404: a comanda já não existe. 409 (já enviada) e 403 (sem permissão)
// saem do caminho com o motivo, sem prender o Registrar. O resto fica na tela para tentar de novo.
export function recusaDoDescarte(erro) {
  if (erro?.status === 404) return { saiu: true, aviso: null }
  if (erro?.status === 409) return { saiu: true, aviso: 'A comanda já tinha sido enviada e não foi descartada. Confira em Pedidos antes de registrar outro.' }
  if (erro?.status === 403) return { saiu: true, aviso: 'Sem permissão para descartar a comanda. Ela segue aberta e não entra neste pedido.' }
  return { saiu: false, aviso: erro?.message || 'Não foi possível descartar a comanda. Tente de novo.' }
}

// Comanda usada que não saiu do link depois do pedido registrado: o pedido vale, nada é desfeito nem repetido.
export function textoDaComandaQueFicou(erro) {
  if (erro?.status === 409) return 'Pedido registrado. A comanda usada já tinha sido enviada: confira em Pedidos se não saiu pedido em dobro.'
  const porque = erro?.status === 403 ? ' (sem permissão)' : ''
  return `Pedido registrado. A comanda usada não foi descartada${porque} e pode aparecer de novo: não registre outro pedido por ela.`
}

// "Usar" numa comanda reaberta pode trazer de volta o que foi tirado de propósito: o que entrou é dito.
export function textoDoQueEntrou(linhas, cardapio = []) {
  const comNome = linhas.map((l) => ({ ...l, nome: itemPorSku(cardapio, l.sku)?.nome ?? l.sku }))
  return `Entrou agora da comanda: ${listaDeLinhas(comNome)}. Se tinha tirado do pedido, tire de novo.`
}
