import { useEffect, useMemo, useState } from 'react'
import { conectarIfood, desconectarIfood, obterConexaoIfood } from '../infra/api/conexaoIfoodApi'
import { criarControleIfood } from './controleIfood'

// F1.10 (#3866): liga o controle do cartão do iFood (aba Integrações) ao React.
export function useConexaoIfood() {
  const [estado, setEstado] = useState({ carregado: false, conexao: null, erro: null, falhouLeitura: false, ocupado: false })
  const controle = useMemo(() => criarControleIfood(
    { obter: obterConexaoIfood, conectar: conectarIfood, desconectar: desconectarIfood }, (e) => setEstado(e)), [])
  useEffect(() => { controle.carregar() }, [controle])
  return { ...estado, conectar: controle.conectar, desconectar: controle.desconectar, tentarDeNovo: controle.carregar }
}
