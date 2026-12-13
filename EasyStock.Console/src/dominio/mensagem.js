// Última fala de verdade da conversa: nota interna e aviso do sistema não contam (#1804 reaproveita).
export const ultimaFala = (conversa) =>
  [...(conversa?.mensagens ?? [])].reverse().find((m) => m.dir === 'in' || m.dir === 'out') ?? null

export const primeiroNome = (nomeCompleto) => nomeCompleto.split(' ')[0]

// Balão que o EasyStok ainda não confirmou na leitura: enviando, recusado (falhou) ou já confirmado pela API mas
// sem um sync que o contenha (`aguardandoSync`, #1287). Só ele sobrevive à volta da polling do lado de cá.
export const mensagemSoLocal = (m) => m.status === 'enviando' || m.status === 'falhou' || Boolean(m.aguardandoSync)

// Tique da mensagem que saiu (#1761). O EasyStok distingue entregue de lida; a bolha juntava as
// duas em "✓✓ entregue" e a atendente nunca via que o cliente leu. Lida ganha a palavra na tela:
// cor sozinha não informa. Enviando e falhou têm aviso próprio e não têm tique.
const TIQUES = {
  enviada: { marca: '✓', rotulo: 'enviada', lida: false },
  entregue: { marca: '✓✓', rotulo: 'entregue', lida: false },
  lida: { marca: '✓✓', rotulo: 'lida', lida: true },
}
export function tiqueDaMensagem(status) {
  if (status === 'falhou' || status === 'enviando') return null
  return TIQUES[status] ?? TIQUES.enviada
}

// --- Pergunta fora do roteiro nunca fica muda -------------------------------
// Achado P2.6 (rodada 10, `aplicacao/casos/simulacao.js`): "D3 pede
// para a Thatiane saem do classificador (US-003, US-008), o mínimo é isto
// aqui: sinalizar que uma pergunta ficou sem resposta, em vez de deixar o
// cliente calado até o próximo aviso de esteira (US-009 trata a resposta
// pronta em si, biblioteca de respostas). Rodada 13 (issue #41):
// para não inventar uma segunda conta do que "parece pergunta".
export const ehPerguntaSemResposta = (texto) => /\?\s*$/.test((texto ?? '').trim())

export const MOTIVO_PERGUNTA_FORA_DO_ROTEIRO = 'Pergunta fora do roteiro, sem resposta pronta.'

// --- Resposta real vs aviso transacional (issue #41, RN-05/RN-32) -----------
// Aviso de esteira (dominio/reducer AVANCAR_ESTEIRA, regra `esteira-<passo>`)
// sai sozinho a cada passo (preparo, embalado, entrega, entregue), mesmo com
// pergunta do cliente: é status da produção, não conversa com ele. Nota de
// sistema (`dir: 'sistema'`, cadastro criado, e-mail/SMS simulado etc.)
// também não fala com o cliente. Nenhum dos dois pode contar como "alguém
// respondeu": antes da correção, o aviso de esteira zerava o "sem resposta"
// de perguntas de verdade só porque virou a última mensagem da lista
// (achado da varredura R13, issue #41).
const ehAvisoDeEsteira = (mensagem) => (mensagem?.regra ?? '').startsWith('esteira-')

// conversa. Na demonstração vem com `regra` `cobranca-*`. Na API a cobrança sai como `Sistema`, igual a FAQ por
// gatilho, boas-vindas e avisos de pedido, e a resposta não traz o que a distingue: lá vale o de antes (a saída do
// Sistema conta como resposta). Separar a cobrança na API pede um campo no servidor.
const ehAvisoDeCobranca = (mensagem) => (mensagem?.regra ?? '').startsWith('cobranca')

// Resposta que conversa de verdade com o cliente: a dona escrevendo, ou o
// captura de lead, agradecimento pós-entrega...). Nota de sistema não conta.
export const respondeAoCliente = (mensagem) => mensagem.dir === 'out' && !['falhou', 'enviando'].includes(mensagem.status)
  && !ehAvisoDeEsteira(mensagem) && !ehAvisoDeCobranca(mensagem)

// Mensagens do cliente ainda sem essa resposta, na ordem em que chegaram.
// Anda de trás para frente: aviso de esteira e nota de sistema são
// transparentes (nem contam como pendência, nem zeram uma que já existia),
// e a busca para no primeiro "out" que conversa de verdade. Uma função só
// "N mensagens sem resposta" (features/caixa-de-entrada/CartaoConversa.jsx)
// contas baterem entre si.
export function fraseSemResposta(conversa) {
  const n = mensagensSemRespostaReal(conversa).length
  return n === 0 ? null : `${n} ${n === 1 ? 'mensagem sem resposta' : 'mensagens sem resposta'}`
}

export function mensagensSemRespostaReal(conversa) {
  const mensagens = conversa?.mensagens ?? []
  const pendentes = []
  for (let i = mensagens.length - 1; i >= 0; i -= 1) {
    const mensagem = mensagens[i]
    // #1600: conversa reaberta recomeça na nota de reabertura (mesma regra da lista da API): a
    // entrada de antes do encerramento não volta como cliente esperando há dias.
    if (respondeAoCliente(mensagem) || mensagem.reabertura) break
    if (mensagem.dir === 'in') pendentes.unshift(mensagem)
  }
  return pendentes
}
