import { useCallback, useEffect, useRef, useState } from 'react'
import { Icone } from '../../componentes/Icone'
import { Botao } from '../../componentes/Botao'
import { CampoArea, CampoSelecao, CampoTexto } from '../../componentes/Campo'
import { Modal } from '../../componentes/Modal'
import { Pilula } from '../../componentes/Pilula'
import { SeletorDeModelo } from './SeletorDeModelo'
import { useAcoes, useAtendimento } from '../../aplicacao/contextos'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { respostasEditaveis } from '../../dominio/acessoModulos'
import { dataHora } from '../../dominio/formato'
import { primeiroNomeDaConversa } from '../../dominio/nomeDoContato'
import {
  FINALIDADES, SITUACOES, faltaParaProgramar, horarioLocalPadrao, horarioLocalParaUtc, podeCancelar,
} from '../../dominio/mensagemProgramada'
import css from './atendimento.module.css'
import { ROTULOS } from '../../dominio/rotulos'

// #1424: programar mensagem ao cliente. Quem guarda e dispara é o EasyStok (S39); aqui só
// se agenda, lista e cancela. O erro da API (janela de 24 h no horário do envio, cliente
// sem consentimento ou sem telefone) fica escrito na modal, com a mensagem dela.
export function ModalProgramarMensagem({
  conversa, canal, rascunho, aoAgendar, aoFechar,
}) {
  const { programarMensagem, listarProgramadas, cancelarProgramada } = useAcoes()
  const { fonteApi } = useAtendimento()
  const { acoes } = useAcessoModulos()
  // #1992: agendar e cancelar é da gerência (a API recusa o Operador); a atendente consulta as programadas.
  const editavel = respostasEditaveis({ fonteApi, acoes })
  const [quandoInicial] = useState(() => horarioLocalPadrao(Date.now()))
  const [quando, setQuando] = useState(quandoInicial)
  const [texto, setTexto] = useState(rascunho ?? '')
  const [finalidade, setFinalidade] = useState(FINALIDADES[0].valor)
  const [usarModelo, setUsarModelo] = useState(false)
  // #2783: o modelo vem da lista de aprovados (SeletorDeModelo), nunca digitado.
  const [selecao, setSelecao] = useState({ modelo: null, parametros: [], falta: true, sujo: false })
  const [erro, setErro] = useState(null)
  const [salvando, setSalvando] = useState(false)
  const [sucesso, setSucesso] = useState(null)
  const ocupado = useRef(false)
  const consulta = useRef(0)
  const montada = useRef(true)
  const [lista, setLista] = useState({ estado: 'carregando', itens: [], erro: null })

  const conversaId = conversa.id
  const recarregar = useCallback(async () => {
    const versao = ++consulta.current
    setLista((atual) => ({ ...atual, estado: 'carregando', erro: null }))
    try {
      const itens = await listarProgramadas(conversaId)
      if (consulta.current === versao) setLista({ estado: 'pronto', itens, erro: null })
    } catch (e) {
      if (consulta.current === versao) setLista((atual) => ({ ...atual, estado: 'erro', erro: e.message }))
    }
  }, [listarProgramadas, conversaId])

  useEffect(() => {
    montada.current = true
    recarregar()
    const versoes = consulta
    return () => { montada.current = false; versoes.current++ }
  }, [recarregar])

  const comModelo = usarModelo && canal.aceitaModelo
  const agendadaPara = horarioLocalParaUtc(quando)
  const bloqueado = Boolean(conversa.bloqueio)
  const fechar = () => { if (!ocupado.current) aoFechar() }
  // #2185 (F16): horário, texto ou modelo mexidos e ainda não programados: Esc e toque no fundo não descartam.
  const sujo = quando !== quandoInicial || texto !== (rascunho ?? '') || usarModelo || selecao.sujo

  async function programar() {
    if (ocupado.current || bloqueado || !editavel) return
    const falta = faltaParaProgramar({ agendadaPara, agoraMs: Date.now(), usarModelo: comModelo, texto, modeloPronto: !selecao.falta })
    if (falta) { setErro(falta); return }
    setErro(null)
    setSucesso(null)
    ocupado.current = true
    setSalvando(true)
    try {
      const programada = await programarMensagem(conversaId, {
        finalidade,
        agendadaPara,
        ...(comModelo
          ? { modelo: { nome: selecao.modelo.nome, idioma: selecao.modelo.idioma, parametros: selecao.parametros } }
          : { texto }),
      })
      if (!montada.current) return
      setLista((atual) => ({ ...atual, itens: [programada, ...atual.itens.filter((p) => p.id !== programada.id)] }))
      setSucesso('Mensagem programada. O envio será tentado no horário escolhido.')
      aoAgendar?.(comModelo ? null : texto)
      if (!comModelo) setTexto('')
      await recarregar()
    } catch (e) {
      if (montada.current) setErro(e.message)
    } finally {
      ocupado.current = false
      setSalvando(false)
    }
  }

  async function cancelar(id) {
    if (ocupado.current) return
    ocupado.current = true
    setSalvando(true)
    setErro(null)
    setSucesso(null)
    try {
      const cancelada = await cancelarProgramada(id)
      if (!montada.current) return
      setLista((atual) => ({ ...atual, itens: atual.itens.map((p) => p.id === id ? cancelada : p) }))
      setSucesso('Mensagem cancelada.')
      await recarregar()
    } catch (e) {
      if (montada.current) setErro(e.message)
    } finally {
      ocupado.current = false
      setSalvando(false)
    }
  }

  return (
    <Modal
      titulo="Programar mensagem"
      descricao={`Tentaremos enviar para ${primeiroNomeDaConversa(conversa)} pelo ${canal.nome}, mesmo com o sistema fechado.`}
      aoFechar={fechar}
      segurarFechamento={sujo}
      rodape={(
        <>
          <Botao variante="texto" onClick={fechar} disabled={salvando}>Fechar</Botao>
          <Botao variante="primario" icone="calendar-clock" disabled={salvando || bloqueado || !editavel} onClick={programar}>
            {salvando ? 'Aguarde…' : 'Programar'}
          </Botao>
        </>
      )}
    >
      <div className={css.programar}>
        {bloqueado && <p className={css.programarErro}>Cliente bloqueado. Novas mensagens não podem ser programadas.</p>}
        {!editavel && <p className={css.restricao}>Somente a gerência pode programar e cancelar mensagens. Aqui você consulta as programadas desta conversa.</p>}
        <fieldset className={css.programarCampos} disabled={salvando || bloqueado || !editavel}>
        <div className={css.programarQuando}>
        <CampoTexto
          rotulo="Quando enviar"
          dica="Horário da loja (Brasília)."
          tipo="datetime-local"
          value={quando}
          onChange={(e) => setQuando(e.target.value)}
        />
        <CampoSelecao
          rotulo="Para quê"
          opcoes={FINALIDADES}
          value={finalidade}
          onChange={(e) => setFinalidade(e.target.value)}
        />
        </div>

        {canal.aceitaModelo && (
          <label className={css.programarOpcao}>
            <input type="checkbox" checked={usarModelo} onChange={(e) => setUsarModelo(e.target.checked)} />
            Usar {ROTULOS.MENSAGEM_PADRAO} (obrigatório se o horário cair fora das 24 h depois da última mensagem do cliente)
          </label>
        )}

        {comModelo ? (
          <>
            <SeletorDeModelo desabilitado={salvando} aoMudar={setSelecao} aoFalhar={(falha) => setErro(falha?.texto ?? null)} />
          </>
        ) : (
          <CampoArea rotulo="Mensagem" rows={3} value={texto} onChange={(e) => setTexto(e.target.value)} />
        )}
        </fieldset>

        {erro && <p className={css.programarErro} role="alert">{erro}</p>}
        {sucesso && <output>{sucesso}</output>}

        {lista.estado === 'erro' && <p className={css.programarErro} role="alert">{lista.erro}</p>}
        <details className={css.programadasResumo}>
        <summary>Programadas desta conversa ({lista.estado === 'carregando' ? 'carregando…' : lista.itens.length})<Icone nome="chevron-down" tamanho={16} /></summary>
        <div className={css.programadaTopo}>
          <Botao onClick={recarregar} disabled={salvando || lista.estado === 'carregando'}>Atualizar lista</Botao>
        </div>
        {lista.estado === 'carregando' && <p className={css.restricao}>Carregando…</p>}
        {lista.estado === 'pronto' && lista.itens.length === 0 && (
          <p className={css.restricao}>Nenhuma mensagem programada para esta conversa.</p>
        )}
        {lista.itens.length > 0 && (
          <ul className={css.programadas}>
            {lista.itens.map((p) => {
              const situacao = SITUACOES[p.situacao] ?? { rotulo: p.situacao, tom: 'neutro' }
              const textoDaProgramada = p.texto ?? `Modelo ${p.modelo?.nome ?? ''}${p.modelo?.parametros?.length ? ` (${p.modelo.parametros.join(', ')})` : ''}`
              return (
                <li key={p.id}>
                  <div className={css.programadaTopo}>
                    <strong>{p.agendadaPara ? dataHora(p.agendadaPara) : 'sem horário'}</strong>
                    <Pilula tom={situacao.tom}>{situacao.rotulo}</Pilula>
                    {editavel && podeCancelar(p) && (
                      <Botao variante="texto" disabled={salvando} onClick={() => cancelar(p.id)}>Cancelar envio</Botao>
                    )}
                  </div>
                  <p className={css.programadaTexto}>{textoDaProgramada}</p>
                  {p.erro && <p className={css.programarErro}>{p.erro}</p>}
                </li>
              )
            })}
          </ul>
        )}
        </details>
      </div>
    </Modal>
  )
}
