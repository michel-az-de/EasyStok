import { useCallback, useEffect, useState } from 'react'
import { lerAparelhosParaListar } from './aparelhos'

// #3717: leitura dos aparelhos para a aba Configurações › Aparelhos. Só lê. Lista vazia sem leitura concluída é
// "carregando" ou "erro", nunca "Nenhum aparelho conectado".
const CARREGANDO = { carregando: true, erro: null, aparelhos: [] }

export function useAparelhosDaGestao() {
  const [estado, setEstado] = useState(CARREGANDO)
  const [tentativa, setTentativa] = useState(0)
  useEffect(() => {
    let vivo = true
    lerAparelhosParaListar()
      .then((aparelhos) => { if (vivo) setEstado({ carregando: false, erro: null, aparelhos }) })
      .catch((falha) => { if (vivo) setEstado({ ...CARREGANDO, carregando: false, erro: falha?.message || 'Não deu certo. Tente de novo.' }) })
    return () => { vivo = false }
  }, [tentativa])
  const tentarDeNovo = useCallback(() => {
    setEstado(CARREGANDO)
    setTentativa((n) => n + 1)
  }, [])
  return { ...estado, tentarDeNovo }
}
