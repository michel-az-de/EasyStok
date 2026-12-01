import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Botao } from '../componentes/Botao'
import { CampoTexto } from '../componentes/Campo'
import { CampoReais } from '../componentes/CampoReais'
import { EsqueletoDeLista } from '../componentes/Esqueleto'
import { Modal } from '../componentes/Modal'
import { AvisoDaAcaoApi } from './FaixaApi'
import { anunciarPedidoRegistrado } from '../aplicacao/pedidoRegistrado'
import { ligarVoltarDaJanela } from '../aplicacao/historicoDaJanela'
import { useAcoes, useAtendimento, useCatalogo } from '../aplicacao/contextos'
import { useSimulacaoDoPedidoComErro } from '../aplicacao/useSimulacaoDoPedido'
import { useClienteDoNovoPedido } from '../aplicacao/clienteDoNovoPedido'
import {
  ajustarNaJanela, definirNaJanela, avisoSemCelular, cadastrarCelularDaJanela, cadastrarEnderecoDaJanela, motivoDeBloqueio, campoDoBloqueio, remontarNaJanela, textoDaFaixa, cardapioPronto, situacaoDoCardapio, comandaDeFora, enderecoQueChegou, enderecoVigente, mostrarAvisoDePedidoEmAndamento, pedidoJaCriadoNaConversa, faltaEndereco, precisaNovaComanda, rascunhoDaMontagem, registrarDaJanela, somaEhDaJanela,
  restaurarRascunho, somarNaJanela, textoDoErro, erroDaSimulacaoNaEntrega,
} from '../aplicacao/janelaDoPedido'
import { EscolhaDeMeio } from '../features/ficha-cliente/EscolhaDeMeio'
import { SeletorJanelaApi } from '../features/ficha-cliente/SeletorJanelaApi'
import { ClienteDoPedido } from '../features/novo-pedido/ClienteDoPedido'
import { PedidoRegistrado } from '../features/novo-pedido/PedidoRegistrado'
import { CelularDoPedido } from '../features/gestao/cadastros/CelularDoPedido'
import { EscolhaDoCardapio } from '../features/cardapio/EscolhaDoCardapio'
import { itemPorSku } from '../dominio/cardapio'
import { simulacaoVale } from '../dominio/simulacaoPedido'
import { chaveDaLinha, chaveDoToque } from '../dominio/pedido'
import {
  avisoAoCliente, comandasAbertas, conversaComCelularDaTela, escolhaDeEndereco, meioDoPedido, nomesForaDeHoje, textoDasUnidades, valorNoCardapio,
  repartirComanda, separarLinhasDaComanda, textoDasLinhasDeFora, textoDoEnderecoSalvo, textoDoQueEntrou,
} from '../dominio/novoPedido'
import { criarRegistroDePagamento } from '../aplicacao/pagamentoDoPedido'
import { metodoDaBaixaValido, metodoDaCobranca } from '../dominio/cobranca'
import { useMetodosPagamento } from '../aplicacao/useMetodosPagamento'
import { CampoComoRecebeu } from '../features/ficha-cliente/BlocoCobranca'
import { avisarReciboDoPedido, lerPedidoDaConversa, receberAgora, comandaJaUsada, descartarComandasUsadas, descartarDoLink, marcarComandaUsada } from '../aplicacao/novoPedidoAvisos'
import { descartarComandaCliente, listarComandasCliente } from '../infra/api/comandasClienteApi'
import { lerSessao } from '../infra/api/sessao'
import { lerMoeda, moeda } from '../dominio/formato'
import { linhasDaRevisao } from '../dominio/resumoPedido'
import { apagarRascunhoDoPedido, gravarRascunhoDoPedido, lerRascunhoDoPedido } from '../infra/api/rascunhosDoPedido'
import { hashDoModulo } from '../dominio/modulos'
import { PaginaDoPedido, areaDoPedido } from './PaginaDoPedido'
import { ID_SEM_CLIENTE, JANELA_SEM_CLIENTE, MOTIVO_SEM_CLIENTE, SEM_CLIENTE, baseDasEscolhas, comEscolhasDaCliente, doQueEntrou, escolhasDe, mesmaBase, somarRascunhos, textoDaMontagem, useAcoesSemCliente } from '../aplicacao/montagemSemCliente'
import css from './novoPedidoJanela.module.css'

// #2921 (fase 1): o "Novo pedido" monta na própria tela (Pedidos, Clientes, Ficha), sem trocar a hash nem selecionar a
// conversa. A montagem mora em `conversas[].pedido` da conversa da janela (`janelaDoPedido.conversaId`). Fica em `app/`
// porque junta Atendimento, Ficha e Cardápio, e feature não importa feature. Não há campo de mensagem aqui: o resumo
// sai pelo `enviarAoCliente` do próprio pedido.
// #3537: formulário de tela cheia, que abre pelo cliente (combo, cadastro e endereços).
const AVISO_PEDIDO_EM_ANDAMENTO = 'Esta cliente já tem um pedido em andamento nesta conversa. Veja e ajuste o pedido em Pedidos ou no Atendimento; um novo pedido só pode ser montado depois que ele for concluído.'
// #3537 F8b: onde está cada coisa no formulário, para o "Alterar" da conferência e para o Registrar parado. Vale o
// primeiro seletor que achar: o endereço salvo marcado antes do digitado e, no Pago agora, "Como recebeu".
const CAMPOS_NA_TELA = {
  janela: ['[data-campo-ficha="janela"] :is(input, button):not(:disabled)'],
  endereco: ['input[name="endereco-do-pedido"]:checked', 'input[name="endereco-do-pedido"]', '[data-campo="endereco"] input'],
  pagamento: ['[data-campo="pagamento"] select', '[aria-label="Meio de pagamento"] [tabindex="0"]'],
  frete: ['[data-campo="frete"] input'],
  comanda: ['[data-campo="comanda"]'],
  cardapio: ['[data-campo="cardapio"]'],
  itens: ['[data-campo="itens"]'],
  cliente: ['input[role="combobox"]'],
}

// #3537 F13: `undefined` não mexe; `null` desfaz (senão a janela ou o troco desfeitos voltavam com o próximo item).
const aplicarEscolhas = (acoes, id, { janela, meio, trocoPara }) => {
  if (janela !== undefined) acoes.escolherJanela(id, janela)
  if (meio !== undefined) acoes.escolherMeioPagamento?.(id, meio)
  if (trocoPara !== undefined) acoes.definirTroco?.(id, trocoPara)
}
// #3537 F14: a montagem que volta vale inteira: o vazio dela limpa o que sobrou na comanda (sem chamar a ação à toa).
const oQueMuda = (escolhas, atual) => Object.fromEntries(Object.entries(escolhas).filter(([campo, valor]) => valor || atual?.[campo]))

export function NovoPedidoJanela() {
  const { janelaDoPedido, conversas } = useAtendimento()
  const acoes = useAcoes()
  const acoesRef = useRef(acoes)
  acoesRef.current = acoes
  // #3537 F10: dentro de uma tela do Console o pedido é uma página (menu, trilho e topo à vista); onde não há área
  // marcada (Balcão) segue o Modal de tela cheia. Quem sai pelo menu fecha o formulário e fica na tela clicada.
  const area = janelaDoPedido ? areaDoPedido() : null
  const Casca = useMemo(() => (area
    ? (props) => <PaginaDoPedido area={area} voltarPara={area.getAttribute('aria-label') ?? 'a tela'} aoSair={() => acoesRef.current.fecharJanelaDoPedido()} {...props} />
    : Modal), [area])
  if (!janelaDoPedido) return null
  const conversa = janelaDoPedido.conversaId ? conversas.find((c) => c.id === janelaDoPedido.conversaId) : null
  if (janelaDoPedido.conversaId && !conversa) return null
  return <Janela janela={janelaDoPedido} conversa={conversa} Casca={Casca} />
}

// #3537: trocar de cliente no combo remonta a montagem. O Voltar do navegador (#2944, E1-18: fecha, com o rascunho já
// guardado, menos no meio do Registrar) e o foco de volta à origem são da janela aberta, não de cada montagem. Sem
// cliente (F10) a janela já mostra o formulário inteiro; a conversa só nasce na escolha do cliente.
function Janela({ janela, conversa, Casca }) {
  const acoes = useAcoes()
  const registrandoRef = useRef(false)
  const [focoDeVolta] = useState(() => (typeof document === 'undefined' ? null : document.activeElement))
  useEffect(() => ligarVoltarDaJanela(window, () => { if (!registrandoRef.current) acoes.fecharJanelaDoPedido() }), [])
  return <Montagem key={janela.conversaId ?? SEM_CLIENTE} janela={janela} conversa={conversa} registrandoRef={registrandoRef} focoDeVolta={focoDeVolta} Casca={Casca} />
}

function Montagem({ janela: janelaDaApi, conversa: conversaDaApi, registrandoRef, focoDeVolta, Casca }) {
  const sessao = lerSessao()
  const semCliente = !janelaDaApi.conversaId
  const [pedidoLocal, acoes] = useAcoesSemCliente(useAcoes(), semCliente)
  const janela = semCliente ? JANELA_SEM_CLIENTE : janelaDaApi
  const conversa = semCliente ? { id: ID_SEM_CLIENTE, nome: '', cliente: {}, canal: null, pedido: pedidoLocal } : conversaDaApi
  const chaveDoRascunho = janela.clienteId ?? SEM_CLIENTE
  const catalogo = useCatalogo()
  const { cardapio } = catalogo
  const leitura = situacaoDoCardapio(catalogo)
  // #3537: `escolha` é o endereço marcado (undefined = ainda não marcou; null = digitado). O pedido da janela é o da
  // conversa com o endereço salvo que vale, para a simulação, o rascunho e o Registrar.
  const cadastro = useClienteDoNovoPedido(janela.clienteId)
  const [escolha, setEscolha] = useState(undefined)
  const enderecoId = cadastro.visto ? escolhaDeEndereco(cadastro.enderecos, escolha) : escolha ?? null
  // #3537 F11: a conversa só guarda janela, pagamento e troco quando já há pedido; sem itens, as escolhas esperam aqui o
  // primeiro, à vista, e seguem guardadas na montagem sem cliente até entrarem no pedido.
  const [pendentes, setPendentes] = useState(null)
  const guardadaSemCliente = useRef(false)
  const pedido = useMemo(() => {
    const daConversa = pendentes && !conversa.pedido?.itens?.length ? { ...conversa.pedido, itens: [], ...pendentes } : conversa.pedido ?? { itens: [] }
    return enderecoId || escolha === null ? { ...daConversa, enderecoId } : daConversa
  }, [conversa.pedido, enderecoId, escolha, pendentes])
  const [avisos, setAvisos] = useState([])
  const [enviarAoCliente, setEnviar] = useState(true)
  const [registrando, setRegistrando] = useState(false)
  const [registrado, setRegistrado] = useState(null)
  // #3537 F5: uma so instancia do registro de pagamento por tela; a repeticao do Pago agora reusa a chave dela.
  const pagamentoRef = useRef(null)
  if (!pagamentoRef.current) pagamentoRef.current = criarRegistroDePagamento()
  const [recebeAgora, setRecebeAgora] = useState(false)
  // #3537: "Como recebeu" do "Marcar pago": formas ativas de Cadastros e o mesmo preenchimento pelo meio escolhido.
  const formas = useMetodosPagamento()
  const [formaEscolhida, setFormaEscolhida] = useState(null)
  const formaRecebida = formaEscolhida ?? metodoDaCobranca({ meio: pedido.meio })
  const [pagamento, setPagamento] = useState(null)
  const [recibo, setRecibo] = useState(null)
  const [enviandoRecibo, setEnviandoRecibo] = useState(false)
  const [comandas, setComandas] = useState([])
  const [decididas, setDecididas] = useState([])
  const [descartarComanda, setDescartarComanda] = useState(null)
  const [descartandoComanda, setDescartandoComanda] = useState(false)
  // #3537 F6b: as comandas usadas nesta montagem saem do link depois do pedido registrado.
  const [usadas, setUsadas] = useState([])
  const [avisoDaComanda, setAvisoDaComanda] = useState(null)
  useEffect(() => {
    if (semCliente) return
    let vivo = true
    listarComandasCliente(conversa.id).then((lista) => { if (vivo) setComandas(comandasAbertas(lista, Date.now())) }, () => {})
    return () => { vivo = false }
  }, [conversa.id])
  const enviandoRef = useRef(false)
  // #3537 F9: um lançamento por vez; a resposta atrasada de um segundo POST dizia "pendente" sobre o já lançado.
  const recebendoRef = useRef(false)
  const [erro, setErro] = useState(null)
  const [descartando, setDescartando] = useState(false)
  // Entrega e endereço como na comanda: a API usa o endereço do cadastro; sem ele, a janela o cadastra aqui.
  const entrega = 'entrega'
  const [enderecoTexto, setEnderecoTexto] = useState(() => conversa.cliente?.endereco ?? conversa.cliente?.enderecoCapturado ?? '')
  const [enderecoCadastrado, setEnderecoCadastrado] = useState(null)
  const [cadastrando, setCadastrando] = useState(false)
  const [erroEndereco, setErroEndereco] = useState(null)
  // #2978: o Revisar mostra o rótulo da janela escolhida; o seletor só existe no passo Entrega.
  const [janelasLidas, setJanelasLidas] = useState([])
  const lerJanelas = useCallback((lidas) => { if (lidas.length > 0) setJanelasLidas(lidas) }, [])
  const [celular, setCelular] = useState({ texto: '', erro: null, gravando: false })
  const restaurado = useRef(false)
  const comandaTrocada = useRef(false)
  const [vezDaRestauracao, restaurarDeNovo] = useState(0)
  const entregaRef = useRef(null)
  const itensRef = useRef(null)
  const formularioRef = useRef(null)
  const manter = useRef(null)
  // #2941: a montagem da própria janela não é "comanda de fora"; a de fora é reavaliada a cada render.
  const montouNaJanela = useRef(false)
  // #3537 F10: o pedido em andamento chega depois da abertura; o que veio do sem cliente fica no rascunho e a tela avisa.
  const doSemCliente = useRef(null)
  const deFora = comandaDeFora(conversa, montouNaJanela.current)
  const jaTemPedido = pedidoJaCriadoNaConversa(conversa)

  // Reabrir a mesma cliente: refaz a montagem com o cardápio de hoje e volta ao passo em que parou.
  const restaurarMontagem = () => {
    // Pedido anterior já entregue ou cancelado: comanda nova (mesmo caminho do Atendimento) e restaura na volta.
    // #3537: vem antes da guarda; senão um pedido que encerra com a janela aberta não ganhava comanda nova.
    // #3537 F12: e a restauração recomeça; senão a comanda vazia gravava por cima da montagem guardada.
    if (precisaNovaComanda(conversa)) { restaurado.current = false; comandaTrocada.current = true; acoes.novaComanda(janela.conversaId); return }
    if (restaurado.current) return
    // As ações só enxergam a comanda nova depois deste ciclo; antes dele, a janela restaurada iria (PATCH) para o pedido encerrado.
    if (comandaTrocada.current) { comandaTrocada.current = false; restaurarDeNovo((n) => n + 1); return }
    // #3537 F10: o que foi montado antes de escolher o cliente (sem cliente) é somado ao rascunho dele.
    // #3537 F11: só a janela aberta pelo combo desta montagem a recebe (`daMontagem`); as escolhas dela valem mesmo sem itens.
    const semCli = semCliente || !janelaDaApi.daMontagem ? null : lerRascunhoDoPedido(sessao, SEM_CLIENTE, { semItens: true })
    const nomesDe = (itens) => itens.map((l) => `${l.qtd}x ${itemPorSku(cardapio, l.sku)?.nome ?? l.nome ?? l.sku}`).join(', ')
    if (deFora || jaTemPedido) {
      restaurado.current = true
      if (semCli) setAvisos((a) => [...a, `Ficaram de fora do pedido, porque a cliente já tem um em andamento: ${textoDaMontagem(semCli, nomesDe(semCli.itens))}. Continuam guardados.`])
      return
    }
    let guardado = lerRascunhoDoPedido(sessao, chaveDoRascunho, { semItens: semCliente })
    // #3537 F12: o que a cliente escolheu nela, antes do primeiro item, vale mais que o da montagem sem cliente.
    const proprias = semCliente || guardado ? null : lerRascunhoDoPedido(sessao, escolhasDe(janela.clienteId), { semItens: true })
    if ((guardado || semCli) && !cardapioPronto(cardapio)) return
    restaurado.current = true
    let avisoDaSoma = null
    if (semCli) {
      const somado = somarRascunhos(guardado, comEscolhasDaCliente(semCli, proprias), { clienteId: janela.clienteId, nome: janela.nome }) ?? { itens: [] }
      const entrou = textoDaMontagem(doQueEntrou(semCli, somado), nomesDe(semCli.itens))
      if (guardado && entrou) avisoDaSoma = `Somei ao rascunho de ${janela.nome || 'a cliente'} o que você já tinha montado: ${entrou}.`
      doSemCliente.current = textoDaMontagem(semCli, nomesDe(semCli.itens))
      gravarRascunhoDoPedido(sessao, janela.clienteId, somado)
      guardadaSemCliente.current = somado.itens.length === 0
      if (!guardadaSemCliente.current) apagarRascunhoDoPedido(sessao, SEM_CLIENTE)
      guardado = somado
    } else if (proprias) guardado = proprias
    if (!guardado) return
    const volta = restaurarRascunho(guardado, cardapio)
    if (volta.itens.length > 0) montouNaJanela.current = true
    remontarNaJanela(acoes, janela, volta.itens, cardapio)
    if (volta.endereco) setEnderecoTexto(volta.endereco)
    if (volta.enderecoCadastrado) setEnderecoCadastrado(volta.enderecoCadastrado)
    if (volta.enderecoId !== undefined) setEscolha(volta.enderecoId)
    const escolhas = { janela: volta.janela, meio: volta.meio, trocoPara: volta.trocoPara }
    if (!semCliente && volta.itens.length === 0 && !conversa.pedido?.itens?.length) {
      // #3537 F13: o que foi escolhido enquanto o cardápio não chegava vale mais. Os itens que saíram do cardápio saem do
      // rascunho, como diz o aviso; as escolhas dele ficam guardadas com a cliente.
      // #3537 F15: a comanda vazia, e a cópia quando existe, ficam iguais à tela; senão o valor antigo delas voltaria.
      const naTela = { ...escolhas, ...pendentes }
      setPendentes(naTela)
      // Só reabrir não regrava a cópia: a `base` nova a faria valer mais que a montagem mudada depois dela.
      if (guardado !== proprias && (proprias || !guardadaSemCliente.current)) guardarEscolhas(naTela)
      espelharNaComanda(naTela)
    } else {
      aplicarEscolhas(acoes, janela.conversaId, oQueMuda(escolhas, conversa.pedido))
      if (!semCliente) apagarRascunhoDoPedido(sessao, escolhasDe(janela.clienteId))
    }
    setAvisos([...volta.avisos, ...(avisoDaSoma ? [avisoDaSoma] : [])])
  }
  useEffect(() => { restaurarMontagem() }, [cardapio, conversa.pedido])
  useEffect(() => { if (vezDaRestauracao > 0) restaurarMontagem() }, [vezDaRestauracao])

  useEffect(() => {
    // #3537 F13: pedido já encerrado só espera a comanda nova; as escolhas continuam valendo.
    if (!pendentes || precisaNovaComanda(conversa) || (!jaTemPedido && !conversa.pedido?.itens?.length)) return
    setPendentes(null)
    // O pedido (ou a comanda) que chegou depois não é desta montagem: escolher a janela nele trocaria a vaga no servidor.
    if (deFora || jaTemPedido) return
    aplicarEscolhas(acoes, janela.conversaId, pendentes)
    apagarRascunhoDoPedido(sessao, escolhasDe(janela.clienteId))
    if (guardadaSemCliente.current) apagarRascunhoDoPedido(sessao, SEM_CLIENTE)
    guardadaSemCliente.current = false
  }, [conversa.pedido, pendentes])
  // #3537 F12: o que se escolhe já com a cliente é dela: a montagem sem cliente guarda o valor original e outra pessoa não o recebe.
  // #3537 F15: antes de a montagem voltar, a mudança entra na cópia que ainda vale, sem apagar o resto dela.
  function guardarEscolhas(escolhas) {
    const semCli = lerRascunhoDoPedido(sessao, SEM_CLIENTE, { semItens: true })
    const copia = restaurado.current ? null : lerRascunhoDoPedido(sessao, escolhasDe(janela.clienteId), { semItens: true })
    const antes = copia && mesmaBase(copia, semCli) ? copia : { clienteId: janela.clienteId, nome: janela.nome, itens: [] }
    gravarRascunhoDoPedido(sessao, escolhasDe(janela.clienteId), { ...antes, ...escolhas, base: baseDasEscolhas(semCli) }, { semItens: true })
  }
  function espelharNaComanda(escolhas) {
    if (conversa.pedido && !conversa.pedido.pedidoId) aplicarEscolhas(acoes, janela.conversaId, oQueMuda(escolhas, conversa.pedido))
  }
  const mudarPendentes = (mudanca) => {
    // #3537 F14: a cópia leva sempre as três escolhas da tela; parcial, ela apagava as outras ao reabrir. Antes de a
    // montagem voltar, a tela ainda não mostra tudo: aí só a mudança conta.
    const naTela = restaurado.current ? { janela: pedido.janela ?? null, meio: pedido.meio ?? null, trocoPara: pedido.trocoPara ?? null } : pendentes
    const novas = { ...naTela, ...mudanca }
    setPendentes(novas)
    guardarEscolhas(novas)
    // #3537 F13: a comanda vazia que já existe acompanha; senão o valor desfeito voltaria dela ao reabrir.
    espelharNaComanda(novas)
  }
  // #3537 F13: antes de a montagem guardada voltar (cardápio chegando), a escolha nova entra nela, para não ser trocada pela antiga.
  const escolher = (mudanca) => {
    const antiga = restaurado.current ? null : lerRascunhoDoPedido(sessao, chaveDoRascunho, { semItens: semCliente })
    if (antiga) gravarRascunhoDoPedido(sessao, chaveDoRascunho, { ...antiga, ...mudanca }, { semItens: semCliente })
    if (esperaItem) mudarPendentes(mudanca)
    else aplicarEscolhas(acoes, janela.conversaId, mudanca)
  }
  // #3537 F12: com a cliente e sem itens a conversa ignora a escolha; ela espera o primeiro item, como as que vieram antes.
  const esperaItem = Boolean(pendentes) || (!semCliente && !deFora && !jaTemPedido && !conversa.pedido?.itens?.length)

  useEffect(() => {
    if (!(jaTemPedido || deFora) || !doSemCliente.current) return
    const itensTexto = doSemCliente.current
    doSemCliente.current = null
    setAvisos((a) => [...a, `Ficaram de fora do pedido, porque a cliente já tem um em andamento: ${itensTexto}. Continuam guardados.`])
  }, [jaTemPedido, deFora])

  // Fechar, trocar de tela ou recarregar guarda a montagem (sessionStorage, por cliente).
  useEffect(() => {
    if (!restaurado.current || deFora || jaTemPedido || registrando) return
    const montagem = rascunhoDaMontagem({ ...janela, clienteId: chaveDoRascunho }, pedido, 'revisar', cardapio, { entrega, endereco: enderecoTexto, enderecoCadastrado })
    gravarRascunhoDoPedido(sessao, chaveDoRascunho, montagem, { semItens: semCliente })
    // #3537 F15: com itens, as escolhas já estão na montagem; a cópia que sobrasse voltaria num pedido seguinte.
    if (!semCliente && pedido.itens?.length) apagarRascunhoDoPedido(sessao, escolhasDe(janela.clienteId))
  }, [pedido, enderecoTexto, enderecoCadastrado, deFora])

  const { simulacao, erro: erroSimulacao } = useSimulacaoDoPedidoComErro({
    conversaId: semCliente ? null : janela.conversaId, clienteId: janela.clienteId, endereco: enderecoCadastrado, pedido, ativo: !semCliente,
  })
  // #3076: o dossiê chega depois de abrir; o endereço Padrão do cadastro preenche o campo que ninguém digitou.
  const enderecoDoCadastro = conversa.cliente?.endereco ?? null
  const [enderecoVisto, setEnderecoVisto] = useState(enderecoDoCadastro)
  if (enderecoDoCadastro !== enderecoVisto) {
    setEnderecoVisto(enderecoDoCadastro)
    const chegou = enderecoQueChegou(enderecoTexto, enderecoDoCadastro)
    if (chegou) setEnderecoTexto(chegou)
  }
  useEffect(() => {
    if (descartando) manter.current?.focus()
  }, [descartando])
  // #2944 (E1-05): "Calculando frete…" vem da mesma chave de simulação do hook: pedido que vale, sem resposta e sem erro.
  const calculando = !semCliente && simulacaoVale(pedido) && !simulacao && !erroSimulacao
  const itens = pedido.itens ?? []
  const total = simulacao?.total ?? itens.reduce((soma, l) => soma + (itemPorSku(cardapio, l.sku)?.preco ?? 0) * l.qtd, 0)
  const nome = janela.nome || conversa.nome || 'a cliente'
  // #2978: o Revisar só registra com endereço do cadastro (ou cadastrado agora) e igual ao que está digitado.
  const salvo = cadastro.enderecos.find((e) => e.id === enderecoId)
  const enderecoDoPedido = enderecoVigente(enderecoCadastrado ?? conversa.cliente?.endereco ?? null, enderecoTexto)
  // #3537: com endereço salvo marcado, é ele que vai (`enderecoId`); o digitado fica para "Outro endereço".
  const enderecoDaEntrega = salvo ? textoDoEnderecoSalvo(salvo) : enderecoDoPedido
  const enderecoValido = Boolean(enderecoDaEntrega) && !faltaEndereco(erroSimulacao)
  // #2978: sem celular a caixa fica desmarcada e desabilitada, e o aviso explica; nunca "vamos enviar" junto de "não será avisada".
  // #3537 F6c: o celular digitado no formulário vale para o aviso; `cadastro.salvar` o grava antes de gerar e de enviar.
  const conversaDoAviso = semCliente ? conversa : conversaComCelularDaTela(conversa, cadastro)
  const semCelular = !semCliente && Boolean(avisoSemCelular(conversaDoAviso, true))
  const enviar = enviarAoCliente && !semCelular

  const fechar = () => acoes.fecharJanelaDoPedido()
  // #3537: caminho para o pedido que já está em andamento: abre a conversa no Atendimento, sem gerar outro.
  const abrirPedidoEmAndamento = () => { acoes.selecionar(janela.conversaId); acoes.fecharJanelaDoPedido(); window.location.hash = hashDoModulo('atendimento', 'balcao') }
  // #3537 F11: o menu só libera quando o "Registrar e receber" termina (com sucesso ou erro); no erro a tela segue com o
  // "Tentar receber de novo". O lançamento começa no registro, antes de o estado dele chegar.
  const recebendo = Boolean(registrado?.pagoAgora) && (!pagamento || pagamento.estado === 'lancando')
  registrandoRef.current = registrando && !registrado
  if (recebendo) registrandoRef.current = true
  // #3537 F4c: o "+" e o "−" do cardápio de escolha (#3536) agem no rascunho da janela, nunca na conversa aberta.
  const somarDoCardapio = (produto) => {
    if (somaEhDaJanela(conversa, montouNaJanela.current)) montouNaJanela.current = true
    somarNaJanela(acoes, janela, produto)
  }
  const ajustarDoCardapio = (sku, delta) => ajustarNaJanela(acoes, janela, chaveDoToque(pedido, sku), delta)
  // #3537 F4s: o clique duplo não manda o segundo POST; sem sucesso, o Registrar volta a valer.
  // #3537 F5: Pago agora lança no caixa depois de gerar (relendo o pedido a cada tentativa); o recibo sai depois de
  // gerar, ou depois de pagar quando e Pago agora.
  const lerPedido = (pedidoId) => lerPedidoDaConversa(janela.conversaId, pedidoId)
  async function receberPagoAgora(pedidoId, metodo) {
    if (recebendoRef.current) return null
    recebendoRef.current = true
    setPagamento({ estado: 'lancando', mensagem: '' })
    const r = await receberAgora({ pedidoId, lerPedido, registrar: pagamentoRef.current, metodo })
    recebendoRef.current = false
    setPagamento(r)
    return r
  }
  async function mandarRecibo(pedidoId) {
    setEnviandoRecibo(true)
    const r = await avisarReciboDoPedido(pedidoId)
    setRecibo(r)
    setEnviandoRecibo(false)
    return r
  }
  // #3537 F6c: só entra o que falta (usar de novo não dobra) e o que ficou de fora aparece.
  function usarComanda(c) {
    const { dentro, fora } = separarLinhasDaComanda(c, cardapio)
    const { somar, aviso: jaEstava } = repartirComanda(dentro, itens, cardapio)
    if (somaEhDaJanela(conversa, montouNaJanela.current)) montouNaJanela.current = true
    remontarNaJanela(acoes, janela, somar, cardapio)
    // #3537 F6b: comanda reaberta (já usada, ou em parte no pedido): o que entra agora é dito, nada volta calado.
    const voltou = somar.length > 0 && (jaEstava || comandaJaUsada(c.linkId)) && textoDoQueEntrou(somar, cardapio)
    marcarComandaUsada(c.linkId)
    const novos = [fora.length > 0 && textoDasLinhasDeFora(fora), jaEstava, voltou].filter(Boolean)
    setAvisos((a) => [...new Set([...a, ...novos])])
    setDecididas((d) => [...d, c.linkId])
    setUsadas((u) => [...u, c.linkId])
  }
  async function descartarDaComanda(c) {
    setErro(null); setDescartandoComanda(true)
    const r = await descartarDoLink(conversa.id, c.linkId, descartarComandaCliente)
    setDescartandoComanda(false)
    if (!r.saiu) { setErro(r.aviso); return }
    setComandas((lista) => lista.filter((x) => x.linkId !== c.linkId))
    setDescartarComanda(null)
    if (r.aviso) setAvisos((a) => [...new Set([...a, r.aviso])])
  }
  const aviso = avisoAoCliente({ avisar: enviarAoCliente, telefone: conversaDoAviso.cliente?.telefone ?? null, canal: conversa.canal ?? null,
    telefoneCanal: conversa.cliente?.telefoneCanal ?? null, meio: pedido.meio, pagoAgora: recebeAgora })
  async function registrar() {
    if (enviandoRef.current || semCliente) return
    enviandoRef.current = true
    setRegistrando(true); setErro(null)
    const resultado = await registrarDaJanela({
      acoes, janela, meio: meioDoPedido(pedido.meio, recebeAgora), enviarAoCliente: aviso.enviarAoCliente, enderecoId, antesDeGerar: cadastro.salvar,
      aoRegistrar: (pedidoNovo) => {
        apagarRascunhoDoPedido(sessao, janela.clienteId); apagarRascunhoDoPedido(sessao, escolhasDe(janela.clienteId)); anunciarPedidoRegistrado(pedidoNovo)
        // #3537 F6b: sem esperar, para não segurar a baixa nem o recibo; a falha só vira aviso no sucesso.
        if (usadas.length > 0) descartarComandasUsadas(conversa.id, usadas, descartarComandaCliente).then(setAvisoDaComanda)
        setRegistrado({
          pedidoId: pedidoNovo.pedidoId, numero: pedidoNovo.numero ?? null, cliente: nome, total, meio: pedido.meio, janela: pedido.janela,
          requerAprovacao: pedidoNovo.requerAprovacao,
          rotuloJanela: janelasLidas.find((j) => j.id === pedido.janela)?.rotulo ?? null,
          itens: itens.map((l) => ({ chave: chaveDaLinha(l), qtd: l.qtd, nome: itemPorSku(cardapio, l.sku)?.nome ?? l.sku, valor: valorNoCardapio(cardapio, l) })),
          em: Date.now(), pagoAgora: recebeAgora, avisoOnline: aviso.enviarAoCliente, avisoRecibo: aviso.recibo, motivoDoAviso: aviso.motivo, metodoRecebido: formaRecebida,
        })
      },
    })
    if (resultado.erro) { enviandoRef.current = false; setErro(resultado.erro); setRegistrando(false); return }
    const pedidoId = resultado.pedido?.pedidoId
    if (!pedidoId) return
    if (recebeAgora) {
      const r = await receberPagoAgora(pedidoId, formaRecebida)
      if (r?.estado === 'pago' && aviso.recibo === 'depois_de_pagar') await mandarRecibo(pedidoId)
    }
    if (aviso.recibo === 'depois_de_gerar') await mandarRecibo(pedidoId)
  }
  async function cadastrarEndereco() {
    setCadastrando(true); setErroEndereco(null)
    const r = await cadastrarEnderecoDaJanela({ acoes, conversa, texto: enderecoTexto })
    if (r.erro) setErroEndereco(r.erro)
    else setEnderecoCadastrado(enderecoTexto.trim())
    // #3537: o endereço novo segue como texto digitado; a lista salva relê para mostrá-lo.
    if (!r.erro) { setEscolha(null); cadastro.recarregar() }
    setCadastrando(false)
  }
  async function cadastrarCelular() {
    setCelular((c) => ({ ...c, erro: null, gravando: true }))
    const r = await cadastrarCelularDaJanela({ acoes, conversa, texto: celular.texto })
    setCelular((c) => ({ ...c, erro: r.erro ?? null, gravando: false }))
    if (!r.erro) cadastro.recarregar()
  }
  function descartar() {
    apagarRascunhoDoPedido(sessao, chaveDoRascunho)
    if (!semCliente) apagarRascunhoDoPedido(sessao, escolhasDe(janela.clienteId))
    if (!conversa.pedido?.pedidoId) aplicarEscolhas(acoes, janela.conversaId, { janela: null, meio: null, trocoPara: null })
    for (const linha of itens) acoes.removerItem(janela.conversaId, chaveDaLinha(linha))
    fechar()
  }

  // #2944 (E1-01): o motivo do bloqueio fica visível ao lado do botão. O texto "Pode continuar" nunca aparece (só com o
  // botão desabilitado); ele mantém o invólucro do Botao estável para o foco não se perder ao habilitar.
  const comandaPendente = comandas.some((c) => !decididas.includes(c.linkId))
  const faltaForma = recebeAgora && !metodoDaBaixaValido(formas, formaRecebida) ? 'Escolha como recebeu o pagamento' : null
  // #3537 F8b: no Pago agora a forma de pagamento sai da tela; o bloqueio olha o meio que vai para a API.
  const pedidoDoBloqueio = { ...pedido, meio: meioDoPedido(pedido.meio, recebeAgora) }
  const motivoAvancar = semCliente ? MOTIVO_SEM_CLIENTE : comandaPendente ? 'Decida sobre a comanda aberta antes de gerar' : motivoDeBloqueio({ passo: 'revisar', itens, pedido: pedidoDoBloqueio, entrega, erroSimulacao, simulacao, enderecoValido, calculando, cardapio: leitura, foraDeHoje: nomesForaDeHoje(itens, cardapio) }) || faltaForma
  const motivoRegistrando = 'Registrando o pedido'
  const comoRecebeu = recebeAgora && !faltaForma ? formas.opcoes.find((o) => o.valor === formaRecebida)?.rotulo ?? null : null
  // #2974/#3537 F8b: o campo do frete só existe fora da área (a combinar) ou já combinado.
  const temCampoDeFrete = Boolean(simulacao?.freteACombinar) || pedido.freteCombinado !== undefined
  // #3537 F8a: a faixa é o atalho até as linhas, que ficam depois do cardápio (acima dele a tela pularia a cada "+").
  const irAosItens = () => { itensRef.current?.scrollIntoView?.({ block: 'start' }); itensRef.current?.focus({ preventScroll: true }) }
  // #3537 F8b: rola até o campo e o foca; sem o campo na tela, vai para a seção "Entrega e pagamento".
  const irAoCampo = (pedido) => {
    // #3537 F10d1: sem cliente o endereço está desabilitado; o caminho é escolher o cliente, no combo.
    const campo = semCliente && pedido === 'endereco' ? 'cliente' : pedido
    const alvo = CAMPOS_NA_TELA[campo].map((s) => formularioRef.current?.querySelector(s)).find(Boolean) ?? entregaRef.current
    alvo?.scrollIntoView?.({ block: alvo.matches?.('input, select, button') ? 'center' : 'start' })
    alvo?.focus({ preventScroll: true })
  }
  // O botão bloqueado leva ao que falta: as escolhas de entrega, à seção delas; o resto, ao próprio destino.
  const irAoQueFalta = () => {
    const campo = campoDoBloqueio(motivoAvancar)
    if (campo === 'entrega') entregaRef.current?.focus()
    else if (campo) irAoCampo(campo)
  }
  // #3537 F8a: o rodapé da janela leva só a faixa, o erro, o motivo e o botão; as escolhas ficam no formulário.
  const rodape = <>
    <AvisoDaAcaoApi />
    {erro && <p className={css.erro} role="alert">{erro}</p>}
    <p className={css.faixa} aria-live="polite" aria-busy={calculando}>
      {itens.length > 0
        ? <Botao className={css.atalho} title="Ver os itens do pedido" onClick={irAosItens}>{textoDaFaixa(itens, moeda(total))}</Botao>
        : textoDaFaixa(itens, moeda(total))}
    </p>
    {motivoAvancar && <p id="motivo-do-registrar" className={css.motivo} role="status">{motivoAvancar}</p>}
    <Botao variante="primario" className={css.registrar} aria-describedby={motivoAvancar ? 'motivo-do-registrar' : undefined} disabled={registrando} aria-disabled={Boolean(motivoAvancar) || undefined} motivo={motivoAvancar ?? motivoRegistrando} onClick={() => { if (motivoAvancar) { irAoQueFalta(); return } registrar() }}>{registrando ? 'Registrando…' : recebeAgora ? 'Registrar e receber' : 'Registrar pedido'}</Botao>
  </>
  const titulo = semCliente ? 'Novo pedido' : `Novo pedido de ${nome}`
  // #3537 F10: o endereço mora na faixa de cima, ao lado do cadastro; com endereço salvo marcado não há o que digitar.
  const blocoDoEndereco = (
    <>
      {salvo ? null : <>
        <div data-campo="endereco"><CampoTexto rotulo="Endereço de entrega" disabled={semCliente} value={enderecoTexto} erro={erroEndereco} onChange={(e) => { setEnderecoTexto(e.target.value); setErroEndereco(null) }} /></div>
        {!semCliente && <Botao disabled={cadastrando || !enderecoTexto.trim() || enderecoValido} motivo={cadastrando ? 'Cadastrando…' : enderecoValido ? 'Este já é o endereço do cadastro' : 'Escreva o endereço de entrega'} onClick={cadastrarEndereco}>{cadastrando ? 'Cadastrando…' : 'Cadastrar endereço'}</Botao>}
        {enderecoValido && <p className={css.aviso} role="status">Entrega no endereço do cadastro: {enderecoDoPedido}</p>}
      </>}
      {erroDaSimulacaoNaEntrega(erroSimulacao, erroEndereco) && <p className={css.erro} role="alert">{textoDoErro(erroSimulacao, { noPassoDaEntrega: true })}</p>}
    </>
  )
  const topo = (
    <ClienteDoPedido clienteId={janela.clienteId} nome={nome} cadastro={cadastro} endereco={enderecoId} aoEscolherEndereco={setEscolha} ocupado={registrando}
      semCliente={semCliente} focarCombo={semCliente} blocoDoEndereco={blocoDoEndereco}
      campoDoCelular={(clienteId, novoPedido) => <CelularDoPedido clienteId={clienteId} novoPedido={novoPedido} />} />
  )
  const sair = () => { if (!registrandoRef.current) fechar() }

  if (registrado) return <PedidoRegistrado registrado={registrado} pagamento={pagamento} recibo={recibo} enviandoRecibo={enviandoRecibo} focoDeVolta={focoDeVolta} aoFechar={recebendo ? undefined : fechar} aoSair={sair} aoAbrirConversa={abrirPedidoEmAndamento} casca={Casca}
    aoReceber={() => receberPagoAgora(registrado.pedidoId, registrado.metodoRecebido)} aoEnviarRecibo={() => mandarRecibo(registrado.pedidoId)} avisoDaComanda={avisoDaComanda} recebendo={recebendo} />

  if (mostrarAvisoDePedidoEmAndamento({ jaTemPedido, registrando })) {
    return (
      <Casca titulo={titulo} focoDeVolta={focoDeVolta} aoFechar={fechar} aoSair={sair} rodape={<Botao onClick={fechar}>Entendi</Botao>} telaCheia>
        <div className={css.recipiente}>
          {topo}
          {avisos.map((aviso) => <p key={aviso} className={css.aviso} role="status">{aviso}</p>)}
          <p className={css.aviso} role="status">{AVISO_PEDIDO_EM_ANDAMENTO}</p>
          <Botao variante="primario" onClick={abrirPedidoEmAndamento}>Abrir o pedido em andamento</Botao>
        </div>
      </Casca>
    )
  }

  const linhasDoResumo = linhasDaRevisao({ pedido, simulacao, endereco: enderecoDaEntrega, rotuloDaJanela: janelasLidas.find((j) => j.id === pedido.janela)?.rotulo, calculando, pagoAgora: recebeAgora, comoRecebeu })
    .map((l) => (semCliente && (l.chave === 'frete' || l.chave === 'endereco') ? { ...l, valor: 'Depois do cliente', pendente: false } : l))
  return (
    <Casca titulo={titulo} focoDeVolta={focoDeVolta} aoFechar={registrando ? undefined : fechar} aoSair={sair} segurarFechamento={registrando} registrando={registrando} focarCombo={semCliente} rodape={rodape} telaCheia>
      <div className={css.recipiente}>
        <div ref={formularioRef} className={css.formulario}>
          {topo}
          {calculando && <p className={css.vazio} role="status">Calculando frete…</p>}
          {comandas.filter((c) => !decididas.includes(c.linkId)).map((c) => (
            <section key={c.linkId} className={css.comanda} aria-label="Comanda aberta do cliente" tabIndex={-1} data-campo="comanda">
              <p role="status">A cliente tem uma comanda aberta: {c.nome ?? 'sem nome'}, {textoDasUnidades(c.selecao)}, {moeda(c.selecao.reduce((soma, i) => soma + i.qtd * i.preco, 0))}.</p>
              <div>
                <Botao variante="primario" disabled={!cardapioPronto(cardapio)} motivo="Aguarde o cardápio carregar" onClick={() => usarComanda(c)}>Usar esta comanda</Botao>
                {/* `motivo` nos dois: o invólucro é o mesmo, o <button> não remonta e o foco fica nele ao pedir a confirmação. */}
                {descartarComanda === c.linkId
                  ? <Botao variante="perigo" disabled={registrando || descartandoComanda} motivo={registrando ? motivoRegistrando : 'Descartando a comanda'} onClick={() => descartarDaComanda(c)}>Confirmar descarte da comanda</Botao>
                  : <Botao variante="texto" motivo="Descartando a comanda" onClick={() => setDescartarComanda(c.linkId)}>Descartar comanda</Botao>}
              </div>
            </section>
          ))}
          {avisos.map((aviso) => <p key={aviso} className={css.aviso} role="status">{aviso}</p>)}
          <div className={css.tres}>
            <section className={css.cardapio} aria-label="Cardápio do dia" tabIndex={-1} data-campo="cardapio">
              {leitura.tipo === 'carregando' ? <EsqueletoDeLista linhas={4}>Carregando o cardápio…</EsqueletoDeLista>
                : leitura.tipo === 'falhou' ? <output className={css.aviso}>{leitura.mensagem}</output>
                  : <EscolhaDoCardapio variante="cartao" pedido={pedido} aoEscolher={somarDoCardapio} aoAjustar={ajustarDoCardapio} />}
            </section>
            <div className={css.centro}>
              <section aria-label="Pedido">
                <h3 ref={itensRef} tabIndex={-1} className={css.tituloDosItens} data-campo="itens">Itens do pedido</h3>
                <Linhas itens={itens} cardapio={cardapio} janela={janela} acoes={acoes} editavel />
              </section>
              <section ref={entregaRef} tabIndex={-1} className={css.entrega} aria-label="Entrega e pagamento">
                <h3 className={css.tituloDosItens}>Entrega</h3>
                <SeletorJanelaApi key={janela.conversaId} pedido={pedido} editavel aoLerJanelas={lerJanelas} aoEscolher={(j, avisar) => (restaurado.current && !esperaItem ? acoes.escolherJanela(janela.conversaId, j, avisar) : escolher({ janela: j }))} />
                {/* #2974: fora da área o frete é combinado com a cliente, como na comanda do Atendimento (#2219). */}
                {temCampoDeFrete && (
                  <div data-campo="frete">
                    <CampoReais
                      rotulo="Frete combinado"
                      dica="CEP fora da área de entrega. Digite o frete que você combinou com a cliente; zero é frete grátis."
                      placeholder="A combinar"
                      mostrarZero
                      centavos={pedido.freteCombinado != null ? Math.round(pedido.freteCombinado * 100) : null}
                      ler={lerMoeda}
                      aoMudar={(centavos) => acoes.definirFreteCombinado(janela.conversaId, centavos == null ? null : centavos / 100)}
                    />
                  </div>
                )}
                {/* #3537 F8b: no Pago agora "Como recebeu" toma o lugar da forma de pagamento; juntos se contradiziam. */}
                <h3 className={css.subtitulo}>{recebeAgora ? 'Pagamento' : 'Forma de pagamento'}</h3>
                <div className={css.pagamento} data-campo="pagamento">
                  <label className={css.enviar}>
                    <input type="checkbox" checked={recebeAgora} disabled={registrando || semCliente} onChange={(e) => setRecebeAgora(e.target.checked)} />
                    Pago agora: lança o pagamento no caixa ao gerar
                  </label>
                  {recebeAgora
                    ? <CampoComoRecebeu formas={formas} value={formaRecebida} onChange={setFormaEscolhida} disabled={registrando} />
                    : <EscolhaDeMeio escolhido={pedido.meio ?? null} pedido={pedido} conversaId={janela.conversaId} aoEscolher={(meio) => escolher({ meio })}
                      aoDefinirTroco={esperaItem || semCliente ? (trocoPara) => escolher({ trocoPara }) : undefined} />}
                </div>
                <div className={css.opcoes}>
                  <label className={css.enviar}>
                    <input type="checkbox" checked={enviar} disabled={semCelular || semCliente} onChange={(e) => setEnviar(e.target.checked)} />
                    {semCelular ? 'Avisar a cliente pelo WhatsApp (precisa do celular)' : `Avisar ${nome} pelo WhatsApp`}
                  </label>
                  {!semCelular && !semCliente && aviso.motivo && <p className={css.motivo} role="status">{aviso.motivo}</p>}
                  {!semCliente && avisoSemCelular(conversaDoAviso, enviarAoCliente) && <>
                    <p className={css.aviso} role="status">{avisoSemCelular(conversaDoAviso, enviarAoCliente)}</p>
                    <CampoTexto rotulo="Celular com DDD" tipo="tel" inputMode="tel" autoComplete="off" placeholder="(11) 98888-7777" value={celular.texto} erro={celular.erro}
                      dica="Fica gravado no cadastro da cliente." onChange={(e) => setCelular({ texto: e.target.value, erro: null, gravando: false })} />
                    <Botao disabled={celular.gravando || !celular.texto.trim()} motivo={celular.gravando ? 'Gravando…' : 'Digite o celular com DDD'} onClick={cadastrarCelular}>{celular.gravando ? 'Gravando…' : 'Salvar celular'}</Botao>
                  </>}
                  {!deFora && itens.length > 0 && (descartando
                    ? <>
                      <Botao variante="perigo" disabled={registrando} motivo={motivoRegistrando} onClick={descartar}>Confirmar descarte</Botao>
                      <Botao ref={manter} variante="texto" disabled={registrando} motivo={motivoRegistrando} onClick={() => setDescartando(false)}>Manter rascunho</Botao>
                    </>
                    : <Botao variante="texto" onClick={() => setDescartando(true)}>Descartar rascunho</Botao>)}
                </div>
              </section>
            </div>
            {/* #3537 F8a: painel só de conferência. Com as linhas editáveis ao lado, a lista do resumo é só do celular. */}
            <aside className={css.resumoFixo} aria-label="Resumo do pedido">
              <div className={css.listaDoResumo}><Linhas itens={itens} cardapio={cardapio} janela={janela} acoes={acoes} /></div>
              <dl className={css.resumo}>
                {linhasDoResumo.map((l) => (
                  <div key={l.chave} className={css.linhaRevisao}>
                    <dt>{l.rotulo}</dt><dd className={l.pendente ? css.pendente : undefined}>{l.valor}</dd>
                    {/* Frete sem campo não tem o que alterar; o botão só guarda o lugar, fora do foco e da leitura. */}
                    <Botao variante="texto" className={l.chave === 'frete' && !temCampoDeFrete ? css.semCampo : undefined} aria-label={`Alterar ${l.rotulo.toLowerCase()}`} onClick={() => irAoCampo(l.chave)}>Alterar</Botao>
                  </div>
                ))}
                <div className={`${css.linhaRevisao} ${css.linhaTotal}`}><dt>Total</dt><dd aria-busy={calculando}>{moeda(total)}</dd></div>
              </dl>
            </aside>
          </div>
        </div>
      </div>
    </Casca>
  )
}

// #3520: o campo guarda a digitação e só a entrega ao sair ou no Enter, porque cada entrega mexe no saldo local.
// Vazio ou zero não remove o prato: o campo volta a mostrar a quantidade que estava.
function CampoDeQuantidade({ qtd, nome, aoDefinir }) {
  const [digitado, setDigitado] = useState(null)
  const entregar = () => {
    if (digitado === null) return
    const nova = Number(digitado)
    if (nova > 0 && nova !== qtd) aoDefinir(nova)
    setDigitado(null)
  }
  return (
    <input type="text" inputMode="numeric" autoComplete="off" aria-label={`Unidades de ${nome}`} value={digitado ?? qtd}
      onChange={(e) => { if (/^\d{0,4}$/.test(e.target.value)) setDigitado(e.target.value) }}
      onBlur={entregar} onKeyDown={(e) => { if (e.key === 'Enter') entregar() }}
      onFocus={(e) => e.target.select()} onMouseUp={(e) => e.preventDefault()} />
  )
}

// #3537 F8c: sem preço conhecido não se mostra valor.
function ValorDaLinha({ valor }) {
  return valor == null ? null : <span className={css.valor}>{moeda(valor)}</span>
}

function Linhas({ itens, cardapio, janela, acoes, editavel = false }) {
  const nomeDe = (sku) => itemPorSku(cardapio, sku)?.nome ?? sku
  // #3537 F6b: prato ou porção fora do cardápio de hoje não ganha unidade; tirar continua valendo.
  const fora = (l) => nomesForaDeHoje([l], cardapio).length > 0
  if (itens.length === 0) return <p className={css.vazio}>Some itens do cardápio para montar o pedido.</p>
  return (
    <ul className={css.lista}>
      {itens.map((l) => (
        <li key={chaveDaLinha(l)}>
          <span className={css.item}>
            <span>{editavel ? nomeDe(l.sku) : `${l.qtd}x ${nomeDe(l.sku)}`}</span>
            <ValorDaLinha valor={valorNoCardapio(cardapio, l)} />
          </span>
          {editavel && (
            <>
              <div className={css.contador} role="group" aria-label={`Quantidade de ${nomeDe(l.sku)}`}>
                <Botao className={css.toque44} aria-label={`Tirar um ${nomeDe(l.sku)}`} onClick={(e) => { const titulo = l.qtd === 1 ? e.currentTarget.closest('section')?.querySelector('[data-campo="itens"]') : null; ajustarNaJanela(acoes, janela, chaveDaLinha(l), -1); titulo?.focus({ preventScroll: true }) }}>−</Botao>
                <CampoDeQuantidade qtd={l.qtd} nome={nomeDe(l.sku)} aoDefinir={(qtd) => definirNaJanela(acoes, janela, chaveDaLinha(l), qtd)} />
                <Botao className={css.toque44} aria-label={`Somar um ${nomeDe(l.sku)}`} disabled={fora(l)} motivo={fora(l) ? 'Fora do cardápio de hoje' : undefined} onClick={() => ajustarNaJanela(acoes, janela, chaveDaLinha(l), 1)}>+</Botao>
              </div>
              <div className={css.obs}><CampoTexto rotulo={`Observação de ${nomeDe(l.sku)}`} value={l.obs ?? ''} onChange={(e) => acoes.ajustarObservacao(janela.conversaId, chaveDaLinha(l), e.target.value)} /></div>
            </>
          )}
        </li>
      ))}
    </ul>
  )
}
