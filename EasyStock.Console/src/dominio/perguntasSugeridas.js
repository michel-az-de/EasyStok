// #4070: o que mais se pergunta nas conversas, pronto para escrever no campo (sem IA). O que o cadastro ou o pedido já
// respondem sai da lista. A ordem é a de utilidade: as quatro primeiras que faltam também ficam no "+".
import { faltaPagar, totalPago } from './pagamento'

const enderecoDe = (c) => c.cliente?.endereco || c.cliente?.enderecoCapturado || c.pedido?.endereco || ''
const itensDe = (c) => c.pedido?.itens?.length > 0
// Sem o total do servidor (rascunho local) não há cardápio aqui para somar: vale o dinheiro que já entrou.
const quitado = ({ pedido }) => (pedido?.totalApi > 0 ? faltaPagar(pedido) === 0 : totalPago(pedido) > 0)

export const PERGUNTAS_SUGERIDAS = [
  { id: 'endereco', titulo: 'Endereço', texto: 'Qual é o endereço da entrega? Rua, número e bairro, por favor.', respondida: (c) => Boolean(enderecoDe(c)) },
  { id: 'casa-ou-predio', titulo: 'Casa ou prédio', texto: 'É casa ou prédio? Se for prédio, me conta o bloco e o apartamento, por favor.', respondida: (c) => /\b(apto?\.?|apartamento|bloco|casa|torre)\b/i.test(String(enderecoDe(c))) },
  { id: 'data-horario', titulo: 'Data e horário', texto: 'Para que dia e horário você quer receber?', respondida: (c) => Boolean(c.pedido?.janela) },
  { id: 'pessoas', titulo: 'Quantas pessoas', texto: 'Para quantas pessoas vai ser? Assim eu indico a quantidade certa.', respondida: itensDe },
  { id: 'alergia', titulo: 'Alergia ou restrição', texto: 'Alguém tem alergia ou restrição a algum alimento?', respondida: (c) => /al[eé]rg|restri|gl[uú]ten|lactose/i.test([c.cliente?.observacoes, ...(c.cliente?.tags ?? [])].join(' ')) },
  { id: 'preparo', titulo: 'Pronto ou para finalizar', texto: 'Você prefere receber pronto para comer ou para finalizar em casa?', respondida: () => false },
  { id: 'pagamento', titulo: 'Pagamento', texto: 'Como prefere pagar: Pix ou link de pagamento?', respondida: (c) => Boolean(c.pedido?.cobranca) || quitado(c) },
  { id: 'quem-recebe', titulo: 'Quem recebe', texto: 'Qual é o nome de quem vai receber?', respondida: () => false },
  { id: 'entrega-ou-retirada', titulo: 'Entrega ou retirada', texto: 'Você prefere que a gente entregue ou vai retirar na loja?', respondida: (c) => Boolean(c.pedido?.entrega || c.pedido?.enderecoId || c.pedido?.frete > 0) },
  { id: 'como-conheceu', titulo: 'Como conheceu a loja', texto: 'Só por curiosidade: como você conheceu a nossa loja?', respondida: (c) => Boolean(c.origem?.fonte) && c.origem.fonte !== 'direto' },
  { id: 'confirmar', titulo: 'Confirmar pedido e total', texto: 'Posso confirmar o seu pedido e o total antes de separar?', respondida: quitado },
]

export const perguntasQueFaltam = (conversa) => PERGUNTAS_SUGERIDAS.filter((p) => !p.respondida(conversa ?? {}))
