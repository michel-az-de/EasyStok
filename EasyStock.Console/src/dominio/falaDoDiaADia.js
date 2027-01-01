// #4161: diz se uma mensagem é só cumprimento, pedido para começar ou cobrança de resposta. Serve a uma decisão só: "Ainda sem resposta?" deixa de
// acender a restrição alimentar quando a conversa inteira é feita disto.
// A lista é curta de propósito, e é de frases inteiras: com palavra comum também se recusa comida ("minha filha não pode essa"). O que não está aqui é
// dúvida, e na dúvida o aviso fica (decisão antiga): frase que falta deixa a conversa como sempre foi; frase errada cala o aviso de quem não pode
// comer. Por isso não entram comida, quantidade, "não", "sim" nem "isso", e depois de "sem" só vale o que está em SEM.
const SEM = 'resposta|retorno|novidades?|noticias?|previsao|entender|dinheiro|tempo|carro|internet'
const FRASES = [
  'oi+|ola+|opa|bom dia|boa tarde|boa noite|tudo bem|tudo bom|por favor|(?:muito )?obrigad[ao]',
  `(?:(?:ainda )?(?:estou|to|continuo|fiquei) |ainda )?sem (?:${SEM})(?: agora| ainda| ate agora| hoje| do meu pedido| da entrega)?`,
  '(?:quero|queria|gostaria de) fazer um pedido|(?:cade|e) (?:o )?meu pedido|(?:tem )?alguem ai|(?:voces|vcs) (?:entregam|fazem entrega)',
  // O que a loja envia sozinha a quem chama.
  'seja bem vindo a a casa da baba|da uma olhada no nosso cardapio https casadababa com cardapio|so um instante que ja te ajudo',
  'recebemos sua mensagem|a equipe da loja responde por aqui|vou encaminhar sua mensagem para a equipe conferir e responder por aqui',
]
const UMA_FRASE = new RegExp(FRASES.join('|'), 'g')

// `texto` já vem sem acento e em minúscula. Sobrou qualquer coisa depois de tirar as frases, é dúvida.
export function soFalaDoDiaADia(texto) {
  const fala = texto.replace(/[\s.,!?;:()/…🍝-]+/gu, ' ').trim()
  return fala !== '' && fala.replace(UMA_FRASE, '').trim() === ''
}
