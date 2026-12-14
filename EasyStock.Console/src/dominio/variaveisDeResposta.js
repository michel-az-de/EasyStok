// Variáveis que os textos das respostas prontas aceitam: o que a equipe escreve entre chaves.


// As cinco variáveis que o texto aceita. Quem escreve precisa ver a lista.
export const VARIAVEIS = [
  { chave: 'nome', descricao: 'primeiro nome de quem está na conversa' },
  { chave: 'faixa', descricao: 'janela de entrega do pedido' },
  { chave: 'pedido', descricao: 'número do pedido em andamento, o mesmo que o cliente lê' },
  { chave: 'abre', descricao: 'quando a loja abre de novo (só na regra Fora do horário)' },
  { chave: 'linkCardapio', descricao: 'link do cardápio (só na regra Primeira resposta)' },
]


export const VARIAVEIS_DA_API = [
  { chave: 'nome', descricao: 'primeiro nome do cliente' },
  { chave: 'pedido', descricao: 'número do pedido em andamento, o mesmo que o cliente lê' },
  { chave: 'faixa', descricao: 'dia e hora agendados da entrega' },
]

// #3461: só no gatilho de pagamento confirmado o EasyStok preenche também as chaves do recibo

const semAcentoNemCaixa = (s) => s.toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '')

export const variaveisDaApi = () => VARIAVEIS_DA_API

export function sugestaoDeVariavel(chave) {
  const chaves = variaveisDaApi().map((v) => v.chave)
  const limpa = semAcentoNemCaixa(String(chave).trim())
  return chaves.includes(limpa) ? limpa : limpa.split('_').find((parte) => chaves.includes(parte)) ?? null
}
