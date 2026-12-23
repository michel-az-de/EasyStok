import { useRef, useState } from 'react'
import { Icone } from '../../componentes/Icone'
import { Botao } from '../../componentes/Botao'
import { Modal } from '../../componentes/Modal'
import { dataHora, moeda } from '../../dominio/formato'
import { mudancaDoLink, situacaoDoLink } from '../../dominio/linkVigente'
import { primeiroNome } from '../../dominio/mensagem'
import { rotuloDoPedido } from '../../dominio/rotulos'
import { devolverFocoAoCampoDepoisDeFechar } from './focoDoComposer'
import css from './atendimento.module.css'

export function ModalEnviarCardapio({
  nomeCliente, canalNome, link, daLoja = false, texto, aoGerar, aoEnviar, aoFechar, numeroComanda, podeEnviar = true,
  consulta, convite, motivoSemEnvio, encerrada = false,
}) {
  const [conteudo, setConteudo] = useState(link ? { link, texto, daLoja, numeroComanda } : null)
  const [copiado, setCopiado] = useState(false)
  const [copiando, setCopiando] = useState(false)
  const [enviando, setEnviando] = useState(false)
  const [erro, setErro] = useState('')
  const [trocando, setTrocando] = useState(false)
  const trava = useRef(false)
  const ocupado = enviando || copiando
  // #3509: o que o cliente já tem. Sem consulta (demonstração) ou com ela falha, a situação fica vazia.
  const vigente = consulta?.estado === 'pronta' ? consulta.dados : null
  const situacao = situacaoDoLink(vigente)
  const consultando = !conteudo && consulta?.estado === 'consultando'
  const conversaFechada = encerrada || situacao.encerrada
  const atual = !conteudo && !trocando && !conversaFechada && situacao.mesmoLink
    ? { link: vigente.url, daLoja: true, numeroComanda: vigente.numeroComanda, texto: convite(vigente.url, vigente.numeroComanda) }
    : null
  const pronto = conteudo || atual
  const substitui = !pronto && situacao.temLink
  const bloqueado = ocupado || consultando || (!conteudo && conversaFechada)
  const envioPermitido = podeEnviar && !situacao.janelaFechada
  // #4003: as frases explicativas ficam recolhidas; fora dele ficam o aviso de estado, o erro e a consequência do gesto.
  const apoio = [
    !conteudo && consulta?.estado === 'erro' && 'Ao gerar agora, um link já enviado que ainda sirva é reaproveitado. Senão, o anterior deixa de valer.',
    !pronto && 'O cliente escolhe pelo link. Você acompanha os itens nesta conversa.',
    !pronto && !consulta && 'Se houver um link ainda não confirmado, ele será substituído ao gerar outro.',
  ].filter(Boolean)
  const numero = pronto?.numeroComanda || vigente?.numeroComanda || numeroComanda
  const mensagem = pronto?.texto ?? convite?.('(o link entra aqui)', numero)
  const endereco = (() => {
    try { return new URL(pronto?.link).host } catch { return pronto?.link }
  })()
  const escolherTroca = (valor) => { setTrocando(valor); setCopiado(false); setErro('') }

  // #3509: o link lido ao abrir pode ter mudado; copiar ou reenviar o mesmo lê de novo antes.
  async function conferir(envio) {
    setCopiado(false)
    const dados = await consulta.revalidar()
    if (!dados) return null
    const motivo = mudancaDoLink(atual.link, dados, envio)
    if (!motivo) return atual
    setErro(`Nada foi ${envio ? 'enviado' : 'copiado'}. ${motivo}`)
    return null
  }

  // Nulo: a conferência barrou e a tela já diz por quê.
  async function preparar(envio) {
    if (conteudo) return conteudo
    if (atual) return conferir(envio)
    // `novo` só quando a tela mostrou que há um link e ela escolheu gerar outro.
    const resultado = await aoGerar({ novo: situacao.temLink })
    if (!resultado?.link) throw new Error('Não foi possível obter o link do pedido. Tente de novo.')
    setConteudo(resultado)
    return resultado
  }

  const copiar = async () => {
    if (trava.current) return
    trava.current = true; setCopiando(true); setErro('')
    try {
      const dados = await preparar(false)
      if (!dados) return
      try {
        await navigator.clipboard.writeText(dados.link)
        setCopiado(true)
      } catch {
        setCopiado(false)
        setErro('Não foi possível copiar. Abra "Detalhes do link" e selecione o endereço para copiá-lo.')
      }
    } catch (e) { setErro(e.message) }
    finally { trava.current = false; setCopiando(false) }
  }

  async function enviar() {
    if (trava.current) return
    trava.current = true
    setEnviando(true); setErro('')
    try {
      const dados = await preparar(true)
      if (!dados) return
      if (await aoEnviar(dados.texto) === false) throw new Error('O pedido não foi enviado. Confira o motivo na conversa. O link continua disponível para copiar ou tentar de novo.')
      aoFechar()
      devolverFocoAoCampoDepoisDeFechar()
    } catch (e) { setErro(e.message) }
    finally { trava.current = false; setEnviando(false) }
  }

  return (
    <Modal
      titulo="Enviar cardápio"
      descricao={`${primeiroNome(nomeCliente)}${numero ? ` · ${rotuloDoPedido(numero)}` : ''} · ${canalNome}`}
      aoFechar={() => { if (!trava.current) aoFechar() }}
      rodape={(
        <>
          {atual && <Botao disabled={ocupado} onClick={() => escolherTroca(true)}>Gerar novo</Botao>}
          {!conteudo && trocando && situacao.mesmoLink && <Botao disabled={ocupado} onClick={() => escolherTroca(false)}>Cancelar</Botao>}
          <Botao disabled={bloqueado} onClick={copiar}>{copiando ? 'Copiando…' : copiado ? 'Link copiado' : pronto ? 'Copiar link' : substitui ? 'Gerar novo e copiar' : 'Gerar e copiar'}</Botao>
          <Botao variante="primario" icone="enviar" disabled={bloqueado || !envioPermitido} onClick={enviar}>
            {enviando ? 'Enviando…' : atual ? 'Reenviar o mesmo' : conteudo ? 'Enviar link' : substitui ? 'Gerar novo e enviar' : 'Gerar e enviar'}
          </Botao>
        </>
      )}
    >
      <div className={css.cardapioEnvio}>
        {erro && <p role="alert">{erro}</p>}
        {consultando && <output>Consultando o link do cliente…</output>}
        {!conteudo && consulta?.estado === 'erro' && <>
          <p role="alert">Não foi possível consultar o link do cliente. {consulta.erro}</p>
          <Botao disabled={ocupado} onClick={consulta.tentarDeNovo}>Tentar de novo</Botao>
        </>}
        {!conteudo && situacao.aviso && <p className={css.cardapioAviso}>{situacao.aviso}</p>}
        {atual && vigente.expiraEm && <p>O cliente já tem este link. Vale até {dataHora(Date.parse(vigente.expiraEm))}.</p>}
        {!conteudo && trocando && <p className={css.cardapioAviso}>O link que o cliente tem deixa de valer assim que o novo for gerado.</p>}
        {substitui && !trocando && !conversaFechada && <p>Ao gerar outro, o link anterior deixa de valer.</p>}
        {conteudo?.reaproveitado && <output>É o mesmo link que o cliente já tem: nenhum outro foi gerado.</output>}
        {!podeEnviar && !situacao.janelaFechada && <p>
          {motivoSemEnvio ? `${motivoSemEnvio.titulo} ${motivoSemEnvio.detalhe}` : 'O canal não permite enviar texto agora.'}
        </p>}
        {!envioPermitido && !conversaFechada && <p>Você ainda pode copiar o link.</p>}
        {vigente?.itens?.length > 0 && <>
          <p className={css.cardapioRotulo}>O cliente já somou</p>
          <ul className={css.cardapioItens}>
            {vigente.itens.map((item) => (
              <li key={`${item.cardapioItemId}-${item.variacaoId ?? ''}`}>
                {item.qtd}× {item.nome} · {moeda(item.preco)} cada
                {item.observacao && <small>{item.observacao}</small>}
              </li>
            ))}
          </ul>
        </>}
        {mensagem && <><p className={css.cardapioRotulo}>Mensagem</p>
          <p className={css.cardapioMensagem}>{mensagem}</p></>}

        {apoio.length > 0 && (
          <details>
            <summary>Como funciona<Icone nome="chevron-down" tamanho={16} /></summary>
            {apoio.map((frase) => <p key={frase}>{frase}</p>)}
          </details>
        )}
        {pronto && <><p className={css.cardapioLink}>
          <a href={pronto.link} target="_blank" rel="noreferrer">Abrir página de compra</a>
        </p>
        <details>
        <summary>Detalhes do link<Icone nome="chevron-down" tamanho={16} /></summary>
        {pronto.daLoja ? (
          // #1353: o link do cardápio da loja (S48). Vale 24 h e um pedido.
          <p>
            É o pedido pessoal no site da Casa da Baba (<strong>{endereco}</strong>). Cliente e
            atendimento acompanham os mesmos itens. Cada link aceita uma confirmação; outro link permite
            acrescentar ou solicitar uma troca antes da entrega. O pagamento é por pedido ou diferença.
            Um novo link mantém o número e substitui a edição anterior ainda não confirmada.
          </p>
        ) : (
          <p>
            É a página de pedido da própria Casa da Baba, neste sistema
            (<strong>{endereco}</strong>). Mostra só o que está disponível hoje. O cliente escolhe,
            paga e o pedido volta sozinho para esta conversa.
          </p>
        )}
        <p className={css.cardapioLink}>
          <code>{pronto.link}</code>
        </p>
        </details></>}
      </div>
    </Modal>
  )
}
