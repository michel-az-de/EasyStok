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
  ajustarNaJanela, definirNaJanela, avisoSemCelular, cadastrarCelularDaJanela, cadastrarEnderecoDaJanela, motivoDeBloqueio, remontarNaJanela, textoDaFaixa, cardapioPronto, situacaoDoCardapio, comandaDeFora, enderecoQueChegou, enderecoVigente, mostrarAvisoDePedidoEmAndamento, pedidoJaCriadoNaConversa, faltaEndereco, precisaNovaComanda, podeAvancarDaEntrega, rascunhoDaMontagem, registrarDaJanela, somaEhDaJanela,
  restaurarRascunho, somarNaJanela, textoDoErro, erroDaSimulacaoNaEntrega,
} from '../aplicacao/janelaDoPedido'
import { EscolhaDeMeio } from '../features/ficha-cliente/EscolhaDeMeio'
import { SeletorJanelaApi } from '../features/ficha-cliente/SeletorJanelaApi'
import { ClienteDoPedido } from '../features/novo-pedido/ClienteDoPedido'
import { CelularDoPedido } from '../features/gestao/cadastros/CelularDoPedido'
import { disponivelHoje, itemPorSku, itensAtivos, porcaoDoToque, produtoDaPorcao } from '../dominio/cardapio'
import { simulacaoVale } from '../dominio/simulacaoPedido'
import { chaveDaLinha, quantidadeNoPedido } from '../dominio/pedido'
import { filtrarCardapio } from '../dominio/filtroDoCardapio'
import { escolhaDeEndereco, textoDoEnderecoSalvo } from '../dominio/novoPedido'
import { lerSessao } from '../infra/api/sessao'
import { lerMoeda, moeda } from '../dominio/formato'
import { linhasDaRevisao } from '../dominio/resumoPedido'
import { apagarRascunhoDoPedido, gravarRascunhoDoPedido, lerRascunhoDoPedido } from '../infra/api/rascunhosDoPedido'
import { hashDoModulo } from '../dominio/modulos'
import css from './novoPedidoJanela.module.css'

// #2921 (fase 1): o "Novo pedido" monta na própria tela (Pedidos, Clientes, Ficha), sem trocar a hash nem selecionar a
// conversa. A montagem mora em `conversas[].pedido` da conversa da janela (`janelaDoPedido.conversaId`). Fica em `app/`
// porque junta Atendimento, Ficha e Cardápio, e feature não importa feature. Não há campo de mensagem aqui: o resumo
// sai pelo `enviarAoCliente` do próprio pedido.
// #3537: formulário de tela cheia, que abre pelo cliente (combo, cadastro e endereços).
const AVISO_PEDIDO_EM_ANDAMENTO = 'Esta cliente já tem um pedido em andamento nesta conversa. Veja e ajuste o pedido em Pedidos ou no Atendimento; um novo pedido só pode ser montado depois que ele for concluído.'
const PASSOS = [{ id: 'itens', rotulo: 'Itens' }, { id: 'entrega', rotulo: 'Entrega e pagamento' }, { id: 'revisar', rotulo: 'Revisar' }]

const doToque = (item) => {
  if ((item.porcoes ?? []).length === 0) return item
  const porcao = porcaoDoToque(item)
  return porcao ? produtoDaPorcao(item, porcao) : null
}

export function NovoPedidoJanela() {
  const { janelaDoPedido, conversas } = useAtendimento()
  if (!janelaDoPedido) return null
  if (!janelaDoPedido.conversaId) return <NovoPedidoSemCliente />
  const conversa = conversas.find((c) => c.id === janelaDoPedido.conversaId)
  if (!conversa) return null
  return <Janela janela={janelaDoPedido} conversa={conversa} />
}

// #3537: "Novo pedido" sem cliente: tela cheia só com o combo. Escolhido o cliente, o fluxo de sempre abre a conversa e
// a janela passa a ter conversaId, e aí a montagem aparece.
function NovoPedidoSemCliente() {
  const acoes = useAcoes()
  const cadastro = useClienteDoNovoPedido(null)
  return (
    <Modal titulo="Novo pedido" telaCheia aoFechar={() => acoes.fecharJanelaDoPedido()}>
      <ClienteDoPedido clienteId={null} nome="" cadastro={cadastro} endereco={null} aoEscolherEndereco={() => {}}
        campoDoCelular={(clienteId, novoPedido) => <CelularDoPedido clienteId={clienteId} novoPedido={novoPedido} />} />
    </Modal>
  )
}

// #3537: trocar de cliente no combo remonta a montagem. O Voltar do navegador (#2944, E1-18: fecha, com o rascunho já
// guardado, menos no meio do Registrar) e o foco de volta à origem são da janela aberta, não de cada montagem.
function Janela({ janela, conversa }) {
  const acoes = useAcoes()
  const registrandoRef = useRef(false)
  const [focoDeVolta] = useState(() => (typeof document === 'undefined' ? null : document.activeElement))
  useEffect(() => ligarVoltarDaJanela(window, () => { if (!registrandoRef.current) acoes.fecharJanelaDoPedido() }), [])
  return <Montagem key={janela.conversaId} janela={janela} conversa={conversa} registrandoRef={registrandoRef} focoDeVolta={focoDeVolta} />
}

function Montagem({ janela, conversa, registrandoRef, focoDeVolta }) {
  const sessao = lerSessao()
  const acoes = useAcoes()
  const catalogo = useCatalogo()
  const { cardapio } = catalogo
  const leitura = situacaoDoCardapio(catalogo)
  // #3537: `escolha` é o endereço marcado (undefined = ainda não marcou; null = digitado). O pedido da janela é o da
  // conversa com o endereço salvo que vale, para a simulação, o rascunho e o Registrar.
  const cadastro = useClienteDoNovoPedido(janela.clienteId)
  const [escolha, setEscolha] = useState(undefined)
  const enderecoId = cadastro.visto ? escolhaDeEndereco(cadastro.enderecos, escolha) : escolha ?? null
  const pedido = useMemo(() => {
    const daConversa = conversa.pedido ?? { itens: [] }
    return enderecoId || escolha === null ? { ...daConversa, enderecoId } : daConversa
  }, [conversa.pedido, enderecoId, escolha])
  const [passo, setPasso] = useState('itens')
  const [busca, setBusca] = useState('')
  const [avisos, setAvisos] = useState([])
  const [enviarAoCliente, setEnviar] = useState(true)
  const [registrando, setRegistrando] = useState(false)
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
  // #2944 (E1-02): a troca de passo remove o botão focado; o foco vai ao título do passo (WCAG 2.4.3).
  const tituloDoPasso = useRef(null)
  const primeiroPasso = useRef(true)
  const manter = useRef(null)
  // #2941: a montagem da própria janela não é "comanda de fora"; a de fora é reavaliada a cada render.
  const montouNaJanela = useRef(false)
  const deFora = comandaDeFora(conversa, montouNaJanela.current)
  const jaTemPedido = pedidoJaCriadoNaConversa(conversa)

  // Reabrir a mesma cliente: refaz a montagem com o cardápio de hoje e volta ao passo em que parou.
  useEffect(() => {
    // Pedido anterior já entregue ou cancelado: comanda nova (mesmo caminho do Atendimento) e restaura na volta.
    // #3537: vem antes da guarda; senão um pedido que encerra com a janela aberta não ganhava comanda nova.
    if (precisaNovaComanda(conversa)) { acoes.novaComanda(janela.conversaId); return }
    if (restaurado.current) return
    if (deFora || jaTemPedido) { restaurado.current = true; return }
    const guardado = lerRascunhoDoPedido(sessao, janela.clienteId)
    if (guardado && !cardapioPronto(cardapio)) return
    restaurado.current = true
    if (!guardado) return
    const volta = restaurarRascunho(guardado, cardapio)
    if (volta.itens.length > 0) montouNaJanela.current = true
    remontarNaJanela(acoes, janela, volta.itens, cardapio)
    if (volta.endereco) setEnderecoTexto(volta.endereco)
    if (volta.enderecoCadastrado) setEnderecoCadastrado(volta.enderecoCadastrado)
    if (volta.enderecoId !== undefined) setEscolha(volta.enderecoId)
    if (volta.janela) acoes.escolherJanela(janela.conversaId, volta.janela)
    if (volta.meio) acoes.escolherMeioPagamento?.(janela.conversaId, volta.meio)
    setAvisos(volta.avisos)
    setPasso(volta.itens.length > 0 ? volta.passo : 'itens')
  }, [cardapio, conversa.pedido])

  // Fechar, trocar de tela ou recarregar guarda a montagem (sessionStorage, por cliente).
  useEffect(() => {
    if (!restaurado.current || deFora || jaTemPedido || registrando) return
    gravarRascunhoDoPedido(sessao, janela.clienteId, rascunhoDaMontagem(janela, pedido, passo, cardapio, { entrega, endereco: enderecoTexto, enderecoCadastrado }))
  }, [pedido, passo, enderecoTexto, enderecoCadastrado, deFora])

  const { simulacao, erro: erroSimulacao } = useSimulacaoDoPedidoComErro({
    conversaId: janela.conversaId, clienteId: janela.clienteId, endereco: enderecoCadastrado, pedido, ativo: passo !== 'itens',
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
    if (primeiroPasso.current) { primeiroPasso.current = false; return }
    tituloDoPasso.current?.focus()
  }, [passo])
  useEffect(() => {
    if (descartando) manter.current?.focus()
  }, [descartando])
  // #2944 (E1-05): "Calculando frete…" vem da mesma chave de simulação do hook: pedido que vale, sem resposta e sem erro.
  const calculando = passo !== 'itens' && simulacaoVale(pedido) && !simulacao && !erroSimulacao
  const ativos = useMemo(() => filtrarCardapio(itensAtivos(cardapio), { busca }).filter((i) => disponivelHoje(i)), [cardapio, busca])
  const itens = pedido.itens ?? []
  const qtdDe = (sku) => quantidadeNoPedido(pedido, sku)
  const total = simulacao?.total ?? itens.reduce((soma, l) => soma + (itemPorSku(cardapio, l.sku)?.preco ?? 0) * l.qtd, 0)
  const nome = janela.nome || conversa.nome || 'a cliente'
  // #2978: o Revisar só registra com endereço do cadastro (ou cadastrado agora) e igual ao que está digitado.
  const salvo = cadastro.enderecos.find((e) => e.id === enderecoId)
  const enderecoDoPedido = enderecoVigente(enderecoCadastrado ?? conversa.cliente?.endereco ?? null, enderecoTexto)
  // #3537: com endereço salvo marcado, é ele que vai (`enderecoId`); o digitado fica para "Outro endereço".
  const enderecoDaEntrega = salvo ? textoDoEnderecoSalvo(salvo) : enderecoDoPedido
  const enderecoValido = Boolean(enderecoDaEntrega) && !faltaEndereco(erroSimulacao)
  // #2978: sem celular a caixa fica desmarcada e desabilitada, e o aviso explica; nunca "vamos enviar" junto de "não será avisada".
  const semCelular = Boolean(avisoSemCelular(conversa, true))
  const enviar = enviarAoCliente && !semCelular

  const fechar = () => acoes.fecharJanelaDoPedido()
  // #3537: caminho para o pedido que já está em andamento: abre a conversa no Atendimento, sem gerar outro.
  const abrirPedidoEmAndamento = () => { acoes.selecionar(janela.conversaId); acoes.fecharJanelaDoPedido(); window.location.hash = hashDoModulo('atendimento', 'balcao') }
  registrandoRef.current = registrando
  async function registrar() {
    setRegistrando(true); setErro(null)
    const resultado = await registrarDaJanela({
      acoes, janela, meio: pedido.meio, enviarAoCliente: enviar, enderecoId, antesDeGerar: cadastro.salvar,
      aoRegistrar: (pedidoNovo) => { apagarRascunhoDoPedido(sessao, janela.clienteId); anunciarPedidoRegistrado(pedidoNovo); fechar() },
    })
    if (resultado.erro) { setErro(resultado.erro); setRegistrando(false) }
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
    apagarRascunhoDoPedido(sessao, janela.clienteId)
    for (const linha of itens) acoes.removerItem(janela.conversaId, chaveDaLinha(linha))
    fechar()
  }
  const podeAvancar = passo === 'itens' ? itens.length > 0 : passo === 'entrega' ? podeAvancarDaEntrega({ pedido, entrega, erroSimulacao, simulacao }) : false
  const anterior = PASSOS[PASSOS.findIndex((p) => p.id === passo) - 1]
  const proximo = PASSOS[PASSOS.findIndex((p) => p.id === passo) + 1]

  // #2944 (E1-01): o motivo do bloqueio fica visível ao lado do botão. O texto "Pode continuar" nunca aparece (só com o
  // botão desabilitado); ele mantém o invólucro do Botao estável para o foco não se perder ao habilitar.
  const motivoAvancar = motivoDeBloqueio({ passo, itens, pedido, entrega, erroSimulacao, simulacao, enderecoValido, calculando, cardapio: leitura })
  const motivoRegistrando = 'Registrando o pedido'
  const rodape = <>
    <AvisoDaAcaoApi />
    <p className={css.faixa} aria-live="polite" aria-busy={calculando}>{textoDaFaixa(itens, moeda(total))}</p>
    {erro && <p className={css.erro} role="alert">{erro}</p>}
    {passo === 'revisar' && (
      <label className={css.enviar}>
        <input type="checkbox" checked={enviar} disabled={semCelular} onChange={(e) => setEnviar(e.target.checked)} />
        {semCelular ? 'Enviar o resumo no WhatsApp (precisa do celular)' : `Vamos enviar o resumo para ${nome} no WhatsApp`}
      </label>
    )}
    {!deFora && itens.length > 0 && (descartando
      ? <>
        <Botao variante="perigo" disabled={registrando} motivo={motivoRegistrando} onClick={descartar}>Confirmar descarte</Botao>
        <Botao ref={manter} variante="texto" disabled={registrando} motivo={motivoRegistrando} onClick={() => setDescartando(false)}>Manter rascunho</Botao>
      </>
      : <Botao variante="texto" onClick={() => setDescartando(true)}>Descartar rascunho</Botao>)}
    {anterior && <Botao onClick={() => setPasso(anterior.id)} disabled={registrando} motivo={motivoRegistrando}>Voltar</Botao>}
    {proximo && <Botao variante="primario" disabled={!podeAvancar} motivo={motivoAvancar ?? 'Pode continuar'} onClick={() => setPasso(proximo.id)}>Continuar</Botao>}
    {passo === 'revisar' && <Botao variante="primario" disabled={registrando || Boolean(motivoAvancar)} motivo={motivoAvancar ?? motivoRegistrando} onClick={registrar}>{registrando ? 'Registrando…' : 'Registrar pedido'}</Botao>}
  </>
  const topo = (
    <ClienteDoPedido clienteId={janela.clienteId} nome={nome} cadastro={cadastro} endereco={enderecoId} aoEscolherEndereco={setEscolha} ocupado={registrando}
      campoDoCelular={(clienteId, novoPedido) => <CelularDoPedido clienteId={clienteId} novoPedido={novoPedido} />} />
  )

  if (mostrarAvisoDePedidoEmAndamento({ jaTemPedido, registrando })) {
    return (
      <Modal titulo={`Novo pedido de ${nome}`} telaCheia focoDeVolta={focoDeVolta} aoFechar={fechar} rodape={<Botao variante="primario" onClick={fechar}>Entendi</Botao>}>
        {topo}
        <p className={css.aviso} role="status">{AVISO_PEDIDO_EM_ANDAMENTO}</p>
        <Botao variante="primario" onClick={abrirPedidoEmAndamento}>Abrir o pedido em andamento</Botao>
      </Modal>
    )
  }

  return (
    <Modal titulo={`Novo pedido de ${nome}`} telaCheia focoDeVolta={focoDeVolta} aoFechar={registrando ? undefined : fechar} segurarFechamento={registrando} rodape={rodape}>
      {topo}
      <ol className={css.passos} aria-label="Passos do pedido">
        {PASSOS.map((p) => <li key={p.id} ref={p.id === passo ? tituloDoPasso : undefined} tabIndex={p.id === passo ? -1 : undefined} aria-current={p.id === passo ? 'step' : undefined} className={p.id === passo ? css.atual : undefined}>{p.rotulo}</li>)}
      </ol>
      {calculando && <p className={css.vazio} role="status">Calculando frete…</p>}
      {avisos.map((aviso) => <p key={aviso} className={css.aviso} role="status">{aviso}</p>)}
      {passo === 'itens' && (
        <div className={css.colunas}>
          <section aria-label="Cardápio do dia">
            <CampoTexto rotulo="Buscar no cardápio" value={busca} onChange={(e) => setBusca(e.target.value)} />
            {leitura.tipo === 'carregando' ? <EsqueletoDeLista linhas={4}>Carregando o cardápio…</EsqueletoDeLista> : leitura.tipo === 'falhou' ? <output className={css.aviso}>{leitura.mensagem}</output> : ativos.length === 0 ? <p className={css.vazio}>{busca ? `Nada no cardápio com "${busca}".` : cardapioPronto(cardapio) ? 'Nada disponível no cardápio hoje.' : 'O cardápio está vazio. Cadastre os itens em Cardápio para montar pedidos.'}</p> : <ul className={css.lista}>
              {ativos.map((item) => {
                const produto = doToque(item)
                return <li key={item.sku}><span>{item.nome} {qtdDe(item.sku) > 0 && <strong className={css.selo} aria-label={`${qtdDe(item.sku)} no pedido`}>{qtdDe(item.sku)}</strong>} <small>{moeda(produto?.preco ?? item.preco)}</small></span>
                  <Botao className={css.toque44} disabled={!produto} motivo="Sem porção disponível" aria-label={`Somar ${item.nome}`} onClick={() => { if (somaEhDaJanela(conversa, montouNaJanela.current)) montouNaJanela.current = true; somarNaJanela(acoes, janela, produto) }}>+</Botao></li>
              })}
            </ul>}
          </section>
          <section aria-label="Pedido">
            <Linhas itens={itens} cardapio={cardapio} janela={janela} acoes={acoes} editavel />
          </section>
        </div>
      )}
      {passo === 'entrega' && (
        <>
          <SeletorJanelaApi key={janela.conversaId} pedido={pedido} editavel aoLerJanelas={lerJanelas} aoEscolher={(j, avisar) => acoes.escolherJanela(janela.conversaId, j, avisar)} />
          <h3 className={css.subtitulo}>Endereço de entrega</h3>
          {/* #3537: com endereço salvo marcado no topo não há o que digitar; "Outro endereço" traz o campo. */}
          {salvo ? <p className={css.aviso} role="status">Entrega no endereço salvo: {enderecoDaEntrega}</p> : <>
            <CampoTexto rotulo="Endereço de entrega" value={enderecoTexto} erro={erroEndereco} onChange={(e) => { setEnderecoTexto(e.target.value); setErroEndereco(null) }} />
            <Botao disabled={cadastrando || !enderecoTexto.trim() || enderecoValido} motivo={cadastrando ? 'Cadastrando…' : enderecoValido ? 'Este já é o endereço do cadastro' : 'Escreva o endereço de entrega'} onClick={cadastrarEndereco}>{cadastrando ? 'Cadastrando…' : 'Cadastrar endereço'}</Botao>
            {enderecoValido && <p className={css.aviso} role="status">Entrega no endereço do cadastro: {enderecoDoPedido}</p>}
          </>}
          {erroDaSimulacaoNaEntrega(erroSimulacao, erroEndereco) && <p className={css.erro} role="alert">{textoDoErro(erroSimulacao, { noPassoDaEntrega: true })}</p>}
          {/* #2974: fora da área o frete é combinado com a cliente, como na comanda do Atendimento (#2219). */}
          {(simulacao?.freteACombinar || pedido.freteCombinado !== undefined) && (
            <CampoReais
              rotulo="Frete combinado"
              dica="CEP fora da área de entrega. Digite o frete que você combinou com a cliente; zero é frete grátis."
              placeholder="A combinar"
              mostrarZero
              centavos={pedido.freteCombinado != null ? Math.round(pedido.freteCombinado * 100) : null}
              ler={lerMoeda}
              aoMudar={(centavos) => acoes.definirFreteCombinado(janela.conversaId, centavos == null ? null : centavos / 100)}
            />
          )}
          <h3 className={css.subtitulo}>Forma de pagamento</h3>
          <EscolhaDeMeio escolhido={pedido.meio ?? null} pedido={pedido} conversaId={janela.conversaId} aoEscolher={(meio) => acoes.escolherMeioPagamento(janela.conversaId, meio)} />
        </>
      )}
      {passo === 'revisar' && (
        <>
          <Linhas itens={itens} cardapio={cardapio} janela={janela} acoes={acoes} />
          {avisoSemCelular(conversa, enviarAoCliente) && <>
            <p className={css.aviso} role="status">{avisoSemCelular(conversa, enviarAoCliente)}</p>
            <CampoTexto rotulo="Celular com DDD" tipo="tel" inputMode="tel" autoComplete="off" placeholder="(11) 98888-7777" value={celular.texto} erro={celular.erro}
              dica="Fica gravado no cadastro da cliente." onChange={(e) => setCelular({ texto: e.target.value, erro: null, gravando: false })} />
            <Botao disabled={celular.gravando || !celular.texto.trim()} motivo={celular.gravando ? 'Gravando…' : 'Digite o celular com DDD'} onClick={cadastrarCelular}>{celular.gravando ? 'Gravando…' : 'Salvar celular'}</Botao>
          </>}
          <dl className={css.resumo}>
            {linhasDaRevisao({ pedido, simulacao, endereco: enderecoDaEntrega, rotuloDaJanela: janelasLidas.find((j) => j.id === pedido.janela)?.rotulo }).map((l) => (
              <div key={l.chave} className={css.linhaRevisao}>
                <dt>{l.rotulo}</dt><dd className={l.pendente ? css.pendente : undefined}>{l.valor}</dd>
                <Botao variante="texto" aria-label={`Alterar ${l.rotulo.toLowerCase()}`} onClick={() => setPasso('entrega')}>Alterar</Botao>
              </div>
            ))}
            <div className={css.linhaRevisao}><dt>Total</dt><dd aria-busy={calculando}>{moeda(total)}</dd></div>
          </dl>
        </>
      )}
    </Modal>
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

function Linhas({ itens, cardapio, janela, acoes, editavel = false }) {
  const nomeDe = (sku) => itemPorSku(cardapio, sku)?.nome ?? sku
  if (itens.length === 0) return <p className={css.vazio}>Some itens do cardápio para montar o pedido.</p>
  return (
    <ul className={css.lista}>
      {itens.map((l) => (
        <li key={chaveDaLinha(l)}>
          <span>{editavel ? nomeDe(l.sku) : `${l.qtd}x ${nomeDe(l.sku)}`}</span>
          {editavel && (
            <>
              <div className={css.contador} role="group" aria-label={`Quantidade de ${nomeDe(l.sku)}`}>
                <Botao className={css.toque44} aria-label={`Tirar um ${nomeDe(l.sku)}`} onClick={() => ajustarNaJanela(acoes, janela, chaveDaLinha(l), -1)}>−</Botao>
                <CampoDeQuantidade qtd={l.qtd} nome={nomeDe(l.sku)} aoDefinir={(qtd) => definirNaJanela(acoes, janela, chaveDaLinha(l), qtd)} />
                <Botao className={css.toque44} aria-label={`Somar um ${nomeDe(l.sku)}`} onClick={() => ajustarNaJanela(acoes, janela, chaveDaLinha(l), 1)}>+</Botao>
              </div>
              <div className={css.obs}><CampoTexto rotulo={`Observação de ${nomeDe(l.sku)}`} value={l.obs ?? ''} onChange={(e) => acoes.ajustarObservacao(janela.conversaId, chaveDaLinha(l), e.target.value)} /></div>
            </>
          )}
        </li>
      ))}
    </ul>
  )
}
