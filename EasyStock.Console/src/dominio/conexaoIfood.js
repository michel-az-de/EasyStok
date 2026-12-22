// F1.10 (#3866): o que o cartão do iFood mostra, só com o que a API entrega (modo, saúde, falhas).
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

export const identificadorDoIfoodValido = (valor) => UUID.test(String(valor ?? '').trim())

const CONFLITOS = {
  CONEXAO_INDISPONIVEL: 'Não foi possível vincular esta conexão a esta loja.',
  CONEXAO_PEDIDO_ABERTO: 'Há pedido aberto do iFood. Termine os pedidos antes de trocar de loja.',
  CONEXAO_ALTERADA: 'A conexão mudou enquanto você salvava. Recarregue e tente de novo.',
}
export const mensagemDoConflitoIfood = (codigo) => CONFLITOS[codigo] ?? null

const SEM_PEDIDOS = { tom: 'neutro', texto: 'Os pedidos do iFood ainda não entram por aqui.' }
const DESCONECTADO = { pilula: { tom: 'neutro', texto: 'Desconectado' }, avisos: [], podeConectar: true, podeDesconectar: false }

export function situacaoDoIfood(conexao) {
  if (!conexao || conexao.modo === 'desconectado') return DESCONECTADO
  if (conexao.modo === 'somenteConsulta') {
    return {
      pilula: { tom: 'aviso', texto: 'Só consulta' },
      avisos: [{ tom: 'aviso', texto: 'Há pedido aberto do iFood. Ao terminar o último, desconecte de novo para liberar a loja.' }, SEM_PEDIDOS],
      podeConectar: false, podeDesconectar: true,
    }
  }
  const base = { avisos: [SEM_PEDIDOS], podeConectar: false, podeDesconectar: true }
  switch (conexao.saude) {
    case 'saudavel': return { ...base, pilula: { tom: 'ok', texto: 'Conectado' } }
    case 'falhando': {
      const n = conexao.falhasSeguidas ?? 0
      return { ...base, pilula: { tom: 'perigo', texto: 'Com falha' }, avisos: [{ tom: 'perigo', texto: `O último teste falhou (${n} ${n === 1 ? 'falha seguida' : 'falhas seguidas'}).` }, SEM_PEDIDOS] }
    }
    case 'vencida': return { ...base, pilula: { tom: 'perigo', texto: 'Autorização vencida' } }
    default: return { ...base, pilula: { tom: 'aviso', texto: 'Conectado, sem teste' } }
  }
}
