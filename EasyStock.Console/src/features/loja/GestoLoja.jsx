// Gesto da loja no modo API (#1443, decisão do Felipe em 07/10). Abrir a loja é abrir o caixa: a
// tela mostra como ficou o caixa de ontem, pede a conferência do saldo inicial (e o motivo, se ela
// retificar) e só abre a loja depois que o caixa abriu. Fechar dentro do horário pede justificativa,
// que a API grava na auditoria e avisa os donos. Quem pede o gesto é `alternarLoja`
// (`aplicacao/api/expediente.js`); fora do horário, fechar segue direto, sem este modal.
import { useImperativeHandle, useRef, useState } from 'react'
import { Botao } from '../../componentes/Botao'
import { CampoArea } from '../../componentes/Campo'
import { CampoReais } from '../../componentes/CampoReais'
import { DiferencaDaGaveta } from '../../componentes/DiferencaDaGaveta'
import { EsqueletoDeLista } from '../../componentes/Esqueleto'
import { Modal, PerguntaNoRodape } from '../../componentes/Modal'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { useAcoes, useAtendimento } from '../../aplicacao/contextos'
import { useCaixaDoDiaApi } from '../../aplicacao/useCaixaDoDiaApi'
import { FALHA_AO_FECHAR, useFechamentoDoCaixa } from '../../aplicacao/fechamentoDoCaixa'
import { useConfirmacaoDaAbertura } from '../../aplicacao/useConfirmacaoDaAbertura'
import { useConfirmacaoDoFechamento } from '../../aplicacao/useConfirmacaoDoFechamento'
import {
  DIFERENCA_GRANDE_NA_ABERTURA, JUSTIFICATIVA_MINIMA, ROTULO_GAVETA_CONTADA_AGORA, avisoAoFecharCaixa, dataDoCaixaAberto, avisoDaAberturaAConfirmar, caixaAoFecharLoja, diaMes, dicaDoSaldoInicial,
  gavetaDoFechamento, justificativaValida, observacaoDaAbertura, observacaoDaConfirmacao, retificacaoDoSaldo, situacaoDoCaixaParaAbrirLoja,
} from '../../dominio/aberturaDaLoja'
import {
  ROTULO_CONTADO_DO_ESQUECIDO, ROTULO_DIAS_DO_MEIO, ROTULO_ENTROU_DEPOIS, conferenciaDaGaveta,
} from '../../dominio/caixa'
import { falhaDeEscrita } from '../../dominio/falha'
import {
  dataIsoNoFuso, horaCurta, lerMoeda, moeda, moedaAltaDemais,
} from '../../dominio/formato'
import css from './loja.module.css'

const MOTIVO_MINIMO = 3

function useEnvio(frase = (erro) => erro.message) {
  const [envio, setEnvio] = useState({ enviando: false, erro: null })
  const enviar = async (fn) => {
    setEnvio({ enviando: true, erro: null })
    try {
      await fn()
      setEnvio({ enviando: false, erro: null })
      return true
    } catch (erro) {
      setEnvio({ enviando: false, erro: frase(erro) })
      return false
    }
  }
  return [envio, enviar]
}

// J2 (#1990): dinheiro do caixa se digita em reais ("100" é R$ 100,00); campo vazio vale zero.
function CampoDinheiro({ rotulo, dica, centavos, aoMudar }) {
  return (
    <CampoReais
      rotulo={rotulo}
      dica={dica}
      centavos={centavos}
      ler={lerMoeda}
      erro={moedaAltaDemais(centavos) ? 'Valor alto demais' : null}
      aoMudar={(valor) => aoMudar(valor ?? 0)}
    />
  )
}

function Erro({ texto }) {
  return texto ? <p className={css.erro} role="alert">{texto}</p> : null
}

// O caixa de um dia anterior ficou aberto: confere a gaveta e fecha aquele dia antes de abrir hoje.
// #1474: confere só o dinheiro da gaveta (Pix e cartão não estão nela) e o campo nasce vazio: o
// botão só libera depois que ela digitar o que contou.
function FecharEsquecido({ ref, situacao, ocupado, erro, aoConfirmar }) {
  const [contado, setContado] = useState(null)
  const [hoje] = useState(() => dataIsoNoFuso(Date.now()))
  // #2113 (D1 da #2084): o esperado do dia da abertura e, à parte, o que entrou depois e fica no caixa de hoje.
  const { esquecido } = situacao
  const conferencia = conferenciaDaGaveta(contado, situacao.naGaveta)
  const confirmacao = useConfirmacaoDoFechamento(contado, conferencia, situacao.naGaveta)
  const { pergunta } = confirmacao
  const blocoRef = useRef(null)
  const voltarAContar = () => { confirmacao.desfazer(); blocoRef.current?.querySelector('input')?.focus() }
  const fechar = () => { if (pergunta) blocoRef.current?.focus(); confirmacao.desfazer(); aoConfirmar(contado / 100, pergunta?.esperadoVisto) }
  // #4133: com a pergunta aberta, Esc e clique fora da janela voltam para a contagem, como no Caixa do dia.
  useImperativeHandle(ref, () => ({ voltar: pergunta ? voltarAContar : null }))

  return (
    <div ref={blocoRef} tabIndex={-1} className={css.bloco}>
      <p className={css.alerta}>
        O caixa de <strong>{diaMes(situacao.desde)}</strong> ficou aberto. Feche aquele dia antes de abrir o de hoje.
      </p>
      <dl className={css.numeros}>
        {esquecido ? (
          <>
            <div><dt>Esperado no fechamento de {diaMes(situacao.desde)}</dt><dd>{moeda(esquecido.esperado)}</dd></div>
            <div><dt>{ROTULO_ENTROU_DEPOIS}</dt><dd>{moeda(esquecido.entrouDepois)}</dd></div>
            {Boolean(esquecido.noMeio) && <div><dt>{ROTULO_DIAS_DO_MEIO}</dt><dd>{moeda(esquecido.noMeio)}</dd></div>}
          </>
        ) : <div><dt>Na gaveta (dinheiro)</dt><dd>{moeda(situacao.naGaveta)}</dd></div>}
      </dl>
      <p className={css.apoio}>{avisoAoFecharCaixa(situacao.desde, hoje)}</p>
      <CampoReais
        disabled={ocupado}
        rotulo={esquecido ? ROTULO_CONTADO_DO_ESQUECIDO : 'Quanto você contou na gaveta (só dinheiro)'}
        dica="Conte o dinheiro. A diferença fica registrada no fechamento."
        placeholder="Digite o que contou"
        centavos={contado}
        ler={lerMoeda}
        erro={moedaAltaDemais(contado) ? 'Valor alto demais' : null}
        aoMudar={(valor) => { setContado(valor); confirmacao.desfazer() }}
      />
      <DiferencaDaGaveta conferencia={conferencia} className={css.diferenca} />
      <Erro texto={erro} />
      {pergunta ? (
        <PerguntaNoRodape className={css.pergunta} titulo={pergunta.titulo} detalhe={pergunta.texto}
          voltar="Contar de novo" aoVoltar={voltarAContar} confirmar="Fechar mesmo assim" aoConfirmar={fechar} />
      ) : (
        <Botao
          variante="secundario"
          icone="log-out"
          disabled={ocupado || !conferencia.pronta || moedaAltaDemais(contado)}
          onClick={() => { if (!confirmacao.segurar()) fechar() }}
        >
          {ocupado ? 'Fechando o caixa…' : `Fechar o caixa de ${diaMes(situacao.desde)}`}
        </Botao>
      )}
    </div>
  )
}

function UltimoFechamento({ ultimo }) {
  if (!ultimo) return <p className={css.apoio}>Nenhum fechamento anterior. Este é o primeiro caixa.</p>
  return (
    <div className={css.bloco}>
      <dl className={css.numeros}>
        {/* #1920: o que ficou na gaveta, o mesmo valor que o saldo inicial sugere; `saldoFinal` soma Pix e cartão. */}
        {/* #2078 (D5/B8): "Entrou" e "Saiu" do fechamento não fechavam com a gaveta (o Entrou levava
            Pix e suprimento e deixava as vendas de fora; o Saiu, a sangria) nem com a tabela dos 7 dias.
            O fechamento não traz a conta só do dinheiro: fica o número que ela confere. */}
        <div><dt>Na gaveta em {diaMes(ultimo.data)}</dt><dd>{moeda(gavetaDoFechamento(ultimo))}</dd></div>
      </dl>
      <p className={css.apoio}>
        Fechado {ultimo.fechadoPorNome ? `por ${ultimo.fechadoPorNome} ` : ''}às {horaCurta(ultimo.fechadoEm)}.
      </p>
      {ultimo.observacoes && <p className={css.nota}>{ultimo.observacoes}</p>}
    </div>
  )
}

// #2078 (revisão R1): simétrico ao Fechar. Sem `controlarLoja` o controle da loja responde 403 depois
// que o caixa já abriu (a política do caixa deixa a operadora abrir): nada sai e a tela diz quem abre.
export function ModalAbrirLoja({ aoFechar }) {
  const { acoes } = useAcessoModulos()
  if (acoes?.controlarLoja !== true) return <AbrirLojaSemPermissao aoFechar={aoFechar} />
  return <AbrirLojaComCaixa aoFechar={aoFechar} />
}

// #2073 (resto da #2113): a operadora também vê aqui o aviso da abertura a confirmar, sem a ação, como no Caixa do dia.
function AbrirLojaSemPermissao({ aoFechar }) {
  const caixa = useCaixaDoDiaApi({ fechamentos: 1 })
  const situacao = caixa.estado === 'ok' ? situacaoDoCaixaParaAbrirLoja(caixa.dia, caixa.fechamentos[0] ?? null) : null
  const aConfirmar = situacao?.tipo === 'aberto' && situacao.aConfirmar
  return (
    <Modal
      titulo="Abrir a loja"
      descricao="Peça a um gerente ou proprietário para abrir a loja."
      aoFechar={aoFechar}
      rodape={<Botao variante="primario" onClick={aoFechar}>Entendi</Botao>}
    >
      {aConfirmar && (
        <p className={css.alerta}>
          {avisoDaAberturaAConfirmar(situacao.saldoInicial, situacao.ultimo)} Peça à gerência para contar a gaveta e confirmar a abertura.
        </p>
      )}
      <p className={css.apoio}>Abrir a loja também abre o caixa do dia, com a conferência da gaveta.</p>
    </Modal>
  )
}

function AbrirLojaComCaixa({ aoFechar }) {
  const { abrirLojaComCaixa, fecharCaixa } = useAcoes()
  const { agora } = useAtendimento()
  const caixa = useCaixaDoDiaApi({ fechamentos: 1 })
  const [centavos, setCentavos] = useState(null)
  const [motivo, setMotivo] = useState('')
  const [envio, enviar] = useEnvio()

  // #4134: a releitura que falha não desmonta o caixa esquecido nem apaga o que ela digitou.
  const situacao = caixa.estado === 'ok' || caixa.dia?.esquecidoAberto ? situacaoDoCaixaParaAbrirLoja(caixa.dia, caixa.fechamentos[0] ?? null) : null
  const [fechando, enviarFechamento] = useEnvio((erro) => falhaDeEscrita(FALHA_AO_FECHAR[0], erro, FALHA_AO_FECHAR[1]))
  const [semConferir, setSemConferir] = useState(null)
  const fechamento = useFechamentoDoCaixa({ caixa })
  const { janela } = fechamento
  const dataEsquecida = caixa.dia?.esquecidoAberto ? dataDoCaixaAberto(caixa.dia) : null
  // Com o desfecho dito, o formulário sai mesmo que a leitura seguinte caia: fica só o caminho de reler.
  const resolvido = Boolean(janela?.frase) && janela.data === dataEsquecida
  // O esquecido trocou de dia com a janela aberta: o desfecho do anterior segue dito acima do formulário do novo.
  const [anterior, setAnterior] = useState(null)
  if (dataEsquecida && (!janela || (janela.data !== dataEsquecida && janela.frase))) { setAnterior(janela); fechamento.abrir(dataEsquecida) }
  const dito = janela?.frase ? janela : anterior
  const fecharEsquecido = (contado, esperadoVisto = situacao.naGaveta) => {
    setSemConferir(null)
    return fechamento.confirmar({
      contado,
      esperadoVisto,
      enviar: (fn) => enviarFechamento(fn).then((ok) => ok && caixa.recarregar()),
      gravar: (naGaveta, data) => fecharCaixa(agora, contado, naGaveta, 'Fechado ao abrir a loja.', data),
      aoNaoConferir: setSemConferir,
    })
  }
  const formularioRef = useRef(null)
  const sair = () => {
    if (fechamento.ocupado) return
    const voltar = formularioRef.current?.voltar
    if (voltar) voltar(); else aoFechar()
  }
  const saldoCentavos = centavos ?? Math.round((situacao?.saldoSugerido ?? 0) * 100)
  const saldoInicial = saldoCentavos / 100
  const retificacao = retificacaoDoSaldo(saldoInicial, situacao)
  const motivoFalta = retificacao.exigeMotivo && motivo.trim().length < MOTIVO_MINIMO
  // J2 (#1990): valor muito longe da sugestão pede um segundo toque; mudar o valor desfaz o primeiro.
  const confirmacao = useConfirmacaoDaAbertura(saldoInicial, situacao)
  const mudarSaldo = (valor) => { setCentavos(valor); confirmacao.desfazer() }

  // #2113 (B1 da #2084): o caixa abriu sozinho; abrir a loja confirma a abertura com a gaveta contada agora.
  const aConfirmar = situacao?.tipo === 'aberto' && situacao.aConfirmar
  const conferenciaDaConfirmacao = conferenciaDaGaveta(centavos, situacao?.naGaveta, DIFERENCA_GRANDE_NA_ABERTURA)

  const abrir = async () => {
    if (confirmacao.segurar()) return
    if (aConfirmar) {
      const contado = centavos / 100
      const ok = await enviar(() => abrirLojaComCaixa({ saldoInicial: contado, observacoes: observacaoDaConfirmacao(contado, situacao.naGaveta), caixaJaAberto: false }))
      if (!ok) caixa.recarregar()
      return
    }
    const caixaJaAberto = situacao.tipo === 'aberto'
    const observacoes = caixaJaAberto ? undefined : observacaoDaAbertura({ saldoInformado: saldoInicial, situacao, motivo })
    const ok = await enviar(() => abrirLojaComCaixa({ saldoInicial, observacoes, caixaJaAberto }))
    // Caixa aberto e loja recusada: relê para o botão não tentar abrir o caixa de novo.
    if (!ok) caixa.recarregar()
  }

  const podeAbrir = situacao?.tipo === 'aberto' || situacao?.tipo === 'novo'
  const rotuloAbrir = aConfirmar ? 'Confirmar abertura e abrir a loja' : situacao?.tipo === 'aberto' ? 'Abrir a loja' : 'Abrir caixa e loja'

  return (
    <Modal
      titulo="Abrir a loja"
      descricao="Abrir a loja é abrir o caixa. Confira a gaveta antes."
      segurarFechamento={fechamento.ocupado}
      aoFechar={sair}
      rodape={(
        <>
          <Botao variante="texto" disabled={fechamento.ocupado} onClick={aoFechar}>Cancelar</Botao>
          {podeAbrir && (
            <Botao
              variante="primario"
              icone="dollar-sign"
              disabled={envio.enviando || moedaAltaDemais(saldoCentavos) || motivoFalta || (aConfirmar && centavos == null)}
              aria-busy={envio.enviando}
              onClick={abrir}
            >
              {envio.enviando ? 'Abrindo…' : confirmacao.rotulo(rotuloAbrir)}
            </Botao>
          )}
        </>
      )}
    >
      <div className={css.corpo}>
        {(caixa.estado === 'carregando' || (resolvido && caixa.estado === 'ok')) && <EsqueletoDeLista linhas={2} altura="var(--toque)">Conferindo o caixa…</EsqueletoDeLista>}
        {caixa.estado === 'erro' && (!situacao || resolvido) && (
          <div className={css.bloco}>
            <Erro texto={`O caixa não carregou: ${caixa.erro}`} />
            <Botao variante="texto" onClick={caixa.recarregar}>Tentar de novo</Botao>
          </div>
        )}

        {dito && (
          <p className={dito.desfecho === 'meu' ? css.apoio : css.alerta} role={dito.desfecho === 'meu' ? 'status' : 'alert'}>{dito.frase}</p>
        )}

        {situacao?.tipo === 'esquecido' && !resolvido && (
          <FecharEsquecido
            key={dataEsquecida}
            ref={formularioRef}
            situacao={situacao}
            ocupado={fechamento.ocupado}
            erro={semConferir ?? fechando.erro}
            aoConfirmar={fecharEsquecido}
          />
        )}

        {situacao?.tipo === 'fechadoHoje' && (
          <p className={css.alerta}>
            O caixa de hoje já foi fechado
            {situacao.fechamento?.fechadoEm ? ` às ${horaCurta(situacao.fechamento.fechadoEm)}` : ''} e não reabre.
            A loja só abre com o caixa aberto.
            {/* #2078 (B6): o modal ficava sem caminho. Só a dona devolve a loja ao horário. */}
            {' '}Para a loja voltar a seguir o horário da semana, a administração da loja usa Atendimento › Horários e mensagens › Voltar a seguir o horário.
          </p>
        )}

        {aConfirmar && (
          <div className={css.bloco}>
            <p className={css.alerta}>
              {avisoDaAberturaAConfirmar(situacao.saldoInicial, situacao.ultimo)} Conte a gaveta inteira para confirmar a abertura.
            </p>
            <dl className={css.numeros}>
              <div><dt>Na gaveta (dinheiro) agora</dt><dd>{moeda(situacao.naGaveta)}</dd></div>
            </dl>
            <CampoReais
              rotulo={ROTULO_GAVETA_CONTADA_AGORA}
              dica="O troco que veio do fechamento e o dinheiro que já entrou hoje."
              placeholder="Digite o que contou"
              centavos={centavos}
              ler={lerMoeda}
              erro={moedaAltaDemais(centavos) ? 'Valor alto demais' : null}
              aoMudar={setCentavos}
            />
            <DiferencaDaGaveta conferencia={conferenciaDaConfirmacao} className={css.diferenca} />
          </div>
        )}

        {situacao?.tipo === 'aberto' && !aConfirmar && (
          <dl className={css.numeros}>
            <div><dt>Caixa de hoje aberto com</dt><dd>{moeda(situacao.saldoInicial)}</dd></div>
            <div><dt>Na gaveta (dinheiro) agora</dt><dd>{moeda(situacao.naGaveta)}</dd></div>
          </dl>
        )}

        {situacao?.tipo === 'novo' && (
          <>
            <UltimoFechamento ultimo={situacao.ultimo} />
            {/* #2078 (D6/B18): "o que está na gaveta agora" contava duas vezes o dinheiro que já entrou hoje. */}
            <CampoDinheiro
              rotulo="Saldo inicial (o troco da gaveta)"
              dica={`${dicaDoSaldoInicial(caixa.dia)}${situacao.saldoSugerido != null ? ` Já vem com o que o fechamento de ${diaMes(situacao.ultimo.data)} deixou.` : ''}`}
              centavos={saldoCentavos}
              aoMudar={mudarSaldo}
            />
            {confirmacao.aviso && <p className={css.alerta} role="alert">{confirmacao.aviso}</p>}
            {retificacao.exigeMotivo && (
              <>
                <p className={css.alerta}>
                  Diferença de <strong>{moeda(retificacao.diferenca)}</strong> contra o fechamento de {diaMes(situacao.ultimo.data)}.
                </p>
                <CampoArea
                  rotulo="Motivo da retificação"
                  dica="Obrigatório. Fica gravado na abertura do caixa."
                  rows={2}
                  value={motivo}
                  onChange={(e) => setMotivo(e.target.value)}
                />
              </>
            )}
          </>
        )}

        <Erro texto={envio.erro} />
      </div>
    </Modal>
  )
}

// #2078: o texto do caixa segue o caixa de verdade (B9: dizia "continua aberto" com ele fechado ou sem
// abrir). Quem não pode fechar a loja (B10: a operadora escrevia a justificativa e ouvia "sem
// permissão") vê o porquê e quem fecha, sem campo nem botão. A permissão continua a da API.
export function ModalFecharLoja({ aoFechar }) {
  const { fecharLojaComJustificativa } = useAcoes()
  const { acoes } = useAcessoModulos()
  const podeFechar = acoes?.controlarLoja === true
  const caixa = useCaixaDoDiaApi({ fechamentos: 1 })
  const [justificativa, setJustificativa] = useState('')
  const [envio, enviar] = useEnvio()

  return (
    <Modal
      titulo="Fechar a loja no horário"
      descricao={podeFechar
        ? 'A loja está dentro do horário de funcionamento. Fechar agora pede justificativa.'
        : 'A loja está no horário de funcionamento. Peça a um gerente ou proprietário para fechá-la agora.'}
      aoFechar={aoFechar}
      rodape={podeFechar ? (
        <>
          <Botao variante="texto" onClick={aoFechar}>Manter aberta</Botao>
          <Botao
            variante="primario"
            icone="lock"
            disabled={envio.enviando || !justificativaValida(justificativa)}
            aria-busy={envio.enviando}
            onClick={() => enviar(() => fecharLojaComJustificativa(justificativa))}
          >
            {envio.enviando ? 'Fechando…' : 'Fechar a loja'}
          </Botao>
        </>
      ) : <Botao variante="primario" onClick={aoFechar}>Entendi</Botao>}
    >
      <div className={css.corpo}>
        {podeFechar && (
          <CampoArea
            rotulo="Justificativa"
            dica={`Pelo menos ${JUSTIFICATIVA_MINIMA} letras. Fica registrada com seu usuário e a hora, e os donos são avisados.`}
            rows={3}
            value={justificativa}
            onChange={(e) => setJustificativa(e.target.value)}
          />
        )}
        <p className={css.apoio}>{caixaAoFecharLoja(caixa.estado === 'ok' ? caixa.dia : null)}</p>
        <Erro texto={envio.erro} />
      </div>
    </Modal>
  )
}

// Montado no topo da tela: abre o modal do gesto que `alternarLoja` pediu.
export function GestoLoja() {
  const { gestoLoja } = useAtendimento()
  const { fecharGestoLoja } = useAcoes()
  if (gestoLoja === 'abrir') return <ModalAbrirLoja aoFechar={fecharGestoLoja} />
  if (gestoLoja === 'fechar') return <ModalFecharLoja aoFechar={fecharGestoLoja} />
  return null
}
