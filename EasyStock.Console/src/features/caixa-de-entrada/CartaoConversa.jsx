import { memo } from 'react'
import { AssuntoEmail } from '../../componentes/AssuntoEmail'
import { NomeDoContato } from '../../componentes/NomeDoContato'
import { Avatar } from '../../componentes/Avatar'
import { Icone } from '../../componentes/Icone'
import { Pilula } from '../../componentes/Pilula'
import { useCatalogo } from '../../aplicacao/contextos'
import { useFotoCliente } from '../../aplicacao/useFotoCliente'
import { previaDaConversa, tagCorrespondida } from '../../dominio/conversa'
import { motivoDePrecisar, respostaAtrasada } from '../../dominio/atencao'
import { GRUPOS, linkVencidoDaConversa } from '../../dominio/grupoDaFila'
import { estadoDaLinha, pendentesDaLinha } from '../../dominio/linhaDoBalcao'
import { canalDaConversa, fotoDoCliente } from '../../dominio/canal'
import { moeda } from '../../dominio/formato'
import { horaDaLista } from '../../dominio/horaDaLista'
import { ESTADO_DO_NOVO, estadoDoClienteNovo, origemDoContato } from '../../dominio/clienteNovo'
import css from './caixa.module.css'
import { marcaDoPedido, motivoResumido, nomeDoCartao, rotuloDoCartao } from './apresentacaoDoCartao'

// #4068: a terceira linha só aparece quando diz algo que o grupo não diz.
function avisosDoCartao(conversa, { motivo, agora, cardapio, fonteApi, origem }) {
  const avisos = []
  // A baixa não chegou: o que o cliente diz não some atrás do link vencido.
  if (motivo?.chave === 'diz-que-pagou') avisos.push(motivo.rotulo)
  if (motivo?.chave === 'cobranca' || linkVencidoDaConversa(conversa, agora)) {
    const valor = conversa.pedido?.cobranca?.valor ?? conversa.pedido?.totalApi
    avisos.push([motivo?.chave === 'cobranca' ? motivo.rotulo : 'Link vencido', valor ? moeda(valor) : null].filter(Boolean).join(' · '))
  } else {
    if (motivo && !['passagem', 'esperando'].includes(motivo.chave)) avisos.push(motivoResumido(motivo.chave)?.texto ?? motivo.rotulo)
    const marca = marcaDoPedido(conversa, cardapio, { fonteApi })
    if (marca?.texto.startsWith('Falta ')) avisos.push(marca.texto)
  }
  if (origem) avisos.push(origem)
  return avisos
}

// Linha da conversa (#4068): avatar com o canal no canto; nome e hora; prévia e não lidas; e, miúdo, só o que diz algo.
// #1577: em `memo`, e sem ler o estado do Balcão: a mudança de UMA conversa não re-renderiza a lista inteira.
export const CartaoConversa = memo(function CartaoConversa({
  conversa, secao, selecionada, agora, pausado = false, pagamentoNaoVisto = false, aberta = true, expediente = null,
  busca, aoAbrir, fonteApi = false, usuario = null, novo = false, tabIndex, atenuado = false,
}) {
  const { canais, janelas, cardapio } = useCatalogo()
  const fotoCadastrada = useFotoCliente(conversa.cliente?.fotoUrl)
  const canal = canalDaConversa(canais, conversa)
  const parada = secao === GRUPOS.BLOQUEADAS || conversa.estado === 'Encerrado'
  const motivo = parada ? null : motivoDePrecisar(conversa, agora, pausado, aberta, janelas, expediente)
  const atrasada = secao === GRUPOS.AGUARDANDO && respostaAtrasada(conversa, agora, pausado, expediente)
  // #3972: pisca só o cliente novo que ninguém abriu; nos vencidos, não.
  const estadoNovo = parada || secao === GRUPOS.VENCIDOS ? null : estadoDoClienteNovo(conversa, agora, pausado, aberta, janelas, expediente)
  const origem = estadoNovo ? origemDoContato(conversa) : null
  const nome = nomeDoCartao(conversa)
  const nomeCombinaBusca = busca?.trim() && conversa.nome.toLowerCase().includes(busca.trim().toLowerCase())
  const tagAchada = busca?.trim() && !nomeCombinaBusca ? tagCorrespondida(conversa, busca) : null
  const avisos = [...new Set([
    ...(parada ? [] : avisosDoCartao(conversa, { motivo, agora, cardapio, fonteApi, origem: origem?.relevante ? origem.texto : null })),
    ...(tagAchada ? [tagAchada] : []),
  ])]
  const previa = previaDaConversa(conversa, usuario)
  // Mensagens do cliente depois da última resposta de verdade (issue #41): aviso de esteira e nota não zeram a contagem.
  const pendentes = pendentesDaLinha(conversa)
  const hora = horaDaLista(conversa.ultimaEm, agora)

  return (
    <button
      type="button"
      data-conversa-id={conversa.id}
      tabIndex={tabIndex}
      className={[css.cartao, atenuado ? css.atenuado : '', novo ? css.cartaoNovo : '', estadoNovo === ESTADO_DO_NOVO.NAO_VISTO ? css.novoNaoVisto : ''].filter(Boolean).join(' ')}
      aria-current={selecionada}
      aria-label={rotuloDoCartao({
        nome: nome.principal, estado: estadoDaLinha(conversa, { pausado, motivo }).texto, pendentes, contexto: avisos,
        atrasada, pagamentoNaoVisto, hora, selecionada, foraDaLista: atenuado,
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
            <NomeDoContato completo={nome.principal} curto={nome.curto} forma="curta" titulo={nome.principal} />
          </strong>
          {pagamentoNaoVisto && <span className={css.pontoNaoVisto} title="Pagamento novo, ainda não visto" />}
          <time dateTime={conversa.ultimaEm} className={atrasada ? css.horaAtrasada : ''}>{hora}</time>
        </span>
        {/* #1432: assunto do e-mail, só no canal E-mail (nos outros não desenha nada). */}
        <AssuntoEmail assunto={conversa.assunto} />
        <span className={css.linhaPrevia}>
          <span className={css.previa}>
            {previa.prefixo && <span className={css.prefixo}>{previa.prefixo.trim()}</span>}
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
        {avisos.length > 0 && <span className={css.contextoLinha}>{avisos.join(' · ')}</span>}
      </span>
    </button>
  )
})
