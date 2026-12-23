// F1.10 (#3866): o que o cartão do iFood mostra, só com o que a API entrega (modo, saúde, falhas).
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
const ZERADO = '00000000-0000-0000-0000-000000000000'

// V-2: o back aceita o código com ou sem traços e entre chaves ou parênteses (Guid.TryParse) e grava no formato
// com traços. Aqui o mesmo: tira as pontas, os envoltórios e põe os traços, para o botão e a API concordarem.
export function normalizarIdentificadorDoIfood(valor) {
  const limpo = String(valor ?? '').trim().replace(/^(?:\{(.*)\}|\((.*)\))$/, '$1$2').trim().toLowerCase()
  return /^[0-9a-f]{32}$/.test(limpo) ? limpo.replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5') : limpo
}

export const identificadorDoIfoodValido = (valor) => {
  const id = normalizarIdentificadorDoIfood(valor)
  return UUID.test(id) && id !== ZERADO
}

// D-4: vazio não é erro (o campo ainda não foi usado); preenchido e inválido diz o que falta.
export const erroDoIdentificadorDoIfood = (valor) =>
  !String(valor ?? '').trim() || identificadorDoIfoodValido(valor) ? null : 'O código tem 36 caracteres, com traços.'

const CONFLITOS = {
  CONEXAO_INDISPONIVEL: 'Não foi possível vincular esta conexão a esta loja.',
  CONEXAO_PEDIDO_ABERTO: 'Há pedido aberto do iFood. Termine os pedidos antes de trocar de loja.',
  CONEXAO_ALTERADA: 'A conexão mudou enquanto você salvava. Conferimos de novo: veja o estado acima e tente outra vez se precisar.',
}
export const mensagemDoConflitoIfood = (codigo) => CONFLITOS[codigo] ?? null

// M-2: a frase fica atrás desta constante; quando os pedidos do iFood entrarem (F1.5), ela sai daqui.
export const FRASE_SEM_PEDIDOS = 'Os pedidos do iFood ainda não entram por aqui.'
const SEM_PEDIDOS = { tom: 'neutro', texto: FRASE_SEM_PEDIDOS }
const FRASE_FALHA_DE_LEITURA = 'Não foi possível ler a conexão com o iFood.'
export const FRASE_RELEITURA_FALHOU = 'Não conseguimos conferir o estado da conexão agora. Tente de novo em instantes.'
const FRASE_DESLIGAR_SEM_MUDANCA = 'A conexão continuou como estava. Confira o estado acima e tente de novo.'
const FRASE_DESLIGAR_COM_PEDIDO = 'Ainda há pedido aberto do iFood. A conexão continua só para consulta.'

// D-9: o texto da confirmação de desligar depende do modo, como o resto do cartão.
export const textoDaConfirmacaoDeDesligar = (modo) => `A loja deixa de estar vinculada ao iFood. ${modo === 'somenteConsulta'
  ? 'Sem pedido aberto, a conexão é desligada e o código fica livre para outra loja.'
  : 'Com pedido aberto do iFood, a conexão fica só para consulta até o último terminar; sem pedido aberto, é desligada e o código fica livre.'}`

// DELETE devolveu 200 mas o modo não saiu do lugar: diz por quê, em vez de fechar a janela em silêncio.
export const fraseDoDesligarSemMudanca = (modo) => (modo === 'somenteConsulta' ? FRASE_DESLIGAR_COM_PEDIDO : FRASE_DESLIGAR_SEM_MUDANCA)

// Erro de leitura: a frase da API só entra quando diz algo além do genérico dela ("Não deu certo. Tente de novo.").
export const fraseDaFalhaDeLeitura = (mensagem) => (!mensagem || mensagem.startsWith('Não deu certo') ? FRASE_FALHA_DE_LEITURA : `${FRASE_FALHA_DE_LEITURA} ${mensagem}`)
// M-8: o que a dona faz quando o iFood derrubou a autorização do app (UC01).
export const INSTRUCAO_VENCIDA = 'O iFood não aceita mais o acesso do app. No Portal do Parceiro do iFood, abra a aba Permissões e aprove o app; depois toque em Testar de novo.'
export const ACAO_TESTAR = 'Testar de novo'
const VINCULAR = 'Vincular ao iFood'
const DESCONECTADO = { pilula: { tom: 'neutro', texto: 'Desconectado' }, avisos: [], podeConectar: true, acaoDeConectar: VINCULAR, podeDesconectar: false }

export function situacaoDoIfood(conexao) {
  if (!conexao || conexao.modo === 'desconectado') return DESCONECTADO
  if (conexao.modo === 'somenteConsulta') {
    return {
      pilula: { tom: 'aviso', texto: 'Só consulta' },
      avisos: [{ tom: 'aviso', texto: 'Há pedido aberto do iFood. Você pode religar a loja agora ou, ao terminar o último pedido, desconectar de novo para liberar a loja.' }],
      podeConectar: true, acaoDeConectar: 'Religar o iFood', podeDesconectar: true,
    }
  }
  const base = { avisos: [SEM_PEDIDOS], podeConectar: true, acaoDeConectar: 'Trocar a loja', podeDesconectar: true }
  switch (conexao.saude) {
    case 'saudavel': return { ...base, pilula: { tom: 'ok', texto: 'Conectado' } }
    case 'falhando': {
      const n = conexao.falhasSeguidas ?? 0
      return { ...base, podeTestar: true, pilula: { tom: 'perigo', texto: 'Com falha' }, avisos: [{ tom: 'perigo', texto: `O último teste falhou (${n} ${n === 1 ? 'falha seguida' : 'falhas seguidas'}).` }, SEM_PEDIDOS] }
    }
    case 'vencida': return { ...base, podeTestar: true, pilula: { tom: 'perigo', texto: 'Autorização vencida' }, avisos: [{ tom: 'perigo', texto: INSTRUCAO_VENCIDA }, SEM_PEDIDOS] }
    default: return { ...base, pilula: { tom: 'aviso', texto: 'Conectado, sem teste' } }
  }
}
