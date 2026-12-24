import { useAcessoModulos } from '../../aplicacao/acessoModulos'
import { Botao } from '../../componentes/Botao'
import { Icone } from '../../componentes/Icone'
import { Tooltip } from '../../componentes/Tooltip'
import { ROTULO_CONFERIR_IDENTIDADE } from '../../dominio/cadastroDoLead'
import { CorrecaoVinculoCliente } from './CorrecaoVinculoCliente'
import { linkDoMapa } from './apresentacaoDaFicha'
import css from './ficha.module.css'

// #3265 (R1): as ações do cartão numa fileira só, logo abaixo da identidade (telefone e endereço seguem como texto).
// Cada uma tem ícone e rótulo curto visível; o nome acessível e a dica dizem a ação inteira. #4071: copiar o telefone
// fica na linha do número (QuemEDoCliente) e o retorno das cópias, um só, no cartão. O lugar logo abaixo desta fileira fica para a distância (#3232) e a mídia (#3233).
export function AcoesDoCliente({ conversa, conferir, aoCopiar }) {
  const { acoes } = useAcessoModulos()
  const endereco = conversa.cliente.endereco
  const podeConferir = conferir && acoes.corrigirVinculoClienteConversa
  if (!endereco && !podeConferir) return null
  return (
    <div className={css.acoesDoCliente} data-acoes-do-cliente>
      <div className={css.fileiraAcoesCliente} role="group" aria-label="Ações do cliente">
        {endereco && <>
          <Tooltip texto="Copiar endereço"><Botao variante="texto" icone="copy" className={css.acaoCliente} aria-label="Copiar endereço"
            onClick={() => aoCopiar(endereco)}>Endereço</Botao></Tooltip>
          <Tooltip texto="Abrir no mapa"><a className={css.acaoCliente} href={linkDoMapa(endereco)} target="_blank" rel="noopener noreferrer" aria-label="Abrir no mapa">
            <Icone nome="external-link" tamanho={20} />Mapa
          </a></Tooltip>
        </>}
        {podeConferir && <CorrecaoVinculoCliente key={conversa.id} conversa={conversa} rotulo={ROTULO_CONFERIR_IDENTIDADE} rotuloCurto="Identidade" className={css.acaoCliente} />}
      </div>
    </div>
  )
}
