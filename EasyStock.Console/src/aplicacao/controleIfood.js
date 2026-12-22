import { mensagemDoConflitoIfood } from '../dominio/conexaoIfood'

// F1.10 (#3866): lógica do cartão do iFood sem React, para provar com chamadas simuladas.
// Falha de leitura não vira "Desconectado": `falhouLeitura` esconde estado e botões. CONEXAO_ALTERADA e 404 do
// DELETE releem a conexão para o cartão sair do estado velho; a frase do erro fica.
const RELER = new Set(['CONEXAO_ALTERADA', 'CONEXAO_NAO_ENCONTRADA'])

export function criarControleIfood({ obter, conectar, desconectar }, publicar) {
  let estado = { carregado: false, conexao: null, erro: null, falhouLeitura: false, ocupado: false }
  const mudar = (parte) => { estado = { ...estado, ...parte }; publicar(estado) }

  const carregar = async () => {
    try {
      mudar({ carregado: true, conexao: await obter(), falhouLeitura: false, erro: null })
    } catch (erro) {
      mudar({ carregado: true, conexao: null, falhouLeitura: true, erro: erro.message })
    }
  }

  const rodar = async (acao) => {
    if (estado.ocupado) return false
    mudar({ ocupado: true, erro: null })
    try {
      mudar({ conexao: await acao(), ocupado: false })
      return true
    } catch (erro) {
      const frase = erro.codigo === 'CONEXAO_NAO_ENCONTRADA' ? null : (mensagemDoConflitoIfood(erro.codigo) ?? erro.message)
      let conexao = estado.conexao
      if (RELER.has(erro.codigo)) conexao = await obter().catch(() => conexao)
      mudar({ conexao, erro: frase, ocupado: false })
      return false
    }
  }

  return {
    estado: () => estado,
    carregar,
    conectar: (identificador) => rodar(() => conectar(identificador.trim().toLowerCase())),
    desconectar: () => rodar(desconectar),
  }
}
