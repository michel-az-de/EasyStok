import { useEffect, useRef, useState } from 'react'
import { Bloco } from '../../componentes/Bloco'
import { Botao } from '../../componentes/Botao'
import { CampoReais } from '../../componentes/CampoReais'
import { CampoSelecao, CampoTexto } from '../../componentes/Campo'
import { Icone } from '../../componentes/Icone'
import { ListaDados } from '../../componentes/ListaDados'
import { Pilula } from '../../componentes/Pilula'
import { Vazio } from '../../componentes/Vazio'
import { useAcoes, useAtendimento, useCatalogo } from '../../aplicacao/contextos'
import { useAcaoDisponivel } from '../../aplicacao/useAcaoDisponivel'
import { useEmissao } from '../../aplicacao/useEmissao'
import { useMetodosPagamento } from '../../aplicacao/useMetodosPagamento'
import { contarPagamento } from '../../aplicacao/usePagamentosQueEntraram'
import {
  AVISO_BAIXA_COM_LINK, MOTIVO_BAIXA_SEM_APROVACAO, aguardaAprovacao, aguardaSinalManual, baixaEsperaAprovacao, baixaCancelaCobrancaOnline, metodoDaCobranca,
  nomeDoMeio, podeAlterarMeio, situacaoDaCobranca, trocasDeFormaNoEasyStok, valorSugeridoParaBaixa, metodoDaBaixaValido,
} from '../../dominio/cobranca'
import { Chip } from '../../componentes/Chip'
import { usePixDireto } from '../../aplicacao/usePixDireto'
import { rotuloDoTotal } from '../../dominio/resumoPedido'
import {
  horaCurta, lerMoeda, moeda, moedaAltaDemais,
} from '../../dominio/formato'
import { diferencaAposPagamento, extratoDoPedido, restanteDoSinal, saldoApi } from '../../dominio/pagamento'
import { pagamentosNovos } from '../../dominio/saldoMudou'
import { totalExibido } from '../../dominio/pedido'
import { encontrarCupom, validarCupom } from '../../dominio/fidelidade'
import { EscolhaDeMeio } from './EscolhaDeMeio'
import { RelogioPix } from './RelogioPix'
import { cobrancaRepeteExtrato, perguntaDaBaixa } from './apresentacaoDaFicha'
import { ConferirPagamento } from './ConferirPagamento'
import { estaNaFrente } from '../../componentes/Modal'
import css from './ficha.module.css'
import { ROTULOS } from '../../dominio/rotulos'

// Campo "Cupom" da Cobrança (frente Fidelidade e cupons, rodada 13, issue
// #45, registro 107): aplica o desconto ANTES de gerar a cobrança e mostra o
// total já líquido, para nunca existir uma tela dizendo um total e a
// cobrança saindo com outro.
function CampoCupom({
  pedido, total, cupons, agora, aoAplicar, aoRemover,
}) {
  const [codigo, setCodigo] = useState('')
  const [erro, setErro] = useState(null)
  const cupomAplicado = pedido.cupom

  if (cupomAplicado) {
    return (
      <p className={css.cupomAplicado}>
        <Icone nome="etiqueta" /> Cupom <b>{cupomAplicado.codigo}</b> aplicado ·
        {' '}desconto {moeda(pedido.valorDesconto ?? 0)}
        <Botao variante="texto" onClick={aoRemover}>Remover</Botao>
      </p>
    )
  }

  function aplicar() {
    const cupom = encontrarCupom(cupons, codigo)
    const { valido, motivo } = validarCupom(cupom, { agora, totalPedido: total })
    if (!valido) { setErro(motivo); return }
    setErro(null)
    setCodigo('')
    aoAplicar(cupom.codigo)
  }

  return (
    <div className={css.linhaCupom}>
      <CampoTexto
        rotulo="Cupom" rotuloOculto dica={erro}
        placeholder="Cupom de desconto"
        value={codigo}
        onChange={(e) => { setCodigo(e.target.value); setErro(null) }}
      />
      <Botao disabled={!codigo.trim()} onClick={aplicar}>Aplicar</Botao>
    </div>
  )
}

function CopiaECola({ codigo, rotulo = 'Copiar código' }) {
  const [status, setStatus] = useState(null) // null | 'copiado' | 'falhou'
  const pendente = useRef(null)
  const codigoRef = useRef(null)

  useEffect(() => () => clearTimeout(pendente.current), [])

  const selecionarCodigo = () => {
    const el = codigoRef.current
    if (!el) return
    const selecao = window.getSelection()
    const intervalo = document.createRange()
    intervalo.selectNodeContents(el)
    selecao.removeAllRanges()
    selecao.addRange(intervalo)
  }

  const copiar = async () => {
    try {
      await navigator.clipboard.writeText(codigo)
      setStatus('copiado')
    } catch {
      // Navegador sem permissão de área de transferência: seleciona o código
      // na tela, porque silêncio aqui parece botão morto (achado QA7).
      setStatus('falhou')
      selecionarCodigo()
    }
    pendente.current = setTimeout(() => setStatus(null), 2000)
  }

  const rotuloBotao = { copiado: 'Copiado', falhou: 'Selecione e copie' }[status] ?? rotulo

  return (
    <div className={css.copiaECola}>
      <code ref={codigoRef} className={css.codigoPix}>{codigo}</code>
      <Botao onClick={copiar}>{rotuloBotao}</Botao>
    </div>
  )
}

// #3537: o "Como recebeu" do "Marcar pago", com as formas ativas de Cadastros. O Pago agora do Novo pedido usa o mesmo.
export function CampoComoRecebeu({ formas, value, onChange, disabled = false }) {
  return (
    <>
      <CampoSelecao rotulo="Como recebeu" value={value} onChange={(e) => onChange(e.target.value)}
        disabled={formas.carregando || disabled}
        opcoes={[{ valor: '', rotulo: formas.carregando ? 'Carregando formas…' : 'Selecione' }, ...formas.opcoes]} />
      {formas.erro && <div role="alert"><p>{formas.erro}</p><Botao onClick={formas.recarregar}>Tentar de novo</Botao></div>}
      {!formas.carregando && !formas.erro && formas.opcoes.length === 0 && <p role="status">Nenhuma forma de pagamento ativa. Revise Cadastros.</p>}
    </>
  )
}

// Baixa à mão, com o valor que ela viu cair. Nasce preenchida com o total,
// que é o caso normal, e aceita um valor diferente, que também acontece:
// cliente arredonda, paga só a entrada ou digita errado. Sem isto a tela
// obrigaria a mentir que bateu. Botão "Marcar pago" saiu do bloco Pix e foi
// para o bloco Pedido (secao 2 da direção visual); este formulário é o que
// abre quando ele é clicado, então mora aqui para o bloco Pedido reusar.
//
// Recebimento manual exige escolher o método usado; a API decide se o pedido foi quitado.
// #1474: com `pedido`, o método nasce com o meio da cobrança e, se ainda há link do Mercado
// Pago pendente, a tela avisa que ele será cancelado antes de ela confirmar.
//
// #1474 (R8): pedido que espera aprovação (fora da área liberado) não aceita baixa no EasyStok;
// a tela diz o motivo e oferece aprovar antes, em vez de deixar falhar depois do clique.
//
// #1586: `aoConfirmar` devolve `{ erro }` na recusa. O erro aparece aqui, com o valor e o
// método digitados; quem abriu o formulário só o fecha no sucesso.
//
// #4136: com o valor e o método vai a pergunta `naFrente`, respondida quando o resultado chega: este formulário ainda está na
// frente da pessoa? Fechado, trocado ou coberto por outra janela com o envio no ar, o resultado não conta como visto.
//
// #4169: vai também o pedido que a pessoa via quando o formulário abriu. O EasyStok não registra se o que falta receber mudou desde
// então, porque pode ser o mesmo dinheiro; a recusa diz quem pagou e traz o pedido de agora, e o próximo toque registra outro.
export function BaixaAMao({ valorCobrado, pedido = null, aoConfirmar, aoCancelar, aoAprovar = null }) {
  // Nasce preenchida com o total cobrado, em centavos por dentro. #2005 (console-04): digitada em reais, como o
  // caixa ("100" é R$ 100,00); a máscara de centavos fazia o mesmo "100" valer R$ 1,00.
  const [centavos, setCentavos] = useState(() => Math.round(valorCobrado * 100))
  const excedeu = moedaAltaDemais(centavos)
  const [metodo, setMetodo] = useState(() => metodoDaCobranca(pedido?.cobranca))
  const [enviando, setEnviando] = useState(false)
  const [recusa, setRecusa] = useState(null)
  const [comoEstava, setComoEstava] = useState(pedido)
  const [jaPagaram, setJaPagaram] = useState(false)
  const formulario = useRef(null)
  const formas = useMetodosPagamento()
  const valido = centavos > 0 && !excedeu && metodoDaBaixaValido(formas, metodo)

  if (baixaEsperaAprovacao(pedido)) {
    return (
      <div className={css.baixaDivergente}>
        <p className={css.motivoDesabilitado} role="note"><Icone nome="alerta" /> {MOTIVO_BAIXA_SEM_APROVACAO}</p>
        <div className={css.acoesCobranca}>
          <Botao largo onClick={aoCancelar}>Cancelar</Botao>
          {aoAprovar && aguardaAprovacao(pedido) && (
            <Botao largo variante="primario" icone="check" disabled={enviando} aria-busy={enviando || undefined} onClick={async () => {
              setEnviando(true)
              try { await aoAprovar() } finally { setEnviando(false) }
            }}>
              Aprovar pedido
            </Botao>
          )}
        </div>
      </div>
    )
  }

  const registrar = async () => {
    setEnviando(true)
    setRecusa(null)
    try {
      const resultado = await aoConfirmar(centavos / 100, metodo, () => estaNaFrente(formulario.current), comoEstava)
      if (resultado?.erro) setRecusa(resultado.erro)
      if (resultado?.comoEstava) {
        if (pagamentosNovos(comoEstava, resultado.comoEstava).length) setJaPagaram(true)
        setComoEstava(resultado.comoEstava)
      }
    } catch (erro) {
      setRecusa(erro.message || 'Não foi possível registrar o pagamento. Tente de novo.')
    } finally { setEnviando(false) }
  }
  // #1683: Enter registra (envio nativo do formulário) e Esc volta, como nas outras confirmações.
  const teclaDaBaixa = (evento) => {
    if (evento.key === 'Escape' && !enviando) { evento.preventDefault(); evento.stopPropagation(); aoCancelar() }
  }

  const rotulo = jaPagaram && centavos <= Math.round(saldoApi(comoEstava) * 100) ? `Registrar mais ${moeda(centavos / 100)}`
    : aguardaSinalManual(pedido) ? 'Registrar sinal' : 'Marcar pago'

  return (
    // oxlint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- Escape em qualquer campo cancela a baixa; o form é o único ancestral comum.
    <form className={css.baixaDivergente} onKeyDown={teclaDaBaixa} onSubmit={(evento) => {
      evento.preventDefault()
      return valido && !enviando ? registrar() : undefined
    }} ref={formulario}>
      {/* #2232 (F6): tocar em "Marcar pago" abre a pergunta com o valor que vai ser lançado. */}
      <p className={css.perguntaDaBaixa}>{perguntaDaBaixa(centavos / 100, { sinal: aguardaSinalManual(pedido) })}</p>
      {baixaCancelaCobrancaOnline(pedido) && (
        <div className={css.avisoDiferenca} role="note">
          <p className={css.corpoBloco}><Icone nome="alerta" /> {AVISO_BAIXA_COM_LINK}</p>
        </div>
      )}
      <CampoComoRecebeu formas={formas} value={metodo} onChange={setMetodo} disabled={enviando} />
      <CampoReais
        rotulo="Valor recebido"
        centavos={centavos}
        ler={lerMoeda}
        erro={excedeu ? 'Valor alto demais' : centavos <= 0 ? 'Informe um valor maior que zero.' : null}
        aoMudar={(valor) => setCentavos(valor ?? 0)}
      />
      {recusa && <p className={css.motivoDesabilitado} role="alert">{recusa}</p>}
      <div className={css.acoesCobranca}>
        <Botao largo disabled={enviando} onClick={aoCancelar}>Cancelar</Botao>
        <Botao largo tipo="submit" variante="primario" disabled={!valido || enviando} aria-busy={enviando || undefined}>
          {enviando ? 'Registrando…' : rotulo}
        </Botao>
      </div>
    </form>
  )
}

// "Alterar forma de pagamento" (rodada 12, issue #13; substitui o "Trocar
// meio" da decisão 19). O antigo só limpava a cobrança: com maquininha ou vale
// a esteira já tinha andado e o bloco caía em "Pago fora da cobrança", sem
// chips, até o pedido vencer. Agora escolhe a forma nova, confirma em linha e
// sai tudo numa ação: a pendente é cancelada e a nova vai ao cliente.
//
// #1683: no modo API o EasyStok só troca entre link e na entrega (Pix e cartão são o mesmo
// link). A tela não pergunta um meio que ele ignora e diz o que acontece de fato.
// #2998: com o Pix direto disponível, o EasyStok também troca para o Pix na chave da loja. Com mais de
// uma forma possível, ela escolhe; com uma só, a tela segue dizendo o que acontece.
function AlterarForma({ cobranca, nomeCliente, fonteApi = false, aoAlterar }) {
  const [aberto, setAberto] = useState(false)
  const [escolhido, setNovo] = useState(null)
  const pixDireto = usePixDireto()
  const trocasApi = fonteApi ? trocasDeFormaNoEasyStok(cobranca, nomeCliente, { pixDireto }) : null
  const trocaApi = trocasApi?.length === 1 ? trocasApi[0] : trocasApi?.find((t) => t.meio === escolhido) ?? null
  const novo = trocasApi ? trocaApi?.meio ?? null : escolhido
  const atual = nomeDoMeio(cobranca.meio)
  const fechar = () => { setAberto(false); setNovo(null) }
  if (!aberto) {
    return (
      <Botao largo variante="secundario" icone="refresh-cw" className={css.alterarForma} onClick={() => setAberto(true)}>
        Alterar forma de pagamento
      </Botao>
    )
  }
  return (
    <div className={css.confirmarTroca}>
      {trocasApi ? (
        <>
          {trocasApi.length > 1 && (
            <>
              <p className={css.perguntaMeio}>{`Hoje: ${atual}. Mudar para:`}</p>
              <div className={css.chipsMeio} role="radiogroup" aria-label="Forma de pagamento">
                {trocasApi.map((t) => (
                  <Chip key={t.meio} papel="escolha" ativo={escolhido === t.meio} onClick={() => setNovo(t.meio)}>{t.rotulo}</Chip>
                ))}
              </div>
            </>
          )}
          {trocaApi && <p>{trocaApi.texto}</p>}
        </>
      ) : (
        <>
          <EscolhaDeMeio escolhido={novo} excluir={cobranca.meio ?? 'pix'} aoEscolher={setNovo} pergunta={`Hoje: ${atual}. Mudar para:`} />
          {novo && (
            <p>
              A cobrança por {atual} é cancelada e {nomeCliente} recebe uma nova por {nomeDoMeio(novo)}.
              O pedido continua o mesmo.
            </p>
          )}
        </>
      )}
      <div className={css.acoesCobranca}>
        <Botao largo onClick={fechar}>Cancelar</Botao>
        <Botao largo variante="primario" disabled={!novo} onClick={() => { const meio = novo; fechar(); aoAlterar(meio) }}>
          Confirmar troca
        </Botao>
      </div>
    </div>
  )
}

// Bloco Cobrança da ficha. A cobrança é do PEDIDO, não da conversa: ela mora
// dentro dele e viaja junto quando o pedido anda.
//
// Rodada 5, seção 4 — pedido do dono, literal: "Gerar Pix deveria ser Gerar
// cobrança, e precisamos ver o que o Mercado Pago oferece para gerar links de
// cobrança e receber por cartão, Pix, VR, VA." Quatro chips de meio
// (`infra/catalogo.js`, MEIOS_DE_PAGAMENTO, lido pelo contexto do catálogo):
// Pix e cartão por link emitem de verdade (link com prazo de 30 min, o mesmo
// anel do Pix); maquininha e vale não têm link nenhum para emitir — o
// Mercado Pago só aceita VR/VA na maquininha (estudo, decisão 18, seção
// 3.2) — e a cobrança vira só um registro de "vai cobrar na entrega".
//
// #4136: o aviso do pagamento que entrou fica acima do bloco, que troca de desenho conforme a cobrança; a faixa da página
// não serve aqui, porque a janela Pagamento a cobre.
// #4169: a recusa aparece no formulário. Quando a cobrança muda de desenho e o leva embora, ela passa para cá, porque quem tocou
// precisa saber que nada foi registrado. O último resultado toma o lugar do anterior, e sai quando o que falta receber deixa de ser o dele.
const recebeAMao = ({ estado, cobranca }) => estado !== 'cancelado' && Boolean(cobranca) && !cobranca.link && !cobranca.pagaEm

export function BlocoCobranca(props) {
  const [dito, dizer] = useState(null)
  const falta = props.pedido.aReceberApi
  const aviso = dito && (dito.falta ?? falta) === falta && !(dito.recusa && recebeAMao(props.pedido)) ? dito.texto : null
  return (
    <>
      {aviso && (
        <div className={css.avisoDiferenca} role="alert">
          <p className={css.corpoBloco}><Icone nome="alerta" /> {aviso}</p>
        </div>
      )}
      <Cobranca {...props} aoDizer={dizer} />
    </>
  )
}

function Cobranca({
  pedido, agora, editavel, nomeCliente, conversaId, aoGerar, aoReenviar, aoMarcarComprovante,
  aoAceitarDivergencia, aoAbrirCardapio, aoCancelarPedido, aoEncerrarAtendimento, aoAlterarMeio, aoDizer,
}) {
  const { cardapio } = useCatalogo()
  const { fidelidade, fonteApi } = useAtendimento()
  const {
    confirmarPagamento, marcarRecebidoEntrega, refazerCobranca, escolherMeioPagamento, aplicarCupom, removerCupomDoPedido,
    aprovarPedido,
  } = useAcoes()
  // #1474 (R2): botão de ação que no modo API só avisaria não aparece.
  const disponivel = useAcaoDisponivel()
  // Ponta (a): o chip marcado mora no pedido, para "Enviar comanda" e a
  // barra mandarem o mesmo meio. Nenhum vem marcado: ela escolhe.
  const meioEscolhido = pedido.meio ?? null
  // Diferença de item novo em pedido pago: pergunta o meio de novo, com os
  // mesmos quatro chips (pago na maquininha pode completar no Pix e vice-versa).
  const [recebendo, setRecebendo] = useState(false)
  const [meioDaDiferenca, setMeioDaDiferenca] = useState(false)
  const cancelado = pedido.estado === 'cancelado'
  const cobranca = pedido.cobranca ?? null
  const situacao = situacaoDaCobranca(cobranca, agora)
  const total = totalExibido(pedido, cardapio)
  // #2005 (console-05): a espera de 700 ms é só da demonstração.
  const geracao = useEmissao(aoGerar, { semEspera: fonteApi })
  const reenvio = useEmissao(aoReenviar, { semEspera: fonteApi })
  const troca = useEmissao(aoAlterarMeio, { semEspera: fonteApi })
  const alterar = editavel && !cancelado && podeAlterarMeio(pedido) && (
    <AlterarForma cobranca={cobranca} nomeCliente={nomeCliente} fonteApi={fonteApi} aoAlterar={troca.emitir} />
  )

  if (geracao.emitindo || reenvio.emitindo || troca.emitindo) {
    return (
      <Bloco titulo="Cobrança">
        <p className={css.carregando} aria-live="polite">
          <Icone nome="relogio" /> Gerando cobrança…
        </p>
      </Bloco>
    )
  }

  if (!cobranca) {
    // Cancelado sem cobrança nunca chegou a cobrar nada: dizer "pago" aqui
    // seria inventar um fato que não aconteceu.
    if (pedido.estado === 'cancelado') {
      return (
        <Bloco titulo="Cobrança">
          <Vazio titulo="Pedido cancelado" />
        </Bloco>
      )
    }
    // Pedido que já andou sem cobrança veio de antes do Pix no sistema (venda
    // antiga, massa de teste). Oferecer cobrar de novo quem já pagou é o tipo de
    // erro que custa cliente, então aqui só se conta o que aconteceu.
    if (pedido.estado !== 'aguardando') {
      return (
        <Bloco titulo="Cobrança">
          <Vazio titulo="Pago fora da cobrança" />
        </Bloco>
      )
    }
    if (pedido.itens.length === 0 || total === 0) {
      return (
        <Bloco titulo="Cobrança">
          <Vazio
            titulo="Pedido vazio"
            acao={<Botao onClick={aoAbrirCardapio} disabled={!editavel}>Adicionar itens</Botao>}
          />
        </Bloco>
      )
    }
    const totalLiquido = total - (pedido.valorDesconto ?? 0)
    // #1474 (R4): no modo API o pedido nasce do botão da barra fixa ("Gerar cobrança e enviar");
    // aqui ficam o total e o meio, sem um segundo botão que cria o mesmo pedido.
    const geraPelaBarra = fonteApi && !pedido.pedidoId
    return (
      <Bloco titulo="Cobrança">
        <p className={css.valorCobranca}>
          <span>{pedido.cupom ? 'Subtotal' : rotuloDoTotal(pedido, { fonteApi })}</span>
          <b>{moeda(total)}</b>
        </p>
        {pedido.cupom && (
          <p className={css.valorCobranca}>
            <span>Total com desconto</span>
            <b>{moeda(totalLiquido)}</b>
          </p>
        )}
        {editavel && disponivel('aplicarCupom') && (
          <CampoCupom
            pedido={pedido}
            total={total}
            cupons={fidelidade.cupons}
            agora={agora}
            aoAplicar={(codigo) => aplicarCupom(conversaId, codigo, agora)}
            aoRemover={() => removerCupomDoPedido(conversaId)}
          />
        )}
        <EscolhaDeMeio
          escolhido={meioEscolhido}
          pedido={pedido}
          aoEscolher={(meio) => escolherMeioPagamento(conversaId, meio)}
          pergunta="Como o cliente vai pagar?"
        />
        {!geraPelaBarra && (
          <Botao
            largo
            variante="primario"
            icone="credit-card"
            disabled={!editavel || !meioEscolhido}
            onClick={() => geracao.emitir(meioEscolhido)}
          >
            {ROTULOS.GERAR_COBRANCA}
          </Botao>
        )}
      </Bloco>
    )
  }

  // Cancelada conta como fechada mesmo sem `pagaEm` (achado da frente
  // Relógio, 24/09/2026): sem isto, o código copia-e-cola e "Trocar meio" de
  // um Pix morto continuavam na tela depois do cancelamento.
  const emAberto = !cobranca.pagaEm && !cobranca.canceladaEm
  // Defeito b (achado do arquiteto, 23/09/2026): item novo em pedido pago não
  // pode crescer o total calado. Por enquanto só impede o silêncio: destaca a
  // diferença e oferece "Cobrar diferença" (o mesmo caminho que a divergência
  // de pagamento já usa). Cobrança complementar completa é de outra frente.
  // Fonte única de "quanto já foi pago" (dominio/pagamento.js, registro 38):
  // depois de um complemento pago, não mostra de novo a parte original.
  const diferencaPosPagamento = diferencaAposPagamento(pedido, cardapio)
  const nome = nomeDoMeio(cobranca.metodoRecebido ?? cobranca.meio)

  // Maquininha ou vale (sem link): sem anel, sem prazo, uma linha só (decisão
  // 19, seção 4: "Linha 'Receber na entrega · maquininha · R$ 68,00'").
  if (!cobranca.link && !cobranca.pagaEm) {
    const sinalPendente = fonteApi && aguardaSinalManual(pedido)
    const recebido = pedido.totalPagoApi ?? 0
    const alocado = pedido.alocadoApi ?? recebido
    const faltaSinal = valorSugeridoParaBaixa(pedido)
    // #1868: com o Extrato acima (PainelFicha), Total e "Recebido, saldo na entrega" já estão lá.
    const repete = cobrancaRepeteExtrato({ extratoAcima: fonteApi && extratoDoPedido(pedido) != null })
    return (
      <Bloco titulo={cancelado ? 'Cobrança original' : 'Cobrança'}>
        {repete && <div className={css.cabecaCobranca}>
          <span className={css.rotuloTotal}>Total</span>
          <b className={css.valorForte}>{moeda(fonteApi ? pedido.totalApi ?? cobranca.valor : cobranca.valor)}</b>
        </div>}
        {cancelado ? <p className={css.corpoBloco}>Pedido cancelado. Forma original: {nome}.</p> : <p className={css.linhaNaEntrega}>
          <Icone nome="credit-card" /> {sinalPendente ? 'Sinal a receber' : 'Receber na entrega'} · {nome} <b>{moeda(faltaSinal)}</b>
        </p>}
        {!cancelado && sinalPendente && (
          <p className={css.corpoBloco}>{recebido > 0 ? `Recebido: ${moeda(recebido)}. ` : ''}O sinal confirma a reserva. Restante na entrega: {moeda(Math.max(saldoApi(pedido) - faltaSinal, 0))}.</p>
        )}
        {repete && !cancelado && !sinalPendente && fonteApi && pedido.sinalNaReserva && alocado > 0 && saldoApi(pedido) > 0 && (
          <p className={css.corpoBloco}>Recebido: {moeda(recebido)}. Saldo na entrega: {moeda(saldoApi(pedido))}.</p>
        )}
        {!cancelado && recebendo && (
          <BaixaAMao valorCobrado={valorSugeridoParaBaixa(pedido)}
            pedido={pedido}
            aoAprovar={aprovarPedido ? () => aprovarPedido(conversaId) : null}
            aoCancelar={() => { setRecebendo(false); aoDizer((dito) => (dito?.recusa ? null : dito)) }}
            aoConfirmar={async (...pagamento) => {
              // #1586: a baixa só fecha no sucesso; a recusa volta para o formulário.
              const resultado = await confirmarPagamento(conversaId, ...pagamento)
              aoDizer(resultado?.erro ? { recusa: true, texto: resultado.erro, falta: (resultado.comoEstava ?? pedido).aReceberApi }
                : resultado?.aviso ? { texto: resultado.aviso, falta: resultado.falta } : null)
              if (!resultado?.erro) { setRecebendo(false); contarPagamento(pedido.pedidoId) }
              return resultado
            }} />
        )}
        {!cancelado && editavel && !recebendo && (
          <div className={css.acoesCobranca}>
            {/* #1683: mesmo rótulo e mesmo formulário do "Marcar pago" da barra; o primário é o dela. */}
            <Botao
              largo
              variante="secundario"
              icone="circle-check"
              onClick={() => pedido.pedidoId ? setRecebendo(true) : marcarRecebidoEntrega(conversaId, true, agora)}
            >
              {sinalPendente ? 'Registrar sinal' : 'Marcar pago'}
            </Botao>
            {disponivel('marcarRecebidoEntrega') && (
              <Botao
                largo
                variante="secundario"
                onClick={() => marcarRecebidoEntrega(conversaId, false, agora)}
              >
                Ainda não recebi
              </Botao>
            )}
          </div>
        )}
        {!cancelado && editavel && disponivel('refazerCobranca') && (
          <Botao
            variante="texto"
            className={css.trocarMeio}
            onClick={() => refazerCobranca(conversaId, pedido, cardapio, agora)}
          >
            Refazer cobrança
          </Botao>
        )}
        {alterar}
      </Bloco>
    )
  }

  // #2079 (C5): o link do sinal cobra metade; rotulado "Total", R$ 59 de um pedido de R$ 118 enganava.
  const sinalAgora = !cancelado && fonteApi && pedido.sinalNaReserva && !cobranca.diferenca && pedido.totalApi > cobranca.valor && !cobranca.pagaEm
  return (
    <Bloco
      titulo={cancelado ? 'Cobrança original' : 'Cobrança'}
      destaque={situacao.chave === 'expirada' || situacao.chave === 'divergente' || diferencaPosPagamento > 0}
    >
      <div className={css.cabecaCobranca}>
        <span className={css.rotuloTotal}>{sinalAgora ? 'Sinal agora' : 'Total'}</span>
        <Pilula tom="neutro" fina>{nome}</Pilula>
        {cobranca.tentativa > 1 && <span className={css.tentativa}>{cobranca.tentativa}ª cobrança</span>}
        <b className={css.valorForte}>{moeda(cobranca.valor)}</b>
      </div>
      {sinalAgora && (
        <p className={css.corpoBloco}>Total do pedido: {moeda(pedido.totalApi)}. Restante na entrega: {moeda(pedido.totalApi - cobranca.valor)}.</p>
      )}

      {restanteDoSinal(pedido) > 0 && (
        <p className={css.corpoBloco}>Sinal pago: {moeda(cobranca.valor)}. Restante na entrega: {moeda(restanteDoSinal(pedido))}.</p>
      )}

      {diferencaPosPagamento > 0 && (
        <div className={css.avisoDiferenca} role="alert">
          <p className={css.corpoBloco}>
            <Icone nome="alerta" /> Item novo depois do pagamento: <b>{moeda(diferencaPosPagamento)}</b> a cobrar.
          </p>
          {disponivel('cobrarDiferenca') && (
            <Botao
              largo
              variante="secundario"
              disabled={!editavel}
              onClick={() => setMeioDaDiferenca(true)}
            >
              Cobrar diferença
            </Botao>
          )}
          {meioDaDiferenca && editavel && (
            <EscolhaDeMeio
              escolhido={null}
              aoEscolher={(meio) => { setMeioDaDiferenca(false); reenvio.emitir(diferencaPosPagamento, meio) }}
              pergunta="Como o cliente vai pagar a diferença?"
            />
          )}
        </div>
      )}

      <RelogioPix
        key={cobranca.id}
        cobranca={cobranca}
        agora={agora}
        editavel={editavel}
        numeroPedido={pedido.numero}
        nomeCliente={nomeCliente}
        statusApi={pedido.statusApi}
        aoReenviar={() => reenvio.emitir()}
        aoCancelarPedido={aoCancelarPedido}
        aoEncerrarAtendimento={aoEncerrarAtendimento}
        aoAceitarDivergencia={aoAceitarDivergencia}
        aoCobrarDiferenca={() => reenvio.emitir(cobranca.valor - (cobranca.valorPago ?? 0))}
      />

      {fonteApi && editavel && emAberto && pedido.pedidoId && pedido.estado !== 'cancelado' && (
        <ConferirPagamento key={`${pedido.pedidoId}:${cobranca.id}`} conversaId={conversaId} />
      )}

      <ListaDados itens={[
        { rotulo: pedido.pedidoId ? 'Recebido nesta cobrança' : 'Recebido', valor: cobranca.valorPago != null ? moeda(cobranca.valorPago) : null },
        {
          rotulo: 'Comprovante',
          valor: cobranca.comprovanteEm ? horaCurta(new Date(cobranca.comprovanteEm).toISOString()) : null,
        },
      ]} />

      {emAberto && cobranca.copiaECola && <CopiaECola codigo={cobranca.copiaECola} />}
      {/* #1683: no modo API não há copia e cola; o link fica à mão para ela mandar pela conversa
          quando o resumo não saiu. */}
      {situacao.chave === 'aguardando' && !cobranca.copiaECola && cobranca.link && <CopiaECola codigo={cobranca.link} rotulo="Copiar link" />}

      {situacao.chave === 'aguardando' && !cobranca.comprovanteEm && editavel && disponivel('marcarComprovante') && (
        <Botao largo variante="secundario" icone="imagem" onClick={aoMarcarComprovante}>
          Conferir comprovante
        </Botao>
      )}

      {alterar}
    </Bloco>
  )
}
