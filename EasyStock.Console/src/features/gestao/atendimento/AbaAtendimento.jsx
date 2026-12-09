// Aba Atendimento da Gestão (F02, só no modo API): o expediente da loja (S40) e a
// configuração do atendimento (S08) gravados no EasyStok. Os horários chegam pela
// composição do App, sem acoplar os editores de áreas diferentes.
import { useCallback, useEffect, useRef, useState } from 'react'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { useGravacaoDoAjuste, useRascunhoDoAjuste } from '../../../aplicacao/rascunhosDosAjustes'
import { Botao } from '../../../componentes/Botao'
import { CampoArea, CampoSelecao, CampoTexto } from '../../../componentes/Campo'
import { algumPassaDoLimite } from '../../../componentes/limiteDoCampo'
import { Pilula } from '../../../componentes/Pilula'
import { useAcoes, useAtendimento } from '../../../aplicacao/contextos'
import css from './abaAtendimento.module.css'
import { PainelAssistente } from './PainelAssistente'
import { ROTULOS } from '../../../dominio/rotulos'

// Igual a ConfiguracaoAtendimento.FraseEsperaPadrao: o servidor não anexa a frase padrão (#3379).
const FRASE_ESPERA_PADRAO = 'Um instante, a Casa já responde.'
const TAMANHO_MENSAGEM = 500
// #2792: limites que espelham o servidor; passar deles avisa no campo e trava o Salvar (sem `maxLength`).
const TAMANHO_NOME_DONA = 60
const TAMANHO_FECHO_CANHOTO = 60
const TAMANHO_MODELO_RETOMADA = 512

const NIVEIS_DE_SUGESTAO = [
  { valor: 'Discreto', rotulo: 'Discreto: só responde o que perguntam' },
  { valor: 'Ativo', rotulo: 'Ativo: oferece cardápio, adicionais e lembretes' },
]

const OCIOSO = { estado: 'ocioso' }
const CAMPOS_CONFIGURACAO = [
  'ativo', 'tom', 'nivelSugestao', 'saudacaoPrimeiroContato', 'saudacaoRetorno',
  'fraseEspera', 'mensagemForaArea', 'mensagemEscalada', 'mensagemEncaminhamento', 'nomeDona', 'fraseFechoCanhoto', 'modeloRetomadaNome', 'respiroMinutos',
  'tempoPreparoPadraoMinutos', 'slaRespostaMinutos',
]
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

function ConfiguracaoDoAtendimento() {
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
    [form.nomeDona, TAMANHO_NOME_DONA], [form.fraseFechoCanhoto, TAMANHO_FECHO_CANHOTO], [form.mensagemEscalada, TAMANHO_MENSAGEM],
    [form.mensagemEncaminhamento, TAMANHO_MENSAGEM], [form.modeloRetomadaNome, TAMANHO_MODELO_RETOMADA],
  )
  // Prévia: o mesmo que SaudacaoAtendimento.Montar faz no primeiro contato (cliente ainda sem nome): {nome} sai
  // vazio, {link} vira o link do cardápio e a frase de espera escrita pela loja vem depois. Nada mais é trocado.
  const fraseEspera = form.fraseEspera?.trim()
  const saudacaoMontada = (form.saudacaoPrimeiroContato ?? '').trim()
    .replaceAll('{nome}', '')
    .replaceAll('{link}', 'link do cardápio')
  // #3680: quando o cliente só cumprimenta, a saudação sai sozinha (#2885); quando já pergunta, vem a frase de espera.
  // Com o Assistente desligado os portões barram (PortoesDoAssistente), e a frase de espera vai mesmo no "oi".
  const previaSoCumprimento = saudacaoMontada.trim()
  const separaCumprimento = form.ativo
  const previaComPergunta = fraseEspera && fraseEspera !== FRASE_ESPERA_PADRAO && previaSoCumprimento
    ? `${previaSoCumprimento}\n\n${fraseEspera}`
    : previaSoCumprimento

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
      if (!confirmado || typeof confirmado.ativo !== 'boolean') throw new Error('O EasyStok não confirmou a configuração. Tente novamente; sua edição continua nesta tela.')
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
          <h3 id="gestao-atend-config">Como o Assistente atende</h3>
        </div>
        <Pendencia visivel={pendente && situacao.estado !== 'salvando'} />
        <div className={css.grupo}>
          <h4 className={css.grupoTitulo}>Assistente ligado</h4>
          {/* #1475: o backend lê este campo; desligado, o agente não responde e a conversa vai para a dona. */}
          <label className={css.chave}>
            <input
              type="checkbox"
              checked={form.ativo}
              aria-describedby="gestao-atend-config-efeito"
              onChange={mudar('ativo', (e) => e.target.checked)}
            />
            Responder os clientes no WhatsApp
          </label>
          <p id="gestao-atend-config-efeito" className={css.descricao}>
            {form.ativo
              ? 'Ele responde e chama você quando precisa. A mudança só vale depois de salvar.'
              : 'As conversas ficam com você; a saudação continua automática. A mudança só vale depois de salvar.'}
          </p>
        </div>
        <div className={css.grupo}>
          <h4 className={css.grupoTitulo}>Como ele fala</h4>
          <p className={css.descricao}>São as palavras que o cliente lê no WhatsApp.</p>
          <CampoTexto
            rotulo="Tom"
            dica="Exemplos: acolhedor, direto, sem gírias."
            value={form.tom}
            required
            onChange={mudar('tom')}
          />
          <CampoTexto
            rotulo="Nome da dona"
            dica="Como o cliente vai ver seu nome, por exemplo Michele. Entra só nas mensagens de quando o Assistente chama você, onde você escreve {dona}; a saudação não usa seu nome."
            value={form.nomeDona ?? ''}
            limite={TAMANHO_NOME_DONA}
            onChange={mudar('nomeDona')}
          />
          <CampoArea
            rotulo="Saudação no primeiro contato"
            value={form.saudacaoPrimeiroContato}
            required
            onChange={mudar('saudacaoPrimeiroContato')}
          />
          <CampoArea rotulo="Saudação para quem volta" value={form.saudacaoRetorno} required onChange={mudar('saudacaoRetorno')} />
          <CampoArea
            rotulo="Frase de espera"
            dica="Enviada com a saudação, antes da resposta automática."
            value={form.fraseEspera}
            required
            onChange={mudar('fraseEspera')}
          />
          <CampoTexto
            rotulo="Frase de fecho do canhoto"
            dica="Fecha a imagem do pedido que a cliente recebe quando paga, por exemplo Boa massa! Em branco, a imagem sai sem fecho."
            value={form.fraseFechoCanhoto ?? ''}
            limite={TAMANHO_FECHO_CANHOTO}
            onChange={mudar('fraseFechoCanhoto')}
          />
          <CampoArea rotulo="Mensagem para endereço fora da área" value={form.mensagemForaArea} required onChange={mudar('mensagemForaArea')} />
          <div className={css.previa}>
            <p className={css.previaTitulo}>Prévia</p>
            {previaSoCumprimento ? (
              <>
                <p className={css.descricao}>Se o cliente só cumprimenta:</p>
                <p className={css.bolha}>{separaCumprimento ? previaSoCumprimento : previaComPergunta}</p>
                {separaCumprimento && previaComPergunta !== previaSoCumprimento && (
                  <>
                    <p className={css.descricao}>Se o cliente já pergunta algo:</p>
                    <p className={css.bolha}>{previaComPergunta}</p>
                  </>
                )}
              </>
            ) : (
              <p className={css.bolha}>Escreva a saudação para ver como ela chega ao cliente.</p>
            )}
            <p className={css.descricao}>
              É o que o cliente lê no primeiro contato, quando a loja ainda não sabe o nome dele. Fora do horário ou com a loja fechada, vai a mensagem de Quando a loja não atende no lugar da saudação; com a automática de primeiro contato ligada, vai ela.
            </p>
          </div>
        </div>
        <div className={css.grupo}>
          <h4 className={css.grupoTitulo}>Quanto ele oferece</h4>
          <p className={css.descricao}>
            {form.nivelSugestao === 'Ativo'
              ? 'Ele também sugere cardápio, adicionais e lembretes. Isso muda como ele vende.'
              : 'Ele só responde o que o cliente perguntar.'}
          </p>
          <CampoSelecao
            rotulo="Sugestões"
            opcoes={NIVEIS_DE_SUGESTAO}
            value={form.nivelSugestao}
            onChange={mudar('nivelSugestao')}
          />
        </div>
        <div className={css.grupo}>
          <h4 className={css.grupoTitulo}>Quando chama você</h4>
          <p className={css.descricao}>Mensagens e prazos que definem quando a conversa volta para a loja.</p>
          <CampoArea
            rotulo="Ao passar o cliente para a equipe"
            dica="Enviada quando o cliente pede uma pessoa ou o Assistente não sabe responder. Escreva {nome} para o primeiro nome do cliente e {dona} para o seu (sem nome preenchido, sai a equipe)."
            value={form.mensagemEscalada ?? ''}
            required
            limite={TAMANHO_MENSAGEM}
            onChange={mudar('mensagemEscalada')}
          />
          <CampoArea
            rotulo="Ao encaminhar quem não é cliente"
            dica="Fornecedor, orçamento ou assunto pessoal. O Assistente fica em silêncio com essa pessoa até você devolver a conversa a ele. Escreva {nome} para o primeiro nome e {dona} para o seu (sem nome preenchido, sai a equipe)."
            value={form.mensagemEncaminhamento ?? ''}
            required
            limite={TAMANHO_MENSAGEM}
            onChange={mudar('mensagemEncaminhamento')}
          />
          <CampoTexto
            rotulo="Modelo de retomada (WhatsApp)"
            dica={`Nome da ${ROTULOS.MENSAGEM_PADRAO} aprovada pela Meta, com o primeiro nome do cliente. Reabre a conversa quando o WhatsApp bloqueia uma resposta depois de 24 h. A mensagem pendente segue quando o cliente responder. Vazio desliga.`}
            value={form.modeloRetomadaNome ?? ''}
            limite={TAMANHO_MODELO_RETOMADA}
            pattern="[a-z0-9_]+"
            title="Só letras minúsculas, números e _, sem espaço. Deixe vazio para desligar."
            onChange={mudar('modeloRetomadaNome')}
          />
          <CampoTexto
            rotulo="Prazo de primeira resposta (min)"
            dica="De 1 a 240 minutos. Ao vencer, a conversa ganha destaque. A contagem pausa fora do horário da loja."
            tipo="number"
            min={1}
            max={240}
            required
            inputMode="numeric"
            value={form.slaRespostaMinutos ?? 5}
            onChange={mudar('slaRespostaMinutos')}
          />
        </div>
        <div className={css.grupo}>
          <h4 className={css.grupoTitulo}>Horários e preparo</h4>
          <p className={css.descricao}>Tempo que a cozinha precisa para cada pedido.</p>
          <div className={css.numeros}>
            <CampoTexto
              rotulo="Tempo extra de preparo (min)"
              tipo="number"
              min={0}
              required
              inputMode="numeric"
              value={form.respiroMinutos}
              onChange={mudar('respiroMinutos')}
            />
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
        <div className={css.acoes}>
          <Botao variante="primario" tipo="submit" className={css.toque} disabled={!pendente || passaDoLimite || gravando || situacao.estado === 'salvando'} motivo={passaDoLimite ? 'Encurte os campos que passam do limite.' : undefined}>
            Salvar configuração
          </Botao>
          <Botao variante="texto" disabled={!pendente || situacao.estado === 'salvando'} onClick={() => { setRascunho(null); limpar() }}>
            Desfazer edição da configuração
          </Botao>
          <Retorno situacao={situacao} gravando={gravando} />
        </div>
      </fieldset>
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
      <PainelAssistente podeEditar={acoes.editarAtendimento === true} />
      {acoes.editarAtendimento === true ? <>
        <MensagensDoExpediente />
        <ConfiguracaoDoAtendimento />
      </> : <p className={css.descricao}>Peça à administração da loja para alterar horários e mensagens.</p>}
    </div>
  )
}
