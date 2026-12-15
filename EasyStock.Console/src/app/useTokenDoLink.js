// O token de um link de e-mail (`#/convite?t=...` da #1753, `#/confirmar-email?t=...` da #3777) sai da barra de
// endereço assim que é lido, para não ficar no histórico do navegador. Fica guardado só nesta aba até concluir:
// recarregar a página não pode virar "o link não vale".
import { useCallback, useEffect, useState } from 'react'
import { tokenDoLink } from '../dominio/usuarios'

export function useTokenDoLink(hash, rota) {
  const chave = `easystok.${rota}`
  const [guardado, setGuardado] = useState(() => { try { return sessionStorage.getItem(chave) } catch { return null } })
  const naBarra = tokenDoLink(hash, rota)
  useEffect(() => {
    if (!naBarra) return
    setGuardado(naBarra)
    try { sessionStorage.setItem(chave, naBarra) } catch { /* sem armazenamento, vale a memória */ }
    window.history.replaceState(window.history.state, '', `#/${rota}`)
  }, [naBarra, chave, rota])
  const largar = useCallback(() => {
    setGuardado(null)
    try { sessionStorage.removeItem(chave) } catch { /* nada a limpar */ }
  }, [chave])
  return [naBarra ?? guardado, largar]
}
