// Aba Caixa no modo API (#1443): o caixa de verdade do EasyStok (`api/caixa`). O resumo e o saldo
// esperado vêm da API (a mesma conta do card do painel); a tela só mostra, lança e relê. A versão
// de demonstração (`AbaCaixa.jsx`) continua com a massa local.
import { useRef, useState } from 'react'
import { Botao } from '../../../componentes/Botao'
import { Vazio } from '../../../componentes/Vazio'
import { EsqueletoDeLista } from '../../../componentes/Esqueleto'
import { CampoArea, CampoSelecao, CampoTexto } from '../../../componentes/Campo'
import { CampoReais } from '../../../componentes/CampoReais'
import { Chip } from '../../../componentes/Chip'
import { DiferencaDaGaveta } from '../../../componentes/DiferencaDaGaveta'
import { Pilula } from '../../../componentes/Pilula'
import { Icone } from '../../../componentes/Icone'
import { Modal } from '../../../componentes/Modal'
import { useAcoes, useAtendimento } from '../../../aplicacao/contextos'
import { useCaixaDoDiaApi } from '../../../aplicacao/useCaixaDoDiaApi'
import { useConfirmacaoDaAbertura } from '../../../aplicacao/useConfirmacaoDaAbertura'
import { useFluxoDeCaixaApi } from '../../../aplicacao/useFluxoDeCaixaApi'
import { FALHA_AO_FECHAR, relerParaFechar, useFechamentoDoCaixa } from '../../../aplicacao/fechamentoDoCaixa'
import { useAviso } from '../../../componentes/Aviso'
import { useAcessoModulos } from '../../../aplicacao/acessoModulos'
import { useMidia } from '../../../hooks/useMidia'
import { useDevolucoesPendentes } from '../../../aplicacao/useDevolucoesPendentes'
import {
  ROTULO_GAVETA_CONTADA_AGORA, avisoDaAberturaAConfirmar, diaMes, dicaDoSaldoInicial, gavetaDoFechamento, observacaoDaAbertura,
  observacaoDaConfirmacao, retificacaoDoSaldo, situacaoDoCaixaParaAbrirLoja, DIFERENCA_GRANDE_NA_ABERTURA, dataDoCaixaAberto,
} from '../../../dominio/aberturaDaLoja'
import {
  CATEGORIAS_ENTRADA_SUGERIDAS, CATEGORIAS_SAIDA_SUGERIDAS, EXPLICACAO_DAS_CATEGORIAS, METODOS_CAIXA, TIPOS_MOVIMENTO, avisoDeDevolucoesNasTelas, avisoForaDoFechamento, categoriaAoTrocarTipo, conferenciaDaGaveta, gavetaDoDia, lancamentosEmOrdem, linhasDoFluxo,
  diasComMovimento, linhaDoFluxo, nomeDoMetodoCaixa, observacaoDoFechamento, quandoNoCaixa, resumoEmDuasContas, temMovimentoNoDia, tituloDaLinhaExtra, tomDoCaixa, totaisDoFluxo,
} from '../../../dominio/caixa'
import {
  horaCurta, lerMoeda, listaEmPortugues, moeda, moedaAltaDemais, plural,
} from '../../../dominio/formato'
import { CONTINUA_AQUI, falhaDeEscrita, falhaDeLeitura, saidaDaFalha, semConfirmacao } from '../../../dominio/falha'
import {
  comparacaoDoDia, contagemPorTipo, escolherFiltro, filtrarLancamentos, filtroDoDia, filtroSemTipoOrfao, formasDeEntrada, maiorSaida, mediaDoFluxo,
  pagamentosDoDia, ritmoPorHora, rotuloDaForma, semanaTemMovimento,
} from '../../../dominio/painelDoCaixa'
import { ComoEntrou, FaixaDoCaixa, FiltroDosLancamentos, GraficoDaSemana, RitmoDoDia } from './PainelDoCaixa'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { MenuDeAcoes } from '../../../componentes/MenuDeAcoes'
import { descricaoDoMovimento } from '../../../dominio/financeiro'
import { Linha, Linhas } from '../../../componentes/Linhas'
import { Secao } from '../../../componentes/Secao'
import { TopoDaTela } from '../../../componentes/TopoDaTela'
import { Explicacao } from '../../../componentes/Explicacao'
import { PromptEstorno } from './PromptEstorno'
import { ModalFecharCaixa } from './ModalFecharCaixa'
import { valorDoResumo } from './ValorDoResumo'
import css from './abaCaixa.module.css'
import cssPainel from './painelDoCaixa.module.css'

const OPCOES_METODO = METODOS_CAIXA.map((id) => ({ valor: id, rotulo: nomeDoMetodoCaixa(id) }))

const EXPLICACAO_DA_GAVETA = <Explicacao rotulo="O que entra na gaveta">Na gaveta é só dinheiro. Pix e cartão aparecem à parte. Suprimento é pôr troco; sangria é tirar dinheiro para guardar.</Explicacao>

// #4124: o que a tela diz quando a ação de cada origem falha. A chave do lançamento vence em 2 minutos
// (chaveDeEnvio.js): repetir depois pode duplicar, então a tela diz onde conferir em vez de prometer.
const FALHAS_DA_ACAO = {
  abertura: ['O caixa não foi aberto.', { fica: CONTINUA_AQUI }],
  confirmacao: ['A abertura não foi confirmada.', { fica: CONTINUA_AQUI }],
  lancamento: ['O lançamento não foi salvo.', { fica: CONTINUA_AQUI, onde: 'em Lançamentos' }],
  estorno: ['O lançamento não foi estornado.', { comChave: true }],
  // Sem chave na rota: quem evita fechar duas vezes é a releitura antes de cada tentativa (#2078, `confirmarFechamento`).
  fechamento: FALHA_AO_FECHAR,
}

// Uma ação por vez, com o erro da API ao lado do botão; depois de gravar, relê o dia.
// #1627: `origem` diz quem pediu a ação ('abertura', 'estorno'). Sem ela, estornar um lançamento no
// dia sem abertura fazia o botão dizer "Abrindo o caixa…" e punha o erro no bloco de abrir.
function useAcaoComRecarga(recarregar) {
  const [situacao, setSituacao] = useState({ enviando: false, falha: null, origem: null })
  const emCurso = useRef(false)
  const executar = async (fn, origem) => {
    if (emCurso.current) return false
    emCurso.current = true
    setSituacao({ enviando: true, falha: null, origem })
    try {
      await fn()
      await recarregar()
      setSituacao({ enviando: false, falha: null, origem: null })
      return true
    } catch (erro) {
      setSituacao({ enviando: false, falha: erro, origem })
      // Mandou conferir: a tela de trás precisa mostrar o dia de agora.
      if (semConfirmacao(erro) && !FALHAS_DA_ACAO[origem]?.[1].comChave) recarregar()
      return false
    } finally {
      emCurso.current = false
    }
  }
  return [situacao, executar, () => setSituacao((atual) => ({ ...atual, falha: null }))]
}

// J2 (#1990): dinheiro do caixa se digita em reais ("100" é R$ 100,00); campo vazio vale zero.
function CampoDinheiro({ rotulo, dica, centavos, aoMudar, disabled = false, ...resto }) {
  return (
    <CampoReais
      {...resto}
      disabled={disabled}
      rotulo={rotulo}
      dica={dica}
      centavos={centavos}
      ler={lerMoeda}
      erro={moedaAltaDemais(centavos) ? 'Valor alto demais' : null}
      aoMudar={(valor) => aoMudar(valor ?? 0)}
    />
  )
}

function AbrirCaixa({ dia, ultimo, executar, enviando, abrindo }) {
  const { agora } = useAtendimento()
  const { abrirCaixa } = useAcoes()
  const situacao = situacaoDoCaixaParaAbrirLoja(dia, ultimo)
  const [centavos, setCentavos] = useState(Math.round((situacao.saldoSugerido ?? 0) * 100))
  const [motivo, setMotivo] = useState('')
  const saldoInicial = centavos / 100
  const retificacao = retificacaoDoSaldo(saldoInicial, situacao)
  // J2 (#1990): valor muito longe da sugestão pede um segundo toque; mudar o valor desfaz o primeiro.
  const confirmacao = useConfirmacaoDaAbertura(saldoInicial, situacao)
  const abrir = () => {
    if (confirmacao.segurar()) return
    executar(() => abrirCaixa(agora, saldoInicial, observacaoDaAbertura({ saldoInformado: saldoInicial, situacao, motivo })), 'abertura')
  }

  return (
    <div className={`${css.painel} ${css.abertura}`}>
      <p className={css.corpoBloco}>
        O caixa de hoje ainda não foi aberto.
        {gavetaDoFechamento(ultimo) != null ? ` O fechamento de ${diaMes(ultimo.data)} deixou ${moeda(gavetaDoFechamento(ultimo))} na gaveta.` : ''}
      </p>
      <CampoDinheiro
        rotulo="Saldo inicial"
        dica={dicaDoSaldoInicial(dia)}
        centavos={centavos}
        disabled={enviando}
        aoMudar={(valor) => { setCentavos(valor); confirmacao.desfazer() }}
      />
      {confirmacao.aviso && <p className={css.avisoAtencao} role="alert">{confirmacao.aviso}</p>}
      {retificacao.exigeMotivo && (
        <CampoArea
          rotulo={`Motivo da diferença de ${moeda(retificacao.diferenca)}`}
          dica="Obrigatório quando o saldo não bate com o último fechamento."
          rows={2}
          disabled={enviando}
          value={motivo}
          onChange={(e) => setMotivo(e.target.value)}
        />
      )}
      <Botao
        variante="primario"
        icone="dollar-sign"
        disabled={enviando || moedaAltaDemais(centavos) || (retificacao.exigeMotivo && motivo.trim().length < 3)}
        onClick={abrir}
      >
        {abrindo ? 'Abrindo o caixa…' : confirmacao.rotulo('Abrir o caixa')}
      </Botao>
    </div>
  )
}

// #2113 (B1 da #2084): o caixa abriu sozinho no primeiro pagamento em dinheiro, com a gaveta do último
// fechamento. A gerente ou a dona conta a gaveta inteira e confirma; a operadora vê o aviso sem a ação
// (a API responde 403). O contado vai como `saldoInicial`; a API desconta o dinheiro do dia.
function ConfirmarAbertura({ dia, gaveta, ultimo, podeGerenciar, executar, enviando, confirmando, erro }) {
  const { agora } = useAtendimento()
  const { abrirCaixa } = useAcoes()
  const [centavos, setCentavos] = useState(null)
  const conferencia = conferenciaDaGaveta(centavos, gaveta.naGaveta, DIFERENCA_GRANDE_NA_ABERTURA)
  const confirmar = () => {
    const contado = centavos / 100
    executar(() => abrirCaixa(agora, contado, observacaoDaConfirmacao(contado, gaveta.naGaveta)), 'confirmacao')
  }
  return (
    <div className={`${css.painel} ${css.abertura}`}>
      <p className={css.avisoAtencao}>
        {avisoDaAberturaAConfirmar(dia.saldoInicial, ultimo)}
        {podeGerenciar ? ' Conte a gaveta inteira e confirme a abertura.' : ' Peça à gerência para contar a gaveta e confirmar a abertura.'}
      </p>
      {podeGerenciar && (
        <>
          <CampoReais
            disabled={enviando}
            rotulo={ROTULO_GAVETA_CONTADA_AGORA}
            dica="O troco que veio do fechamento e o dinheiro que já entrou hoje."
            placeholder="Digite o que contou"
            centavos={centavos}
            ler={lerMoeda}
            erro={moedaAltaDemais(centavos) ? 'Valor alto demais' : null}
            aoMudar={setCentavos}
          />
          <DiferencaDaGaveta conferencia={conferencia} className={css.corpoDiferenca} />
          <Botao variante="primario" icone="check" disabled={enviando || centavos == null || moedaAltaDemais(centavos)} onClick={confirmar}>
            {confirmando ? 'Confirmando…' : 'Confirmar abertura'}
          </Botao>
        </>
      )}
      {erro}
    </div>
  )
}

// #2078 (B11/E4): o modal mora aqui, junto do que ela digitou. O foco abre no valor e, com algo
// digitado, Esc e clique fora não fecham; o X fecha.
function ModalLancamento({ executar, enviando, erro, aoFechar }) {
  const { agora } = useAtendimento()
  const { lancarMovimentoCaixa } = useAcoes()
  const [tipo, setTipo] = useState(TIPOS_MOVIMENTO.SAIDA)
  const [categoria, setCategoria] = useState('')
  const [centavos, setCentavos] = useState(0)
  const [metodo, setMetodo] = useState('dinheiro')
  const [descricao, setDescricao] = useState('')
  const saida = tipo === TIPOS_MOVIMENTO.SAIDA
  // #1584: a categoria sugerida do tipo anterior não acompanha a troca.
  const trocarTipo = (novo) => { setTipo(novo); setCategoria((atual) => categoriaAoTrocarTipo(atual, novo)) }
  // Saída pela web exige descrição (FIN-003): é o rastro da auditoria.
  const faltam = [!categoria.trim() && 'categoria', centavos <= 0 && 'valor', saida && !descricao.trim() && 'descrição'].filter(Boolean)
  const incompleto = faltam.length > 0 || moedaAltaDemais(centavos)
  const digitado = Boolean(categoria.trim() || centavos > 0 || descricao.trim())

  return (
    <Modal titulo="Lançar entrada ou saída" aoFechar={enviando ? undefined : aoFechar} focarCampo segurarFechamento={enviando} confirmarDescarte={digitado}>
      <form
        className={css.formLancamento}
        onSubmit={async (e) => {
          e.preventDefault()
          if (enviando || incompleto) return
          const ok = await executar(() => lancarMovimentoCaixa(agora, {
            tipoMovimento: tipo, categoria, valor: centavos / 100, meio: metodo, descricao,
          }), 'lancamento')
          if (ok) { setCategoria(''); setCentavos(0); setDescricao(''); aoFechar() }
        }}
      >
        {erro}
        <div className={css.tiposLancamento} role="radiogroup" aria-label="Tipo de lançamento">
          <Chip papel="escolha" disabled={enviando} ativo={!saida} onClick={() => trocarTipo(TIPOS_MOVIMENTO.ENTRADA)}>Entrada</Chip>
          <Chip papel="escolha" disabled={enviando} ativo={saida} onClick={() => trocarTipo(TIPOS_MOVIMENTO.SAIDA)}>Saída</Chip>
        </div>
        {/* #1474: suprimento (reforço de troco) entra na gaveta; sangria e despesa saem. */}
        <div className={css.categoriasSugeridas}>
          {(saida ? CATEGORIAS_SAIDA_SUGERIDAS : CATEGORIAS_ENTRADA_SUGERIDAS).map((sugestao) => (
            <Chip key={sugestao} papel="filtro" disabled={enviando} ativo={categoria === sugestao} onClick={() => setCategoria(sugestao)}>{sugestao}</Chip>
          ))}
        </div>
        <p className={css.corpoBloco}>{EXPLICACAO_DAS_CATEGORIAS[tipo]}</p>
        <div className={css.formGrade}>
          <CampoTexto disabled={enviando} rotulo="Categoria" value={categoria} onChange={(e) => setCategoria(e.target.value)} />
          <CampoSelecao disabled={enviando} rotulo="Forma de pagamento" opcoes={OPCOES_METODO} value={metodo} onChange={(e) => setMetodo(e.target.value)} />
        </div>
        <CampoDinheiro disabled={enviando} rotulo="Valor" centavos={centavos} aoMudar={setCentavos} data-foco-inicial="" />
        <CampoTexto
          rotulo={saida ? 'Descrição (obrigatória na saída)' : 'Descrição (opcional)'}
          value={descricao}
          disabled={enviando}
          onChange={(e) => setDescricao(e.target.value)}
        />
        <Botao tipo="submit" variante="primario" icone={saida ? 'menos' : 'mais'} largo disabled={enviando || incompleto} motivo={faltam.length > 0 ? `Falta: ${listaEmPortugues(faltam)}.` : undefined}>
          {enviando ? 'Registrando…' : `Lançar ${saida ? 'saída' : 'entrada'}`}
        </Botao>
      </form>
    </Modal>
  )
}

const LANCAMENTOS_DE_INICIO = 15
// Mesma forma do Extrato: o nome na frente; categoria e parcela (só quando há mais de uma) no apoio.
const CATEGORIA_DO_TIPO = { entrada: 'Entrada', saida: 'Saída' }
function nomeDoMovimento(m) {
  const categoria = CATEGORIA_DO_TIPO[m.categoria] ?? m.categoria
  const lancado = m.tipo === TIPOS_MOVIMENTO.ENTRADA || m.tipo === TIPOS_MOVIMENTO.SAIDA
  const { nome, parcela } = lancado ? descricaoDoMovimento(m.descricao) : { nome: null, parcela: null }
  const semNome = !nome || categoria === CATEGORIA_DO_TIPO[m.categoria]
  return {
    titulo: nome || categoria,
    apoio: [!semNome && categoria, parcela, !lancado && m.descricao].filter(Boolean),
  }
}

// #3574: a lista filtra por tipo (abas com contagem) e pelo que se escolheu no gráfico (hora, forma).
function Lancamentos({ dia, executar, podeGerenciar, enviando, erro, limparErro, filtro, aoFiltrar }) {
  const { agora } = useAtendimento()
  const { estornarMovimentoCaixa } = useAcoes()
  const [estornando, setEstornando] = useState(null)
  // #1474: movimentos e pagamentos numa lista só, na ordem da hora.
  const [todosVisiveis, setTodosVisiveis] = useState(false)
  const todos = lancamentosEmOrdem(dia)
  // O tipo sem lançamento já chega fora do filtro (#3586, AbaCaixaApi).
  const contagem = contagemPorTipo(todos)
  const filtrados = filtrarLancamentos(todos, filtro)
  // #3574: num dia de 40 lançamentos a lista empurrava os 7 dias para longe; os 15 mais recentes primeiro.
  const lancamentos = todosVisiveis ? filtrados : filtrados.slice(0, LANCAMENTOS_DE_INICIO)
  const podeEstornar = (m) => podeGerenciar && !dia.fechado && !m.estornadoEm && !m.devolucaoPedido && !m.pagamentoDeConta && (m.tipo === TIPOS_MOVIMENTO.ENTRADA || m.tipo === TIPOS_MOVIMENTO.SAIDA)

  if (todos.length === 0) return <div className={css.vazioSemRecuo}><Vazio variante="linha" titulo="Nenhum lançamento neste caixa." /></div>
  return (
    <>
      <h3 className={css.tituloSecao} id="lancamentos-do-caixa">Lançamentos</h3>
      <FiltroDosLancamentos contagem={contagem} filtro={filtro} rotuloDoMeio={rotuloDaForma} aoMudar={aoFiltrar} mostrando={filtrados.length} />
      {filtrados.length === 0 && (
        <div className={css.vazioSemRecuo}>
          <Vazio variante="linha" titulo="Nenhum lançamento com este filtro." acao={<Botao variante="texto" onClick={() => aoFiltrar({})}>Mostrar todos</Botao>} />
        </div>
      )}
      <ul className={css.lista}>
        {lancamentos.map((m, indice) => (m.origemLinha === 'extra'
          ? (
            <li key={`${m.origem}-${m.tipo}-${m.em}-${m.valor}-${indice}`} className={css.linha}>
              <span className={css.linhaInfo}>
                <strong>{tituloDaLinhaExtra(m)}</strong>
                <span className={css.dicaItem}>{quandoNoCaixa(m.em, dia.data)}{m.meio && ` · ${nomeDoMetodoCaixa(m.meio)}`}{m.clienteNome && ` · ${m.clienteNome}`}{m.tipo !== 'estorno' && m.descricao && ` · ${m.descricao}`}{m.autorNome && ` · ${m.autorNome}`}</span>
              </span>
              <span className={m.valor < 0 ? `${css.linhaValor} ${css.valorSaida}` : css.linhaValor}>{m.valor < 0 ? '−' : '+'} {moeda(Math.abs(m.valor))}</span>
              <span className={css.colunaMenu} />
            </li>
          )
          : estornando === m.id && podeEstornar(m)
          ? (
            <li key={m.id}>
              <PromptEstorno
                rotulo={`${nomeDoMovimento(m).titulo}, ${moeda(m.valor)}, das ${horaCurta(m.em)}`}
                enviando={enviando}
                erro={erro}
                aoCancelar={() => { limparErro(); setEstornando(null) }}
                aoConfirmar={async (motivo) => {
                  if (await executar(() => estornarMovimentoCaixa(agora, m.id, motivo), 'estorno')) setEstornando(null)
                }}
              />
            </li>
          )
          : (
            <li key={m.id} className={`${css.linha} ${m.estornadoEm ? css.linhaEstornada : ''}`}>
              <span className={css.linhaInfo}>
                <strong>{nomeDoMovimento(m).titulo}</strong>
                <span className={css.dicaItem}>
                  {quandoNoCaixa(m.em, dia.data)}
                  {m.meio && ` · ${nomeDoMetodoCaixa(m.meio)}`}
                  {nomeDoMovimento(m).apoio.map((parte) => ` · ${parte}`)}
                  {m.autorNome && ` · ${m.autorNome}`}
                </span>
                {m.estornadoEm && <span className={css.dicaItem}>Estornado{m.estornadoPorNome ? ` por ${m.estornadoPorNome}` : ''} · {m.motivoEstorno}</span>}
              </span>
              <span className={css.linhaValor}>
                <span className={m.tipo === TIPOS_MOVIMENTO.SAIDA ? css.valorSaida : undefined}>{m.tipo === TIPOS_MOVIMENTO.SAIDA ? '−' : '+'} {moeda(m.valor)}</span>
              </span>
              <span className={css.colunaMenu}>
                {podeEstornar(m) && (
                  <MenuDeAcoes
                    rotulo={`Mais opções de ${nomeDoMovimento(m).titulo}`}
                    itens={[{ chave: 'estornar', rotulo: 'Estornar', icone: 'undo-2', tom: 'perigo', desabilitado: enviando, aoEscolher: () => { limparErro(); setEstornando(m.id) } }]}
                  />
                )}
              </span>
            </li>
          )))}
      </ul>
      {filtrados.length > lancamentos.length && (
        <Botao variante="texto" icone="chevron-down" className={css.verTodos} onClick={() => setTodosVisiveis(true)}>
          Mostrar todos os {filtrados.length} lançamentos
        </Botao>
      )}
    </>
  )
}

// #2535 (Q05): a nota de quem fechou fica como está; o aviso de lançamentos fora do fechamento vira frase do produto
// com o período e o caminho para conferir. O Extrato mostra 90 dias de movimento.
function ObservacaoDoFechamento({ texto, className }) {
  const { nota, foraDoFechamento } = observacaoDoFechamento(texto)
  return (
    <>
      {nota && <span className={className}>{nota}</span>}
      {foraDoFechamento && (
        <span className={className}>
          {avisoForaDoFechamento(foraDoFechamento)}{' '}<a href="#/m/financeiro/extrato">Conferir no Extrato</a>
        </span>
      )}
    </>
  )
}

function UltimosFechamentos({ fechamentos }) {
  if (fechamentos.length === 0) return <p className={css.corpoBloco}>Nenhum fechamento anterior registrado.</p>
  return (
    <>
      <Secao titulo="Últimos fechamentos" nivel="h3">
        <Linhas>
          {fechamentos.map((f) => (
            <Linha
              key={f.id}
              nivel="h4"
              titulo={diaMes(f.data)}
              apoio={<>
                {/* #2512 (Q06, Q04): fechamento antigo pode não ter quem fechou; e quem fecha o caixa esquecido fecha outro dia. */}
                <span className={css.dicaItem}>{f.fechadoPorNome ?? 'Sem registro de quem fechou'} · {quandoNoCaixa(f.fechadoEm, f.data)}</span>
                {/* #2512 (N4): a observação junta nota e aviso com quebra de linha. */}
                {f.observacoes && <ObservacaoDoFechamento texto={f.observacoes} className={`${css.dicaItem} ${css.observacao}`} />}
              </>}
              /* #1920: o valor da linha é o dinheiro que ficou na gaveta, o mesmo que a abertura sugere;
                 `saldoFinal` soma Pix e cartão e desmentia o "Contado na gaveta" da observação. */
              acoes={<span className={css.linhaValor} title={`${ROTULO_TOTAL_DO_CAIXA}: ${moeda(f.saldoFinal)}`}>{moeda(gavetaDoFechamento(f))}</span>}
            />
          ))}
        </Linhas>
      </Secao>
    </>
  )
}

// #2078 (D7/B17): um nome só para o total da API (troco, dinheiro, Pix e cartão). Eram quatro ("Total do
// caixa" no Hall, "Total esperado do dia", "Total do dia", "Total do dia até agora"), e o "do dia" se
// confundia com o resultado do dia da tabela dos 7 dias.
const ROTULO_TOTAL_DO_CAIXA = 'Total do caixa (com Pix e cartão)'

// #1474: a gaveta primeiro, porque é o número que ela confere na mão. #1624: a linha de vendas
// entra quando há venda; sem ela as linhas não somavam o total.
// #1627: sem abertura ninguém disse quanto havia na gaveta, então a tela não afirma "na gaveta" nem
// "saldo inicial": mostra o que entrou e saiu, por onde. O que veio sem forma de pagamento (venda
// do pedido entregue pelo PWA, #1630) tem linha própria em vez de engordar "Pix e cartão".
// #2512 (Q08, N3): duas contas, cada uma com a sua grade, que fecham no mesmo total. A grade se ajusta ao
// número de linhas sozinha; antes o layout trocava quando a conta não dava seis.
function ContaDoResumo({ titulo, linhas, duasColunas = false }) {
  return (
    <section className={css.contaDoResumo} aria-label={titulo}>
      {/* #3389: h3 (o h4 pulava o nível). */}
      <h3 className={css.tituloConta}>{titulo}</h3>
      <dl className={duasColunas ? `${css.resumoLista} ${css.duasColunas}` : css.resumoLista}>
        {linhas.map((l) => (
          <div key={l.rotulo} className={l.forte ? css.resumoForte : undefined}><dt title={l.rotulo}>{l.rotulo}</dt><dd>{valorDoResumo(l.valor)}</dd></div>
        ))}
      </dl>
    </section>
  )
}

export function ResumoDoDia({ dia, gaveta, semAbertura = false }) {
  const { lugar, origem, pagoNoIfood } = resumoEmDuasContas(dia, gaveta, semAbertura)
  return (
    <div className={css.resumoDoDia}>
      <div className={css.contasDoResumo}>
        <ContaDoResumo titulo="Onde está" linhas={lugar} />
        <ContaDoResumo titulo="De onde veio" linhas={origem} duasColunas />
      </div>
      <dl className={css.resumoLista}>
        <div className={css.resumoTotal}><dt>{ROTULO_TOTAL_DO_CAIXA}</dt><dd>{valorDoResumo(dia.saldoEsperado)}</dd></div>
        {pagoNoIfood.map((l) => <div key={l.rotulo} className={css.resumoPagoNoIfood}><dt>{l.rotulo}</dt><dd>{valorDoResumo(l.valor)}</dd></div>)}
      </dl>
      <p className={css.notaGaveta}>
        {semAbertura
          ? 'Sem abrir o caixa, o sistema não sabe quanto havia na gaveta: aqui está só o que entrou e saiu hoje.'
          : 'Pix e cartão não compõem o dinheiro da gaveta.'}
        {pagoNoIfood.length > 0 && ' O que foi pago no iFood não está no total do caixa: o iFood repassa depois, já descontadas as taxas.'}
        {/* #2078 (B20): com o caixa fechado não há mais o que conferir antes de fechar. */}
        {gaveta.semForma !== 0 && (dia.fechado
          ? ' O que veio sem forma de pagamento pode ter sido dinheiro.'
          : ' O que veio sem forma de pagamento pode ser dinheiro: confira antes de fechar o caixa.')}
      </p>
    </div>
  )
}

const SITUACAO_DO_DIA = {
  fechado: { tom: 'neutro', rotulo: 'Fechado' },
  aberto: { tom: 'ok', rotulo: 'Aberto' },
  'sem-abertura': { tom: 'aviso', rotulo: 'Sem abertura' },
  'sem-movimento': { tom: 'neutro', rotulo: 'Sem movimento' },
}
const diaDaSemana = (data) => new Date(`${data}T12:00:00Z`).toLocaleDateString('pt-BR', { weekday: 'short', timeZone: 'UTC' })

// #1624: o fluxo de caixa que faltava no Financeiro. Hoje vem do caixa do dia (relido a cada
// lançamento); os seis dias anteriores, da mesma conta, lida dia a dia.
// #1627: cada célula leva o rótulo da coluna, para a tabela virar cartões em tela estreita.
// #3393: o zero dos 7 dias fica esmaecido; a saída pinta vermelho como antes.
const valorDoFluxo = (valor, saida = false) => (saida && valor < 0 ? css.valorSaida : valor === 0 ? css.zero : undefined)
// #3574: os dias anteriores são lidos pela tela (o painel de cima também compara com eles) e chegam por `anteriores`.
function FluxoDaSemana({ hoje, anteriores }) {
  const linhas = linhasDoFluxo(hoje, anteriores.dias)
  const total = totaisDoFluxo(linhas)
  const desde = linhas[0].desde
  return (
    <section className={css.grupoRegistros} aria-label="Fluxo de caixa dos últimos 7 dias">
      <h3 className={css.tituloSecao}>Últimos 7 dias</h3>
      {anteriores.estado === 'carregando' && <output className={css.corpoBloco}>Carregando os dias anteriores…</output>}
      {anteriores.estado === 'erro' && (
        <p className={css.avisoFechado} role="alert">
          {falhaDeLeitura('Os dias anteriores não carregaram.', anteriores.erro)}
          {' '}<Botao variante="texto" icone="refresh-cw" onClick={anteriores.recarregar}>Tentar de novo</Botao>
        </p>
      )}
      {desde && (
        <p className={css.corpoBloco}>
          O caixa está aberto desde {diaMes(desde)}: a primeira linha soma tudo desde a abertura. O que entrou em {diaMes(desde)} antes de abrir o caixa não aparece nesta tabela.
        </p>
      )}
      {anteriores.estado === 'ok' && semanaTemMovimento(linhas) && <GraficoDaSemana linhas={linhas} media={mediaDoFluxo(linhas.slice(1))} />}
      <div className={css.rolagemFluxo}>
        <table className={css.fluxo}>
          <caption>Entrou e saiu não contam suprimento e sangria, que só trocam o dinheiro de lugar.</caption>
          <thead>
            <tr><th scope="col">Dia</th><th scope="col">Entrou</th><th scope="col">Saiu</th><th scope="col">Resultado do dia</th><th scope="col">Caixa</th></tr>
          </thead>
          <tbody>
            {linhas.map((l, indice) => (
              <tr key={l.data}>
                <th scope="row">{l.desde ? `Desde ${diaMes(l.desde)}` : indice === 0 ? `Hoje, ${diaMes(l.data)}` : `${diaDaSemana(l.data)}, ${diaMes(l.data)}`}</th>
                <td data-rotulo="Entrou" className={valorDoFluxo(l.entrou)}>{moeda(l.entrou)}</td>
                <td data-rotulo="Saiu" className={valorDoFluxo(l.saiu)}>{moeda(l.saiu)}</td>
                <td data-rotulo="Resultado do dia" className={valorDoFluxo(l.saldo, true)}>{moeda(l.saldo)}</td>
                <td data-rotulo="Caixa">
                  <Pilula tom={l.desde ? tomDoCaixa({ esquecido: true }) : SITUACAO_DO_DIA[l.situacao].tom} fina>{SITUACAO_DO_DIA[l.situacao].rotulo}</Pilula>
                  {/* O dia fechado vem com os números do fechamento; o que entrou depois vem à parte (#1630). */}
                  {l.depoisDoFechamento !== 0 && (
                    <span className={css.dicaItem}>{moeda(Math.abs(l.depoisDoFechamento))} {l.depoisDoFechamento > 0 ? 'depois de fechar' : 'a menos depois de fechar'}</span>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
          {anteriores.estado === 'ok' && (
            <tfoot>
              <tr>
                <th scope="row">{desde ? 'Total' : '7 dias'}</th>
                <td data-rotulo="Entrou">{moeda(total.entrou)}</td>
                <td data-rotulo="Saiu">{moeda(total.saiu)}</td>
                <td data-rotulo="Resultado" className={total.saldo < 0 ? css.valorSaida : undefined}>{moeda(total.saldo)}</td>
                <td data-rotulo="Caixa">{plural(diasComMovimento(linhas), 'dia com movimento', 'dias com movimento')}</td>
              </tr>
            </tfoot>
          )}
        </table>
      </div>
    </section>
  )
}

export function AbaCaixaApi() {
  const { acoes } = useAcessoModulos()
  const podeGerenciar = acoes.gerenciarCaixa === true
  const celular = useMidia('(max-width: 640px)')
  const { agora } = useAtendimento()
  const { fecharCaixa } = useAcoes()
  const caixa = useCaixaDoDiaApi({ fechamentos: 7 })
  // #3574: os 6 dias anteriores servem à tabela e ao painel (média, ritmo). Lidos aqui, antes dos retornos de carga.
  const anteriores = useFluxoDeCaixaApi(caixa.dia?.data ?? null, 6, `${caixa.dia?.esquecidoAberto}|${caixa.dia?.abertoDesde ?? ''}`)
  // O filtro vale para o dia em que foi escolhido (#3586): na virada do dia a lista volta inteira.
  const dataDoDia = caixa.dia?.data ?? null
  const [escolha, setEscolha] = useState({ data: null, filtro: {} })
  const guardado = filtroDoDia(escolha, dataDoDia)
  const filtro = caixa.dia ? filtroSemTipoOrfao(guardado, contagemPorTipo(lancamentosEmOrdem(caixa.dia))) : guardado
  // Tipo que ficou sem lançamento sai também do estado (ajuste durante a renderização, o padrão do React para isso).
  if (filtro !== guardado) setEscolha(escolherFiltro(escolha, dataDoDia, filtro))
  const setFiltro = (mudar) => setEscolha((e) => escolherFiltro(e, dataDoDia, mudar))
  // #2275: o aviso soma o mesmo período dos totais: o dia, ou desde a abertura no caixa esquecido aberto.
  const inicioDevolucoes = caixa.dia?.esquecidoAberto && caixa.dia?.abertoDesde ? caixa.dia.abertoDesde : caixa.dia?.data
  // #2267: o pagamento do pedido cancelado está nos totais; o aviso diz que ele não é da loja.
  // #2512 (Q03): o aviso diz o recorte que conta; o Extrato soma 90 dias e dava outro número sem explicar.
  const avisoDevolucoes = avisoDeDevolucoesNasTelas(
    useDevolucoesPendentes(Boolean(caixa.dia?.data), inicioDevolucoes, caixa.dia?.data),
    { desde: caixa.dia?.esquecidoAberto ? caixa.dia?.abertoDesde ?? null : null },
  )
  // #2275: alerta com ícone e título curto; o corpo é o aviso de sempre.
  const devolucoesPendentes = avisoDevolucoes && (
    <p className={`${css.alerta} ${css.alertaAtencao}`} role="status">
      <Icone nome="alerta" tamanho={20} className={css.alertaIcone} />
      <span className={css.alertaCorpo}>
        <strong className={css.alertaTitulo}>Devolução a fazer.</strong> {avisoDevolucoes}
        {' '}<a href="#/m/financeiro/extrato">Ver no Extrato</a>
      </span>
    </p>
  )
  const [acao, executar, limparErro] = useAcaoComRecarga(caixa.recarregar)
  const { mostrar: avisar } = useAviso()
  const fechamento = useFechamentoDoCaixa({ caixa, aoFechado: (texto) => avisar({ texto, tom: 'sucesso' }), aoResolver: () => { limparErro(); setAvisoDoFechamento(null) } })
  const fecharAberto = Boolean(fechamento.janela) && fechamento.janela.desfecho !== 'meu'
  const [lancamentoAberto, setLancamentoAberto] = useState(false)
  // #2005 (console-02): o fechamento só abre, e só confirma, com o dia relido.
  const [conferindo, setConferindo] = useState(false)
  const [avisoDoFechamento, setAvisoDoFechamento] = useState(null)

  if (caixa.estado === 'carregando') return (
    <div className={`${css.painel} ${css.caixaApi}`}>
      {/* Os botões do topo ficam no lugar, parados, enquanto o dia não chega. */}
      <TopoDaTela>
        {(!celular || podeGerenciar) && EXPLICACAO_DA_GAVETA}
        <BotaoIcone rotulo="Atualizar" icone="refresh-cw" disabled />
        {podeGerenciar && <Botao variante="texto" icone="lock" disabled>Fechar o caixa</Botao>}
        <Botao variante="primario" icone="mais" disabled>Lançamento</Botao>
      </TopoDaTela>
      <div className={css.formaDosNumeros} aria-hidden="true"><i /><i /><i /><i /></div>
      <EsqueletoDeLista linhas={5} altura="var(--toque)">Carregando o caixa…</EsqueletoDeLista>
    </div>
  )
  if (caixa.estado === 'erro' && !caixa.dia) {
    const falha = caixa.falha ?? caixa.erro
    const saida = saidaDaFalha(falha)
    return (
      <Vazio icone="alerta" role="alert" titulo="O caixa não carregou."
        acao={saida && <Botao icone="refresh-cw" onClick={caixa.recarregar}>{saida === 'atualizar' ? 'Atualizar a lista' : 'Tentar de novo'}</Botao>}>
        {falhaDeLeitura('', falha)}
      </Vazio>
    )
  }

  const { dia, fechamentos } = caixa
  const frase = acao.falha && falhaDeEscrita(FALHAS_DA_ACAO[acao.origem][0], acao.falha, FALHAS_DA_ACAO[acao.origem][1])
  const aviso = frase && <p className={css.avisoFechado} role="alert">{frase}</p>
  // O erro aparece junto de quem pediu: o do estorno, no quadro dele; o do fechamento, no modal; os outros, no bloco de cima.
  const erroDoEstorno = acao.origem === 'estorno' && aviso
  const erro = acao.origem !== 'estorno' && !(acao.origem === 'fechamento' && fecharAberto) && aviso
  const erroDaConsulta = caixa.estado === 'erro' && <p className={css.avisoFechado} role="alert">
    {falhaDeLeitura('O caixa não foi atualizado. Os valores abaixo podem estar desatualizados.', caixa.falha ?? caixa.erro)}
    {' '}<Botao variante="texto" icone="refresh-cw" disabled={acao.enviando} onClick={caixa.recarregar}>Recarregar caixa</Botao>
  </p>
  const avisoDePermissao = !podeGerenciar && <p className={css.corpoBloco}>Somente a gerência pode fechar o caixa e estornar lançamentos.</p>

  // #1474: a dona confere a gaveta; Pix e cartão não estão nela.
  const gaveta = gavetaDoDia(dia)
  // #1624: sem abertura o dia já pode ter dinheiro (Pix de pedido, venda, lançamento do PWA, que não
  // abre caixa). A tela mostrava só o campo do saldo inicial; agora o movimento aparece junto.
  const semAbertura = !dia.aberto && !dia.fechado
  const comMovimento = temMovimentoNoDia(dia)
  const diasAnteriores = anteriores.estado === 'ok' ? anteriores.dias : []
  const faixa = (
      <FaixaDoCaixa
        linha={linhaDoFluxo(dia)}
        comparacao={anteriores.estado === 'ok' ? comparacaoDoDia(dia, diasAnteriores, agora) : { texto: 'Comparando com os dias anteriores…', tom: 'neutro', variacao: null }}
        pagamentos={pagamentosDoDia(dia)}
        saida={maiorSaida(dia)}
        depoisDoFechamento={dia.fechado ? dia.posFechamento : 0}
      />
  )
  const analise = (
      <div className={cssPainel.analise}>
        <RitmoDoDia ritmo={ritmoPorHora(dia, diasAnteriores, agora)} horaEscolhida={filtro.hora ?? null} aoEscolherHora={(hora) => setFiltro((f) => ({ ...f, hora }))} />
        <ComoEntrou formas={formasDeEntrada(dia)} meioEscolhido={filtro.meio ?? null} aoEscolherMeio={(meio) => setFiltro((f) => ({ ...f, meio }))} />
      </div>
  )
  const titulo = dia.esquecidoAberto ? `Aberto desde ${diaMes(dia.abertoDesde)}` : 'Hoje'
  const podeLancar = dia.aberto && !dia.fechado && !dia.esquecidoAberto
  // Com a abertura por confirmar, o botão cheio é o do cartão de confirmação.
  const aConfirmar = podeGerenciar && dia.aberturaAConfirmar && !dia.fechado && !dia.esquecidoAberto
  const fecharLancamento = () => { limparErro(); setLancamentoAberto(false) }
  const abrirFechamento = async () => {
    limparErro()
    setAvisoDoFechamento(null)
    setConferindo(true)
    // O caixa do botão clicado: se a releitura traz outro, a janela diz o desfecho dele.
    const clicado = dataDoCaixaAberto(dia)
    try {
      const lido = await relerParaFechar(caixa.recarregar)
      if (lido.erro) setAvisoDoFechamento(lido.erro)
      else fechamento.abrir(clicado)
    } finally { setConferindo(false) }
  }
  // #2078 (B12): cada tentativa começa sem o erro da anterior (o erro velho da API vencia o aviso
  // novo da releitura).
  const confirmarFechamento = (contado, esperadoVisto = gaveta.naGaveta) => {
    limparErro()
    setAvisoDoFechamento(null)
    return fechamento.confirmar({
      contado,
      esperadoVisto,
      enviar: (fn) => executar(fn, 'fechamento'),
      gravar: (naGaveta, data) => fecharCaixa(agora, contado, naGaveta, undefined, data),
      aoNaoConferir: setAvisoDoFechamento,
    })
  }

  // #1627: um retorno só. Com dois, a tabela dos 7 dias mudava de lugar na árvore ao abrir o caixa,
  // desmontava e refazia as seis leituras, piscando "Carregando".
  return (
    <div className={`${css.painel} ${css.caixaApi}`}>
      <TopoDaTela>
        {/* #4133: no celular, duas ações além da principal viram menu. Sem o "Fechar o caixa", o "?" tiraria o Atualizar da barra. */}
        {(!celular || (podeGerenciar && podeLancar)) && EXPLICACAO_DA_GAVETA}
        <BotaoIcone rotulo="Atualizar" icone="refresh-cw" disabled={acao.enviando} onClick={caixa.recarregar} />
        {/* #2512 (Q07): no caixa esquecido aberto o botão de fechar é o do alerta, um só na vista. */}
        {podeGerenciar && dia.aberto && !dia.fechado && !dia.esquecidoAberto && (
          <Botao variante="texto" icone="lock" disabled={acao.enviando || conferindo} onClick={abrirFechamento} ocupado={conferindo}>
            Fechar o caixa
          </Botao>
        )}
        {podeLancar && (
          <Botao variante={aConfirmar ? 'secundario' : 'primario'} data-principal icone="mais" disabled={acao.enviando} onClick={() => { limparErro(); setLancamentoAberto(true) }}>
            Lançamento
          </Botao>
        )}
      </TopoDaTela>
      {erroDaConsulta}
      {semAbertura ? (
        <>
          <div className={`${css.painel} ${css.abertura}`}>
            <AbrirCaixa dia={dia} ultimo={fechamentos[0] ?? null} executar={executar} enviando={acao.enviando} abrindo={acao.enviando && acao.origem === 'abertura'} />
            {avisoDePermissao}
            {erro}
          </div>
          <h3 className={css.tituloSecao}>Movimento de hoje</h3>
          {comMovimento
            ? <p className={css.corpoBloco}>Já tem dinheiro no dia, mesmo sem abrir o caixa. Ao abrir, informe só o troco: o que entrou hoje já está na conta.</p>
            : <Vazio variante="linha" titulo="Nada entrou nem saiu hoje ainda." />}
          {comMovimento && faixa}
          {comMovimento && analise}
          {comMovimento && <ResumoDoDia dia={dia} gaveta={gaveta} semAbertura />}
          {devolucoesPendentes}
        </>
      ) : (
        <>
          <header className={css.cabecalho}>
            <div className={css.identificacao}>
              <p className={css.tituloSecao}>{titulo}</p>
              <Pilula tom={tomDoCaixa({ fechado: dia.fechado, esquecido: dia.esquecidoAberto })} icone={dia.fechado ? 'lock' : undefined}>
                {dia.fechado ? 'Fechado' : 'Aberto'}
              </Pilula>
            </div>
          </header>

          {dia.esquecidoAberto && (
            // #2275: alerta com ícone, título curto e a ação dele; quem não gerencia só lê.
            <p className={`${css.alerta} ${css.alertaErro}`} role="alert">
              <Icone nome="alerta" tamanho={20} className={css.alertaIcone} />
              <span className={css.alertaCorpo}>
                <strong className={css.alertaTitulo}>Caixa de {diaMes(dia.abertoDesde)} ainda aberto.</strong>{' '}
                {podeGerenciar ? 'Confira a gaveta e feche aquele dia para abrir o de hoje.' : 'Peça à gerência para fechar aquele dia antes de abrir o de hoje.'}
              </span>
              {podeGerenciar && (
                <Botao variante="primario" icone="lock" disabled={acao.enviando || conferindo} onClick={abrirFechamento}>
                  Fechar o caixa de {diaMes(dia.abertoDesde)}
                </Botao>
              )}
            </p>
          )}
          {dia.fechado && dia.fechamento && (
            <p className={css.corpoBloco}>
              Fechado às {horaCurta(dia.fechamento.fechadoEm)}{dia.fechamento.fechadoPorNome ? ` por ${dia.fechamento.fechadoPorNome}` : ''}.
              {dia.fechamento.observacoes && <>{' '}<ObservacaoDoFechamento texto={dia.fechamento.observacoes} className={css.observacao} /></>}
              {dia.posFechamento !== 0 && ` ${dia.posFechamento > 0 ? 'Entrou' : 'Saiu'} ${moeda(Math.abs(dia.posFechamento))} depois de fechar, fora do total do dia.`}
              {/* #2113 (B4 da #2084): o dinheiro vivo dessa conta vai para a gaveta sugerida na abertura seguinte. */}
              {dia.dinheiroPosFechamento > 0 && ` ${moeda(dia.dinheiroPosFechamento)} em dinheiro entrou na gaveta depois de fechar e vai para a abertura de amanhã.`}
            </p>
          )}
          {faixa}
          {dia.aberturaAConfirmar && !dia.fechado && !dia.esquecidoAberto && (
            <ConfirmarAbertura
              dia={dia} gaveta={gaveta} ultimo={fechamentos[0] ?? null} podeGerenciar={podeGerenciar}
              executar={executar} enviando={acao.enviando} confirmando={acao.enviando && acao.origem === 'confirmacao'}
              erro={acao.origem === 'confirmacao' ? erro : null}
            />
          )}

          {analise}
          <ResumoDoDia dia={dia} gaveta={gaveta} />
          {devolucoesPendentes}
          {!fecharAberto && avisoDoFechamento && <p className={css.avisoFechado} role="alert">{avisoDoFechamento}</p>}
          {!(podeLancar && lancamentoAberto) && acao.origem !== 'abertura' && acao.origem !== 'confirmacao' && erro}
          {avisoDePermissao}
        </>
      )}

      <section className={css.extrato} aria-label="Movimentação do caixa">
        {(!semAbertura || comMovimento) && (
          <div className={css.grupoRegistros}>
            <Lancamentos dia={dia} executar={executar} podeGerenciar={podeGerenciar} enviando={acao.enviando} erro={erroDoEstorno} limparErro={limparErro} filtro={filtro} aoFiltrar={setFiltro} />
          </div>
        )}
        <FluxoDaSemana hoje={dia} anteriores={anteriores} />
        <div className={css.grupoRegistros}>
          <UltimosFechamentos fechamentos={fechamentos} />
        </div>
      </section>

      {podeLancar && lancamentoAberto && (
        <ModalLancamento executar={executar} enviando={acao.enviando} erro={acao.origem === 'lancamento' ? aviso : null} aoFechar={fecharLancamento} />
      )}

      {podeGerenciar && fecharAberto && (
        <ModalFecharCaixa
          consultarDevolucoes
          resumo={dia}
          gaveta={gaveta}
          enviando={acao.enviando || conferindo || fechamento.ocupado}
          erro={acao.origem === 'fechamento' ? frase : null}
          aviso={avisoDoFechamento}
          desfecho={fechamento.janela.frase}
          aoFechar={() => { limparErro(); fechamento.fechar() }}
          aoConfirmar={confirmarFechamento}
        />
      )}
    </div>
  )
}
