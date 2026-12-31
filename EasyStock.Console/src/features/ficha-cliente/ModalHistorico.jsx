import { useEffect, useId, useRef, useState } from 'react'
import { BarraDeAbas } from '../../componentes/BarraDeAbas'
import { Botao } from '../../componentes/Botao'
import { CampoArea } from '../../componentes/Campo'
import { Icone } from '../../componentes/Icone'
import { Modal } from '../../componentes/Modal'
import { Pilula } from '../../componentes/Pilula'
import { Vazio } from '../../componentes/Vazio'
import { useAcoes, useAtendimento } from '../../aplicacao/contextos'
import { useNovoPedidoDoCliente } from '../../aplicacao/novoPedidoDoCliente'
import { useChaveDaNota, useEnviosSemResposta, useGravacaoDoAjuste, useRascunhoDoAjuste } from '../../aplicacao/rascunhosDosAjustes'
import { envioDaNota, envioQueSobra, falhaDaNota } from '../../aplicacao/envioDaNota'
import { deveCarregarDossie } from '../../aplicacao/planoDeSincronizacao'
import { useAvisoDaNota } from '../../componentes/avisoDaNota'
import { FalhaDoEnvio } from '../../componentes/FalhaDoEnvio'
import { ehLead } from '../../dominio/conversa'
import { diasEntre, quandoRelativo, resumoFinanceiro } from '../../dominio/cliente'
import { FUSO, moeda } from '../../dominio/formato'
import { pedidoEncerrado, rotuloDoEstado, totalDaComanda } from '../../dominio/pedido'
import { numeroParaEntregador, textoDoEntregador } from '../../dominio/despacho'
import css from './cliente.module.css'

const dataCurta = (iso) =>
  new Date(iso + (iso.length === 10 ? 'T12:00:00' : '')).toLocaleDateString('pt-BR', { day: '2-digit', month: 'short' })

// Nasce de `BlocoHistorico.jsx` (rodada 4), mas em modal e com três abas
// (seção 2 da direção visual). `BlocoHistorico.jsx` e `BlocoNotas.jsx`
// continuam de pé na coluna: tirar os dois é do passe de integração
// (auditoria/decisoes/19, seção 8, "PainelFicha.jsx não é de ninguém nas
// frentes"), então até lá o conteúdo aparece duas vezes na tela. Aceito, é o
// mesmo caso do Endereço capturado.
function AvaliacaoCliente({ avaliacao }) {
  if (avaliacao === 'positiva') return <span className={css.avaliacao}><Icone nome="thumbs-up" tamanho={20} /> Positiva</span>
  if (avaliacao === 'negativa') return <span className={css.avaliacao}><Icone nome="thumbs-down" tamanho={20} /> Negativa</span>
  return <span className={css.avaliacaoVazia}>Sem avaliação</span>
}

// #2258 (T20): a ficha dizia "Nenhum pedido ainda" com a Comanda 6 de R$ 495,00 aberta na conversa. Comanda
// com itens e sem encerrar conta como aberta; o total só aparece quando o servidor o calculou (`totalApi`).
function comandaAberta(conversa) {
  const pedido = conversa.pedido
  if (!pedido || pedido.itens.length === 0 || pedidoEncerrado(pedido)) return null
  // #2258 (T20, banca): sem `totalApi`, o total calculado das linhas.
  return { total: typeof pedido.totalApi === 'number' ? pedido.totalApi : totalDaComanda(pedido) }
}

const textoDaComandaAberta = (aberta) => `1 pedido aberto${aberta.total == null ? '' : ` · ${moeda(aberta.total)}`}`

function AbaPedidos({ historico, pedidosAnteriores, aberta, clienteId = null, nome }) {
  const novoPedido = useNovoPedidoDoCliente()
  const comAcao = novoPedido.disponivel && Boolean(clienteId)
  if (historico.length === 0) {
    // #2944 (E1-14): o vazio da Ficha diz o que fazer e já traz o botão.
    const acao = !aberta && comAcao
      ? <Botao variante="primario" disabled={Boolean(novoPedido.abrindo || novoPedido.motivo)} motivo={novoPedido.motivo ?? undefined} onClick={() => novoPedido.iniciar(clienteId, { nome })}>Novo pedido</Botao>
      : null
    // #3155: a recusa do Novo pedido aparece aqui (antes sumia) e recebe o foco.
    return (<>
      <Vazio acao={acao} titulo={aberta ? textoDaComandaAberta(aberta) : `Nenhum pedido ainda${comAcao ? '. Use Novo pedido para começar.' : ''}`}>
        {aberta ? 'Ela entra no histórico quando o pedido for concluído.' : pedidosAnteriores > 0
          ? `${pedidosAnteriores} ${pedidosAnteriores === 1 ? 'pedido anterior' : 'pedidos anteriores'}, sem detalhe para mostrar aqui.`
          : 'Primeira vez na casa.'}
      </Vazio>
      {novoPedido.erro && <p ref={novoPedido.refDoErro} tabIndex={-1} className={css.avisoErro} role="alert">{novoPedido.erro}</p>}
    </>)
  }
  return (
    <ul className={css.listaPedidos}>
      {historico.map((pedido) => (
        <li key={pedido.numero} className={css.linhaPedido}>
          <header>
            <time dateTime={pedido.em}>{dataCurta(pedido.em)}</time>
            <b>{pedido.numero}</b>
            <span className={css.itensPedido}>{pedido.itens.join(', ')}</span>
            <b className={css.totalPedido}>{moeda(pedido.total)}</b>
            <Pilula tom={pedido.estado === 'entregue' ? 'ok' : 'neutro'} fina>{rotuloDoEstado(pedido.estado)}</Pilula>
            <AvaliacaoCliente avaliacao={pedido.avaliacaoCliente} />
          </header>
          {/* Issue #17: quem levou, com veículo, placa e empresa, e o número
              que o entregador conferiu. */}
          {pedido.entregador && (
            <p className={css.notaPedido}>
              {pedido.estado === 'entregue' ? 'Entregue por ' : 'Com '}{textoDoEntregador(pedido.entregador)}
              {' · pedido '}{numeroParaEntregador(pedido)}
            </p>
          )}
          {pedido.nota && <p className={css.notaPedido}>{pedido.nota}</p>}
        </li>
      ))}
    </ul>
  )
}

// Desfecho e avisos (decisão 46, "Encerrar" v2): quem encerrou, quando, com
// que desfecho, e se mandou mensagem, e-mail e SMS: o log de auditoria do
// atendimento que a direção pede visível aqui. `desfecho` só existe a partir
// desta decisão: atendimento antigo (nenhum nesta massa) cairia no rótulo
// padrão "manual" em vez de quebrar.
const ROTULO_DESFECHO = { manual: 'concluído por', tempo: 'concluído por tempo, sem mensagem ·' }

function LogDeEncerramento({ atendimento }) {
  const desfecho = atendimento.desfecho ?? 'manual'
  const avisos = [
    atendimento.mensagemEnviada && 'mensagem enviada',
    atendimento.avisoEmailEnviado && 'e-mail enviado',
    atendimento.avisoSmsEnviado && 'SMS enviado',
  ].filter(Boolean)
  return (
    <p className={css.logEncerramento}>
      {ROTULO_DESFECHO[desfecho]} {atendimento.encerradoPor}
      {avisos.length > 0 && ` · ${avisos.join(', ')}`}
    </p>
  )
}

// Ponta (d) da integração: cada linha é um resumo que a F5 congelou em
// `conversa.atendimentos` (número AT, trecho, duração, receita líquida,
// avaliação). "Ver resumo" abre a MESMA folha do Encerrar, só leitura
// (seção 5: "o resumo volta pela modal Histórico, só pra leitura").
function AbaAtendimentos({ conversaId, atendimentos }) {
  const { abrirEncerramento } = useAcoes()
  if (atendimentos.length === 0) {
    return <Vazio titulo="Nenhum atendimento registrado">Aparece aqui a cada conversa concluída.</Vazio>
  }
  return (
    <ul className={css.listaPedidos}>
      {[...atendimentos].reverse().map((a) => (
        <li key={a.numero ?? a.encerradoEm} className={css.linhaPedido}>
          <header>
            {/* `encerradoEm` é o relógio da tela em ms (casos/encerramento.js). */}
            <time dateTime={new Date(a.encerradoEm).toISOString()}>
              {new Date(a.encerradoEm).toLocaleDateString('pt-BR', { day: '2-digit', month: 'short', timeZone: FUSO })}
            </time>
            <span>{a.numero} · {a.faixaHorario} · {a.duracaoTexto}</span>
            <b className={css.totalPedido}>{a.receita ? moeda(a.receita.liquido) : 'Sem venda'}</b>
            <AvaliacaoCliente avaliacao={a.avaliacaoCliente} />
          </header>
          <LogDeEncerramento atendimento={a} />
          {a.anotacao && <p className={css.notaPedido}>{a.anotacao}</p>}
          <Botao variante="texto" onClick={() => abrirEncerramento(conversaId, a.numero)}>
            Ver resumo {a.numero}
          </Botao>
        </li>
      ))}
    </ul>
  )
}

function AbaNotas({ conversa, ocupado, iniciarGravacao, rascunho, aoMudarRascunho }) {
  const { salvarNota } = useAcoes()
  const avisarFora = useAvisoDaNota()
  const [aviso, setAviso] = useState(null)
  const bloco = useRef(null)
  const campo = useRef(null)
  const resultado = useRef(null)
  const montada = useRef(true)
  useEffect(() => { montada.current = true; return () => { montada.current = false } }, [])
  // #4174: o resultado sai abaixo do botão e, no celular, nascia atrás do rodapé da ficha. Quem já saiu da nota não é puxado de volta.
  useEffect(() => {
    if (bloco.current?.contains(document.activeElement)) resultado.current?.scrollIntoView?.({ block: 'nearest' })
  }, [aviso])
  const notas = conversa.cliente.notas
  const texto = rascunho?.texto ?? ''
  // #4174: o envio (chave e rota) acompanha o rascunho e, com o campo vazio ou a nota descartada, espera fora dele.
  const semResposta = useEnviosSemResposta()
  const ultimoEnvio = useRef(rascunho?.envio ?? semResposta.get(conversa.id) ?? null)
  const lembrar = (envio) => { ultimoEnvio.current = envio; semResposta.set(conversa.id, envio) }
  // Com o campo vazio e a nota já na lista, a chave cumpriu o papel: a mesma frase, escrita de novo, é outra nota.
  const quantasComo = (frase) => notas.filter((n) => n.texto === frase).length
  const guardar = (proximo) => {
    const anterior = ultimoEnvio.current
    if (proximo && !texto.trim() && anterior && quantasComo(anterior.texto) > anterior.jaNaLista) lembrar(null)
    aoMudarRascunho(proximo ? { texto: proximo, envio: ultimoEnvio.current } : null)
  }

  async function salvar(repetindo = false) {
    if (!texto.trim()) return
    const concluirGravacao = iniciarGravacao()
    if (!concluirGravacao) return
    if (!repetindo) { campo.current?.focus(); setAviso(null) }
    // Antes de a ficha carregar, a lista não diz quantas havia: a chave fica até a nota ser salva.
    const jaNaLista = deveCarregarDossie(conversa) ? Infinity : quantasComo(texto.trim())
    const envio = { jaNaLista, ...envioDaNota(ultimoEnvio.current, texto.trim(), conversa.clienteId) }
    lembrar(envio)
    guardar(texto)
    try {
      if (await salvarNota(conversa.id, envio.texto, envio) === false) {
        setAviso({ erro: true, texto: falhaDaNota(null).texto })
      } else {
        lembrar(null)
        aoMudarRascunho(null)
        setAviso({ erro: false, texto: 'Nota salva.' })
      }
    } catch (erro) {
      const falha = falhaDaNota(erro)
      lembrar(envioQueSobra(envio, erro))
      guardar(texto)
      if (montada.current) setAviso({ erro: true, ...falha })
      else avisarFora(conversa.nome, falha)
    } finally {
      concluirGravacao()
    }
  }

  return (
    <div ref={bloco} className={css.abaNotas}>
      <div className={css.novaNota}>
        <CampoArea
          rotulo="Nova nota"
          rows={2}
          value={texto}
          ref={campo}
          readOnly={ocupado}
          aria-busy={ocupado}
          onChange={(e) => guardar(e.target.value)}
          placeholder="Nunca chega ao cliente."
        />
        <Botao variante="primario" disabled={!texto.trim() || ocupado} onClick={() => salvar()}>{ocupado ? 'Salvando…' : 'Salvar nota'}</Botao>
      </div>
      {aviso && (aviso.erro
        ? <FalhaDoEnvio ref={resultado} falha={aviso} enviado={rascunho?.envio?.texto} digitado={texto} classeDoTexto={css.avisoErro} ocupado={ocupado} aoRepetir={() => salvar(true)} focoDepois={campo} />
        : <p ref={resultado} className={css.corpoBloco} role="status">{aviso.texto}</p>)}
      {notas.length === 0
        ? <p className={css.corpoBloco}>Nenhuma nota.</p>
        : (
          <ul className={css.listaNotas}>
            {notas.map((n) => (
              <li key={n.id ?? n.em + n.texto.slice(0, 12)} className={css.linhaNota}>
                <span className={css.quemNota}>{n.autor} · {n.em}</span>
                {n.texto}
              </li>
            ))}
          </ul>
        )}
    </div>
  )
}

// #1441: o que a casa mandou sozinha nesta conversa (avisos do
// pedido). A API grava cada envio como mensagem; o gatilho de cada uma e os
// disparos que não saíram (fora da janela, desligada) ainda não ficam registrados.

export function ModalHistorico({ conversa, historico, agora, aoFechar, embutido = false, aoOcupar, aoMudarSujo }) {
  const id = useId()
  const [aba, setAba] = useState('pedidos')
  const chaveNota = useChaveDaNota(conversa)
  const [rascunhoNota, definirNota] = useRascunhoDoAjuste(chaveNota)
  const [salvandoNota, iniciarGravacao] = useGravacaoDoAjuste(chaveNota)
  const textoNota = rascunhoNota?.texto ?? ''
  useEffect(() => { aoMudarSujo?.(Boolean(textoNota)) }, [aoMudarSujo, textoNota])
  useEffect(() => { aoOcupar?.(salvandoNota) }, [aoOcupar, salvandoNota])
  const fechar = () => { definirNota(null); aoFechar() }
  // #1586: o resumo de cada encerramento só existe na demonstração; no modo API o EasyStok não
  // guarda, e a aba ficaria sempre vazia.
  const { fonteApi } = useAtendimento()
  const { cliente } = conversa
  const lead = ehLead(conversa)
  const financeiro = resumoFinanceiro(historico)
  const aberta = comandaAberta(conversa)

  const conteudo = (
    <>
      {lead ? (
        <p className={css.faixaLead}>
          Contato {quandoRelativo(diasEntre(conversa.mensagens[0]?.em ?? agora, agora))} · {aberta ? textoDaComandaAberta(aberta) : 'nenhum pedido'}
        </p>
      ) : (
        <div className={css.faixaNumeros}>
          {cliente.desde && <div><b>{cliente.desde}</b><span>Cliente desde</span></div>}
          <div><b>{cliente.pedidos}</b><span>{cliente.pedidos === 1 ? 'pedido' : 'pedidos'}</span></div>
          <div><b>{moeda(financeiro.total)}</b><span>total comprado</span></div>
          <div><b>{moeda(financeiro.ticketMedio)}</b><span>Ticket médio</span></div>
        </div>
      )}

      <BarraDeAbas
        desabilitada={salvandoNota}
        idPainel={`${id}-painel`}
        prefixoId={`${id}-aba`}
        abas={[
          { id: 'pedidos', rotulo: 'Pedidos', contador: cliente.pedidos },
          ...(fonteApi ? [] : [{ id: 'atendimentos', rotulo: 'Atendimentos', contador: (conversa.atendimentos ?? []).length }]),
          { id: 'notas', rotulo: 'Notas', contador: cliente.notas.length },
        ]}
        ativa={aba}
        aoTrocar={(novaAba) => { if (!salvandoNota) setAba(novaAba) }}
      />

      <div role="tabpanel" id={`${id}-painel`} aria-labelledby={`${id}-aba-${aba}`} tabIndex={0} className={css.painelAba}>
        {aba === 'pedidos' && <AbaPedidos historico={historico} pedidosAnteriores={cliente.pedidos} aberta={aberta} clienteId={conversa.clienteId} nome={conversa.nome} />}
        {aba === 'atendimentos' && (
          <AbaAtendimentos conversaId={conversa.id} atendimentos={conversa.atendimentos ?? []} />
        )}
        <div hidden={aba !== 'notas'}>
          <AbaNotas key={conversa.id} conversa={conversa} ocupado={salvandoNota} iniciarGravacao={iniciarGravacao}
            rascunho={rascunhoNota} aoMudarRascunho={definirNota} />
        </div>
      </div>
    </>
  )
  if (embutido) return <section data-historico-cliente aria-label="Histórico do cliente">{conteudo}</section>
  return <Modal titulo={`Histórico · ${conversa.nome}`} aoFechar={salvandoNota ? undefined : fechar}
    largura="lg" confirmarDescarte={Boolean(textoNota)}
    rodape={<Botao variante="texto" disabled={salvandoNota} onClick={(evento) => evento.currentTarget.closest('dialog')?.dispatchEvent(new Event('cancel', { cancelable: true }))}>Fechar</Botao>}>{conteudo}</Modal>
}
