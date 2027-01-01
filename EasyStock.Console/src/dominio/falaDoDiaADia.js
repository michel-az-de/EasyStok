// #4161: diz se uma fala é só conversa de pedido, entrega, pagamento ou cortesia. Serve a uma decisão só: "Ainda sem resposta?" deixa de acender a
// restrição alimentar quando nada do que se disse na conversa aberta, pela cliente e pela loja, pode ser comida, sintoma ou recusa.
// A lista é de frases, e não de palavras, porque só com palavra comum também se recusa: "minha filha não pode essa", "nhoque? nem pensar", "não me
// faz bem". A fala tem de ser uma soma de frases daqui. O que não está aqui é dúvida, e na dúvida o aviso fica (decisão antiga): frase que falta
// deixa a conversa como sempre foi; frase errada cala o aviso de quem não pode comer.
// Para pôr uma: inteira, sem recheio, pessoa da família, corpo nem saúde. Prato, só em pedido, preço ou entrega, nunca negado. "Não", "nada", "só",
// "pode" e "sem" só dentro da frase que dizem, nunca soltos. "Sim", "essa" e "isso" ficam de fora: ninguém sabe do que falam.
// " + " separa as partes da frase e "|" as opções de cada uma; a opção vazia, no começo, diz que a parte pode faltar. "#" é um número.
const PRATO = 'lasanha|lasanhas|nhoque|nhoques|marmita|marmitas|kit|kits'
const DIA = 'hoje|amanha|segunda|terca|quarta|quinta|sexta|sabado|domingo|o almoco|o jantar|o natal|o ano novo|o fim de semana|feriado'
const FRASES = `
oi|ola|opa|alo|e ai|bom dia|boa tarde|boa noite|gente|pessoal|moca|moco|e|mas|entao|ai|aqui|por favor|por gentileza
tudo bem|tudo bom|tudo certo|como vai|como vao + |ai|por ai|com voces
|muito + obrigada|agradeco|valeu + |pela atencao|pela ajuda|pelo retorno|pela resposta|pela preferencia|pelo contato
de nada|imagina|desculpa|desculpe + |a demora|o incomodo
ok|okay|certo|esta bom|esta bem|esta certo|beleza|combinado|perfeito|otimo|entendi|anotado|pedido anotado
ainda|ja|ontem|agora|ate agora|ate hoje|ainda hoje|desde ontem|desde cedo|faz tempo|agora ha pouco|mais cedo|${DIA}
|ja + faz|ha|tem + |mais de|quase + #|uma|duas|tres|meia + hora|horas|minutos|dia|dias + |que pedi|que paguei|que estou esperando|que mandei mensagem
faz horas|faz dias|ha horas|ha dias
as|ate as|depois das|antes das|a partir das + # + |horas|da manha|da tarde|da noite
|e + para|ate|na|no|desde + ${DIA}
|eu + quero|queria|gostaria de|preciso|posso|vou|consigo|como faco para|como posso|como|da para|ainda da para|ainda da tempo de|ainda posso + fazer um pedido|fazer o pedido|fazer uma encomenda|pedir|encomendar|retirar|buscar|pagar|pago + |na loja|por aqui|pelo site|na entrega|na retirada|no pix|no cartao|em dinheiro
|eu + quero|queria|gostaria de|vou querer|preciso de|quero pedir|queria pedir|gostaria de pedir|quero encomendar|queria encomendar|gostaria de encomendar + |a|o|uma|duas|um|dois|tres|# + ${PRATO}
uma|duas|um|dois|tres|# + ${PRATO}
da para|tem como|consegue|conseguem|voces conseguem + entregar|retirar|buscar|parcelar
tem|ainda tem|voces tem|teria + |algum|alguma + ${PRATO}|desconto|cupom|promocao|entrega|vaga|horario|cardapio|previsao|previsao de entrega|novidade|noticia|retorno|resposta|retirada|entrega e retirada|loja|loja fisica
cade|onde esta|e + |o|a|meu|minha|o meu|a minha + ${PRATO}|pedido|encomenda|entrega|motoboy|entregador|link|pix|pagamento
|o|a|meu|minha|o meu|a minha + ${PRATO}|pedido|encomenda|entrega|motoboy|entregador + |ainda + nao chegou|nao saiu|ja saiu|saiu|saiu para entrega|chegou|ja chegou|vai chegar|vai demorar|nao veio|esta demorando|esta atrasada|esta atrasado|esta pronto|esta pronta
|o|meu + link|site|pix|cartao|pagamento|codigo|cardapio + |ainda + nao abre|nao abriu|nao esta abrindo|nao funciona|nao carrega|nao esta carregando|nao passou|nao foi|nao caiu|nao chegou|nao apareceu|venceu|expirou|deu erro|foi recusado
|ainda + nao chegou|nao saiu|nao veio|nao apareceu|nao recebi|nao recebi nada|nao recebi resposta|nao recebi retorno|nao recebi o pedido|nao recebi meu pedido|nao recebi o link|nao recebi o codigo|nao tive resposta|nao tive retorno + |ainda
ainda nada|nada ainda|ate agora nada|nada de resposta|nada de retorno|nada do pedido|nada do meu pedido|nada da entrega
chega|vai chegar|vai demorar|esta demorando|demora|falta muito|ja saiu|saiu para entrega|esta pronto|ja esta pronto|esta a caminho|esta vindo + |muito|que horas
quanto tempo + |demora|leva + |a entrega|para chegar|para entregar
qual|qual e|qual seria + |o|a + prazo|prazo de entrega|horario|horario de funcionamento|horario de entrega|endereco|endereco da loja|telefone|valor|valor da entrega|valor do frete|valor total|preco|total|taxa de entrega|frete|pix|chave pix|chave do pix|link|link do cardapio|status|previsao|previsao de entrega|site + |do pedido|do meu pedido|da lasanha|do nhoque|da marmita|do kit
quanto|quanto e que + e|custa|fica|ficou|deu|da|esta|sai + |o frete|a entrega|a taxa de entrega|o pedido|meu pedido|o total|tudo|com a entrega|com o frete|a lasanha|o nhoque|a marmita|o kit
|eu + |ja|acabei de + paguei|pagar|fiz o pix|fazer o pix|fiz o pagamento|fazer o pagamento|mandei o comprovante|enviei o comprovante|mandei o pix|pedi|fiz o pedido|fiz um pedido|fazer um pedido|encomendei|mandei mensagem|mandei uma mensagem|chamei|liguei + |no pix|no cartao|pelo site|no site|por aqui|duas vezes|varias vezes|e nada
|ainda + nao + consigo|consegui|estou conseguindo + pagar|pagar no pix|abrir o link|abrir o site|abrir o cardapio|acessar o link|acessar o site|entrar no site|fazer o pedido|finalizar o pedido|finalizar|falar com voces
nao posso|nao da para|nao quero|nao consigo + esperar|aguardar|esperar mais|esperar muito|aguardar mais|pagar agora|buscar hoje|sair agora|atender agora
|alguem|voce|voces + pode|podem|poderia|poderiam + me + responder|ajudar|atender|ligar|dar um retorno|dar uma posicao|mandar o link|mandar o pix|mandar o cardapio|enviar o link|passar o pix
alguem|tem alguem + ai|online|disponivel|para atender|para me atender|me responde|me atende|me ajuda
ninguem + |me|mais + responde|respondeu|atende|atendeu|fala nada|falou nada|deu retorno
me + responde|respondam|ajuda|ajudem|atende|atendam|liga|da um retorno|da uma posicao
|estou|fico|estamos|continuo + aguardando|esperando|no aguardo + |um|uma|o|a|de + |retorno|resposta|confirmacao|link|posicao
aguardo|espero|so + |um|uma|o|a + retorno|resposta|confirmacao|link|posicao
voces|voce + nao respondem|nao responde|nao atendem|nao atende|viram minha mensagem|viu minha mensagem|receberam minha mensagem|estao ai|esta ai|sumiram|esqueceram de mim
alguma|alguma nova + novidade|noticia|previsao|resposta|posicao|atualizacao
preciso de|quero|queria|gostaria de + |uma|um + resposta|retorno|ajuda|previsao|posicao|informacao|atualizacao
|quero|queria|gostaria de|preciso|posso|consigo + falar com + um atendente|uma atendente|alguem|uma pessoa|voces|a loja
do|sobre|sobre o|com o + meu pedido|pedido|pagamento|pix
da entrega|sobre a entrega|da minha encomenda|da encomenda|de voces|da loja|pelo site|no site|na loja|por aqui|pelo whatsapp
|voces|a loja + |ainda + entregam|entrega|fazem entrega|fazem entregas|estao abertos|esta aberta|esta aberto|abrem|abre|fecham|fecha|atendem|funcionam
|voces|a loja|a entrega + abrem|abre|fecham|fecha|entregam|vai|e + que horas|ate que horas|a que horas
que horas|ate que horas|a que horas|que dia|quando + |voces|a loja + abrem|abre|fecham|fecha|entregam|entrega|chega|vai chegar|sai|vai sair|posso retirar|posso buscar|fica pronto
|ainda|estou|ainda estou|ja estou|estamos|fiquei|ficamos|ficou|continuo|estava + sem + resposta|respostas|retorno|novidade|novidades|noticia|noticias|previsao|registro|registros|duvida|duvidas|entender|entender nada|saber de nada|dinheiro|grana|tempo|carro|celular|bateria|internet|wifi|wi fi|sinal|luz|credito|cartao|frete|desconto|cupom|prejuizo|prejuizos|atraso|demora|stress|estresse|pressa|problema|problemas|falta|compromisso|jeito|troco|talher|talheres|sacola|sacolas|acesso|atendimento|informacao|explicacao|confirmacao|posicao|atualizacao|solucao|comprovante|link|considerar o frete|contar o frete|conseguir pagar|conseguir falar com voces
|fiquei|estou + sem entender + o + valor|prazo|frete|link|site|total
|estou|ainda estou + sem + tempo|carro|dinheiro + para|de + |ir + buscar|retirar|pagar
sem previsao de quando + respondem|entregam|chega|abre|abrem
manda|deixa|pode mandar|pode vir|pode deixar|nao precisa + sem + talher|talheres|sacola|sacolas|troco
seja bem vindo|seja bem vinda|seja bem vindo a|bem vindo|bem vinda + |a casa da baba
da uma olhada no nosso cardapio|confira nosso cardapio
segue|vai|aqui esta|esta ai + |o|meu|nosso|seu + comprovante|link|link de pagamento|cardapio|pix
|so + um instante|um momento|um minuto|um minutinho + |que + |ja te ajudo|ja te atendo|ja te respondo|ja respondo|ja te confirmo por aqui|ja te confirmo isso por aqui
vou conferir|vou verificar|vou ver + |aqui + |e + |ja + |respondo|te respondo|retorno|te retorno|te aviso
recebemos|confirmamos + sua mensagem|seu pedido|seu pagamento
|seu + pedido|pagamento + confirmado|foi confirmado|esta confirmado|entregue|foi entregue|saiu para entrega|esta a caminho|esta em preparo|esta pronto
a equipe da loja responde por aqui|vou encaminhar sua mensagem para a equipe conferir e responder por aqui|ja vamos te atender|ja vamos responder
o link de pagamento venceu de novo mas seu pedido continua guardado|em instantes alguem da equipe te manda um novo link ou combina o pagamento por aqui
|como|em que + posso + |te + ajudar`
const POR_EXTENSO = {
  vc: 'voce', vcs: 'voces', hj: 'hoje', pra: 'para', pro: 'para o', to: 'estou', tou: 'estou', ta: 'esta', n: 'nao', naum: 'nao', td: 'tudo', mto: 'muito',
  msg: 'mensagem', obg: 'obrigada', obrigado: 'obrigada', brigada: 'obrigada', brigado: 'obrigada', blz: 'beleza', pfv: 'por favor', pf: 'por favor',
}
const semRepetir = (texto) => texto.replace(/([a-z])\1+/g, '$1') // "oiii", "nãoo"
const LINHAS = semRepetir(FRASES).trim().split('\n').map((linha) => linha.split(' + ').map((parte) => parte.split('|').map((opcao) => opcao.split(' ').filter(Boolean))))
// Onde terminam as frases da linha que começam em `inicio`.
const finais = (linha, palavras, inicio) => linha.reduce((ate, parte) => [...new Set(ate.flatMap((i) => parte
  .filter((opcao) => opcao.every((palavra, n) => palavras[i + n] === palavra)).map((opcao) => i + opcao.length)))], [inicio])

const LINK_DA_LOJA = /https:\/\/(?:pix\.casadababa\.com\.br\/c\/[a-z0-9_-]+|casadababa\.com\.br(?:\/cardapio)?\/?)/g
const RISO = /\b(?:k{2,}|(?:ha|he|rs){2,}|rs)\b/g
// O 🍝 assina a saudação da loja. Figura que não é mão, rosto de cortesia ou coração é dúvida: "🥜🚫", "😷".
// oxlint-disable-next-line no-misleading-character-class -- o tom de pele e o seletor da figura saem sozinhos também
const CORTESIA = /[👍👏👋🙏🤝🙌👌❤💛💚💙💜🧡🤍💕😊🙂😀😃😄😁😆😅😂🤣😉😍🥰😘🤗🤔😢😭🎉✨✅🍝\u{1F3FB}-\u{1F3FF}\u{FE0F}]/gu

// `texto` já vem sem acento e em minúscula. O teto limita a conta: fala comprida não é frase do dia a dia.
export function soFalaDoDiaADia(texto) {
  if (!texto.trim() || texto.length > 600) return false
  const palavras = semRepetir(texto.replace(LINK_DA_LOJA, ' ').replace(RISO, ' ').replace(CORTESIA, ' ')
    .replace(/\b\d{1,2}:\d{2}\b/g, '0')
    .replace(/[\s.,!?;:…()"'“”‘’–—*_~#-]+/g, ' ')
    .replace(/(?<=^| )\d{1,5}(?:h\d{0,2}|hs|min)?(?= |$)/g, '#')
    .replace(/(?<=^| )[a-z]+(?= |$)/g, (palavra) => POR_EXTENSO[palavra] ?? palavra)).split(' ').filter(Boolean)
  const chega = new Set([0])
  palavras.forEach((_, i) => {
    if (chega.has(i)) LINHAS.forEach((linha) => finais(linha, palavras, i).forEach((fim) => chega.add(fim)))
  })
  return chega.has(palavras.length)
}
