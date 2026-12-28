// Aba Atendimento da Gestão (F02, só no modo API): o expediente da loja (S40) e a
// configuração do atendimento (S08) gravados no EasyStok. Os horários chegam pela
// composição do App, sem acoplar os editores de áreas diferentes.
import { useCallback, useEffect, useRef, useState } from 'react'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { useGravacaoDoAjuste, useRascunhoDoAjuste } from '../../../aplicacao/rascunhosDosAjustes'
import { Botao } from '../../../componentes/Botao'
import { Explicacao } from '../../../componentes/Explicacao'
import { CampoArea, CampoTexto } from '../../../componentes/Campo'
import { algumPassaDoLimite } from '../../../componentes/limiteDoCampo'
import { Pilula } from '../../../componentes/Pilula'
import { DIAS_DA_SEMANA, chaveDoDiaNaLoja } from '../../../dominio/funcionamento'
import { useAcoes, useAtendimento } from '../../../aplicacao/contextos'
import css from './abaAtendimento.module.css'
import { ROTULOS } from '../../../dominio/rotulos'
import { horaComH, minutosDoDia } from '../../../dominio/entrega'

const TAMANHO_MENSAGEM = 500
// #2792: limites que espelham o servidor; passar deles avisa no campo e trava o Salvar (sem `maxLength`).
const TAMANHO_FECHO_CANHOTO = 60
const TAMANHO_MODELO_RETOMADA = 512
const OCIOSO = { estado: 'ocioso' }
const CAMPOS_CONFIGURACAO = [
  'mensagemForaArea', 'fraseFechoCanhoto', 'modeloRetomadaNome', 'respiroMinutos', 'tempoPreparoPadraoMinutos', 'slaRespostaMinutos',
]
const valorComparavel = (valor) => String(valor ?? '')
const camposMudaram = (atual, salvo, campos) => campos.some((campo) => valorComparavel(atual?.[campo]) !== valorComparavel(salvo?.[campo]))

// Mesma escrita das Entregas ("9h00"); o que não for hora passa como veio.
const horaNaTela = (hhmm) => (minutosDoDia(hhmm) == null ? hhmm : horaComH(minutosDoDia(hhmm)))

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

// O campo com a explicação longa atrás do "?"; o texto continua sendo a descrição do campo.
function ComAjuda({ id, rotulo, texto, children }) {
  return (
    <div className={css.comAjuda}>
      {children}
      <Explicacao rotulo={rotulo}><p>{texto}</p></Explicacao>
      <p id={id} className="sr">{texto}</p>
    </div>
  )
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

function LojaAgora({ horariosAtendimento, semResposta, aoTentar }) {
  const { agora, aberta, lojaAberta, funcionamento, expediente } = useAtendimento()
  const { alternarLoja, voltarAoHorario } = useAcoes()
  const { acoes } = useAcessoModulos()
  const hoje = chaveDoDiaNaLoja(agora)
  return (
    <>
      <section className={`${css.secao} ${css.loja}`} aria-labelledby="gestao-atend-loja">
        <h3 id="gestao-atend-loja">Loja agora</h3>
        <div className={css.estado}>
          <Pilula tom={aberta ? 'ok' : 'perigo'}>{aberta ? 'Aberta' : 'Fechada'}</Pilula>
          <p className={css.descricao}>
            {lojaAberta == null
              ? 'Segue os horários da semana.'
              : `${lojaAberta ? 'Aberta' : 'Fechada'} manualmente, sem seguir os horários da semana.`}
          </p>
        </div>
        <div className={css.acoes}>
          {acoes.controlarLoja === true && <Botao className={css.toque} onClick={() => alternarLoja(agora)}>
            {aberta ? 'Fechar loja agora' : 'Abrir loja agora'}
          </Botao>}
          {acoes.editarAtendimento === true && lojaAberta != null && <Botao className={css.toque} onClick={voltarAoHorario}>
            Voltar a seguir o horário
          </Botao>}
        </div>
      </section>
      {horariosAtendimento && <section className={`${css.secao} ${css.semana}`} aria-labelledby="gestao-atend-semana">
        <h3 id="gestao-atend-semana">Horários da semana</h3>
        {!expediente.carregado
          ? semResposta
            ? <div className={css.acoes} role="alert">
              <p className={css.erro}>Os horários não carregaram.</p>
              <Botao className={css.toque} onClick={aoTentar}>Tentar de novo</Botao>
            </div>
            : <output className={css.descricao}>Carregando os horários…</output>
          : <table className={css.dias}>
            <thead><tr><th scope="col">Dia</th><th scope="col">Abre</th><th scope="col">Fecha</th></tr></thead>
            <tbody>
              {DIAS_DA_SEMANA.map(({ chave, rotulo }) => {
                const dia = funcionamento?.[chave]
                return (
                  <tr key={chave} aria-current={chave === hoje ? 'date' : undefined}>
                    <th scope="row">{rotulo}{chave === hoje && <small>hoje</small>}</th>
                    {!dia || dia.fechado
                      ? <td colSpan={2} className={css.fechado}>Fechado</td>
                      : <><td>{horaNaTela(dia.abre)}</td><td>{horaNaTela(dia.fecha)}</td></>}
                  </tr>
                )
              })}
            </tbody>
          </table>}
        <div className={css.acoes}>{horariosAtendimento}</div>
      </section>}
    </>
  )
}

function MensagemDeLojaFechada({ semResposta }) {
  const { expediente } = useAtendimento()
  const { salvarMensagemLojaFechada, recarregarExpediente } = useAcoes()
  const [rascunho, setRascunho] = useRascunhoDoAjuste('mensagens-expediente')
  const [situacao, salvar, limpar, gravando] = useSalvar('expediente-atendimento')
  const expedienteDuranteGravacao = useRef(null)

  const valor = rascunho ?? { mensagemLojaFechada: expediente.mensagemLojaFechada }
  const pendente = camposMudaram(valor, expediente, ['mensagemLojaFechada'])
  const passaDoLimite = algumPassaDoLimite([valor.mensagemLojaFechada, TAMANHO_MENSAGEM])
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
    setRascunho(gravando || camposMudaram(proximo, expediente, ['mensagemLojaFechada']) ? proximo : null)
  }

  async function aoSalvar(evento) {
    evento.preventDefault()
    if (!expediente.carregado || !pendente || passaDoLimite || gravando || situacao.estado === 'salvando') return
    const { ok } = await salvar(() => salvarMensagemLojaFechada(valor))
    if (ok) setRascunho((atual) => atual === rascunho ? null : atual)
  }

  return (
    <form className={`${css.secao} ${css.mensagem}`} aria-labelledby="gestao-atend-expediente" onSubmit={aoSalvar}>
      <h3 id="gestao-atend-expediente">Quando a loja não atende</h3>
      <Pendencia visivel={pendente && situacao.estado !== 'salvando'} />
      {!expediente.carregado && <output className={css.descricao}>{semResposta ? 'A mensagem não carregou.' : 'Carregando o expediente…'}</output>}
      <CampoArea
        rotulo="Loja fechada manualmente"
        dica="Aparece para o cliente que tenta fechar o pedido no site enquanto a loja estiver fechada à mão."
        limite={TAMANHO_MENSAGEM}
        value={valor.mensagemLojaFechada}
        disabled={!expediente.carregado || situacao.estado === 'salvando'}
        onChange={mudar('mensagemLojaFechada')}
      />
      <div className={css.acoes}>
        {(pendente || situacao.estado === 'salvando') && <>
          <Botao
            variante="primario"
            tipo="submit"
            className={css.toque}
            disabled={!expediente.carregado || !pendente || passaDoLimite || gravando || situacao.estado === 'salvando'}
            motivo={passaDoLimite ? 'Encurte a mensagem que passa do limite.' : undefined}
          >
            Salvar mensagem
          </Botao>
          <Botao variante="texto" disabled={!pendente || situacao.estado === 'salvando'} onClick={() => { setRascunho(null); limpar() }}>
            Desfazer edição da mensagem
          </Botao>
        </>}
        <Retorno situacao={situacao} gravando={gravando} />
      </div>
    </form>
  )
}

function OperacaoDoAtendimento() {
  const { carregarConfiguracao, salvarConfiguracao } = useAcoes()
  const [carga, setCarga] = useState({ estado: 'carregando' })
  const [rascunho, setRascunho] = useRascunhoDoAjuste('configuracao-atendimento')
  const [gravado, setGravado] = useState(null)
  const form = rascunho ?? gravado
  const [situacao, salvar, limpar, gravando, estaGravando] = useSalvar('configuracao-atendimento')
  const consulta = useRef(0)

  const buscar = useCallback(() => {
    const atual = ++consulta.current
    const semGravacao = !estaGravando()
    return carregarConfiguracao()
      .then((c) => {
        if (atual !== consulta.current) return
        // Consulta repetida ou atrasada não substitui um rascunho já aberto.
        setGravado(c)
        if (semGravacao && !estaGravando()) setRascunho((atual) => atual && camposMudaram(atual, c, CAMPOS_CONFIGURACAO) ? atual : null)
        setCarga({ estado: 'ok' })
      })
      .catch((erro) => {
        if (atual === consulta.current) setCarga({ estado: 'erro', mensagem: erro.message })
      })
  }, [carregarConfiguracao, setRascunho, estaGravando])

  useEffect(() => {
    buscar()
    return () => { consulta.current++ }
  }, [buscar])

  const tentarDeNovo = () => {
    setCarga({ estado: 'carregando' })
    buscar()
  }

  useAtualizarAposLimparRascunho(rascunho, situacao, buscar, gravando)

  if (carga.estado === 'carregando') return <p className={css.descricao}>Carregando a configuração…</p>
  if (carga.estado === 'erro') {
    return (
      <div className={css.secao} role="alert">
        <p className={css.erro}>A configuração não carregou: {carga.mensagem}</p>
        <div className={css.acoes}>
          <Botao className={css.toque} onClick={tentarDeNovo}>Tentar de novo</Botao>
        </div>
      </div>
    )
  }

  const mudar = (campo, lerValor = (e) => e.target.value) => (e) => {
    e.target.setCustomValidity?.('')
    limpar()
    const proximo = { ...form, [campo]: lerValor(e) }
    setRascunho(gravando || camposMudaram(proximo, gravado, CAMPOS_CONFIGURACAO) ? proximo : null)
  }
  const pendente = camposMudaram(form, gravado, CAMPOS_CONFIGURACAO)
  const passaDoLimite = algumPassaDoLimite(
    [form.fraseFechoCanhoto, TAMANHO_FECHO_CANHOTO], [form.modeloRetomadaNome, TAMANHO_MODELO_RETOMADA],
  )

  async function aoSalvar(evento) {
    evento.preventDefault()
    if (!pendente || passaDoLimite || gravando || situacao.estado === 'salvando') return
    // Texto em branco é ignorado pela API. Impedir aqui evita confirmar uma alteração que não aconteceu.
    for (const campo of evento.currentTarget.querySelectorAll('[required]')) {
      campo.setCustomValidity(campo.value.trim() ? '' : 'Preencha este campo antes de salvar.')
    }
    if (!evento.currentTarget.reportValidity()) return
    // Uma leitura iniciada ao desfazer não pode substituir a confirmação desta gravação.
    let atual
    // A resposta é o que ficou gravado: o formulário passa a mostrar isso.
    const { ok, resultado } = await salvar(async () => {
      atual = ++consulta.current
      const confirmado = await salvarConfiguracao(form)
      if (!confirmado || typeof confirmado.respiroMinutos !== 'number') throw new Error('O EasyStok não confirmou a configuração. Tente de novo; sua edição continua nesta tela.')
      return confirmado
    })
    if (ok) {
      if (atual === consulta.current) setGravado(resultado)
      setRascunho((atual) => atual === rascunho ? null : atual)
    }
  }

  return (
    <form className={css.secao} aria-labelledby="gestao-atend-config" onSubmit={aoSalvar}>
      <fieldset disabled={situacao.estado === 'salvando'} className={css.campos}>
        <div className={css.topo}>
          <h3 id="gestao-atend-config">Operação do atendimento</h3>
        </div>
        <Pendencia visivel={pendente && situacao.estado !== 'salvando'} />
        <div className={css.grupo}>
          <h4 className={css.grupoTitulo}>Imagem do pedido e entrega</h4>
          <ComAjuda id="gestao-atend-fecho" rotulo="Sobre a frase de fecho" texto="Fecha a imagem do pedido que a cliente recebe quando paga, por exemplo Boa massa! Em branco, a imagem sai sem fecho.">
            <CampoTexto
              rotulo="Frase de fecho da imagem do pedido"
              aria-describedby="gestao-atend-fecho"
              value={form.fraseFechoCanhoto ?? ''}
              limite={TAMANHO_FECHO_CANHOTO}
              onChange={mudar('fraseFechoCanhoto')}
            />
          </ComAjuda>
          <CampoArea
            rotulo="Mensagem para endereço fora da área"
            dica="Aparece quando o endereço de um cadastro está fora da área de entrega."
            value={form.mensagemForaArea}
            required
            onChange={mudar('mensagemForaArea')}
          />
        </div>
        <div className={css.grupo}>
          <h4 className={css.grupoTitulo}>Equipe</h4>
          <ComAjuda id="gestao-atend-retomada" rotulo="Sobre a mensagem de retomada" texto={`Nome da ${ROTULOS.MENSAGEM_PADRAO} aprovada pela Meta, com o primeiro nome do cliente. Reabre a conversa quando o WhatsApp bloqueia uma resposta depois de 24 h. A mensagem pendente segue quando o cliente responder. Vazio desliga.`}>
            <CampoTexto
              rotulo="Modelo de retomada (WhatsApp)"
              aria-describedby="gestao-atend-retomada"
              value={form.modeloRetomadaNome ?? ''}
              limite={TAMANHO_MODELO_RETOMADA}
              pattern="[a-z0-9_]+"
              title="Só letras minúsculas, números e _, sem espaço. Deixe vazio para desligar."
              onChange={mudar('modeloRetomadaNome')}
            />
          </ComAjuda>
          <ComAjuda id="gestao-atend-sla" rotulo="Sobre o prazo de resposta" texto="De 1 a 240 minutos. Ao vencer, a conversa ganha destaque. A contagem pausa fora do horário da loja.">
            <div className={css.curto}>
              <CampoTexto
                rotulo="Prazo de primeira resposta (min)"
                aria-describedby="gestao-atend-sla"
                tipo="number"
                min={1}
                max={240}
                required
                inputMode="numeric"
                value={form.slaRespostaMinutos ?? 5}
                onChange={mudar('slaRespostaMinutos')}
              />
            </div>
          </ComAjuda>
        </div>
        <div className={css.grupo}>
          <h4 className={css.grupoTitulo}>Horários e preparo</h4>
          <p className={css.descricao}>Tempo que a cozinha precisa para cada pedido.</p>
          <div className={css.numeros}>
            <div className={css.curto}>
              <CampoTexto
                rotulo="Tempo extra de preparo (min)"
                tipo="number"
                min={0}
                required
                inputMode="numeric"
                value={form.respiroMinutos}
                onChange={mudar('respiroMinutos')}
              />
            </div>
            <div className={css.curto}>
              <CampoTexto
                rotulo="Preparo padrão (min)"
                tipo="number"
                min={1}
                required
                inputMode="numeric"
                value={form.tempoPreparoPadraoMinutos}
                onChange={mudar('tempoPreparoPadraoMinutos')}
              />
            </div>
          </div>
        </div>
        <div className={css.acoes}>
          {(pendente || situacao.estado === 'salvando') && <>
            <Botao variante="primario" tipo="submit" className={css.toque} disabled={!pendente || passaDoLimite || gravando || situacao.estado === 'salvando'} motivo={passaDoLimite ? 'Encurte os campos que passam do limite.' : undefined}>
              Salvar configuração
            </Botao>
            <Botao variante="texto" disabled={!pendente || situacao.estado === 'salvando'} onClick={() => { setRascunho(null); limpar() }}>
              Desfazer edição da configuração
            </Botao>
          </>}
          <Retorno situacao={situacao} gravando={gravando} />
        </div>
      </fieldset>
    </form>
  )
}

export function AbaAtendimento({ horariosAtendimento = null }) {
  const { recarregarExpediente } = useAcoes()
  const { acoes } = useAcessoModulos()
  const [semResposta, setSemResposta] = useState(false)
  // A leitura que falha não rejeita: volta sem o expediente, e a tela ficava em "Carregando…" para sempre.
  const conferir = useCallback(async () => {
    setSemResposta(false)
    setSemResposta(!(await recarregarExpediente())?.funcionamento)
  }, [recarregarExpediente])
  // O expediente pode ter mudado em outro aparelho: abrir a aba traz o de agora.
  useEffect(() => { conferir() }, [conferir])
  return (
    <div className={css.aba}>
      <LojaAgora horariosAtendimento={horariosAtendimento} semResposta={semResposta} aoTentar={conferir} />
      {acoes.editarAtendimento === true ? <>
        <MensagemDeLojaFechada semResposta={semResposta} />
        <OperacaoDoAtendimento />
      </> : <p className={css.descricao}>Peça à administração da loja para alterar horários e mensagem.</p>}
    </div>
  )
}
