// #4124: a falha diz primeiro O QUE não aconteceu ("Os pedidos não carregaram."). O motivo da API só entra
// quando acrescenta: a frase genérica dela não diz nada a quem está na loja.
export const FRASE_GENERICA = 'Não deu certo. Tente de novo.'
export const FRASE_GENERICA_DE_ESCRITA = 'Não deu certo. Confira antes de repetir.'
export const FRASE_NAO_ENCONTRADO = 'Não encontrado.'
export const CONTINUA_AQUI = 'O que você digitou continua aqui.'
const A_QUEM_PEDIR = 'Peça a quem administra a loja.'
// A gravação anterior com a mesma chave existe: dizer "não foi salvo" ao lado seria mentira.
const ENVIO_REPETIDO = new Set(['IDEMPOTENCY_IN_FLIGHT', 'IDEMPOTENCY_PAYLOAD_MISMATCH'])

const juntar = (...frases) => frases.filter(Boolean).join(' ')
function motivo(erro) {
  const texto = (typeof erro === 'string' ? erro : erro?.message ?? '').trim()
  if (!texto || texto.startsWith('Não deu certo') || texto === FRASE_NAO_ENCONTRADO) return ''
  return /[.!?…]$/.test(texto) ? texto : `${texto}.` // a API às vezes manda o motivo sem ponto
}
const semAcesso = (erro) => erro?.status === 403
// Leitura feita por POST (prévia do papel, abrir a conversa) recebe da rede a frase da gravação: nela não há o que conferir.
const motivoDaLeitura = (erro) => { const texto = motivo(erro); return texto.endsWith('Confira antes de repetir.') ? '' : texto }

// Sem resposta (0) ou com falha do servidor (5xx), a gravação pode ter sido feita.
export const semConfirmacao = (erro) => erro?.status === 0 || erro?.status >= 500

// `erro` é o erro da chamada ou, onde o hook só guarda a mensagem, a frase.
export const falhaDeLeitura = (oQue, erro) => juntar(oQue, motivoDaLeitura(erro), semAcesso(erro) && A_QUEM_PEDIR)

// O botão ao lado da falha de leitura: sem permissão, repetir não adianta; o que sumiu pede a lista nova.
export const saidaDaFalha = (erro) => (semAcesso(erro) ? null : erro?.status === 404 ? 'atualizar' : 'repetir')

// `fica` é o que continua na tela (CONTINUA_AQUI, em formulário). Sem resposta: `comChave` diz que repetir não duplica;
// `onde`, em que lugar conferir antes de repetir.
export function falhaDeEscrita(oQue, erro, { fica = '', comChave = false, onde = '' } = {}) {
  if (ENVIO_REPETIDO.has(erro?.codigo)) return motivo(erro)
  if (semAcesso(erro)) return falhaDeLeitura(oQue, erro)
  if (!semConfirmacao(erro)) return juntar(oQue, motivo(erro), fica)
  const feito = oQue.charAt(0).toLowerCase() + oQue.slice(1).replace(' não ', ' ')
  return juntar(erro.codigo === 'SEM_CONEXAO' && erro.message, `Não deu para saber se ${feito}`,
    comChave ? 'Pode tentar de novo: não vai duplicar.' : juntar('Confira', onde, 'antes de repetir.'))
}
