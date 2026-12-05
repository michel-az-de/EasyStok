import { useEffect, useRef, useState } from 'react'
import { AlcaLargura } from '../../componentes/AlcaLargura'
import { AjusteLargura } from '../../componentes/AjusteLargura'
import { Icone } from '../../componentes/Icone'
import { Pilula } from '../../componentes/Pilula'
import { Botao } from '../../componentes/Botao'
import { useAcoes, useAtendimento, useCatalogo } from '../../aplicacao/contextos'
import { useAcaoDisponivel } from '../../aplicacao/useAcaoDisponivel'
import { useEscape } from '../../hooks/useEscape'
import { abrirSecao } from '../../hooks/useRecolhido'
import { adicionaisDoItem, contarDisponiveis, ehNovidade, estaEmValidacao, itensAtivos, itensRemovidos, situacaoDoItem } from '../../dominio/cardapio'
import { aceitaFormato, canalDaConversa, motivoDeFormato } from '../../dominio/canal'
import { permissaoDeEscrita } from '../../dominio/janela'
import { mensagemDaFotoDoItem } from '../../dominio/vitrineCardapio'
import { moeda } from '../../dominio/formato'
import { agruparPorLinha, chaveDaLinha, comandaTravada, itensDetalhados, numeroDaComanda } from '../../dominio/pedido'
import { totalDaVenda } from '../../dominio/resumoAtendimento'
import { diferencaAposPagamento } from '../../dominio/pagamento'
import { primeiroNome } from '../../dominio/mensagem'
import { LINHA_COMANDA_TRAVADA } from '../../dominio/resumoPedido'
import { EscolhaDoCardapio, FotoDoItem, PorCategoria, SituacaoQueMudaAVenda } from './EscolhaDoCardapio'
import { EditorItemCardapio } from './EditorItemCardapio'
import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import css from './cardapio.module.css'

// #1474: largura em que nome, porção, preço e o botão de foto cabem sem espremer o nome.
const LARGURA_MINIMA = 440

const PAPEIS = [
  { id: 'escolher', rotulo: 'Anotar no pedido' },
  { id: 'gerir', rotulo: 'Gerir o dia' },
]

// O cartãozinho de 64 px que segue o dedo durante o arrasto (seção 9): só
// foto e nome, leve o bastante para acompanhar o ponteiro sem travar.
export function CartaoArrasto({ item }) {
  return (
    <div className={css.cartaoArrasto}>
      <FotoDoItem item={item} />
      <span>{item.nome}</span>
    </div>
  )
}

// Papel 2: gerir o dia. Duas coisas diferentes, separadas de propósito: o saldo
// é quanto tem no congelador, a disponibilidade é se a casa vende isso hoje.
// Gerir o dia (US-020): além de saldo e disponibilidade (rodada 2), a dona
// inclui item, edita, marca novidade e tira do cardápio sem apagar
// histórico. RN-15: item recém-criado nasce em validação, com "Confirmar" e
// "Tirar" lado a lado — a decisão é sempre dela, nunca automática.
function Gerir({
  cardapio, removidos, linhas, adicionais, agora, aoAlternar, aoAjustar,
  aoAbrirNovo, aoAbrirEditar, aoTirar, aoRepor, aoConfirmarValidacao,
  podeEditar,
}) {
  return (
    <div className={css.gerir}>
      {podeEditar && <Botao variante="secundario" icone="mais" className={css.botaoNovoItem} onClick={aoAbrirNovo}>
        Incluir item novo
      </Botao>}

      <PorCategoria itens={cardapio}>
        {(itens) => (
          <ul className={css.gestao}>
            {itens.map((item) => {
              const situacao = situacaoDoItem(item)
              const novidade = ehNovidade(item, agora)
              return (
                <li key={item.sku} className={`${css.cartaoItem} ${situacao.vendavel ? '' : css.apagado}`}>
                  <FotoDoItem item={item} className={css.miniatura} />

                  <div className={css.corpoItem}>
                    <strong>
                      {item.nome}
                      {novidade && <Pilula tom="marca" fina>Novidade</Pilula>}
                      {estaEmValidacao(item) && <Pilula tom="aviso" fina>Em validação</Pilula>}
                    </strong>
                    <small>
                      {linhas[item.linha]?.rotulo} · {item.porcao} · {moeda(item.preco)}
                      <SituacaoQueMudaAVenda situacao={situacao} />
                    </small>
                    <small className={css.extras}>
                      {adicionaisDoItem(cardapio, adicionais, item.sku).map((a) => a.nome).join(' · ')
                        || 'Sem adicional'}
                    </small>
                    {podeEditar && estaEmValidacao(item) && (
                      <p className={css.avisoValidacao}>
                        Vendeu menos de duas vezes. Confirme se ele fica no cardápio ou tire.
                        <button type="button" className={css.linkValidacao} onClick={() => aoConfirmarValidacao(item.sku)}>
                          Confirmar no cardápio
                        </button>
                      </p>
                    )}
                  </div>

                  <div className={css.controles}>
                    <label className={css.chave}>
                      <input
                        type="checkbox"
                        checked={situacao.chave !== 'fora-do-dia'}
                        onChange={() => aoAlternar(item.sku)}
                      />
                      Hoje
                    </label>
                    {item.estoque != null ? <span className={css.saldo}>
                      <button
                        type="button"
                        onClick={() => aoAjustar(item.sku, -1)}
                        disabled={item.estoque === 0}
                      >
                        <Icone nome="menos" rotulo={'Tirar uma porção de ' + item.nome} />
                      </button>
                      <b>{item.estoque}</b>
                      <button type="button" onClick={() => aoAjustar(item.sku, 1)}>
                        <Icone nome="mais" rotulo={'Somar uma porção de ' + item.nome} />
                      </button>
                    </span> : <span className={css.semSaldo}>Sem controle de saldo</span>}
                    {podeEditar && <span className={css.acoesItem}>
                      <button type="button" onClick={() => aoAbrirEditar(item)}>
                        <Icone nome="lapis" rotulo={'Editar ' + item.nome} />
                      </button>
                      <button type="button" onClick={() => aoTirar(item.sku)}>
                        <Icone nome="x" rotulo={'Tirar ' + item.nome + ' do cardápio'} />
                      </button>
                    </span>}
                  </div>
                </li>
              )
            })}
          </ul>
        )}
      </PorCategoria>

      {podeEditar && removidos.length > 0 && (
        <details className={css.foraDoCardapio}>
          <summary>Fora do cardápio · {removidos.length}</summary>
          <ul className={css.gestao}>
            {removidos.map((item) => (
              <li key={item.sku} className={`${css.cartaoItem} ${css.apagado}`}>
                <FotoDoItem item={item} className={css.miniatura} />
                <div className={css.corpoItem}>
                  <strong>{item.nome}</strong>
                  <small>{linhas[item.linha]?.rotulo} · {item.porcao} · {moeda(item.preco)}</small>
                </div>
                <div className={css.controles}>
                  <Botao variante="texto" icone="undo-2" onClick={() => aoRepor(item.sku)}>
                    Repor no cardápio
                  </Botao>
                </div>
              </li>
            ))}
          </ul>
        </details>
      )}
    </div>
  )
}

// Rodapé fixo da comanda dentro do painel do cardápio (seção 3.1, pedido
// literal do dono: "quando adiciono um item do cardápio na comanda, eu não
// tenho uma visão do valor total nem da comanda"). Recolhido por padrão
// (total sempre à vista sem empurrar a lista de pratos), com "Ver itens" para
// conferir a comanda inteira sem fechar o cardápio. `aria-live` fala o nome
// do último prato somado porque quem está de olho na tela do cardápio,
// não na comanda, precisa ouvir a confirmação, não só ver o número mudar.
function RodapeComanda({ pedido, cardapio, linhas, nomeCliente }) {
  const { fonteApi } = useAtendimento()
  const [aberto, setAberto] = useState(false)
  const [eco, setEco] = useState('')
  const totalAnteriorRef = useRef(null)
  const [somaEmDestaque, setSomaEmDestaque] = useState(null)

  const itens = itensDetalhados(pedido, cardapio)
  // #2002 comanda-20: no pedido do EasyStok o total é o do servidor (frete e preço gravado), não a soma pelo cardápio de hoje.
  const total = totalDaVenda(pedido, cardapio)
  const qtdItens = itens.reduce((soma, linha) => soma + linha.qtd, 0)
  const grupos = agruparPorLinha(itens, linhas)
  // Mesmo cálculo de BlocoPedido.jsx (defeito c, decisão 23; a conta mora em
  // `dominio/pedido.js` pra não duplicar aqui e lá).
  const diferencaPosPagamento = diferencaAposPagamento(pedido, cardapio)

  useEffect(() => {
    const anterior = totalAnteriorRef.current
    totalAnteriorRef.current = total
    if (anterior == null || total <= anterior) return
    setSomaEmDestaque(total - anterior)
    const t = setTimeout(() => setSomaEmDestaque(null), 600)
    return () => clearTimeout(t)
  }, [total])

  useEffect(() => {
    const ultimo = itens.at(-1)
    if (!ultimo) return
    setEco(`${ultimo.produto?.nome ?? 'Item'} no pedido. Total ${moeda(total)}.`)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [qtdItens])

  if (qtdItens === 0) return null
  const numero = numeroDaComanda(pedido, { fonteApi })

  return (
    <div className={css.rodapeComanda}>
      <button
        type="button"
        className={css.rodapeResumo}
        aria-expanded={aberto}
        onClick={() => setAberto((v) => !v)}
      >
        <span className={css.rodapeTitulo}>
          {/* #1587: de quem é a comanda, sempre à vista (o painel não fecha ao trocar de conversa). */}
          Pedido{nomeCliente ? ` de ${nomeCliente}` : ''} · {numero ? `Nº ${numero}` : 'rascunho'} · {qtdItens} {qtdItens === 1 ? 'item' : 'itens'}
        </span>
        <span className={`${css.rodapeTotal} ${somaEmDestaque ? css.rodapeTotalSomando : ''}`}>
          {somaEmDestaque != null && <b className={css.rodapeSoma}>+ {moeda(somaEmDestaque)}</b>}
          {moeda(total)}
        </span>
        <Icone nome="chevron-up" tamanho={20} rotulo={aberto ? 'Recolher itens do pedido' : 'Ver itens do pedido'} />
      </button>

      {diferencaPosPagamento > 0 && (
        <p className={css.rodapeAcrescimo} role="alert">
          <Icone nome="alerta" /> Acréscimo a cobrar <b>{moeda(diferencaPosPagamento)}</b>
        </p>
      )}

      {aberto && (
        <div className={css.rodapeItens}>
          {grupos.map((grupo) => (
            <div key={grupo.chave}>
              <span>{grupo.rotulo}</span>
              <ul>
                {grupo.itens.map((linha) => (
                  <li key={chaveDaLinha(linha)}>
                    <span>{linha.qtd}× {linha.produto?.nome}</span>
                    <span>{moeda((linha.produto?.preco ?? 0) * linha.qtd)}</span>
                    {linha.obs && <span className={css.rodapeObs}>{linha.obs}</span>}
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </div>
      )}

      <p className="sr" aria-live="polite">{eco}</p>
    </div>
  )
}

// Cardápio como painel lateral, ancorado à Ficha (seção 9: "o 'janela' da fala
// do dono"). Deixa de tampar a tela porque ela consulta o cardápio enquanto lê
// a conversa: sem cortina, sem <dialog>, o resto da tela continua clicável.
export function PainelCardapio({
  pedido, aoEscolher, aoAjustar, aoFechar, largura: larguraGuardada, ladoDoBalcao = false, aoRedimensionar,
  larguraMaxima = 600, amplo = false, aoAlternarAmplo, aoTrocarLado,
}) {
  // #1474: largura guardada de antes (320 a 400) espremia o nome do prato; o mínimo agora é 440.
  const largura = Math.max(larguraGuardada ?? LARGURA_MINIMA, LARGURA_MINIMA)
  const { cardapio, linhas, adicionais, canais } = useCatalogo()
  const { agora, selecionada, fonteApi } = useAtendimento()
  const {
    alternarDisponibilidade, ajustarSaldo,
    alternarRemocaoItemCardapio, confirmarValidacaoItem, enviarMidia,
  } = useAcoes()
  const [papel, setPapel] = useState('escolher')
  // #1474 (R2): a aba "Gerir o dia" só aparece quando a ação está ligada (#1241 ligou no modo API);
  // ação não ligada some em vez de só avisar.
  const podeGerir = useAcaoDisponivel()('alternarDisponibilidade')
  const acesso = useAcessoModulos()
  const podeEditar = !fonteApi || acesso.acoes.editarCardapio === true
  const papeis = podeGerir ? PAPEIS : PAPEIS.filter((p) => p.id !== 'gerir')
  const [modal, setModal] = useState(null)
  const [enviandoSku, setEnviandoSku] = useState(null)
  const [enviadoSku, setEnviadoSku] = useState(null)
  // Falha do envio de foto (#1587), com a conversa em que aconteceu: não segue para a próxima.
  const [falhaFoto, setFalhaFoto] = useState(null)
  // #1587: o painel não é modal e o "+" soma na conversa selecionada NAQUELE instante. O nome
  // do cliente fica no cabeçalho e no rodapé, para a troca de conversa não passar em silêncio.
  const nomeCliente = selecionada?.nome ? primeiroNome(selecionada.nome) : ''
  const travada = comandaTravada(pedido, { fonteApi })
  const fecharRef = useRef(null)
  const buscaRef = useRef(null)
  const focoAnterior = useRef(null)

  useEscape(!modal, aoFechar)

  useEffect(() => {
    focoAnterior.current = document.activeElement
    const focoInicial = buscaRef.current ?? fecharRef.current
    focoInicial?.focus()
    return () => {
      if (focoAnterior.current?.isConnected) focoAnterior.current.focus()
      else {
        const comanda = document.getElementById('comanda-pedido')
        comanda?.focus({ preventScroll: true })
        comanda?.scrollIntoView({ block: 'start' })
      }
    }
  }, [])

  const temPedido = Boolean(pedido)
  useEffect(() => {
    if (!temPedido) return
    // Seção 3.1: abrir o cardápio rola a Ficha até a comanda, pra ela ficar
    // ao lado do painel em vez de escondida acima da dobra. `id` compartilhado
    // por atributo (não por import) porque cardápio e ficha-cliente são
    // features separadas — a fronteira de camadas não deixa uma importar a
    // outra, então o encontro é só no DOM, como o resto do arrasto já faz.
    // #1442: a comanda pode estar recolhida na Ficha; abre e rola depois que
    // ela volta ao layout.
    abrirSecao('comanda')
    const reduzMovimento = window.matchMedia('(prefers-reduced-motion: reduce)').matches
    const rolar = setTimeout(() => document.getElementById('comanda-pedido')
      ?.scrollIntoView({ behavior: reduzMovimento ? 'auto' : 'smooth', block: 'nearest' }))
    return () => {
      clearTimeout(rolar)
    }
  }, [temPedido])

  const ativos = itensAtivos(cardapio)
  const removidos = itensRemovidos(cardapio)
  const noDia = contarDisponiveis(ativos)

  // Mesma regra da galeria (PainelGaleria.jsx): canal que aceita foto, janela aberta e, no modo
  // API, só o WhatsApp tem envio de foto. O motivo vai no title do botão desabilitado.
  const canal = canalDaConversa(canais, selecionada)
  const escrita = permissaoDeEscrita(selecionada, agora, canal)
  let motivoFoto = null
  if (!escrita.pode) motivoFoto = escrita.motivo?.detalhe ?? 'Conversa sem envio agora.'
  else if (!aceitaFormato(canal, 'foto')) motivoFoto = motivoDeFormato(canal, 'foto')
  else if (fonteApi && selecionada?.canal !== 'WhatsApp') motivoFoto = `${selecionada?.canal} ainda não recebe foto pelo EasyStok.`

  async function enviarFoto(item) {
    const mensagem = mensagemDaFotoDoItem(item)
    if (!mensagem || !selecionada) return
    setEnviandoSku(item.sku)
    setFalhaFoto(null)
    const enviado = await enviarMidia(selecionada.id, mensagem)
    setEnviandoSku(null)
    if (enviado === false) { setFalhaFoto({ sku: item.sku, conversaId: selecionada.id }); return }
    setEnviadoSku(item.sku)
    setTimeout(() => setEnviadoSku((atual) => (atual === item.sku ? null : atual)), 1400)
  }

  const envioDeFoto = selecionada
    ? {
      pode: !motivoFoto, motivo: motivoFoto, enviando: enviandoSku, enviado: enviadoSku, enviar: enviarFoto,
      falhou: falhaFoto?.conversaId === selecionada.id ? falhaFoto.sku : null,
    }
    : null

  // #3322: a alça e o botão Largura usam os mesmos limites e a mesma função.
  const limitesLargura = { min: LARGURA_MINIMA, max: larguraMaxima, padrao: Math.min(460, larguraMaxima) }

  return (
    <aside
      className={`${css.painel} ${ladoDoBalcao ? css.painelDoBalcao : ''}`}
      aria-label="Cardápio de hoje"
      style={{ width: `${largura}px` }}
    >
      <AlcaLargura
        rotulo="Redimensionar painel do cardápio"
        valor={largura}
        min={LARGURA_MINIMA}
        max={larguraMaxima}
        padrao={limitesLargura.padrao}
        invertida={!ladoDoBalcao}
        aoMudar={aoRedimensionar}
      />

      <div className={css.corpoPainel}>
        <header className={css.cabecalhoPainel}>
          <div>
            <h2>{travada && papel === 'escolher' ? 'Consulta do cardápio' : 'Cardápio de hoje'}</h2>
            {nomeCliente && <p className={css.donoDaComanda} aria-live="polite">Pedido de <b>{nomeCliente}</b></p>}
            <p className={css.subPainel}>{noDia} de {ativos.length} itens no dia.</p>
            {papel === 'escolher' && !travada && <p className={css.subPainel}>Busque um prato e escolha a porção para adicionar ao pedido.</p>}
          </div>
          <div className={css.ferramentasPainel}>
            <AjusteLargura nome="do cardápio" valor={largura} {...limitesLargura} aoMudar={aoRedimensionar} />
            {/* #1806: lado e tamanho do painel, lembrados por aparelho. Só ícone para caber nos
                440 px do painel ao lado do título; o nome vai no aria-label e no title. */}
            {aoTrocarLado && (
              <button
                type="button"
                className={css.fechar}
                aria-label={`Mover o cardápio para a ${ladoDoBalcao ? 'direita, sobre o Resumo' : 'esquerda, sobre o Balcão'}`}
                title={ladoDoBalcao ? 'Mover para a direita' : 'Mover para a esquerda'}
                onClick={aoTrocarLado}
              >
                <Icone nome="trocarLado" />
              </button>
            )}
            {aoAlternarAmplo && (
              <button
                type="button"
                className={css.fechar}
                aria-label={`${amplo ? 'Reduzir' : 'Ampliar'} o cardápio`}
                title={amplo ? 'Reduzir' : 'Ampliar'}
                onClick={aoAlternarAmplo}
              >
                <Icone nome={amplo ? 'reduzir' : 'ampliar'} />
              </button>
            )}
            <button type="button" ref={fecharRef} className={css.fechar} aria-label="Fechar cardápio" title="Fechar cardápio" onClick={aoFechar}>
              <Icone nome="fechar" />
            </button>
          </div>
        </header>
        {/* #1587 e #2634: pedido já criado não soma nem tira por aqui. O motivo vem antes dos pratos,
            à vista de quem abriu "Ver cardápio"; o `title` de cada prato não aparece no toque. */}
        {papel === 'escolher' && travada && <output className={css.comandaTravada}>{LINHA_COMANDA_TRAVADA}</output>}

        {/* Botão de alternância em vez do padrão ARIA de aba: aba promete
            navegação por seta, e prometer teclado que não existe é pior que
            não prometer. */}
        {papeis.length > 1 && (
          <fieldset className={css.papeis}>
            <legend className="sr">O que fazer no cardápio</legend>
            {papeis.map((p) => (
              <button
                type="button"
                key={p.id}
                aria-pressed={papel === p.id}
                className={`${css.papel} ${papel === p.id ? css.papelAtivo : ''}`}
                onClick={() => setPapel(p.id)}
              >
                {p.id === 'escolher' && travada ? 'Consultar pratos' : p.rotulo}
              </button>
            ))}
          </fieldset>
        )}

        {/* #3536: busca, categorias e escolha moram no componente compartilhado; "Gerir o dia" usa a mesma busca. */}
        <EscolhaDoCardapio
          pedido={pedido}
          aoEscolher={aoEscolher}
          aoAjustar={aoAjustar}
          arrastavel
          envioDeFoto={envioDeFoto}
          podeGerir={podeGerir}
          refDaBusca={buscaRef}
          aoEditar={podeEditar ? (item) => setModal({ modo: 'editar', item }) : undefined}
          acaoSemItens={podeEditar && <Botao variante="primario" onClick={() => setModal({ modo: 'novo' })}>Incluir item novo</Botao>}
        >
          {papel === 'gerir' ? (visiveis) => podeGerir && (
            <Gerir
              podeEditar={podeEditar}
              cardapio={visiveis}
              removidos={removidos}
              linhas={linhas}
              adicionais={adicionais}
              agora={agora}
              aoAlternar={alternarDisponibilidade}
              aoAjustar={ajustarSaldo}
              aoAbrirNovo={() => setModal({ modo: 'novo' })}
              aoAbrirEditar={(item) => setModal({ modo: 'editar', item })}
              aoTirar={(sku) => alternarRemocaoItemCardapio(sku, agora)}
              aoRepor={(sku) => alternarRemocaoItemCardapio(sku, agora)}
              aoConfirmarValidacao={confirmarValidacaoItem}
            />
          ) : null}
        </EscolhaDoCardapio>

        {/* `cardapio` cheio (não só `ativos`) de propósito: um item já anotado
            na comanda continua precificando certo mesmo depois de tirado do
            cardápio (RN de não apagar histórico). */}
        {papel === 'escolher' && pedido && <RodapeComanda pedido={pedido} cardapio={cardapio} linhas={linhas} nomeCliente={nomeCliente} />}
      </div>

      {modal && (
        <EditorItemCardapio
          // #3518: um editor por prato, para o id nunca ser o de outro.
          key={modal.modo === 'editar' ? modal.item.sku : 'novo'}
          item={modal.modo === 'editar' ? modal.item : null}
          aoFechar={() => setModal(null)}
        />
      )}
    </aside>
  )
}
