// #3777: o link do e-mail abre aqui, com o token no fragmento. Abrir o link não gasta nada; só o botão confirma. A API
// troca o e-mail e encerra as sessões da conta, então a pessoa entra de novo.
import { useEffect, useId, useRef, useState } from 'react'
import { confirmarEmail } from '../../aplicacao/usuarios'
import { Botao } from '../../componentes/Botao'
import { Marca } from '../../componentes/Marca'
import { FASES_DA_CONFIRMACAO } from '../../dominio/usuarios'
import css from './login.module.css'

export function TelaConfirmarEmail({ token, aoConcluir }) {
  const id = useId()
  const [fase, setFase] = useState(token ? 'pedindo' : 'semToken')
  const [enviando, setEnviando] = useState(false)
  const [erro, setErro] = useState(null)
  const tela = FASES_DA_CONFIRMACAO[fase]

  // A tela trocou: o foco vai para o título novo, como no convite.
  const titulo = useRef(null)
  const faseAnterior = useRef(fase)
  useEffect(() => {
    if (faseAnterior.current === fase) return
    faseAnterior.current = fase
    titulo.current?.focus()
  }, [fase])

  async function confirmar() {
    setEnviando(true)
    setErro(null)
    try {
      await confirmarEmail(token)
      setFase('pronto')
    } catch (falha) {
      if (falha.status === 400) setFase('invalido')
      else if (falha.status === 429) setFase('limitado')
      else setErro(falha.message)
    } finally {
      setEnviando(false)
    }
  }

  return (
    <main className={css.tela}>
      <section className={css.cartao} aria-labelledby={`${id}-titulo`}>
        <div className={css.marca}><Marca /></div>
        <div>
          <h1 id={`${id}-titulo`} ref={titulo} tabIndex={-1} className={css.titulo}>{tela.titulo}</h1>
          <p className={css.apoio}>{tela.texto}</p>
        </div>
        {erro && <p className={css.erro} role="alert">{erro}</p>}
        <Botao variante="primario" largo disabled={enviando} onClick={fase === 'pedindo' ? confirmar : () => aoConcluir(fase === 'pronto')}>
          {enviando ? 'Confirmando…' : tela.botao}
        </Botao>
      </section>
    </main>
  )
}
