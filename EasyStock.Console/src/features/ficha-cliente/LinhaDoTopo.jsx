import { Icone } from '../../componentes/Icone'
import { Tooltip } from '../../componentes/Tooltip'
import { caminhoParaMostrar, primeiroContato } from '../../dominio/clienteNovo'
import { diaMes } from '../../dominio/formato'
import css from './ficha.module.css'

// #3972, #4071: número e de onde a pessoa veio (sem origem, o canal), numa linha só; o caminho inteiro está no cabeçalho da conversa.
export function LinhaDoTopo({ conversa, conversas }) {
  const caminho = caminhoParaMostrar(conversa, conversas)
  const origem = caminho?.origem?.informada ? caminho.origem : null
  const unica = !conversas.some((c) => c.id !== conversa.id && conversa.clienteId && c.clienteId === conversa.clienteId)
  const inicio = primeiroContato(conversa)
  const primeiraHoje = unica && conversa.relacionamento === 'lead' && inicio && diaMes(inicio) === diaMes(Date.now())
  const numero = conversa.numeroComanda && `Atendimento nº ${conversa.numeroComanda}`
  const fim = origem ? `veio do ${origem.texto}` : conversa.canal
  const linha = [numero, fim].filter(Boolean).join(' · ')
  return (
    <Tooltip texto={primeiraHoje ? 'Primeira conversa hoje' : linha} soSeCortado={!primeiraHoje}>
      <p className={css.linhaDoTopo} data-linha-do-topo tabIndex={primeiraHoje ? 0 : undefined}>
        {!origem ? linha : <>
          {numero && `${numero} · `}
          <span data-de-onde-veio>veio do <Icone nome={origem.icone} tamanho={16} /> {origem.texto}</span>
        </>}
      </p>
    </Tooltip>
  )
}
