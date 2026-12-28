import { useEffect, useRef } from 'react'
import { useDraggable } from '@dnd-kit/core'
import { Botao } from '../../componentes/Botao'
import { Icone } from '../../componentes/Icone'
import { ImprimirPedido } from '../../componentes/ImprimirPedido'
import { DesfazerComPrazo } from '../../componentes/DesfazerComPrazo'
import { impressaoDoPedido } from '../../aplicacao/impressos'
import {
  avisoDeInicio, colunaDoStatusKds, gruposDoKds, leituraDasObservacoes, nomeNaComanda, proximoStatusKds, rotuloDoDestinoKds, rotuloDoStatusKds,
  tempoAteInicio, tempoNaCozinha, urgenciaDoPedido,
} from '../../dominio/kds'
import { nomeDoPedido } from '../../dominio/pedido'
import css from './cozinha.module.css'

// Cartão do KDS no modo API (issue #1446), no desenho do cartão do protótipo
// (`CartaoCozinha.jsx`): itens por linha com porção e observação, botão de um
// toque, arrastar para a próxima coluna. A cor vem com o rótulo escrito (RN-30).
// O movimento conta o que mudou: entra quando chega, assenta quando muda de
// coluna, sai quando deixa a fila, e o atrasado pulsa. Com movimento reduzido o
// CSS global (`estilos/base.css`) para tudo e fica só a cor e o texto.
const COR_DA_URGENCIA = { atrasado: 'cor-atraso', agora: 'cor-agora', logo: 'cor-esperando' }

const corDoCartao = (pedido, urgencia) => COR_DA_URGENCIA[urgencia]
  ?? (colunaDoStatusKds(pedido.status) === 'aguardando' ? 'cor-esperando' : 'cor-preparo')

export function CartaoKds({
  pedido, agora, linhas, linhaFiltro, movendo = false, novo = false, mudou = false, saindo = false, recusa = null,
  aoAvancar, aoAbrir, retomarFoco = false, aoConsumirFoco, adiado = null, aoDesfazer = null,
}) {
  const proximo = saindo ? null : proximoStatusKds(pedido.status)
  const urgencia = urgenciaDoPedido(pedido, agora)
  const nome = nomeDoPedido(pedido)
  // #2663: cada botão diz de qual pedido é; o texto visível vem primeiro (como a alça).
  const doPedido = (acao) => `${acao}: ${nome.frase} de ${nomeNaComanda(pedido)}`
  const textoAvancar = movendo ? 'Enviando…' : proximo?.toque
  const { attributes, listeners, setNodeRef, setActivatorNodeRef, isDragging } = useDraggable({
    id: pedido.id,
    disabled: !proximo || movendo || Boolean(adiado),
    attributes: { roleDescription: 'pedido arrastável' },
    // Os anúncios do arrasto dizem "Pegou o pedido <numero>": fica o código curto, único e sem prefixo.
    data: { numero: pedido.numeroCurto, nome: nomeNaComanda(pedido), status: pedido.status },
  })
  const alcaRef = useRef(null)
  useEffect(() => {
    if (retomarFoco && document.activeElement === document.body && !document.querySelector('dialog[open]')) {
      alcaRef.current?.focus({ preventScroll: true })
    }
    if (retomarFoco) aoConsumirFoco?.()
  }, [retomarFoco, aoConsumirFoco])

  const classes = [
    css.cartao, css[corDoCartao(pedido, urgencia)],
    proximo && css.cartaoArrastavel,
    novo && css.cartaoEntra, mudou && css.cartaoAssenta, saindo && css.cartaoSai,
    urgencia === 'atrasado' && css.cartaoAtrasado,
    isDragging && css.cartaoOrigem, movendo && css.cartaoACaminho, recusa && css.cartaoRecusado,
  ].filter(Boolean).join(' ')

  return (
    <li ref={saindo ? undefined : setNodeRef} className={classes} inert={saindo || undefined} {...(saindo ? {} : listeners)}>
      <CorpoKds
        pedido={pedido} agora={agora} linhas={linhas} linhaFiltro={linhaFiltro} urgencia={urgencia}
        alca={proximo && (
          <button
            ref={(no) => { alcaRef.current = no; setActivatorNodeRef(no) }} type="button" className={css.alca}
            disabled={movendo}
            aria-label={`Mover ${nome.frase} de ${nomeNaComanda(pedido)}`} {...attributes}
          >
            <Icone nome="grip-vertical" tamanho={20} />
          </button>
        )}
      />
      {recusa && (
        <p className={css.motivoRecusa}><Icone nome="circle-x" tamanho={16} />{recusa}</p>
      )}
      {/* #1686 (item 5): o toque espera alguns segundos com "Desfazer"; só depois o cliente é avisado. */}
      {proximo && adiado && (
        <DesfazerComPrazo largo className={css.desfazerEtapa} ate={adiado.ate}
          texto={`Vai para ${rotuloDoDestinoKds(adiado.status)}`} aoDesfazer={() => aoDesfazer?.(pedido.id)} />
      )}
      {proximo && !adiado && (
        <Botao
          largo variante="primario" className={css.botaoAvancar} disabled={movendo}
          onClick={() => aoAvancar(pedido.id, proximo.status)} aria-label={doPedido(textoAvancar)}
        >
          {textoAvancar}
        </Botao>
      )}
      {!saindo && (
        <div className={css.acoesCartao}>
          <Botao variante="texto" icone="nota" onClick={() => aoAbrir(pedido.id)} aria-label={doPedido('Ver pedido')}>Ver pedido</Botao>
          {/* #1839: um caminho só, o impresso da API com o papel na tela (o PDF próprio saiu). */}
          <ImprimirPedido {...impressaoDoPedido(pedido.id, null, nomeNaComanda(pedido))} documentoInicial="cozinha" variante="texto" rotulo="Imprimir pedido"
            aria-label={doPedido('Imprimir pedido')} />
        </div>
      )}
    </li>
  )
}

// O cartão na mão durante o arrasto (DragOverlay): cópia sem ação, `inert`.
export function CartaoKdsErguido({ pedido, agora, linhas, linhaFiltro }) {
  const urgencia = urgenciaDoPedido(pedido, agora)
  return (
    <div className={`${css.cartao} ${css[corDoCartao(pedido, urgencia)]} ${css.cartaoErguido}`} inert>
      <CorpoKds
        pedido={pedido} agora={agora} linhas={linhas} linhaFiltro={linhaFiltro} urgencia={urgencia}
        alca={<span className={css.alca}><Icone nome="grip-vertical" tamanho={20} /></span>}
      />
    </div>
  )
}

function CorpoKds({ pedido, agora, linhas, linhaFiltro, urgencia, alca }) {
  const aviso = avisoDeInicio(pedido, agora)
  const todos = gruposDoKds(pedido, linhas)
  const nome = nomeDoPedido(pedido)
  const leitura = leituraDasObservacoes(pedido.observacoes)
  const grupos = linhaFiltro ? todos.filter((g) => g.chave === linhaFiltro) : todos
  const fracao = tempoAteInicio(pedido, agora)
  const decorrido = tempoNaCozinha(pedido, agora)

  return (
    <>
      <div className={css.cabecaCartao}>
        <span className={css.numeroCartao} title={nome.titulo || undefined}>{nome.principal}{nome.referencia && <small className={css.referencia}>{nome.referencia}</small>} · {nomeNaComanda(pedido)}</span>
        {alca}
      </div>
      <p className={css.rotuloSituacao}>
        {/* Atraso é vermelho em qualquer coluna: quem decide é o `atrasado` da API. */}
        <span className={aviso?.atrasado ? css.comandaAtraso : undefined}>{aviso ? aviso.texto : rotuloDoStatusKds(pedido)}</span>
        {decorrido && <> · <span data-tempo className={`${css.tempoDecorrido} ${pedido.atrasado ? css.comandaAtraso : ''}`}>{decorrido}</span></>}
      </p>
      {fracao !== null && (
        <div
          className={`${css.barraTempo} ${urgencia ? css[`barra-${urgencia}`] : ''}`}
          role="presentation"
        >
          <span style={{ transform: `scaleX(${fracao})` }} />
        </div>
      )}
      {pedido.janela && (
        <p className={css.horaJanela}>
          <Icone nome="relogio" tamanho={16} /> {pedido.janela.label}
        </p>
      )}
      {grupos.map((grupo) => (
        <div key={grupo.chave} className={css.grupo}>
          <span className={css.rotuloGrupo}>{grupo.rotulo}</span>
          <ul className={css.itens}>
            {grupo.itens.map((linha) => (
              <li key={linha.sku} className={css.item}>
                <span className={css.qtd}>{linha.qtd}×</span>
                <span className={css.nomeItem}>{linha.produto.nome}</span>
                <span className={css.porcao}>{linha.produto.porcao}</span>
                {linha.obs && <span className={css.obs}>{linha.obs}</span>}
              </li>
            ))}
          </ul>
        </div>
      ))}
      {/* D2 (#1769): o endereço do checkout sai formatado, sem os rótulos de máquina. */}
      {leitura.endereco && <p className={css.comandaApoio}>{leitura.endereco}</p>}
      {leitura.observacoes && <p className={css.obsPedido}>{leitura.observacoes}</p>}
    </>
  )
}
