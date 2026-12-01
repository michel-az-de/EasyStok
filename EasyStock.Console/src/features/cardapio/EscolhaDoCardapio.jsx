import { useEffect, useState } from 'react'
import { useDraggable } from '@dnd-kit/core'
import { EsqueletoDeLista } from '../../componentes/Esqueleto'
import { Icone } from '../../componentes/Icone'
import { MarcaIcone } from '../../componentes/MarcaIcone'
import { Pilula } from '../../componentes/Pilula'
import { Vazio } from '../../componentes/Vazio'
import { Botao } from '../../componentes/Botao'
import { BotaoIcone } from '../../componentes/BotaoIcone'
import { useAcoes, useAtendimento, useCatalogo } from '../../aplicacao/contextos'
import { lerFichaDoPrato } from '../../aplicacao/edicaoCardapio'
import {
  adicionaisDoItem, alternativasPara, ehNovidade, itensAtivos, porcaoDoToque, produtoDaPorcao, situacaoDoItem,
} from '../../dominio/cardapio'
import { cartaDoItem } from '../../dominio/arteCardapio'
import { agruparApresentacoes } from '../../dominio/apresentacoesDoCardapio'
import { itemDoEstado, opcoesDoCartao } from '../../dominio/opcoesDoCartao'
import { SEM_CATEGORIA, agruparPorCategoria, filtrarCardapio, fotoDoItem } from '../../dominio/vitrineCardapio'
import { moeda } from '../../dominio/formato'
import { chaveDoToque, comandaTravada, quantidadeNoPedido } from '../../dominio/pedido'
import { FOTO_NAO_ENVIADA } from '../../dominio/anexos'
import { LINHA_COMANDA_TRAVADA } from '../../dominio/resumoPedido'
import css from './cardapio.module.css'
import cart from './cartoes.module.css'

// Dois papéis na mesma janela, porque são a mesma conversa com o cardápio: ela
// abre para anotar o pedido e descobre ali que acabou, ou abre para acertar o
// dia e já anota. Obrigar a fechar uma tela para abrir outra é o rodeio que ela
// odeia (áudio 03).
// Só o estado que muda a venda vira texto colorido. Saldo folgado não precisa
// de marca: o número já está no contador de Gerir o dia.
const PEDE_ACAO = new Set(['esgotado', 'fora-do-dia', 'pouco'])

// O estado do item, escrito só quando muda a venda. Vale para a escolha e para o "Gerir o dia".
export function SituacaoQueMudaAVenda({ situacao, separador = ' · ' }) {
  return PEDE_ACAO.has(situacao.chave) && <b className={css[situacao.tom]}>{separador}{situacao.rotulo}</b>
}

// Foto real do item (#1448), a mesma da vitrine. Sem foto, ou se ela não carregar, a carta
// desenhada: honesta, parece arte de cardápio e não finge ser fotografia.
export function FotoDoItem({ item, className, alt = '', tamanho }) {
  const foto = fotoDoItem(item)
  const [falhou, setFalhou] = useState(null)
  const usarFoto = foto && falhou !== foto
  return (
    <img
      className={className}
      src={usarFoto ? foto : cartaDoItem(item)}
      alt={alt}
      width={tamanho} height={tamanho}
      onError={usarFoto ? () => setFalhou(foto) : undefined}
    />
  )
}

function FichaDoItem({ item, adicionais, linhas, aoEditar }) {
  const { fonteApi } = useAtendimento()
  const [detalhe, setDetalhe] = useState(null)
  const [erro, setErro] = useState(null)
  const [tentativa, setTentativa] = useState(0)
  useEffect(() => {
    if (!fonteApi) return undefined
    let vivo = true
    lerFichaDoPrato(item.sku).then((d) => { if (vivo) { setDetalhe(d); setErro(null) } })
      .catch((e) => { if (vivo) setErro(e.message) })
    return () => { vivo = false }
  }, [fonteApi, item, tentativa])
  return (
    <div className={css.ficha}>
      {(detalhe?.descricao || item.descricao) && <p className={css.descricaoPrato}>{detalhe?.descricao || item.descricao}</p>}
      {fonteApi && !detalhe && !erro && <EsqueletoDeLista linhas={3} altura="var(--e-5)">Consultando informações do prato…</EsqueletoDeLista>}
      {erro && <p role="alert">{erro} <Botao variante="texto" onClick={() => setTentativa((v) => v + 1)}>Tentar de novo</Botao></p>}
      <dl className={css.dados}>
        <div><dt>Como sai</dt><dd>{linhas[item.linha]?.dica}</dd></div>
        {detalhe && <>
          <div><dt>Ingredientes</dt><dd>{detalhe.ingredientes || 'Ainda não informados'}</dd></div>
          <div><dt>Alérgenos</dt><dd>{detalhe.alergenos || 'Não informados. Confirme com a cozinha.'}</dd></div>
          <div><dt>Preparo</dt><dd>{detalhe.tempoPreparoMinutos ? `${detalhe.tempoPreparoMinutos} minutos` : 'Tempo padrão da loja'}</dd></div>
          {item.linha === 'casa' && <div><dt>Em casa</dt><dd>{detalhe.instrucaoFinalizacao || 'Instruções ainda não cadastradas'}</dd></div>}
        </>}
        <div>
          <dt>Adicionais</dt>
          <dd>
            {adicionais.length === 0
              ? 'Nenhum para este item'
              : adicionais.map((a) => a.nome + ' ' + moeda(a.preco)).join(' · ')}
          </dd>
        </div>
      </dl>
      {aoEditar && <Botao variante="texto" icone="lapis" onClick={() => aoEditar(item)}>Editar prato e fotos</Botao>}
    </div>
  )
}

// O arrasto só existe para quem tem um DndContext em volta (#3536). É um componente por linha,
// porque `useDraggable` precisa de ordem de hooks estável quando a lista muda de tamanho.
function BotaoArrastavel({ arrasto, ...botao }) {
  const { attributes, listeners, setNodeRef, isDragging } = useDraggable(arrasto)
  return (
    <button
      type="button"
      ref={setNodeRef}
      {...botao}
      style={isDragging ? { opacity: 0.5 } : undefined}
      {...listeners}
      {...attributes}
    />
  )
}

function BotaoDaLinha({ arrasto, ...botao }) {
  return arrasto ? <BotaoArrastavel arrasto={arrasto} {...botao} /> : <button type="button" {...botao} />
}

function ItemEscolher({
  item, situacao, quantos, alternativas, linhas, adicionais, cardapio, novidade, aoEscolher, aoAjustar, envioDeFoto,
  podeGerir, naComanda, aoEditar, travada, arrastavel, semDestino, compacto = false,
}) {
  const [detalheAberto, setDetalheAberto] = useState(false)
  // M1.4b (#1531): prato com porções. O toque (e o arrasto) soma a porção padrão; cada porção tem
  // o seu botão, com o preço dela, e a esgotada não entra.
  const porcoes = item.porcoes ?? []
  const padrao = porcaoDoToque(item)
  const doToque = porcoes.length > 0 ? (padrao ? produtoDaPorcao(item, padrao) : null) : item

  return (
    <li className={`${css.itemVenda} ${compacto ? css.apresentacao : ''} ${compacto && detalheAberto ? css.apresentacaoAberta : ''} ${situacao.vendavel ? '' : css.apagado}`}>
      {/* `.linhaComAjuste` só existe pra por o "−" ao LADO do <button> da
          linha, nunca dentro dele: HTML não aceita botão dentro de botão (o
          navegador reparenta e quebra o clique). Os dois são irmãos que
          dividem a largura da linha (seção 3.1). */}
      <div className={css.linhaComAjuste}>
        <BotaoDaLinha
          arrasto={arrastavel ? {
            id: 'prato-' + item.sku,
            data: { type: 'prato', item: doToque ?? item },
            disabled: !situacao.vendavel || !doToque || travada || semDestino,
          } : null}
          className={css.linha}
          aria-label={compacto ? `Somar ${item.nome} no pedido` : undefined}
          disabled={!situacao.vendavel || !doToque || travada || semDestino}
          title={travada ? LINHA_COMANDA_TRAVADA : undefined}
          onClick={() => aoEscolher(doToque)}
        >
          {!compacto && <FotoDoItem item={item} className={css.foto} tamanho={72} />}
          {/* Sete itens viravam sete manchas de cor. O estado do item é
              texto na segunda linha, e só aparece quando muda a venda. */}
          <span className={css.nome}>
            {compacto ? item.porcao : item.nome}
            {novidade && <Pilula tom="marca" fina>Novidade da casa</Pilula>}
            <small>
              {[!compacto && linhas[item.linha]?.rotulo, !compacto && item.porcao].filter(Boolean).join(' · ')}
              <SituacaoQueMudaAVenda situacao={situacao} separador={compacto ? '' : ' · '} />
            </small>
          </span>
          {/* #3537 F8a: o preço é o do que o "+" ao lado soma (a porção do toque), não o do prato. */}
          <span className={css.preco}>{moeda(doToque?.preco ?? item.preco)}</span>
          {!travada && (
            <span className={css.somar}>
              <Icone nome="mais" rotulo={`Somar ${item.nome} no pedido${arrastavel ? ', ou arrastar até o pedido' : ''}`} />
            </span>
          )}
        </BotaoDaLinha>

        {/* Pílula "N na comanda" + "−" (seção 3.1): desfazer um toque errado
            sem sair do cardápio. Fora do botão da linha (largura própria,
            nunca por cima dele), então nunca disputa espaço com nome/preço
            nem depende de posição absoluta pra não se sobrepor. */}
        {quantos > 0 && porcoes.length === 0 && (
          <div className={css.ajusteNaLinha}>
            <span className={css.contagem}>{quantos} no pedido</span>
            {!travada && (
              <button
                type="button"
                className={css.botaoMenosCardapio}
                disabled={semDestino}
                onClick={() => aoAjustar(item.sku, -1)}
              >
                <Icone nome="menos" rotulo={'Tirar uma unidade de ' + item.nome} />
              </button>
            )}
          </div>
        )}

      </div>

      {porcoes.length > 0 && (
        <ul className={css.porcoesVenda} aria-label={'Porções de ' + item.nome}>
          {porcoes.map((p) => {
            const produto = produtoDaPorcao(item, p)
            const qtd = naComanda(produto.sku)
            return (
              <li key={p.id} className={css.linhaPorcao}>
                <button
                  type="button"
                  className={css.botaoPorcao}
                  disabled={!situacao.vendavel || !p.disponivel || travada || semDestino}
                  title={travada ? LINHA_COMANDA_TRAVADA : undefined}
                  onClick={() => aoEscolher(produto)}
                >
                  <span className={css.nome}>
                    {p.rotulo}
                    <small>{p.disponivel ? (p.padrao ? 'padrão' : '') : 'esgotada'}</small>
                  </span>
                  <span className={css.preco}>{moeda(p.preco)}</span>
                  {qtd === 0 && p.disponivel && !travada && <Icone nome="mais" rotulo={`Somar ${item.nome} ${p.rotulo} no pedido`} />}
                </button>
                {qtd > 0 && (
                  <div className={css.ajusteNaLinha}>
                    <span className={css.contagem}>{qtd} no pedido</span>
                    {!travada && (
                      <button type="button" className={css.botaoMenosCardapio} disabled={semDestino} onClick={() => aoAjustar(produto.sku, -1)}>
                        <Icone nome="menos" rotulo={`Tirar uma unidade de ${item.nome} ${p.rotulo}`} />
                      </button>
                    )}
                  </div>
                )}
              </li>
            )
          })}
        </ul>
      )}

      {/* O erro caro não é o item acabar, é a conversa morrer em "não tem".
          A alternativa nasce junto com a má notícia. */}
      {alternativas.length > 0 && (
        <p className={css.alternativa}>
          {situacao.chave === 'fora-do-dia'
            ? (podeGerir ? 'Você tirou do dia. Ligue de volta em Gerir o dia, ou ofereça: ' : 'Fora do dia. Ofereça: ')
            : 'Sem saldo, mas ainda vende. No lugar dele: '}
          {alternativas.map((a) => a.nome).join(' ou ')}.
        </p>
      )}

      <div className={css.acoesConsulta}>
        <button type="button" className={css.consultar} aria-label={compacto ? `Ingredientes e detalhes de ${item.nome}` : undefined} aria-expanded={detalheAberto} onClick={() => setDetalheAberto((aberto) => !aberto)}>
          <MarcaIcone nome="informacao" tamanho={20} /> <span className={compacto ? 'sr' : undefined}>Ingredientes e detalhes</span>
        </button>
        {envioDeFoto && fotoDoItem(item) && (
          <button type="button" className={css.enviarFoto}
            disabled={!envioDeFoto.pode || envioDeFoto.enviando !== null}
            title={envioDeFoto.motivo ?? 'Enviar a foto ao cliente'}
            aria-label={rotuloDoEnvio(envioDeFoto, item)} onClick={() => envioDeFoto.enviar(item)}>
            <Icone nome={envioDeFoto.enviado === item.sku ? 'check' : 'imagem'} />
            <span className={compacto ? 'sr' : undefined}>{envioDeFoto.enviando === item.sku ? 'Enviando…' : envioDeFoto.enviado === item.sku ? 'Foto enviada' : 'Enviar foto'}</span>
          </button>
        )}
        {/* #1587: a falha fica escrita junto do botão; antes ele só voltava a "Enviar foto". */}
        {envioDeFoto?.falhou === item.sku && <p className={css.falhaFoto} role="alert">{FOTO_NAO_ENVIADA}</p>}
      </div>
      {detalheAberto && <FichaDoItem
          item={item}
          linhas={linhas}
          aoEditar={aoEditar}
          adicionais={adicionaisDoItem(cardapio, adicionais, item.sku)}
        />}
    </li>
  )
}

// #3537 F10b: o saldo do prato em palavra curta, só com o dado que a API traz (`estoque`, de `estoqueAtual`).
function textoDeDisponibilidade(situacao, item) {
  if (situacao.chave === 'fora-do-dia') return 'Fora do dia'
  if (situacao.chave === 'esgotado') return 'Esgotado, mas ainda vende'
  if (item.estoque == null) return 'Disponível'
  if (situacao.chave === 'pouco') return `Só ${item.estoque} ${item.estoque === 1 ? 'restante' : 'restantes'}`
  return `Disponível · ${item.estoque}`
}

function CartaoDoPrato({ itens, nome, cardapio, linhas, adicionais, naComanda, novidade, aoEscolher, aoAjustar, aoEditar, travada, semDestino }) {
  const [aberto, setAberto] = useState(false)
  const [item] = itens
  const doEstado = itemDoEstado(itens)
  const situacao = situacaoDoItem(doEstado)
  const opcoes = opcoesDoCartao(itens)
  // RN-48: o esgotado avisa e sugere outro prato, mas continua vendendo.
  // Em apresentações agrupadas cada SKU tem o seu saldo: a alternativa vem do SKU que esgotou (#3537 F10d1).
  const alternativas = itens.flatMap((i) => {
    const s = situacaoDoItem(i)
    const alt = s.chave === 'esgotado' || s.chave === 'fora-do-dia' ? alternativasPara(cardapio, i.sku) : []
    return alt.length ? [{ de: itens.length > 1 ? i.porcao : null, alt }] : []
  })
  return (
    <li data-prato className={`${cart.cartao} ${aberto ? cart.aberto : ''} ${situacao.vendavel ? '' : cart.apagado}`}>
      <FotoDoItem item={item} className={cart.foto} tamanho={56} />
      <div className={cart.corpo}>
        <h4 className={cart.nome}>{nome}{novidade && <Pilula tom="marca" fina>Novidade</Pilula>}</h4>
        <span className={`${cart.disp} ${css[situacao.tom]}`}>{textoDeDisponibilidade(situacao, doEstado)}</span>
      </div>
      <button type="button" className={cart.detalhes} aria-label={`Ingredientes e detalhes de ${nome}`} aria-expanded={aberto} title="Ingredientes e detalhes" onClick={() => setAberto((v) => !v)}>
        <MarcaIcone nome="informacao" tamanho={20} />
      </button>
      <div className={cart.capsulas} role="group" aria-label={'Porções de ' + nome}>
        {opcoes.map((o) => {
          const qtd = naComanda(o.produto.sku)
          const fora = !o.situacao.vendavel || !o.livre || travada || semDestino
          const rotulo = [nome, o.rotulo].filter(Boolean).join(' ')
          return (
            <span key={o.chave} data-capsula className={`${cart.capsula} ${qtd > 0 ? cart.comQtd : ''}`}>
              <button type="button" className={cart.somar} disabled={fora} title={travada ? LINHA_COMANDA_TRAVADA : undefined}
                aria-label={`Somar ${rotulo}, ${moeda(o.preco)}${o.aviso ? `, ${o.aviso}` : ''}${qtd > 0 ? `, ${qtd} no pedido` : ''}`} onClick={() => aoEscolher(o.produto)}>
                {o.rotulo && <span>{o.rotulo}</span>}
                <b>{moeda(o.preco)}</b>
                {o.aviso && <small>{o.aviso}</small>}
                {qtd > 0 ? <span className={cart.qtd}>{qtd}</span> : !fora && <span className={cart.mais}><Icone nome="mais" /></span>}
              </button>
              {qtd > 0 && !travada && (
                <BotaoIcone className={cart.tirar} icone="menos" rotulo={`Tirar uma unidade de ${rotulo}`} disabled={semDestino} onClick={(e) => {
                  // Tirar a última unidade some com este botão: o foco vai ao somar da mesma cápsula (F10d4).
                  const somar = qtd === 1 ? e.currentTarget.closest('[data-capsula]')?.querySelector('button') : null
                  aoAjustar(o.produto.sku, -1)
                  somar?.focus()
                }} />
              )}
            </span>
          )
        })}
      </div>
      {alternativas.map((a) => <p key={a.de ?? 'prato'} className={cart.alternativa}>{a.de ? `No lugar de ${a.de}: ` : 'No lugar dele: '}{a.alt.map((x) => x.nome).join(' ou ')}.</p>)}
      {aberto && <div className={cart.ficha}>{itens.map((i) => {
        const ficha = <FichaDoItem key={i.sku} item={i} linhas={linhas} aoEditar={aoEditar} adicionais={adicionaisDoItem(cardapio, adicionais, i.sku)} />
        // Agrupado: cada ficha diz de qual tamanho é (#3537 F10d3).
        return itens.length > 1
          ? <section key={i.sku} role="group" aria-label={`Ficha de ${i.porcao}`}><h5 className={cart.nome}>{i.porcao}</h5>{ficha}</section>
          : ficha
      })}</div>}
    </li>
  )
}

function rotuloDoEnvio(envioDeFoto, item) {
  if (envioDeFoto.enviando === item.sku) return 'Enviando a foto de ' + item.nome
  if (envioDeFoto.enviado === item.sku) return 'Foto de ' + item.nome + ' enviada'
  return 'Enviar a foto de ' + item.nome + ' ao cliente'
}

// Grupos pela categoria da vitrine (#1448): 43 itens em lista corrida não se
// leem. O título do grupo é texto, sem caixa: a hierarquia vem da tipografia.
// Cardápio sem categoria nenhuma (a massa de demonstração) é uma lista só, sem título "Outros".
export function PorCategoria({ itens, children }) {
  const grupos = agruparPorCategoria(itens)
  if (grupos.length === 1 && grupos[0].categoria === SEM_CATEGORIA) return children(grupos[0].itens)
  return grupos.map((grupo) => (
    <section key={grupo.categoria} className={css.grupo} aria-label={grupo.categoria}>
      <h3 className={css.categoria}>
        {grupo.categoria} <span>{grupo.itens.length}</span>
      </h3>
      {children(grupo.itens)}
    </section>
  ))
}

// Papel 1: anotar. Um toque soma na comanda, sem passo intermediário. Item
// esgotado continua vendendo (D7 e RN-48), item fora do dia não: quem desligou
// foi ela, de propósito. No Atendimento o prato também se arrasta até a comanda
// (seção 9); o toque continua somando, e é o caminho mais rápido.
function Escolher({
  cardapio, visiveis, linhas, adicionais, pedido, agora, aoEscolher, aoAjustar, envioDeFoto, podeGerir, aoEditar,
  travada, arrastavel, semDestino, variante,
}) {
  const naComanda = (sku) => quantidadeNoPedido(pedido, sku)
  const mostrar = (item, compacto = false) => {
    const situacao = situacaoDoItem(item)
    return <ItemEscolher key={item.sku} item={item} situacao={situacao}
      quantos={naComanda(item.sku)} compacto={compacto}
      alternativas={situacao.chave === 'esgotado' || situacao.chave === 'fora-do-dia' ? alternativasPara(cardapio, item.sku) : []}
      linhas={linhas} adicionais={adicionais} cardapio={cardapio} novidade={ehNovidade(item, agora)}
      aoEscolher={aoEscolher} aoAjustar={aoAjustar} envioDeFoto={envioDeFoto} podeGerir={podeGerir}
      naComanda={naComanda} aoEditar={aoEditar} travada={travada} arrastavel={arrastavel} semDestino={semDestino} />
  }

  if (variante === 'cartao') {
    return (
      <PorCategoria itens={visiveis}>
        {(itens) => (
          <ul className={cart.cartoes}>
            {agruparApresentacoes(itens).map((grupo) => (
              <CartaoDoPrato key={grupo.itens[0].sku} itens={grupo.itens} nome={grupo.itens.length === 1 ? grupo.itens[0].nome : grupo.nome}
                cardapio={cardapio} linhas={linhas} adicionais={adicionais} naComanda={naComanda} novidade={ehNovidade(grupo.itens[0], agora)}
                aoEscolher={aoEscolher} aoAjustar={aoAjustar} aoEditar={aoEditar} travada={travada} semDestino={semDestino} />
            ))}
          </ul>
        )}
      </PorCategoria>
    )
  }

  return (
    <PorCategoria itens={visiveis}>
      {(itens) => (
        <ul className={css.lista}>
          {agruparApresentacoes(itens).map((grupo) => grupo.itens.length === 1 ? mostrar(grupo.itens[0]) : (
            <li key={grupo.itens[0].sku} className={css.receita}>
              <div className={css.cabecalhoReceita}>
                <h4>{grupo.nome}</h4>
              </div>
              <ul className={css.tamanhos} aria-label={`Apresentações de ${grupo.nome}`}>
                {grupo.itens.map(item => mostrar(item, true))}
              </ul>
            </li>
          ))}
        </ul>
      )}
    </PorCategoria>
  )
}

/**
 * Cardápio de escolha, dentro ou fora do Atendimento (spec docs/plan/novo-pedido-na-tela-2921.md, seção 7).
 * O "+" soma na conversa de `conversaId`; sem a prop, na conversa aberta. `aoEscolher` e `aoAjustar` trocam
 * esse destino. Sem destino (conversa que não existe, ou só `pedido`), os controles ficam desligados.
 * `arrastavel` exige um DndContext em volta. `children(visiveis)`
 * troca a lista de escolha por outra visão dos pratos filtrados pela mesma busca. `variante="cartao"` (#3537 F10b,
 * só a página do Novo pedido) troca as linhas largas por cartões com foto, cápsulas de porção e disponibilidade.
 */
export function EscolhaDoCardapio({
  conversaId, pedido, aoEscolher, aoAjustar, arrastavel = false, podeGerir = false, aoEditar, envioDeFoto,
  acaoSemItens, refDaBusca, variante = 'lista', children,
}) {
  const { cardapio, linhas, adicionais } = useCatalogo()
  const { agora, selecionada, conversas, fonteApi } = useAtendimento()
  const { adicionarItem, ajustarQuantidade } = useAcoes()
  const [busca, setBusca] = useState('')
  // Destino dos "+" e "−": a conversa de `conversaId`, ou a selecionada quando não há `conversaId` nem `pedido`.
  // Com `pedido` e sem `conversaId`, não há conversa para somar: só `aoEscolher` e `aoAjustar` dão destino.
  const alvo = conversaId ? conversas.find((c) => c.id === conversaId) : pedido === undefined ? selecionada : undefined
  const comanda = pedido === undefined ? alvo?.pedido ?? null : pedido
  const somar = aoEscolher ?? (alvo ? (produto) => adicionarItem(alvo.id, produto) : undefined)
  const ajustar = aoAjustar ?? (alvo ? (sku, delta) => ajustarQuantidade(alvo.id, chaveDoToque(comanda, sku), delta) : undefined)
  // Sem destino para os dois, os controles ficam desligados em vez de fingir que somam.
  const semDestino = !somar || !ajustar
  const travada = comandaTravada(comanda, { fonteApi })
  const ativos = itensAtivos(cardapio)
  const visiveis = filtrarCardapio(ativos, busca)

  return (
    <>
      {ativos.length > 0 && (
        <label className={css.busca}>
          <Icone nome="lupa" />
          <span className="sr">Buscar no cardápio</span>
          <input
            ref={refDaBusca}
            type="search"
            value={busca}
            onChange={(e) => setBusca(e.target.value)}
            placeholder="Buscar prato, categoria ou porção"
          />
        </label>
      )}

      <div className={css.rolavelPainel}>
        {ativos.length > 0 && visiveis.length === 0 && (
          <p className={css.semResultado}>Nada com &ldquo;{busca.trim()}&rdquo; no cardápio de hoje.</p>
        )}

        {ativos.length === 0 && (
          <Vazio titulo="Cardápio sem itens" acao={acaoSemItens}>
            Nenhum item no cardápio de hoje. Sem cardápio não dá para anotar comanda
            nem dizer o que a casa vende hoje.
          </Vazio>
        )}

        {children ? children(visiveis) : ativos.length > 0 && (
          <Escolher
            cardapio={ativos}
            visiveis={visiveis}
            linhas={linhas}
            adicionais={adicionais}
            pedido={comanda}
            agora={agora}
            aoEscolher={somar}
            aoAjustar={ajustar}
            envioDeFoto={envioDeFoto}
            podeGerir={podeGerir}
            aoEditar={aoEditar}
            travada={travada}
            arrastavel={arrastavel}
            semDestino={semDestino}
            variante={variante}
          />
        )}
      </div>
    </>
  )
}
