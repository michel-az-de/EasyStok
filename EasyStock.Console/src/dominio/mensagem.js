// Última fala de verdade da conversa: nota interna e aviso do sistema não contam (#1804 reaproveita).
export const ultimaFala = (conversa) =>
  [...(conversa?.mensagens ?? [])].reverse().find((m) => m.dir === 'in' || m.dir === 'out') ?? null

// Única regra de "primeiro nome" (#3767): sem espaço sobrando nas pontas ou no meio, nulo vira ''. Quem quer texto de
// reserva usa `primeiroNome(n) || 'reserva'`.
export const primeiroNome = (nomeCompleto) => String(nomeCompleto ?? '').trim().split(/\s+/)[0]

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
export const MOTIVO_PERGUNTA_FORA_DO_ROTEIRO = 'Pergunta fora do roteiro, sem resposta pronta.'

// --- Resposta real vs aviso transacional (issue #41, RN-05/RN-32) -----------
// Aviso de esteira (dominio/reducer AVANCAR_ESTEIRA, regra `esteira-<passo>`)
// sai sozinho a cada passo (preparo, embalado, entrega, entregue),
// mesmo que ninguém tenha respondido a pergunta do cliente: é status da produção, não conversa com ele. Nota de
// sistema (`dir: 'sistema'`, cadastro criado, e-mail/SMS simulado etc.)
// também não fala com o cliente. Nenhum dos dois pode contar como "alguém
// respondeu": antes da correção, o aviso de esteira zerava o "sem resposta"
// de perguntas de verdade só porque virou a última mensagem da lista
// (achado da varredura R13, issue #41).
const ehAvisoDeEsteira = (mensagem) => (mensagem?.regra ?? '').startsWith('esteira-')

// #3339 (R1C-03): o balão automático de cobrança (link ou Pix reenviado) também é aviso, não
// conversa. Na demonstração vem com `regra` `cobranca-*`. Na API a cobrança sai como `Sistema`, igual a FAQ por
// gatilho, boas-vindas e avisos de pedido, e a resposta não traz o que a distingue: lá vale o de antes (a saída do
// Sistema conta como resposta). Separar a cobrança na API pede um campo no servidor.
const ehAvisoDeCobranca = (mensagem) => (mensagem?.regra ?? '').startsWith('cobranca')

// Resposta que conversa de verdade com o cliente: a dona escrevendo, ou o
// sistema respondendo algo que não seja aviso de esteira nem de cobrança. Nota de sistema não conta.
export const respondeAoCliente = (mensagem) => mensagem.dir === 'out' && !['falhou', 'enviando'].includes(mensagem.status)
  && !ehAvisoDeEsteira(mensagem) && !ehAvisoDeCobranca(mensagem)

// Mensagens do cliente ainda sem essa resposta, na ordem em que chegaram.
// Anda de trás para frente: aviso de esteira e nota de sistema são
// transparentes (nem contam como pendência, nem zeram uma que já existia),
// e a busca para no primeiro "out" que conversa de verdade. Uma função só
// alimenta o contador de "Precisa de você" (dominio/atencao.js) e o selo
// "N mensagens sem resposta" (features/caixa-de-entrada/CartaoConversa.jsx),
// para as contas baterem entre si.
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
