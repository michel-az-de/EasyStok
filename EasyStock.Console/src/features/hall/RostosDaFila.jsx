import { Avatar } from '../../componentes/Avatar'
import { useFotoCliente } from '../../aplicacao/useFotoCliente'
import css from './hall.module.css'

// #3459: a foto cadastrada vem pela API com o token (useFotoCliente, com cache); sem foto, a inicial do Avatar.
function Rosto({ rosto }) {
  const foto = useFotoCliente(rosto.foto)
  return <Avatar nome={rosto.nome} foto={foto.url ?? null} tamanho="pequeno" />
}

function Grupo({ rotulo, fila }) {
  if (!fila.total) return null
  const resto = fila.total - fila.rostos.length
  return (
    <span className={css.grupoRostos}>
      {/* Os rostos são para quem olha; o leitor de tela ouve o rótulo e o total. */}
      <span className={css.pilhaRostos} aria-hidden="true">
        {fila.rostos.map((rosto) => <Rosto key={rosto.id} rosto={rosto} />)}
        {resto > 0 && <span className={css.maisRostos}>+{resto}</span>}
      </span>
      <span className={css.rotuloRostos}>{rotulo}<span className="sr">: {fila.total}</span></span>
    </span>
  )
}

// Rostos da fila do Atendimento no cartão: quem precisa de você e quem está com a IA. Nada aqui é link nem botão: o
// cartão inteiro já leva ao Atendimento.
export function RostosDaFila({ rostos }) {
  if (!rostos || (!rostos.precisa.total && !rostos.ia.total && !rostos.leads)) return null
  return (
    <div className={css.rostos} data-rostos="">
      <Grupo rotulo={rostos.rotulo} fila={rostos.precisa} />
      <Grupo rotulo="Com a IA" fila={rostos.ia} />
      {rostos.leads > 0 && <span className={css.leads}>{rostos.leads} {rostos.leads === 1 ? 'lead' : 'leads'} sem cadastro</span>}
    </div>
  )
}
