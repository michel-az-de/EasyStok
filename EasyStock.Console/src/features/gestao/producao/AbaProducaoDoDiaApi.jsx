import { useEffect, useMemo, useRef, useState } from 'react'
import { BarraDeFiltros } from '../../../componentes/BarraDeFiltros'
import { Botao } from '../../../componentes/Botao'
import { TopoDaTela } from '../../../componentes/TopoDaTela'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { CampoSelecao, CampoTexto } from '../../../componentes/Campo'
import { Chip } from '../../../componentes/Chip'
import { Icone } from '../../../componentes/Icone'
import { Modal } from '../../../componentes/Modal'
import { Vazio } from '../../../componentes/Vazio'
import { useCatalogo } from '../../../aplicacao/contextos'
import { useEstoqueDoDiaApi } from '../../../aplicacao/useEstoqueDoDiaApi'
import { aoLancarLote, dispensarLote, guardarRascunho, linhasDoRascunho, lotesLancados, marcarPassosVistos, producaoDoDia } from '../../../aplicacao/producaoDoDia'
import { lerSugestao, retirarProducaoPlanejada } from '../../../aplicacao/planejamento'
import { AVISO_LOJA_DESLIGADA } from '../../../aplicacao/planoDeSincronizacao'
import { estaRemovido } from '../../../dominio/cardapio'
import { plural } from '../../../dominio/formato'
import {
  VALIDADES_RAPIDAS, cartoesDaGrade, categoriasDaGrade, definirNoLote, descontarDoLote, faltaProduzir, filtrarGrade, linhasIniciais, nomeDoCartao,
  mensagemDoPorTudo, ordenarPeloCardapio, porTudoNoLote, porcoesNoLote, quantidadeDigitada, resumoDoLote, somarNoLote, tamanhoNoCartao,
} from '../../../dominio/gradeDeProducao'
import { agruparPelaLeitura, diaCurto, leituraDaGrade, maiuscula, quantoFalta, resumoDaLeitura } from '../../../dominio/leituraDaProducao'
import { hashDoModulo } from '../../../dominio/modulos'
import { erroDaLinha, sobraDaLinha } from '../../../dominio/producao'
import { urlDaMiniaturaDaFoto } from '../../../dominio/vitrineCardapio'
import { linhaComPorcao } from '../../../dominio/porcoes'
import css from '../cardapio/abaCardapio.module.css'
import grade from './producaoDoDia.module.css'
import { ConectarAparelho } from './ConectarAparelho'
import { PreviaDasEtiquetas } from './etiqueta/PreviaDasEtiquetas'

// M2 › Produção do dia (M2.2, #1491). #1624: a dona produz como no PWA. Toca no prato para somar uma
// porção, vê o saldo no cartão e o que falta para os pedidos, confere validade e peso no lote e
// confirma. Confirmar cria o lote no EasyStok (etiquetas e entrada em porções); prato que ainda não
// tinha estoque passa a ter. Depois, "Imprimir etiquetas" imprime uma por porção (D-M2-04).
const VALIDADE_PADRAO = 5
const ID_DO_LOTE = 'lote-da-producao'
const ID_DOS_AVISOS = 'lotes-lancados'
const novaLinha = () => ({ id: crypto.randomUUID(), sku: '', variacaoId: '', porcoes: '', pesoPorPorcaoG: '', pesoRealG: '', validadeDias: String(VALIDADE_PADRAO) })
const inteiro = (texto) => (String(texto).trim() === '' ? null : Number(texto))
// #2364: quanto tempo segurando o cartão abre o campo da quantidade.
const SEGURAR_MS = 500
const semTexto = (aviso) => ({ ...aviso, texto: null })
// #3301: o tom da leitura (o que pede produção, o que vence) vira cor e ícone; a cor nunca vai sozinha.
const TOM = { perigo: grade.tomPerigo, atencao: grade.tomAtencao, ok: grade.tomOk, neutro: grade.tomNeutro }
const ICONE_DO_NIVEL = { urgente: 'circle-x', repor: 'alerta', vence: 'hourglass' }
const ICONE_DO_TOM = { perigo: 'circle-x', atencao: 'alerta', ok: 'check' }
const CLASSE_DO_NIVEL = { urgente: grade.pedeUrgente, repor: grade.pedeRepor }
const CAMPO_DO_ERRO = {
  'Escolha a porção produzida.': 'variacaoId',
  'Quantas porções saíram?': 'porcoes',
  'Informe porções inteiras maiores que zero.': 'porcoes',
  'O lote aceita até 9.999 porções.': 'porcoes',
  'Validade em dias inteiros.': 'validadeDias',
  'Validade de até 3.650 dias.': 'validadeDias',
  'Peso da porção em gramas inteiros.': 'pesoPorPorcaoG',
  'Peso real em gramas inteiros.': 'pesoRealG',
  'O peso real não fecha as porções.': 'pesoRealG',
}

// M1.4c (#1537): prato com porções exige a porção produzida (o saldo é dela).
function paraEnviar(linha, pratos = []) {
  const prato = pratos.find((p) => p.sku === linha.sku)
  const porcoesDoPrato = prato?.porcoes ?? []
  return {
    sku: linha.sku,
    // #1585: só para o erro dizer de qual prato é; não vai no corpo.
    nome: prato?.nome ?? null,
    variacaoId: linha.variacaoId || null,
    exigePorcao: porcoesDoPrato.length > 0,
    porcoes: inteiro(linha.porcoes),
    pesoPorPorcaoG: inteiro(linha.pesoPorPorcaoG),
    pesoRealG: inteiro(linha.pesoRealG),
    validadeDias: inteiro(linha.validadeDias),
  }
}

// #1627: o que ela confere de cada prato cabe numa linha; validade e peso ficam em "Ajustar".
// #2081 (A11): as porções saíram do resumo e viraram o campo ao lado do nome, à vista como no APK.
function resumoDaLinha(linha, faltaPorcao) {
  const enviada = paraEnviar(linha)
  return [
    faltaPorcao ? 'escolha a porção' : null,
    enviada.validadeDias > 0 ? `validade ${plural(enviada.validadeDias, 'dia', 'dias')}` : 'sem validade',
    enviada.pesoPorPorcaoG > 0 ? `${enviada.pesoPorPorcaoG} g cada` : 'sem peso',
  ].filter(Boolean).join(' · ')
}

// #1809: a foto do prato no cartão, a mesma do cardápio. Sem foto, ou se ela não carregar, o
// lugar fica reservado com o desenho de imagem: o cartão não muda de altura e a grade não pula.
// #2081 (A14): quando nenhum prato da grade tem foto, a reserva some e o cartão fica compacto; no
// tablet eram 43 cartões de 250 px com o mesmo desenho vazio.
// #2235 (banca T3-5): 600 g, 800 g e 1 kg usam a mesma foto; o tamanho vai em selo grande sobre ela.
// O nome do prato da linha do lote, com o tamanho escolhido: no painel do lote e na conferência.
function nomeDaLinha(linha, pratos) {
  const prato = pratos.find((p) => p.sku === linha.sku)
  const porcoesDoPrato = prato?.porcoes ?? []
  const tamanho = porcoesDoPrato.length > 0 ? porcoesDoPrato.find((v) => v.id === linha.variacaoId)?.rotulo : prato?.porcao
  return nomeDoCartao({ nome: prato?.nome ?? 'Prato fora do cardápio', tamanho: tamanho ?? '' })
}

function FotoDoCartao({ foto, selo }) {
  const [falhou, setFalhou] = useState(null)
  return (
    <span className={grade.fotoDoPrato}>
      {foto && falhou !== foto
        ? <img src={urlDaMiniaturaDaFoto(foto)} alt="" loading="lazy" decoding="async" onError={() => setFalhou(foto)} />
        : <Icone nome="imagem" tamanho={24} />}
      {selo && <span className={grade.seloDoTamanho} aria-hidden="true">{selo}</span>}
    </span>
  )
}

export function AbaProducaoDoDiaApi() {
  const { cardapio } = useCatalogo()
  const pratos = useMemo(() => (cardapio ?? []).filter((i) => !estaRemovido(i)), [cardapio])
  // O saldo de cada cartão. Sem ele (API fora, prato sem estoque ligado) a grade continua servindo.
  const estoque = useEstoqueDoDiaApi()
  const recarregarEstoque = estoque.recarregar
  // M2.5 (#1502): vindo do Planejamento, as porções planejadas já entram no lote.
  // #1585: a tela desmonta a cada troca de rota; ela abre com o que ficou guardado.
  const [linhas, setLinhas] = useState(() => linhasIniciais(linhasDoRascunho(retirarProducaoPlanejada()), { pratos, novaLinha }))
  // #1627: o envio em voo é do módulo. A tela que volta no meio dele nasce travada, sem deixar
  // confirmar de novo nem mexer num lote que já foi.
  const [enviando, setEnviando] = useState(() => producaoDoDia.enviando())
  const [erro, setErro] = useState(null)
  const [ajustesAbertos, setAjustesAbertos] = useState({})
  const [lotes, setLotes] = useState(lotesLancados)
  // O que está na folha, de qual lote: { loteId } buscando, com `folha` pronta, com `erro` falhou.
  const [impressao, setImpressao] = useState(null)
  // #2081 (A4): o lote cuja prévia de etiquetas está aberta.
  const [previa, setPrevia] = useState(null)
  // A ajuda abre a pedido para manter a grade à vista também na primeira visita pelo celular.
  const [passosAbertos, setPassosAbertos] = useState(false)
  // "Falta produzir": a sugestão do planejamento. Sem permissão ou sem rede, o bloco não aparece.
  const [sugestao, setSugestao] = useState(null)
  const [leitura, setLeitura] = useState(0)
  const [categoria, setCategoria] = useState(null)
  const [busca, setBusca] = useState('')
  const [confirmandoLimpar, setConfirmandoLimpar] = useState(false)
  const [revisando, setRevisando] = useState(false)
  // #3301: o que o "Pôr tudo no lote" fez, dito uma vez; some quando ela mexe no lote.
  // #3316: `vez` cresce a cada toque e é a chave do texto na tela: a mesma frase entra como nó novo, e o leitor de tela a repete.
  const [avisoDoPorTudo, setAvisoDoPorTudo] = useState({ texto: null, vez: 0 })
  const [soAVencer, setSoAVencer] = useState(false)
  // #2364: o cartão cuja quantidade está sendo digitada: { cartao, texto, erro }.
  const [digitando, setDigitando] = useState(null)
  const segurar = useRef(null)
  const barraDoLote = useRef(null)
  const segurou = useRef(false)
  // #1585: cada lote imprime as próprias etiquetas. A folha esvazia antes de buscar: se a busca
  // falhar, não sobra a do lote anterior, e o erro aparece junto do botão do lote.
  // #2081 (A4): a folha traz a empresa e as etiquetas. #2247 (v3): nada imprime sozinho; quem
  // imprime é o botão da prévia, depois que a etiqueta aparece.
  async function buscarEtiquetas(loteId) {
    setImpressao({ loteId })
    try {
      const folha = await producaoDoDia.folhaDeEtiquetas(loteId)
      setImpressao({ loteId, folha })
    } catch (e) {
      setImpressao({ loteId, erro: e.message })
    }
  }
  // #2247 (v3): todo caminho para o papel passa pela prévia, que mostra a etiqueta que sai.
  const abrirPrevia = (loteId) => {
    setPrevia(loteId)
    buscarEtiquetas(loteId)
  }
  useEffect(() => producaoDoDia.aoMudarEnvio(setEnviando), [])
  useEffect(() => { guardarRascunho(linhas) }, [linhas])
  // O lote gravado entra na lista e as linhas dele saem, mesmo quando o envio partiu antes de ela
  // sair da tela e voltar. A folha do lote anterior sai junto: não imprime etiqueta de outro lote.
  // O saldo dos cartões e o que falta produzir mudaram: os dois são relidos.
  // #2081 (A4): a prévia das etiquetas do lote novo abre sozinha, como no APK.
  useEffect(() => aoLancarLote((lote) => {
    setLotes(lotesLancados())
    setLinhas([])
    setErro(null)
    setAvisoDoPorTudo(semTexto)
    setAjustesAbertos({})
    setRevisando(false)
    setLeitura((n) => n + 1)
    recarregarEstoque()
    marcarPassosVistos()
    abrirPrevia(lote.loteId)
  }), [recarregarEstoque])
  // O campo inválido ganha foco dentro da revisão; falha da API anuncia o erro sem perder o lote.
  useEffect(() => {
    if (!erro) return
    const campo = globalThis.document?.querySelector(`#${ID_DO_LOTE} [aria-invalid="true"]`)
      ?? globalThis.document?.querySelector(`#${ID_DO_LOTE} [role="alert"]`)
    campo?.focus()
    campo?.scrollIntoView({ block: 'nearest' })
  }, [erro])
  useEffect(() => {
    if (leitura === 0) return
    const avisos = globalThis.document?.getElementById(ID_DOS_AVISOS)
    avisos?.scrollIntoView({ block: 'nearest' })
    avisos?.querySelector('button')?.focus({ preventScroll: true })
  }, [leitura])
  useEffect(() => {
    let vivo = true
    lerSugestao().then((r) => { if (vivo) setSugestao(r) }).catch(() => { if (vivo) setSugestao(null) })
    return () => { vivo = false }
  }, [leitura])

  const cartoes = useMemo(() => cartoesDaGrade(pratos, estoque.pratos), [pratos, estoque.pratos])
  const categorias = categoriasDaGrade(cartoes)
  const falta = descontarDoLote(faltaProduzir(sugestao?.pratos, cartoes), linhas)
  const resumo = resumoDoLote(linhas)
  const apoio = { pratos, novaLinha }
  // #3301: a leitura dos dados (urgência, motivo, ordem) não depende do lote: tocar nos cartões não
  // muda os grupos, só um estoque ou uma sugestão novos mudam.
  const leituras = useMemo(() => leituraDaGrade(cartoes, { estoque: estoque.pratos, sugestao }), [cartoes, estoque.pratos, sugestao])
  const resumoDaTela = resumoDaLeitura(leituras, { sugestaoCarregada: sugestao != null, falta })
  // "Ver os N": só quando a frase do topo é a do vencimento; o número é o mesmo dela.
  const aVencer = cartoes.filter((c) => leituras.get(c.chave)?.nivel === 'vence')
  const avisaVencimento = resumoDaTela?.texto.endsWith('perto de vencer.') === true
  const filtraVencimento = soAVencer && avisaVencimento
  const visiveis = filtrarGrade(filtraVencimento ? aVencer : cartoes, { categoria, busca })
  const { pedem, emDia } = agruparPelaLeitura(visiveis, leituras)
  const grupos = [
    { chave: 'grupo-pedem', titulo: 'Pedem produção', cartoes: pedem },
    { chave: 'grupo-em-dia', titulo: pedem.length > 0 ? 'Em dia' : null, cartoes: emDia },
  ].filter((grupo) => grupo.cartoes.length > 0)

  // Mexeu no lote: o aviso do envio anterior não vale mais (o número do prato já pode ser outro) e
  // a pergunta do Limpar se desfaz.
  const mexerNoLote = (mudanca) => {
    setErro(null)
    setConfirmandoLimpar(false)
    setAvisoDoPorTudo(semTexto)
    setLinhas(mudanca)
  }
  // #3301: o que falta de cada prato de um tamanho entra no lote de uma vez (o tamanho de prato com porções
  // ela escolhe na grade); nunca rebaixa o que já está no lote nem passa do teto.
  const colocarTudo = () => {
    const feito = porTudoNoLote(linhas, falta.filter((item) => item.restante > 0), apoio)
    // #3316: nada entrou, o lote é o mesmo: o erro do envio e a pergunta do Limpar seguem valendo.
    if (feito.postos.length > 0) mexerNoLote(() => feito.linhas)
    setAvisoDoPorTudo(({ vez }) => ({ texto: mensagemDoPorTudo(feito), vez: vez + 1 }))
  }
  // Fechada a prévia que abriu sozinha depois de confirmar, o botão que a abriu já não existe: o foco vai
  // para o aviso do lote lançado em vez de cair no corpo da página.
  const fecharPrevia = () => {
    setPrevia(null)
    globalThis.requestAnimationFrame?.(() => {
      const ativo = globalThis.document?.activeElement
      if (!ativo || ativo === globalThis.document.body) globalThis.document.getElementById(ID_DOS_AVISOS)?.querySelector('button')?.focus({ preventScroll: true })
    })
  }
  const naLinha = (id, mudanca) => mexerNoLote((atual) => atual.map((l) => (l.id === id ? mudanca(l) : l)))
  const somar = (cartao, delta) => mexerNoLote((atual) => somarNoLote(atual, cartao, delta, apoio))
  // #2364: 30 lasanhas eram 30 toques. Tocar no contador (ou segurar o cartão) abre o campo com a
  // quantidade atual; confirmar troca o número de uma vez e 0 tira o prato do lote.
  const abrirDigitacao = (cartao) => {
    const atual = porcoesNoLote(linhas, cartao)
    setDigitando({ cartao, texto: atual > 0 ? String(atual) : '', erro: undefined })
  }
  const usarQuantidade = () => {
    const { cartao, texto } = digitando
    // #4127: digitar começa como um toque: a linha do Planejamento ainda sem o tamanho vira deste cartão, em vez
    // de ficar ao lado e somar em dobro. O 1 do toque não conta: o número digitado entra no lugar dele.
    const tocado = (lote) => somarNoLote(lote, cartao, 1, apoio)
    const lida = quantidadeDigitada(texto, tocado(linhas), cartao)
    if (lida.erro) {
      setDigitando({ ...digitando, erro: lida.erro })
      return
    }
    mexerNoLote((atual) => definirNoLote(tocado(atual), cartao, lida.valor, apoio))
    setDigitando(null)
  }
  // Segurar o cartão abre o campo; o clique que vem junto ao soltar não soma. Rolar a grade
  // cancela o ponteiro e o toque longo não dispara.
  const comecarASegurar = (cartao) => () => {
    segurou.current = false
    clearTimeout(segurar.current)
    segurar.current = setTimeout(() => {
      segurou.current = true
      abrirDigitacao(cartao)
    }, SEGURAR_MS)
  }
  const soltar = () => clearTimeout(segurar.current)
  const tocarNoCartao = (cartao) => () => {
    if (segurou.current) {
      segurou.current = false
      return
    }
    somar(cartao, 1)
  }
  useEffect(() => () => clearTimeout(segurar.current), [])
  // Um toque no que falta: prato de um tamanho só entra no lote com a quantidade (nunca abaixo do
  // que ela já pôs); prato com porções mostra os tamanhos dele na grade.
  const atender = (item) => {
    if (item.cartao) {
      if (item.restante > 0) mexerNoLote((atual) => porTudoNoLote(atual, [item], apoio).linhas)
      return
    }
    setCategoria(null)
    setBusca(item.nome)
  }
  const mudar = (id, campo) => (e) => naLinha(id, (l) => ({ ...l, [campo]: e.target.value }))
  const alternarAjustes = (id) => (e) => {
    const aberto = e.currentTarget.open
    setAjustesAbertos((atual) => ({ ...atual, [id]: aberto }))
  }
  const definirValidade = (id, dias) => naLinha(id, (l) => ({ ...l, validadeDias: String(dias) }))
  // M1.4e (#1552): escolher a porção traz o peso dela, que é o que faz a receita em peso baixar o
  // insumo certo; o que ela digitou fica.
  const escolherPorcao = (id) => (e) => mexerNoLote((atual) => ordenarPeloCardapio(atual.map((l) => (l.id === id ? linhaComPorcao(l, pratos, e.target.value) : l)), pratos))
  const tirar = (id) => mexerNoLote((atual) => atual.filter((l) => l.id !== id))

  async function confirmar(evento) {
    evento.preventDefault()
    if (producaoDoDia.enviando()) return
    setErro(null)
    setConfirmandoLimpar(false)
    // Gravou: quem mostra o lote e zera as linhas é o `aoLancarLote` acima.
    const r = await producaoDoDia.produzir(linhas.map((l) => paraEnviar(l, pratos)))
    if (!r.ok) {
      setErro(r.erro)
      setAjustesAbertos(Object.fromEntries(linhas.map((l) => [l.id, true])))
    }
  }


  function dispensar(loteId) {
    setLotes(dispensarLote(loteId))
    if (impressao?.loteId === loteId) setImpressao(null)
    if (previa === loteId) setPrevia(null)
  }

  const buscandoEtiquetas = impressao !== null && !impressao.folha && !impressao.erro
  const loteDaPrevia = previa ? lotes.find((l) => l.loteId === previa) ?? null : null
  // #2081 (A14): sem nenhuma foto na grade, o cartão não reserva o lugar da foto.
  const gradeComFoto = cartoes.some((c) => c.foto)
  const semLote = linhas.length === 0
  const rotuloDoConfirmar = enviando ? 'Confirmando…' : 'Confirmar produção'

  const lancadas = lotes.reduce((soma, lote) => soma + lote.pratos.reduce((n, p) => n + (Number(p.porcoes) || 0), 0), 0)

  return (
    <div className={css.aba}>
      <TopoDaTela><ConectarAparelho /></TopoDaTela>

      {/* #1585: um aviso por lote lançado na visita, o mais novo primeiro, até ela fechar. */}
      {lotes.length > 0 && (
        <section id={ID_DOS_AVISOS} className={`${css.secao} ${grade.aparecer}`} aria-label="Lotes lançados nesta visita">
          <p className={grade.totalLancado}><strong>{plural(lancadas, 'porção', 'porções')}</strong> em {plural(lotes.length, 'lote', 'lotes')} nesta visita</p>
          {lotes.map((lote) => (
            <output key={lote.loteId} className={css.aviso}>
              <strong>Lote {lote.codigo}</strong> lançado: {lote.pratos.map((p) => `${p.porcoes}× ${p.nome}${p.sobraG ? ` (sobra ${p.sobraG} g)` : ''}`).join(', ')}.
              <span className={grade.acoesDoAviso}>
                <BotaoIcone icone="printer" disabled={buscandoEtiquetas} rotulo={`Etiquetas do lote ${lote.codigo}`} dica="Etiquetas" onClick={() => abrirPrevia(lote.loteId)} />
                <Botao variante="texto" disabled={buscandoEtiquetas} aria-label={`Fechar o aviso do lote ${lote.codigo}`} onClick={() => dispensar(lote.loteId)}>Fechar aviso</Botao>
              </span>
              {impressao?.loteId === lote.loteId && impressao.erro && <>{' '}<strong>Não foi possível carregar as etiquetas deste lote. {impressao.erro}</strong></>}
              {lote.avisos.length > 0 && (
                <ul aria-label="Avisos de insumo">
                  {lote.avisos.map((a) => <li key={a}>{a}</li>)}
                </ul>
              )}
            </output>
          ))}
        </section>
      )}

      {/* #3301: o que os dados dizem, numa frase, antes da grade; o passo a passo abre a pedido, na mesma linha.
          Fechar à mão também conta como visto. */}
      <div className={grade.topoDaProducao}>
        {resumoDaTela && (
          <p className={`${grade.leitura} ${TOM[resumoDaTela.tom]}`}>
            <Icone nome={ICONE_DO_TOM[resumoDaTela.tom]} tamanho={20} />
            <span className={grade.fraseDoTopo} data-cheia={resumoDaTela.cheia}><span>{resumoDaTela.texto}</span></span>
          </p>
        )}
        {avisaVencimento && (
          <Botao onClick={() => { setSoAVencer(!soAVencer); setBusca(''); setCategoria(null) }}>
            {soAVencer ? 'Ver todos os pratos' : aVencer.length === 1 ? 'Ver o prato' : `Ver os ${aVencer.length}`}
          </Botao>
        )}
        <details className={grade.ajudaDosPassos} open={passosAbertos} onToggle={(e) => {
          const aberto = e.currentTarget.open
          setPassosAbertos(aberto)
          if (!aberto) marcarPassosVistos()
        }}>
          <summary><span className={grade.verPassos}>{passosAbertos ? 'Esconder o passo a passo' : 'Ver passo a passo'}</span></summary>
          <ol className={grade.passos} aria-label="Como registrar a produção">
            <li><span className={grade.numeroDoPasso} aria-hidden="true">1</span><span><strong>Toque nos pratos que ficaram prontos.</strong> Cada toque soma uma porção; o − tira. Para digitar a quantidade, toque no número ou segure o prato.</span></li>
            <li><span className={grade.numeroDoPasso} aria-hidden="true">2</span><span><strong>Confira</strong> porções, validade e peso em Conferir produção.</span></li>
            <li><span className={grade.numeroDoPasso} aria-hidden="true">3</span><span><strong>Registre a produção</strong> em Confirmar produção. O estoque só muda nessa hora.</span></li>
          </ol>
        </details>
      </div>

      {falta.length > 0 && (
        <section className={grade.falta} aria-label="Falta produzir">
          <div className={grade.cabecaDaFalta}>
            <div>
              <h2 className={css.tituloSecao}>Falta produzir</h2>
              <p className={grade.contaDaFalta}>
                Pedidos até {diaCurto(sugestao?.ate)}, estoque mínimo e vendas sem estoque. Toque para pôr no lote.
              </p>
              {/* Sempre montada (vazia some sem ocupar linha): o leitor de tela só anuncia o que muda numa região que já existia. */}
              <p aria-live="polite" className={`${css.detalhe} ${grade.avisoDoPorTudo}`}>{avisoDoPorTudo.texto && <span key={avisoDoPorTudo.vez}>{avisoDoPorTudo.texto}</span>}</p>
            </div>
            <Botao icone="package" disabled={enviando} onClick={colocarTudo}>Pôr tudo no lote</Botao>
          </div>
          <div className={grade.chips}>
            {falta.map((item) => {
              const { noLote, restante } = item
              const feito = restante === 0
              const parcial = !feito && noLote > 0
              const pendente = quantoFalta(restante, `de ${item.quantidade}`)
              return (
                <Chip key={item.sku} papel="acao" disabled={enviando} icone={feito ? 'check' : undefined}
                  title={parcial ? maiuscula(pendente) : undefined} onClick={() => atender(item)}>
                  {parcial ? restante : item.quantidade}× {item.nome}
                  {parcial && <span className="sr"> ({pendente})</span>}
                  {feito && <span className="sr"> (já no lote)</span>}
                </Chip>
              )
            })}
          </div>
          <a className={`${css.link} ${grade.verConta}`} href={hashDoModulo('producao', 'planejamento')}>Ver a conta no Planejamento</a>
        </section>
      )}

      <div className={grade.palco}>
        <div className={grade.bancada}>
          <section className={grade.cardapio} aria-label="Pratos para produzir">
            {/* #2235 (banca T3-4): buscar é o atalho mais rápido e vem antes dos filtros. */}
            {cartoes.length > 0 && <BarraDeFiltros className={grade.filtros}>
              <CampoTexto rotulo="Buscar prato" rotuloOculto type="search" data-lupa placeholder="Buscar prato" value={busca} onChange={(e) => { setSoAVencer(false); setBusca(e.target.value) }} />
              {/* #2439: a categoria é uma seleção ao lado da busca; os chips quebravam em várias linhas. */}
              {categorias.length > 1 && (
                <CampoSelecao rotulo="Categoria" rotuloOculto value={categoria ?? ''} onChange={(e) => { setSoAVencer(false); setCategoria(e.target.value || null) }}
                  opcoes={[{ valor: '', rotulo: 'Todas as categorias' }, ...categorias.map((c) => ({ valor: c, rotulo: c }))]} />
              )}
            </BarraDeFiltros>}
            {estoque.estado === 'erro' && cartoes.length > 0 && (
              <p className={css.aviso}>
                Não foi possível carregar o saldo dos pratos. Você pode registrar a produção mesmo assim.
                {' '}<Botao variante="texto" icone="refresh-cw" onClick={recarregarEstoque}>Tentar de novo</Botao>
              </p>
            )}
            {cartoes.length === 0 ? (
              <Vazio icone="cardapio" titulo="Nenhum prato para produzir"
                acao={<a className={css.link} href={hashDoModulo('cardapio', 'itens')}>Abrir Itens do cardápio</a>}>
                {estoque.semLoja
                  ? AVISO_LOJA_DESLIGADA
                  : 'Cadastre um prato no cardápio para começar.'}
              </Vazio>
            ) : visiveis.length === 0 ? (
              <Vazio variante="linha" como="output" titulo="Nenhum prato com esse nome."
                acao={<Botao variante="texto" onClick={() => { setSoAVencer(false); setBusca(''); setCategoria(null) }}>Ver todos os pratos</Botao>} />
            ) : (
              <div className={grade.grupos}>
                {/* #3316: são até três paradas de Tab por prato antes do lote; o atalho de cada grupo só aparece com o foco do teclado. */}
                {grupos.map((grupo) => (
                  <div key={grupo.chave} className={grade.grupo}>
                    {!semLote && <Botao className={grade.pularParaOLote} onClick={() => barraDoLote.current?.focus({ preventScroll: true })}>Pular para o lote</Botao>}
                    {grupo.titulo && <h2 id={grupo.chave} className={css.tituloSecao}>{grupo.titulo} <span className={grade.totalDoGrupo}>{grupo.cartoes.length}</span></h2>}
                    <ul className={grade.grade} aria-labelledby={grupo.titulo ? grupo.chave : undefined}>
                      {grupo.cartoes.map((cartao) => {
                        const leituraDoPrato = leituras.get(cartao.chave)
                        const noLote = porcoesNoLote(linhas, cartao)
                        const nome = nomeDoCartao(cartao)
                        const tamanho = cartao.tamanho?.trim() ?? ''
                        const nomeVisual = tamanho && !tamanhoNoCartao(cartao) ? cartao.nome.trimEnd().slice(0, -tamanho.length).trimEnd() : cartao.nome
                        // O rótulo do botão diz a ação; saldo e quantidade no lote vêm como descrição, para o leitor de tela também.
                        // #2235 (banca T3-6): todo cartão tem a linha do estoque. Sem estoque ligado, diz isso em vez
                        // de inventar um zero; com o saldo fora do ar, nenhum cartão mostra (o aviso acima explica).
                        const semEstoqueLigado = cartao.saldo == null && estoque.estado === 'ok'
                        const idDoSaldo = cartao.saldo == null && !semEstoqueLigado && !leituraDoPrato.motivo ? undefined : `saldo-${cartao.chave}`
                        const idDaContagem = noLote > 0 ? `lote-${cartao.chave}` : undefined
                        const naSelecao = `${plural(noLote, 'porção', 'porções')} de ${nome} no lote`
                        return (
                          <li key={cartao.chave} data-prato={cartao.chave} className={`${grade.cartao} ${CLASSE_DO_NIVEL[leituraDoPrato.nivel] ?? ''} ${noLote > 0 ? grade.noLote : ''}`}>
                            <button type="button" className={grade.tocar} disabled={enviando} aria-label={`Somar 1 porção de ${nome}`}
                              title={`Adicionar 1 porção de ${nome} ao lote. O estoque só muda ao confirmar.`}
                              aria-describedby={[idDoSaldo, idDaContagem].filter(Boolean).join(' ') || undefined} onClick={tocarNoCartao(cartao)}
                              onPointerDown={comecarASegurar(cartao)} onPointerUp={soltar} onPointerLeave={soltar} onPointerCancel={soltar}
                              onContextMenu={(e) => e.preventDefault()}>
                              {gradeComFoto && <FotoDoCartao foto={cartao.foto} selo={tamanho} />}
                              <span className={grade.linhaDoNome}><span className={grade.nomeDoPrato}>{nomeVisual}</span></span>
                              <span className={grade.tamanhoESaldo}>
                                {tamanho && <span className={gradeComFoto ? grade.tamanhoComFoto : grade.tamanho}>{tamanho}</span>}
                                {idDoSaldo && (
                                  <span id={idDoSaldo} className={grade.descricaoDoCartao}>
                                    {cartao.saldo != null && (
                                      <span className={grade.saldo}>
                                        {cartao.saldo} no estoque{noLote > 0 && <strong> · {cartao.saldo + noLote} depois</strong>}
                                      </span>
                                    )}
                                    {semEstoqueLigado && <span className={grade.saldo}>Ainda sem estoque</span>}
                                    {leituraDoPrato.motivo && (
                                      <span className={`${grade.motivo} ${TOM[leituraDoPrato.tom]}`}>
                                        <Icone nome={ICONE_DO_NIVEL[leituraDoPrato.nivel]} tamanho={16} />{leituraDoPrato.motivo}
                                      </span>
                                    )}
                                  </span>
                                )}
                              </span>
                              {/* #2439: o "+" mostra que o toque soma; o botão é o cartão inteiro. Fica no pé, fechando o "− 3 +". */}
                              <span className={grade.mais} aria-hidden="true"><Icone nome="mais" tamanho={20} /></span>
                            </button>
                            {noLote > 0 && (
                              <div className={grade.passo}>
                                <BotaoIcone tom="secundario" icone="menos" rotulo={`Tirar 1 porção de ${nome}`} className={grade.menos} disabled={enviando} onClick={() => somar(cartao, -1)} />
                                <span id={idDaContagem} className="sr">{naSelecao}</span>
                                <button type="button" className={grade.contagem} disabled={enviando} title={`${naSelecao}. Toque para digitar a quantidade.`}
                                  aria-label={`Digitar a quantidade de ${nome}`} onClick={() => abrirDigitacao(cartao)}>
                                  <span aria-hidden="true">{noLote}</span>
                                </button>
                              </div>
                            )}
                          </li>
                        )
                      })}
                    </ul>
                  </div>
                ))}
              </div>
            )}
          </section>

          <div className={grade.colunaDoLote}>
            {revisando && <Modal titulo="Conferir produção" largura="680px" aoFechar={enviando ? undefined : () => setRevisando(false)}
              descricao="Confira as porções, a validade e o peso. Ao confirmar, o lote entra no estoque e as etiquetas ficam prontas."
              rodape={<>
                <Botao variante="texto" disabled={enviando} onClick={() => setRevisando(false)}>Voltar aos pratos</Botao>
                <Botao tipo="submit" form={ID_DO_LOTE} variante="primario" icone="check" disabled={enviando || semLote}>{rotuloDoConfirmar}</Botao>
              </>}>
            <form id={ID_DO_LOTE} className={grade.lote} aria-label="Lote de hoje" onSubmit={confirmar}>
              <p className={grade.resumoDoLote}>{plural(resumo.porcoes, 'porção', 'porções')} · {plural(resumo.pratos, 'prato', 'pratos')}</p>
              {semLote && <Vazio como="output" icone="package" titulo="O lote ficou vazio">Volte aos pratos para escolher o que foi produzido.</Vazio>}
              {erro && <p id="erro-da-producao" className={`${css.aviso} ${grade.aparecer}`} role="alert" tabIndex={-1}>{erro}</p>}
              {!semLote && (
                <ol className={grade.itens}>
                  {linhas.map((l, indice) => {
                    const prato = pratos.find((p) => p.sku === l.sku)
                    const porcoesDoPrato = prato?.porcoes ?? []
                    const nome = nomeDaLinha(l, pratos)
                    const faltaPorcao = porcoesDoPrato.length > 0 && !l.variacaoId
                    const sobra = sobraDaLinha(paraEnviar(l))
                    const campoComErro = erro ? CAMPO_DO_ERRO[erroDaLinha(paraEnviar(l, pratos))] : null
                    const validacao = (campo) => campoComErro === campo ? { 'aria-invalid': true, 'aria-describedby': 'erro-da-producao' } : {}
                    return (
                      <li key={l.id} className={grade.itemDoLote}>
                        {/* #2081 (A11): as porções à vista, ao lado do nome; validade e peso ficam em "Ajustar". */}
                        <div className={grade.porcoesDoItem}>
                          <CampoTexto disabled={enviando} inputMode="numeric" rotulo="Porções" aria-label={`Porções de ${nome}`} value={l.porcoes} onChange={mudar(l.id, 'porcoes')} {...validacao('porcoes')} />
                        </div>
                        {/* Abre sozinho quando o prato pede decisão dela ou quando o envio foi recusado. */}
                        <details open={faltaPorcao || !prato || ajustesAbertos[l.id] || undefined} onToggle={alternarAjustes(l.id)}>
                          <summary className={grade.resumoDoItem}>
                            <span className={css.numeroPrato}>{String(indice + 1).padStart(2, '0')}</span>
                            <span className={grade.textoDoItem}>
                              <strong className={grade.nomeDoItem}>{nome}</strong>
                              <span className={css.detalhe}>{resumoDaLinha(l, faltaPorcao)}</span>
                            </span>
                            <span className={grade.ajustar}>Ajustar<span className="sr"> validade e peso</span></span>
                          </summary>
                          <div className={grade.editorDoItem}>
                            {porcoesDoPrato.length > 0 && (
                              <CampoSelecao disabled={enviando} rotulo="Porção" aria-label={`Porção de ${prato.nome}`} value={l.variacaoId} onChange={escolherPorcao(l.id)} {...validacao('variacaoId')}
                                opcoes={[{ valor: '', rotulo: 'Escolha a porção' }, ...porcoesDoPrato.map((v) => ({ valor: v.id, rotulo: v.rotulo }))]} />
                            )}
                            <div className={grade.camposDoItem}>
                              <CampoTexto disabled={enviando} inputMode="numeric" rotulo="Validade (dias)" aria-label={`Validade em dias de ${nome}`} value={l.validadeDias} onChange={mudar(l.id, 'validadeDias')} {...validacao('validadeDias')} />
                            </div>
                            <div className={grade.chips} role="radiogroup" aria-label={`Validade de ${nome}`}>
                              {VALIDADES_RAPIDAS.map((dias) => (
                                <Chip key={dias} papel="escolha" reservarIcone disabled={enviando} ativo={String(l.validadeDias).trim() === String(dias)} onClick={() => definirValidade(l.id, dias)}>
                                  {dias} dias
                                </Chip>
                              ))}
                            </div>
                            <div className={grade.camposDoItem}>
                              <CampoTexto disabled={enviando} inputMode="numeric" rotulo="Peso de cada porção (g)" aria-label={`Peso de cada porção de ${nome}, em gramas`} placeholder="g por porção" value={l.pesoPorPorcaoG} onChange={mudar(l.id, 'pesoPorPorcaoG')} {...validacao('pesoPorPorcaoG')} />
                              <CampoTexto disabled={enviando} inputMode="numeric" rotulo="Peso real total (g)" aria-label={`Peso real total de ${nome}, em gramas`} placeholder="Opcional" value={l.pesoRealG} onChange={mudar(l.id, 'pesoRealG')} {...validacao('pesoRealG')} />
                            </div>
                            {sobra != null && <p className={css.detalhe}>{sobra < 0 ? 'Peso real menor que as porções' : `Sobra ${sobra} g`}</p>}
                            <div>
                              <Botao variante="texto" icone="lixeira" aria-label={`Tirar ${nome} do lote`} disabled={enviando} onClick={() => tirar(l.id)}>Tirar do lote</Botao>
                            </div>
                          </div>
                        </details>
                      </li>
                    )
                  })}
                </ol>
              )}
            </form>
            </Modal>}
          </div>
        </div>

        {/* #2439: "Lote a registrar" fica ao lado da grade no largo, sempre à vista; no estreito, é a barra fixa do rodapé. */}
        <aside ref={barraDoLote} tabIndex={-1} className={`${grade.barraDoLote} ${semLote ? grade.semNada : ''}`} aria-labelledby="titulo-do-lote">
          <h2 id="titulo-do-lote" className={grade.tituloDoLote}>
            <Icone nome="package" tamanho={20} />
            <span>Lote a registrar{!semLote && <span className={grade.itensDoLote}> · {plural(resumo.pratos, 'item', 'itens')}</span>}</span>
          </h2>
          {confirmandoLimpar ? (
            <>
              <p className={grade.resumoDoLote} role="alert">Tirar {linhas.length === 1 ? 'o prato' : `os ${linhas.length} pratos`} do lote?</p>
              <div className={grade.acoesDoLote}>
                <Botao variante="texto" onClick={() => setConfirmandoLimpar(false)}>Manter o lote</Botao>
                <Botao onClick={() => mexerNoLote(() => [])}>Sim, limpar</Botao>
              </div>
            </>
          ) : (
            <>
              {semLote ? (
                <span className={grade.loteVazio} aria-hidden="true"><Icone nome="package" tamanho={32} /></span>
              ) : (
                <ul className={grade.listaDoLote}>
                  {linhas.map((l) => (
                    <li key={l.id}><span>{nomeDaLinha(l, pratos)}</span><strong>{String(l.porcoes).trim() || '0'}</strong></li>
                  ))}
                </ul>
              )}
              <p className={grade.resumoDoLote} aria-live="polite">
                {semLote ? 'Lote vazio. Selecione os pratos que ficaram prontos.' : `No lote: ${plural(resumo.porcoes, 'porção', 'porções')} · ${plural(resumo.pratos, 'prato', 'pratos')}`}
              </p>
              <div className={grade.acoesDoLote}>
                {/* #2235 (banca T3-8): sem nada no lote, não há o que limpar. */}
                {!semLote && <Botao variante="texto" disabled={enviando} onClick={() => setConfirmandoLimpar(true)}>Limpar</Botao>}
                <Botao variante="primario" icone="check" disabled={semLote}
                  onClick={() => setRevisando(true)}>Conferir produção</Botao>
              </div>
              <p className={grade.notaDoLote}>O estoque será atualizado após a confirmação.</p>
            </>
          )}
        </aside>
      </div>

      {digitando && (
        <Modal titulo={`Quantas porções de ${nomeDoCartao(digitando.cartao)}?`} largura="360px" focarCampo aoFechar={() => setDigitando(null)}
          descricao="O número substitui o que está no lote. 0 tira o prato."
          rodape={<>
            <Botao variante="texto" onClick={() => setDigitando(null)}>Cancelar</Botao>
            <Botao variante="primario" icone="check" onClick={usarQuantidade}>Usar quantidade</Botao>
          </>}>
          <form onSubmit={(e) => { e.preventDefault(); usarQuantidade() }}>
            <CampoTexto rotulo="Porções" inputMode="numeric" autoComplete="off" enterKeyHint="done" value={digitando.texto} erro={digitando.erro}
              onChange={(e) => setDigitando({ ...digitando, texto: e.target.value, erro: undefined })} />
          </form>
        </Modal>
      )}
      {loteDaPrevia && <PreviaDasEtiquetas loteId={loteDaPrevia.loteId} codigo={loteDaPrevia.codigo} quantas={loteDaPrevia.etiquetas}
        impressao={impressao} aoFechar={fecharPrevia} />}
    </div>
  )
}
