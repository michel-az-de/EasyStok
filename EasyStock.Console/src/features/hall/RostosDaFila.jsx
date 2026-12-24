import { Avatar } from '../../componentes/Avatar'
import { useFotoCliente } from '../../aplicacao/useFotoCliente'
import css from './hall.module.css'

// #3459: a foto cadastrada vem pela API com o token (useFotoCliente, com cache); sem foto, a inicial do Avatar.
function Rosto({ rosto }) {
  const foto = useFotoCliente(rosto.foto)
  return <Avatar nome={rosto.nome} foto={foto.url ?? null} tamanho="pequeno" />
}

// Rostos de quem está aguardando atendimento (#4069). São para quem olha: o leitor de tela ouve o número da linha.
// Nada aqui é link nem botão: o cartão inteiro já leva ao Atendimento.
export function RostosDaFila({ rostos }) {
  if (!rostos?.rostos.length) return null
  return (
    <div className={css.rostos} data-rostos="">
      <span className={css.pilhaRostos} aria-hidden="true">
        {rostos.rostos.map((rosto) => <Rosto key={rosto.id} rosto={rosto} />)}
        {rostos.resto && <span className={css.maisRostos}>{rostos.resto}</span>}
      </span>
    </div>
  )
}
