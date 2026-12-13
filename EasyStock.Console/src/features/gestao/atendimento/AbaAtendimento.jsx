// Aba Atendimento da Gestão (F02, só no modo API): o expediente da loja (S40) e a
// configuração do atendimento (S08) gravados no EasyStok. Os horários chegam pela
// composição do App, sem acoplar os editores de áreas diferentes.
import { useEffect, useRef, useState } from 'react'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { useGravacaoDoAjuste, useRascunhoDoAjuste } from '../../../aplicacao/rascunhosDosAjustes'
import { Botao } from '../../../componentes/Botao'
import { CampoArea } from '../../../componentes/Campo'
import { algumPassaDoLimite } from '../../../componentes/limiteDoCampo'
import { Pilula } from '../../../componentes/Pilula'
import { useAcoes, useAtendimento } from '../../../aplicacao/contextos'
import css from './abaAtendimento.module.css'

const TAMANHO_MENSAGEM = 500
// #2792: limites que espelham o servidor; passar deles avisa no campo e trava o Salvar (sem `maxLength`).
const OCIOSO = { estado: 'ocioso' }
const valorComparavel = (valor) => String(valor ?? '')
const camposMudaram = (atual, salvo, campos) => campos.some((campo) => valorComparavel(atual?.[campo]) !== valorComparavel(salvo?.[campo]))

function Pendencia({ visivel }) {
  return <output className={visivel ? css.pendencia : 'sr'}>{visivel ? 'Alterações não salvas. Rascunho só nesta sessão; salve ou desfaça antes de sair.' : ''}</output>
}

function useAtualizarAposLimparRascunho(rascunho, situacao, recarregar, gravando) {
  const anterior = useRef({ rascunho, gravando })
  useEffect(() => {
    const limpou = anterior.current.rascunho !== null && rascunho === null
    const terminou = anterior.current.gravando && !gravando
    anterior.current = { rascunho, gravando }
    // Uma gravação iniciada antes de sair desta tela pode terminar depois de voltar.
    if ((limpou || terminou) && situacao.estado === 'ocioso') recarregar()
  }, [rascunho, situacao.estado, recarregar, gravando])
}

// Situação de um "Salvar", mostrada ao lado do botão: o erro da API nunca some calado.
function Retorno({ situacao, gravando }) {
  if (gravando && situacao.estado !== 'salvando') return <output className={css.retorno}>Outro ajuste está sendo salvo. Você pode editar; aguarde para salvar.</output>
  if (situacao.estado === 'salvando') return <output className={css.retorno}>Salvando…</output>
  if (situacao.estado === 'salvo') return <output className={css.retorno}>Salvo no EasyStok.</output>
  if (situacao.estado === 'erro') {
    return <output className={`${css.retorno} ${css.erro}`} role="alert">Não foi possível confirmar o salvamento. {situacao.mensagem}</output>
  }
  return null
}

function useSalvar(chave) {
  const [situacao, setSituacao] = useState(OCIOSO)
  const [gravando, iniciar, estaGravando] = useGravacaoDoAjuste(chave)
  const salvar = async (chamada) => {
    const liberar = iniciar()
    if (!liberar) return { ok: false }
    setSituacao({ estado: 'salvando' })
    try {
      const resultado = await chamada()
      setSituacao({ estado: 'salvo' })
      return { ok: true, resultado }
    } catch (erro) {
      setSituacao({ estado: 'erro', mensagem: erro.message })
      return { ok: false }
    } finally {
      liberar()
    }
  }
  return [situacao, salvar, () => setSituacao(OCIOSO), gravando, estaGravando]
}

function LojaAgora({ horariosAtendimento }) {
  const { agora, aberta, lojaAberta } = useAtendimento()
  const { alternarLoja, voltarAoHorario } = useAcoes()
  const { acoes } = useAcessoModulos()
  return (
    <section className={css.secao} aria-labelledby="gestao-atend-loja">
      <div className={css.topo}>
        <h3 id="gestao-atend-loja">Loja agora</h3>
        <Pilula tom={aberta ? 'ok' : 'perigo'}>{aberta ? 'Aberta' : 'Fechada'}</Pilula>
      </div>
      <p className={css.descricao}>
        {lojaAberta == null
          ? 'Segue os horários da semana.'
          : `${lojaAberta ? 'Aberta' : 'Fechada'} manualmente, sem seguir os horários da semana.`}
      </p>
      {horariosAtendimento && <div className={css.acoes}>{horariosAtendimento}</div>}
      <div className={css.acoes}>
        {acoes.controlarLoja === true && <Botao className={css.toque} onClick={() => alternarLoja(agora)}>
          {aberta ? 'Fechar loja agora' : 'Abrir loja agora'}
        </Botao>}
        {acoes.editarAtendimento === true && <Botao className={css.toque} disabled={lojaAberta == null} motivo="A loja já segue os horários da semana." onClick={voltarAoHorario}>
          Voltar a seguir o horário
        </Botao>}
      </div>
    </section>
  )
}

function MensagensDoExpediente() {
  const { expediente } = useAtendimento()
  const { salvarMensagensExpediente, recarregarExpediente } = useAcoes()
  const [rascunho, setRascunho] = useRascunhoDoAjuste('mensagens-expediente')
  const [situacao, salvar, limpar, gravando] = useSalvar('expediente-atendimento')
  const expedienteDuranteGravacao = useRef(null)

  const valor = rascunho ?? {
    mensagemForaDoHorario: expediente.mensagemForaDoHorario,
    mensagemLojaFechada: expediente.mensagemLojaFechada,
  }
  const pendente = camposMudaram(valor, expediente, ['mensagemForaDoHorario', 'mensagemLojaFechada'])
  const passaDoLimite = algumPassaDoLimite([valor.mensagemForaDoHorario, TAMANHO_MENSAGEM], [valor.mensagemLojaFechada, TAMANHO_MENSAGEM])
  useAtualizarAposLimparRascunho(rascunho, situacao, recarregarExpediente, gravando)
  useEffect(() => {
    if (gravando) { expedienteDuranteGravacao.current = expediente; return }
    if (expedienteDuranteGravacao.current === expediente) return
    expedienteDuranteGravacao.current = null
    if (expediente.carregado && rascunho && !pendente) setRascunho((atual) => atual === rascunho ? null : atual)
  }, [expediente, gravando, pendente, rascunho, setRascunho])
  const mudar = (campo) => (e) => {
    limpar()
    const proximo = { ...valor, [campo]: e.target.value }
    setRascunho(gravando || camposMudaram(proximo, expediente, ['mensagemForaDoHorario', 'mensagemLojaFechada']) ? proximo : null)
  }

  async function aoSalvar(evento) {
    evento.preventDefault()
    if (!expediente.carregado || !pendente || passaDoLimite || gravando || situacao.estado === 'salvando') return
    const { ok } = await salvar(() => salvarMensagensExpediente(valor))
    if (ok) setRascunho((atual) => atual === rascunho ? null : atual)
  }

  return (
    <form className={css.secao} aria-labelledby="gestao-atend-expediente" onSubmit={aoSalvar}>
      <h3 id="gestao-atend-expediente">Quando a loja não atende</h3>
      <Pendencia visivel={pendente && situacao.estado !== 'salvando'} />
      {!expediente.carregado && <output className={css.descricao}>Carregando o expediente…</output>}
      <CampoArea
        rotulo="Fora do horário"
        dica="Substitui a saudação na primeira mensagem fora do horário. {abre} vira a próxima abertura, por exemplo: amanhã às 08:00."
        limite={TAMANHO_MENSAGEM}
        value={valor.mensagemForaDoHorario}
        disabled={!expediente.carregado || situacao.estado === 'salvando'}
        onChange={mudar('mensagemForaDoHorario')}
      />
      <CampoArea
        rotulo="Loja fechada manualmente"
        dica="Substitui a saudação na primeira mensagem enquanto a loja estiver fechada à mão."
        limite={TAMANHO_MENSAGEM}
        value={valor.mensagemLojaFechada}
        disabled={!expediente.carregado || situacao.estado === 'salvando'}
        onChange={mudar('mensagemLojaFechada')}
      />
      <div className={css.acoes}>
        <Botao
          variante="primario"
          tipo="submit"
          className={css.toque}
          disabled={!expediente.carregado || !pendente || passaDoLimite || gravando || situacao.estado === 'salvando'}
          motivo={passaDoLimite ? 'Encurte as mensagens que passam do limite.' : undefined}
        >
          Salvar mensagens
        </Botao>
        <Botao variante="texto" disabled={!pendente || situacao.estado === 'salvando'} onClick={() => { setRascunho(null); limpar() }}>
          Desfazer edição das mensagens
        </Botao>
        <Retorno situacao={situacao} gravando={gravando} />
      </div>
    </form>
  )
}

export function AbaAtendimento({ horariosAtendimento = null }) {
  const { recarregarExpediente } = useAcoes()
  const { acoes } = useAcessoModulos()
  // O expediente pode ter mudado em outro aparelho: abrir a aba traz o de agora.
  useEffect(() => { recarregarExpediente() }, [recarregarExpediente])
  return (
    <div className={css.aba}>
      <LojaAgora horariosAtendimento={horariosAtendimento} />
      {acoes.editarAtendimento === true ? <MensagensDoExpediente /> : <p className={css.descricao}>Peça à administração da loja para alterar horários e mensagens.</p>}
    </div>
  )
}
