import { useEffect, useRef, useState } from 'react'

// D-10 (#3959): a máquina de formulário que os cartões da aba repetiam; o iFood migrou primeiro.
// Abrir/fechar o formulário do cartão. `alvos` são refs de botões que existem fora do formulário: ao fechar, o
// foco vai para o primeiro que estiver na tela (D-5), em vez de se perder junto com o campo desmontado.
// Ao abrir, o foco vai para o campo (`campoRef`).
export function useFormularioDoCartao(...alvos) {
  const [editando, setEditando] = useState(false)
  const [valor, setValor] = useState('')
  const eraEditando = useRef(false)
  const campoRef = useRef(null)
  useEffect(() => {
    if (editando) campoRef.current?.focus()
    else if (eraEditando.current) alvos.map((alvo) => alvo.current).find(Boolean)?.focus()
    eraEditando.current = editando
  }, [editando]) // eslint-disable-line react-hooks/exhaustive-deps -- os alvos são refs estáveis
  return {
    editando, valor, setValor, campoRef,
    abrir: (inicial = '') => { setValor(inicial); setEditando(true) },
    fechar: () => { setValor(''); setEditando(false) },
  }
}
