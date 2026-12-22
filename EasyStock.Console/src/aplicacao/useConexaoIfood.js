import { useCallback, useEffect, useState } from 'react'
import { conectarIfood, desconectarIfood, obterConexaoIfood } from '../infra/api/conexaoIfoodApi'
import { mensagemDoConflitoIfood } from '../dominio/conexaoIfood'

// F1.10 (#3866): conexão da loja com o iFood (aba Integrações). Conectar e desconectar já devolvem a
// conexão nova; o erro volta como frase, sem dizer de quem é um merchant já vinculado.
export function useConexaoIfood() {
  const [estado, setEstado] = useState({ carregado: false, conexao: null, erro: null, ocupado: false })

  useEffect(() => {
    let vivo = true
    obterConexaoIfood()
      .then((conexao) => { if (vivo) setEstado((e) => ({ ...e, carregado: true, conexao })) })
      .catch((erro) => { if (vivo) setEstado((e) => ({ ...e, carregado: true, erro: erro.message })) })
    return () => { vivo = false }
  }, [])

  const rodar = useCallback(async (acao) => {
    setEstado((e) => ({ ...e, ocupado: true, erro: null }))
    try {
      const conexao = await acao()
      setEstado((e) => ({ ...e, conexao, ocupado: false }))
      return true
    } catch (erro) {
      setEstado((e) => ({ ...e, erro: mensagemDoConflitoIfood(erro.codigo) ?? erro.message, ocupado: false }))
      return false
    }
  }, [])

  return {
    ...estado,
    conectar: (identificador) => rodar(() => conectarIfood(identificador.trim().toLowerCase())),
    desconectar: () => rodar(desconectarIfood),
  }
}
