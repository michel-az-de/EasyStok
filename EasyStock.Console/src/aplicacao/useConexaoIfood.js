import { useEffect, useMemo, useState } from 'react'
import { conectarIfood, desconectarIfood, obterConexaoIfood, testarIfood } from '../infra/api/conexaoIfoodApi'
import { criarControleIfood, ESTADO_INICIAL } from './controleIfood'

// F1.10 (#3866): liga o controle do cartão do iFood (aba Integrações) ao React.
export function useConexaoIfood() {
  const [estado, setEstado] = useState(ESTADO_INICIAL)
  const controle = useMemo(() => criarControleIfood(
    { obter: obterConexaoIfood, conectar: conectarIfood, desconectar: desconectarIfood, testar: testarIfood }, (e) => setEstado(e)), [])
  useEffect(() => { controle.carregar() }, [controle])
  return { ...estado, conectar: controle.conectar, desconectar: controle.desconectar, testar: controle.testar, limparErro: controle.limparErro, tentarDeNovo: controle.carregar }
}
