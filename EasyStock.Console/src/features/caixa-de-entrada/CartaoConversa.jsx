import { memo, useEffect, useLayoutEffect, useRef } from 'react'
import { AssuntoEmail } from '../../componentes/AssuntoEmail'
import { NomeDoContato } from '../../componentes/NomeDoContato'
import { Avatar } from '../../componentes/Avatar'
import { Icone } from '../../componentes/Icone'
import { Pilula } from '../../componentes/Pilula'
import { useCatalogo } from '../../aplicacao/contextos'
import { useFotoCliente } from '../../aplicacao/useFotoCliente'
import { previaDaConversa, tagCorrespondida } from '../../dominio/conversa'
import { motivoDePrecisar, respostaAtrasada, tomDoMotivo } from '../../dominio/atencao'
import { contextoDaLinha, estadoDaLinha, pendentesDaLinha } from '../../dominio/linhaDoBalcao'
import { canalDaConversa, fotoDoCliente } from '../../dominio/canal'
import { estadoDaJanela } from '../../dominio/janela'
import { inicioDoPedidoAtivo } from '../../dominio/entrega'
import { horaMono } from '../../dominio/formato'
import { horaDaLista } from '../../dominio/horaDaLista'
import { ESTADO_DO_NOVO, esperaDoNovo, estadoDoClienteNovo, origemDoContato } from '../../dominio/clienteNovo'
import css from './caixa.module.css'
import { classesDoCartao } from './classesDoCartao'
import { marcaDoPedido, mostraEtiquetaDoEstado, motivoResumido, nomeDoCartao, origemNoCartao, rotuloDoCartao, temLinhaDeContexto, pilulasDaLinha, medidaDaLinha } from './apresentacaoDoCartao'

// DEN-06: cobrança vencida repete o aviso do pedido e do lembrete de
// pagamento em outro lugar da tela, então não pede o vermelho de alarme aqui
// dentro: vira estado neutro, com o rótulo escrito.
function motivoDaLinha(motivo, origem) {
  if (!motivo) return null
  // #2258 (T6): rótulo de até 18 caracteres; a frase inteira segue no `title` (estado.titulo).
  const resumido = motivoResumido(motivo.chave, origem)
  return {
    ...motivo,
    tom: tomDoMotivo(motivo),
    // O rótulo de cobrança vem do domínio: depende do meio (Pix, link de cartão) e de haver cobrança.
    rotulo: motivo.chave === 'cobranca' ? motivo.rotulo : (resumido?.texto ?? motivo.rotulo),
    icone: resumido?.icone ?? null,
    texto: motivo.texto ?? resumido?.titulo ?? null,
  }
}

// Linha da conversa (#1442, homologação de 07/10): avatar com o canal no
// selo; nome e hora; prévia em largura cheia com quantas mensagens esperam
// resposta; e, miúdo, quem está com a conversa (ou o motivo de precisar dela)
// seguido do contexto que existir (origem da passagem, pedido, entrega,
// janela, tag).
// #1577: em `memo`, e sem ler o estado do Balcão. O que é da conversa (`pausado`, `pagamentoNaoVisto`) desce
// já resolvido, senão a mudança de UMA conversa re-renderizava a lista inteira.
export const CartaoConversa = memo(function CartaoConversa({
  conversa, selecionada, agora, pausado = false, pagamentoNaoVisto = false, aberta = true, expediente = null,
  grupo, busca, aoAbrir, fonteApi = false, usuario = null, novo = false, tabIndex, atenuado = false,
}) {
  const { canais, janelas, cardapio } = useCatalogo()
  const fotoCadastrada = useFotoCliente(conversa.cliente?.fotoUrl)
  const canal = canalDaConversa(canais, conversa)
  const motivo = grupo ? null : motivoDaLinha(motivoDePrecisar(conversa, agora, pausado, aberta, janelas, expediente), conversa.passagem?.origem)
  const slaEstourado = !grupo && respostaAtrasada(conversa, agora, pausado, expediente)
  // #3972: quem nunca comprou e espera resposta ganha destaque, selo e o tempo de espera no lugar da hora.
  const estadoNovo = grupo ? null : estadoDoClienteNovo(conversa, agora, pausado, aberta, janelas, expediente)
  const clienteNovo = Boolean(estadoNovo)
  const origemDoCartao = origemDoContato(conversa)
  const espera = clienteNovo ? esperaDoNovo(conversa, agora) : null
  const estado = estadoDaLinha(conversa, { pausado, grupo, motivo })
  // Rodada 12 (issue #16): "Passou para você" sem origem obrigava a abrir a
  // conversa para saber por quê. O contexto diz quem passou, a hora e o motivo.
  // #1868: "Chat do site" repetia o selo do canal no avatar em 38 de 39 cartões e sai daqui.
  const origem = motivo?.chave === 'passagem' ? origemNoCartao(conversa.passagem) : null
  // Item 2 (rodada 10, achado 4): selo "novo, não visto" do pagamento (`pagamentoNaoVisto`),
  // independente do sinal verde (RN-25) já ter expirado.

  // Janela de 24 h fechada (só modelo) vence a hora do pedido; a tag que achou
  // só aparece quando o nome sozinho não explicaria a busca (US-016).
  const estadoJanela = canal.temJanela ? estadoDaJanela(conversa, agora, canal) : null
  const janelaFechada = estadoJanela ? estadoJanela.restam <= 0 : false
  const inicioPedido = !janelaFechada ? inicioDoPedidoAtivo(conversa, janelas, agora) : null
  const nomeCombinaBusca = busca?.trim() && conversa.nome.toLowerCase().includes(busca.trim().toLowerCase())
  const tagAchada = busca?.trim() && !nomeCombinaBusca ? tagCorrespondida(conversa, busca) : null
  const nome = nomeDoCartao(conversa)
  // Só o número (#57) fica ao lado do nome; o aviso "Completar nome" vai para a linha de baixo (e some no cartão do novo, que tem uma linha só).
  const capsulaNoNome = /^#/.test(nome.capsula?.texto ?? '') ? nome.capsula : null
  const contexto = contextoDaLinha({
    avisoDoNome: !clienteNovo && !capsulaNoNome ? nome.capsula : null,
    // #2232 (L9): no cartão vai o chip curto do motivo; a frase inteira fica na conversa.
    origem: origem?.chip ?? null,
    clienteNovo: estadoNovo ?? false,
    // Cartão comum: a origem só vira pílula quando diz algo (anúncio, Instagram, Google); o ícone do canal já diz o resto.
    origemContato: clienteNovo || origemDoCartao?.relevante ? origemDoCartao : null,
    pedido: grupo ? null : marcaDoPedido(conversa, cardapio, { fonteApi, semSeloDeContato: clienteNovo }),
    entregaAte: inicioPedido != null ? horaMono(inicioPedido) : null,
    janelaFechada,
    tagAchada,
  })
  const previa = previaDaConversa(conversa, usuario)
  // Mensagens do cliente depois da última resposta de verdade (issue #41):
  // aviso de esteira e nota não zeram a contagem.
  const pendentes = pendentesDaLinha(conversa)
  // #1868: o genérico "Visitante do site" cede o nome à comanda; a etiqueta da passagem vira o
  // ícone ao lado da hora (#2420, sem traço lateral) e o texto fica no nome acessível. #1899:
  // Com você também sai da etiqueta (quem conduz está na BarraModo).
  // O cartão do novo tem uma linha só de estado e origem (a pílula Novo · Instagram): sem a etiqueta do estado.
  const etiqueta = !clienteNovo && mostraEtiquetaDoEstado(estado)
  // #2232 (L8): "21:48", "ontem", "26 out"; o alerta de cor fica só para o prazo estourado.
  const hora = horaDaLista(conversa.ultimaEm, agora)
  // #3386 (r8 P1): todas as pílulas, na ordem de ação (estado, dinheiro, aviso, resto); o CSS mostra duas fileiras inteiras.
  const pilulas = pilulasDaLinha(estado, etiqueta, contexto)
  // #3363 (S4): ao responder, a conversa aberta sai do estado "Precisa de você" e perderia a segunda fileira; o cartão guarda
  // a altura da linha de contexto de antes e a mantém enquanto estiver atenuado, para nenhum cartão se deslocar.
  const linhaRef = useRef(null)
  const alturaDaLinha = useRef(0)
  useLayoutEffect(() => { if (!atenuado) alturaDaLinha.current = medidaDaLinha(linhaRef.current) })
  // Mudou a largura da janela: a medida guardada deixa de valer e é descartada.
  useEffect(() => {
    const descartar = () => { alturaDaLinha.current = 0 }
    window.addEventListener('resize', descartar)
    return () => window.removeEventListener('resize', descartar)
  }, [])
  const reservaAltura = atenuado && alturaDaLinha.current > 0 ? alturaDaLinha.current : null

  return (
    <button
      type="button"
      data-conversa-id={conversa.id}
      tabIndex={tabIndex}
      className={[classesDoCartao(css, { motivo, slaEstourado, atenuado }), novo ? css.cartaoNovo : '', clienteNovo ? css.clienteNovo : '', estadoNovo === ESTADO_DO_NOVO.NAO_VISTO ? css.novoNaoVisto : '', estadoNovo === ESTADO_DO_NOVO.VISTO ? css.novoVisto : ''].filter(Boolean).join(' ')}
      aria-current={selecionada}
      aria-label={rotuloDoCartao({
        nome: nome.titulo, estado: estado.texto, pendentes, contexto: contexto.map((item) => item.texto),
        atrasada: slaEstourado, pagamentoNaoVisto, hora: espera ? `espera ${espera}` : hora, selecionada, foraDaLista: atenuado,
      })}
      onClick={() => aoAbrir(conversa.id)}
    >
      <span className={css.avatarCartao}>
        <Avatar
          nome={conversa.nome}
          foto={fotoCadastrada.url ?? fotoDoCliente(canal, conversa.cliente)}
          tamanho="grande"
          selo={{ titulo: canal.nome, icone: <Icone nome={canal.icone} tamanho={16} className={css['canal_' + canal.icone]} /> }}
        />
      </span>
      <span className={css.corpo}>
        <span className={css.topo}>
          <strong className={pendentes > 0 ? css.semResposta : ''}>
            <NomeDoContato
              completo={nome.principal} curto={nome.curto} forma="curta" capsula={capsulaNoNome} titulo={nome.titulo}
              complemento={nome.complemento && <small aria-label={nome.complemento}> · {nome.numeroPedido ? `#${nome.numeroPedido}` : nome.complemento}</small>}
            />
          </strong>
          {/* #2258 (T7): a cor da borda não é o único sinal; o prazo estourado e a vez da equipe têm ícone e texto. */}
          {slaEstourado && (
            <span className={css.sinalPrazo} title="Prazo de resposta estourado" role="img" aria-label="Prazo de resposta estourado">
              <Icone nome="relogio" tamanho={16} />
            </span>
          )}
          {(!slaEstourado && motivo && !etiqueta && !clienteNovo) && (
            <span className={`${css.sinalPrazo} ${css.sinalAtencao}`} title={estado.texto} role="img" aria-label={estado.texto}>
              <Icone nome={estado.icone ?? 'hand'} tamanho={16} />
            </span>
          )}
          {pagamentoNaoVisto && (
            <span className={css.pontoNaoVisto} title="Pagamento novo, ainda não visto" />
          )}
          <time dateTime={conversa.ultimaEm} className={clienteNovo && slaEstourado ? css.esperaDoNovo : slaEstourado ? css.horaAtrasada : ''}>
            {espera ? `espera ${espera}` : hora}
          </time>
        </span>
        {/* #1432: assunto do e-mail, só no canal E-mail (nos outros não desenha nada). */}
        <AssuntoEmail assunto={conversa.assunto} />
        <span className={css.linhaPrevia}>
          <span className={css.previa}>
            {/* Quem escreveu por último: "Você:" e "Sistema:" por extenso; */}
            {previa.prefixo && (
              <span className={css.prefixo}>
                {previa.prefixo.trim()}
              </span>
            )}
            {previa.corpo}
          </span>
          {pendentes > 0 && (
            <Pilula
              contagem={pendentes} key={pendentes} tom="marca" className={css.naoLidas}
              aria-label={pendentes === 1 ? '1 mensagem sem resposta' : `${pendentes} mensagens sem resposta`}
              titulo={pendentes === 1 ? '1 mensagem sem resposta' : `${pendentes} mensagens sem resposta`}
            />
          )}
        </span>
        {(temLinhaDeContexto({ etiqueta, contexto }) || reservaAltura) && <span ref={linhaRef} style={reservaAltura ? { minHeight: reservaAltura } : undefined} className={css.contextoLinha} title={pilulas.map((item) => item.texto).join(' · ')}>
          {pilulas.map((item) => item.chave === 'estado'
? <Pilula key="estado" tamanho="inline" tom={estado.tom} icone={estado.icone ?? undefined} titulo={estado.titulo ?? undefined}>{estado.texto}</Pilula>
: <Pilula key={item.chave} tamanho="inline" tom={item.tom ?? 'neutro'} icone={item.icone ?? undefined}>{item.texto}</Pilula>)}
</span>}
      </span>
    </button>
  )
})
