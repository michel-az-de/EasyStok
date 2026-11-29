import { useEffect, useMemo, useRef, useState } from 'react'
import { estaNoApp, imprimirTela } from '../../componentes/aplicativo'
import { Botao } from '../../componentes/Botao'
import { CampoArea } from '../../componentes/Campo'
import { Modal } from '../../componentes/Modal'
import { FolhaImpressao } from '../../componentes/FolhaImpressao'
import { ImprimirPedido } from '../../componentes/ImprimirPedido'
import { impressaoDoResumo } from '../../aplicacao/impressos'
import { useAviso } from '../../componentes/Aviso'
import { useAcoes, useAtendimento, useCatalogo } from '../../aplicacao/contextos'
import { useAcaoDisponivel } from '../../aplicacao/useAcaoDisponivel'
import { useOcorrenciasDoPedido } from '../../aplicacao/useOcorrenciasDoPedido'
import { falhaAoCancelarNoEncerramento, pedidoAoEncerrar, rotuloCancelarAoEncerrar } from '../../aplicacao/api/encerramentoEMidia'
import { canalDaConversa } from '../../dominio/canal'
import { conversaEncerrada } from '../../dominio/conversa'
import { permissaoDeEscrita } from '../../dominio/janela'
import { pedidoEncerrado } from '../../dominio/pedido'
import {
  PEDE_TEXTO_DA_DESPEDIDA, avisoDaNotaAoEncerrar, avisoDoEstornoAoEncerrar, avisoDoPedidoAoEncerrar, despedirAoEncerrar, faltaTextoDaDespedida, montarResumoAtendimento, resumoParaImpresso,
} from '../../dominio/resumoAtendimento'
import { GATILHOS, contextoDePrevia, regraDoGatilho, textoDaRegra } from '../../dominio/automacao'
import { FolhaResumo } from './FolhaResumo'
import css from './encerramento.module.css'

const RASCUNHO_PADRAO = { avaliacaoCliente: null, autoavaliacao: null, anotacao: '', guardarNota: true }

// Modal do resumo de encerramento (rodada 5, seção 5). Abre de três lugares
// (cabeçalho, menu do pedido, barra do Pedido em Entregue/Cancelado), todos já
// ligados no passo zero por `ui.encerrando` — este arquivo só constrói o
// CONTEÚDO que a decisão 31 (item 7) cobrou: "hoje o botão Encerrar abre modal
// vazia, é casca".
//
// A mesma `FolhaResumo` serve três situações: prévia ao vivo (antes de
// clicar Encerrar, os números seguem o relógio da tela), resumo definitivo
// (depois de clicar, lido de `conversa.atendimentos.at(-1)`, já congelado) e a
// cópia impressa (sempre somente leitura, com só a opção marcada, seção 5).
export function ModalEncerrar({ conversaId, numeroAtendimento = null, notas = [], aoFechar }) {
  const { conversas, agora, regras, fonteApi } = useAtendimento()
  const { canais, cardapio } = useCatalogo()
  const {
    salvarAvaliacaoCliente, salvarAutoavaliacao, salvarAnotacaoFechamento,
    encerrarComResumo, cancelarPedido,
  } = useAcoes()

  const conversa = conversas.find((c) => c.id === conversaId) ?? null
  // Leitura de um resumo já fechado (ponta d, aba Atendimentos do Histórico):
  // mesma folha, sem Encerrar e sem nada editável.
  const leitura = numeroAtendimento != null
  const encerrada = leitura || (conversa ? conversaEncerrada(conversa) : false)
  const rascunho = conversa?.fechamentoRascunho ?? RASCUNHO_PADRAO

  // Confirmação de encerrar (decisão 46, "Encerrar" v2): escolha de mandar a
  // mensagem de despedida, com o texto pronto da regra de automação
  // (gatilho ENCERRAMENTO) já editável na hora. Reseta ao trocar de conversa,
  // mesmo padrão do formulário de cadastro rápido em BlocoCliente.jsx.
  const regraEncerramento = regraDoGatilho(regras, GATILHOS.ENCERRAMENTO)
  // #2185 (E08): janela de 24 h fechada, cadastro bloqueado ou canal sem regra: a despedida não sai. A caixa
  // nasce desmarcada e desligada, com o motivo, em vez de concluir "com ressalva" depois do toque.
  const escrita = permissaoDeEscrita(conversa, agora, canalDaConversa(canais, conversa))
  const podeDespedir = !conversa || escrita.pode
  // #3339 (R1D-01): com estorno em aberto ou ocorrência aberta, a caixa nasce desmarcada. No modo API a ocorrência
  // vem de uma leitura ao abrir; se ela chega antes de a dona mexer na caixa, a caixa se desmarca.
  // Enquanto a leitura não chega, ou se ela falha, não se sabe se há estorno pendente: a caixa nasce desmarcada.
  const pedidoParaLer = fonteApi && numeroAtendimento == null ? conversa?.pedido?.pedidoId ?? null : null
  const { lista: ocorrenciasDoPedido, estado: estadoDasOcorrencias } = useOcorrenciasDoPedido(pedidoParaLer)
  const ocorrenciasIncertas = estadoDasOcorrencias === 'lendo' || estadoDasOcorrencias === 'falhou'
  const [enviarMensagem, setEnviarMensagem] = useState(despedirAoEncerrar(conversa, { regra: regraEncerramento, podeDespedir, ocorrenciasIncertas }))
  const mexeuNaCaixa = useRef(false)
  useEffect(() => {
    if (!mexeuNaCaixa.current) setEnviarMensagem(despedirAoEncerrar(conversa, { regra: regraEncerramento, podeDespedir, ocorrenciasDoPedido, ocorrenciasIncertas }))
    // eslint-disable-next-line react-hooks/exhaustive-deps -- só reage à leitura da ocorrência
  }, [ocorrenciasDoPedido, estadoDasOcorrencias])
  const [textoMensagem, setTextoMensagem] = useState(() => (regraEncerramento
    ? textoDaRegra(regraEncerramento, contextoDePrevia(conversa, null, agora))
    : ''))
  // #1683: cancelar o pedido sem pagamento é escolha de quem atende. A caixa nasce sempre
  // desmarcada (decisão de 22/10); quem quiser cancelar marca.
  const [cancelarMarcado, setCancelarMarcado] = useState(false)
  const pedidoJaCancelado = useRef(false)
  useEffect(() => {
    setCancelarMarcado(false)
    pedidoJaCancelado.current = false
    mexeuNaCaixa.current = false
    setEnviarMensagem(despedirAoEncerrar(conversa, { regra: regraEncerramento, podeDespedir, ocorrenciasIncertas: Boolean(pedidoParaLer) }))
    setTextoMensagem(regraEncerramento ? textoDaRegra(regraEncerramento, contextoDePrevia(conversa, null, agora)) : '')
    // eslint-disable-next-line react-hooks/exhaustive-deps -- só reseta ao trocar de conversa, não a cada tecla
  }, [conversaId])

  // eslint-disable-next-line react-hooks/exhaustive-deps -- resumo depende do conteudo de `conversa`, nao da referencia
  const resumo = useMemo(() => {
    if (!conversa) return null
    if (leitura) return (conversa.atendimentos ?? []).find((a) => a.numero === numeroAtendimento) ?? null
    // #1586: conversa da API não guarda `atendimentos`; encerrada por fora, não há resumo a ler.
    if (encerrada) return conversa.atendimentos?.at(-1) ?? null
    return montarResumoAtendimento(conversa, cardapio, agora, rascunho)
  }, [conversa, leitura, numeroAtendimento, encerrada, cardapio, agora, rascunho])

  // #1586: no modo API avaliação e anotação não gravam (só avisariam na faixa): não aparecem.
  const disponivel = useAcaoDisponivel()
  const guardaAvaliacaoEAnotacao = ['salvarAvaliacaoCliente', 'salvarAutoavaliacao', 'salvarAnotacaoFechamento'].every(disponivel)
  // #1586: Encerrar trava no primeiro toque e espera a resposta; o erro aparece aqui dentro,
  // porque a faixa do rodapé fica atrás da cortina.
  const emVoo = useRef(false)
  const despedidaJaSaiu = useRef(false)
  const [encerrandoAgora, setEncerrandoAgora] = useState(false)
  const [erroAoEncerrar, setErroAoEncerrar] = useState(null)
  // #1761: só cobra o texto depois do toque em Encerrar; o aviso fica junto do campo.
  const [cobrouDespedida, setCobrouDespedida] = useState(false)
  const campoDespedida = useRef(null)

  // #2185 (F32): conversa que sumiu ou foi concluída por outro atendente (na API não há resumo a ler) deixava
  // `ui.encerrando` marcado com o modal em branco, e ele reaparecia sozinho ao reabrir. Fecha de verdade.
  const semResumo = Boolean(conversaId) && (!conversa || !resumo)
  const aviso = useAviso()
  useEffect(() => {
    if (!semResumo) return
    // Quem escreveu a despedida precisa saber por que a janela fechou.
    aviso.mostrar({ texto: 'Esta conversa já não está aberta.' })
    aoFechar()
  }, [semResumo, aoFechar, aviso])

  if (!conversaId || !conversa || !resumo) return null

  const pedido = conversa.pedido
  const pedidoAtivo = Boolean(pedido) && !pedidoEncerrado(pedido)
  const noPedido = pedidoAoEncerrar(pedidoAtivo ? pedido : null, { fonteApi, cancelarMarcado })
  const canal = canalDaConversa(canais, conversa)

  // Faixa da seção 5: pago e na esteira só fecha a conversa, o pedido segue em
  // Entregas por conta própria. #1683: aguardando pagamento só é cancelado se a
  // atendente marcar a caixa (antes a regra da rodada 4 cancelava sem perguntar).
  // Canais de aviso (decisão 46): ligados no cadastro (BlocoCliente.jsx),
  // aqui só leitura — a escolha por atendimento é só a da mensagem.
  const avisoEmailLigado = Boolean(conversa.cliente?.avisos?.email)
  const avisoSmsLigado = Boolean(conversa.cliente?.avisos?.sms)

  const despedir = enviarMensagem && podeDespedir
  const semDespedida = faltaTextoDaDespedida(despedir && !despedidaJaSaiu.current, textoMensagem)

  const clicarEncerrar = async () => {
    if (emVoo.current) return
    if (semDespedida) {
      setCobrouDespedida(true)
      campoDespedida.current?.querySelector('textarea')?.focus()
      return
    }
    emVoo.current = true
    setEncerrandoAgora(true)
    setErroAoEncerrar(null)
    try {
      // Na demonstração as duas ações são síncronas e não devolvem nada: segue como sucesso.
      // #1683: cancelamento que falha não encerra; o erro fica aqui dentro.
      if (noPedido.cancelar && !pedidoJaCancelado.current) {
        const cancelamento = await cancelarPedido(conversa.id, `Cancelei o pedido ${pedido.numero}. Qualquer coisa, é só chamar.`)
        const falha = falhaAoCancelarNoEncerramento(cancelamento, pedido.numero)
        if (falha) { setErroAoEncerrar(falha); return }
        pedidoJaCancelado.current = true
      }
      const resultado = await encerrarComResumo(conversa.id, agora, {
        enviarMensagem: despedir && !despedidaJaSaiu.current,
        textoMensagem,
        avisoEmail: avisoEmailLigado,
        avisoSms: avisoSmsLigado,
        pedidoCancelado: pedidoJaCancelado.current,
      })
      if (resultado?.despedidaSaiu) despedidaJaSaiu.current = true
      if (resultado?.erro) {
        setErroAoEncerrar(despedidaJaSaiu.current
          ? `${resultado.erro} A despedida já foi enviada: tentar de novo não manda outra.`
          : resultado.erro)
      }
    } catch (erro) {
      setErroAoEncerrar(erro.message || 'Não foi possível concluir a conversa. Tente de novo.')
    } finally {
      emVoo.current = false
      setEncerrandoAgora(false)
    }
  }

  const propsDaFolha = {
    nomeCliente: conversa.nome,
    canalNome: canal.nome,
    telefone: conversa.cliente?.telefone,
    resumo,
  }

  return (
    <>
      <Modal
        titulo={leitura ? `Resumo do atendimento ${resumo.numero}` : 'Concluir conversa'}
        aoFechar={aoFechar}
        rodape={(
          <>
            {erroAoEncerrar && <p className={css.erroAoEncerrar} role="alert">{erroAoEncerrar}</p>}
            <Botao variante="texto" onClick={aoFechar}>{leitura ? 'Fechar' : 'Cancelar'}</Botao>
            {/* #1839: no EasyStok o resumo sai pelo mesmo modal, papel e prévia dos impressos; o
                "Salvar como PDF" fica no diálogo. A demonstração segue com a folha da tela. */}
            {fonteApi
              ? <ImprimirPedido {...impressaoDoResumo(resumoParaImpresso({ ...propsDaFolha, comAvaliacaoEAnotacao: guardaAvaliacaoEAnotacao }))} rotulo="Imprimir resumo" />
              : (
                <Botao variante="secundario" icone="printer" disabled={estaNoApp()} onClick={imprimirTela}>
                  {estaNoApp() ? 'O app não exporta PDF' : 'Exportar PDF'}
                </Botao>
              )}
            {!encerrada && (
              <Botao variante="primario" icone="circle-check" disabled={encerrandoAgora} onClick={clicarEncerrar}>
                {encerrandoAgora ? 'Concluindo…' : 'Concluir conversa'}
              </Botao>
            )}
          </>
        )}
      >
        <div className={css.canhotoTela}>
          <div className={css.corpoModal}>
            {!encerrada && pedidoAtivo && !leitura && !noPedido.cancelar && (
              <p className={css.faixaAtencao}>
                {avisoDoPedidoAoEncerrar(conversa, { fonteApi })}
              </p>
            )}
            {!encerrada && !leitura && avisoDoEstornoAoEncerrar(conversa, ocorrenciasDoPedido) && (
              <p className={css.faixaAtencao}>{avisoDoEstornoAoEncerrar(conversa, ocorrenciasDoPedido)}</p>
            )}
            {!encerrada && !leitura && estadoDasOcorrencias === 'falhou' && (
              <p className={css.faixaAtencao}>Não deu para conferir as ocorrências do pedido. A mensagem de encerramento ficou desmarcada.</p>
            )}
            {!encerrada && !leitura && avisoDaNotaAoEncerrar(notas, conversaId) && (
              <p className={css.faixaAtencao}>{avisoDaNotaAoEncerrar(notas, conversaId)}</p>
            )}
            {!encerrada && !leitura && (
              <div className={css.confirmacaoEncerrar}>
                {noPedido.ofereceCancelar && (
                  <label>
                    <input
                      type="checkbox"
                      checked={cancelarMarcado}
                      disabled={encerrandoAgora}
                      onChange={(e) => setCancelarMarcado(e.target.checked)}
                    />
                    {rotuloCancelarAoEncerrar(pedido.numero)}
                  </label>
                )}
                <label>
                  <input
                    type="checkbox"
                    checked={despedir}
                    disabled={!podeDespedir}
                    aria-describedby={podeDespedir ? undefined : 'sem-despedida'}
                    onChange={(e) => { mexeuNaCaixa.current = true; setEnviarMensagem(e.target.checked) }}
                  />
                  Mandar mensagem de encerramento ao cliente
                </label>
                {!podeDespedir && (
                  <p id="sem-despedida" className={css.avisosConfigurados}>
                    A despedida não pode sair agora. {[escrita.motivo?.titulo, escrita.motivo?.detalhe].filter(Boolean).join(' ')}
                  </p>
                )}
                {despedir && (
                  <div ref={campoDespedida}>
                    <CampoArea
                      rotulo="Mensagem de encerramento"
                      rotuloOculto
                      placeholder="Ex.: Obrigada pela preferência! Qualquer coisa, é só chamar."
                      aria-invalid={cobrouDespedida && semDespedida ? true : undefined}
                      value={textoMensagem}
                      onChange={(e) => setTextoMensagem(e.target.value)}
                    />
                    {cobrouDespedida && semDespedida && (
                      <p className={css.erroAoEncerrar} role="alert">{PEDE_TEXTO_DA_DESPEDIDA}</p>
                    )}
                  </div>
                )}
                {(avisoEmailLigado || avisoSmsLigado) && (
                  <p className={css.avisosConfigurados}>
                    Também avisa por {[avisoEmailLigado && 'e-mail', avisoSmsLigado && 'SMS'].filter(Boolean).join(' e ')},
                    conforme o cadastro.
                  </p>
                )}
              </div>
            )}
            <details open={leitura || undefined} className={css.detalhesResumo}>
              <summary>Ver resumo da conversa</summary>
              <FolhaResumo
                {...propsDaFolha}
                editavel={!encerrada}
                comAvaliacaoEAnotacao={guardaAvaliacaoEAnotacao}
                aoMarcarAvaliacaoCliente={(valor) => salvarAvaliacaoCliente(conversa.id, valor)}
                aoMarcarAutoavaliacao={(valor) => salvarAutoavaliacao(conversa.id, valor)}
                aoMudarAnotacao={(texto) => salvarAnotacaoFechamento(conversa.id, { texto })}
                aoMudarGuardarNota={(guardarNota) => salvarAnotacaoFechamento(conversa.id, { guardarNota })}
              />
            </details>
          </div>
        </div>
      </Modal>
      {!fonteApi && <FolhaImpressao>
        <FolhaResumo {...propsDaFolha} editavel={false} impresso comAvaliacaoEAnotacao={guardaAvaliacaoEAnotacao} />
      </FolhaImpressao>}
    </>
  )
}
