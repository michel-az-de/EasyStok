import { FRASE_RELEITURA_FALHOU, fraseDaFalhaDeLeitura, fraseDoDesligarSemMudanca, mensagemDoConflitoIfood, normalizarIdentificadorDoIfood } from '../dominio/conexaoIfood'

// F1.10 (#3866): lógica do cartão do iFood sem React, para provar com chamadas simuladas.
// Falha de leitura não vira "Desconectado": `falhouLeitura` esconde estado e botões. CONEXAO_ALTERADA e 404 do
// DELETE releem a conexão para o cartão sair do estado velho; a frase do erro fica.
const RELER = new Set(['CONEXAO_ALTERADA', 'CONEXAO_NAO_ENCONTRADA'])

// `origemDoErro` diz qual ação gerou o erro ('conectar' ou 'desconectar').
// `aviso` é o que não é erro nem estado (ex.: o desligar que não mudou nada); some na próxima ação.
export const ESTADO_INICIAL = Object.freeze({ carregado: false, conexao: null, erro: null, aviso: null, falhouLeitura: false, ocupado: false, origemDoErro: null })

export function criarControleIfood({ obter, conectar, desconectar, testar }, publicar) {
  let estado = ESTADO_INICIAL
  const mudar = (parte) => { estado = { ...estado, ...parte }; publicar(estado) }

  // `ocupado` vale também para o "Tentar de novo": mostra o andamento e um clique repetido não dispara outro GET (D-6).
  const carregar = async () => {
    if (estado.ocupado) return
    mudar({ ocupado: true })
    try {
      mudar({ carregado: true, conexao: await obter(), falhouLeitura: false, erro: null, ocupado: false })
    } catch (erro) {
      mudar({ carregado: true, conexao: null, falhouLeitura: true, erro: fraseDaFalhaDeLeitura(erro.message), ocupado: false })
    }
  }

  const rodar = async (acao, origem) => {
    if (estado.ocupado) return false
    mudar({ ocupado: true, erro: null, aviso: null, origemDoErro: null })
    try {
      mudar({ conexao: await acao(), ocupado: false })
      return true
    } catch (erro) {
      const frase = erro.codigo === 'CONEXAO_NAO_ENCONTRADA' ? null : (mensagemDoConflitoIfood(erro.codigo) ?? erro.message)
      let conexao = estado.conexao
      let releituraFalhou = false
      if (RELER.has(erro.codigo)) conexao = await obter().catch(() => { releituraFalhou = true; return conexao })
      mudar({ conexao, erro: releituraFalhou ? FRASE_RELEITURA_FALHOU : frase, origemDoErro: origem, ocupado: false })
      return false
    }
  }

  return {
    estado: () => estado,
    carregar,
    limparErro: () => mudar({ erro: null, aviso: null }),
    conectar: (identificador) => rodar(() => conectar(normalizarIdentificadorDoIfood(identificador)), 'conectar'),
    testar: () => rodar(testar, 'testar'),
    desconectar: async () => {
      const antes = estado.conexao?.modo
      const ok = await rodar(desconectar, 'desconectar')
      if (ok && estado.conexao?.modo === antes && antes !== 'desconectado') mudar({ aviso: fraseDoDesligarSemMudanca(antes) })
      return ok
    },
  }
}
