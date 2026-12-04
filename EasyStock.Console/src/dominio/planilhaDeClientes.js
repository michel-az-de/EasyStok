// #3627: a planilha de Clientes (Cadastros > Clientes). Leva o filtro inteiro da tela, todas as páginas, com o
// relacionamento que a lista mostra (estágio, gasto, ticket, última compra e tags).
import { carimboDaPlanilha } from './carimboDaPlanilha'
import { emailCadastro, situacaoDaLinha, telefoneCadastro, telefoneNaTela } from './cadastros'
import { nomeExibido } from './nomeDoContato'
import { estagioDoCliente, tagsVisiveis } from './relacionamento'
import { rotuloDaTag } from './tag'

const numero = (v) => (Number.isFinite(v) ? v : null)
const situacao = (c) => { const s = situacaoDaLinha('clientes', c, false); return s.rotulo ?? s.texto }

const instante = (iso) => (iso ? new Date(iso) : null)

const COLUNAS = [
  { titulo: 'Nome', tipo: 'texto', valor: (c) => nomeExibido({ nome: c.nome || c.contatoInformado?.nome, telefone: telefoneCadastro(c) }) },
  { titulo: 'Telefone', tipo: 'texto', valor: (c) => telefoneNaTela(telefoneCadastro(c)) ?? '' },
  { titulo: 'E-mail', tipo: 'texto', valor: (c) => emailCadastro(c) ?? '' },
  { titulo: 'Situação', tipo: 'texto', valor: situacao },
  { titulo: 'Estágio', tipo: 'texto', valor: (c) => estagioDoCliente(c.relacao?.estagio) ?? '' },
  { titulo: 'Em risco', tipo: 'simNao', valor: (c) => c.relacao?.emRisco === true },
  { titulo: 'Compras', tipo: 'inteiro', valor: (c) => numero(c.relacao?.compras) },
  { titulo: 'Gasto total', tipo: 'moeda', valor: (c) => numero(c.relacao?.gastoTotal) },
  { titulo: 'Ticket médio', tipo: 'moeda', valor: (c) => numero(c.relacao?.ticketMedio) },
  // Instantes UTC viram o dia de quem exporta: compra às 22h de Brasília não pode cair no dia seguinte.
  { titulo: 'Última compra', tipo: 'data', valor: (c) => instante(c.relacao?.ultimaCompraEm) },
  { titulo: 'Cliente desde', tipo: 'data', valor: (c) => instante(c.relacao?.criadoEm) },
  { titulo: 'Tags', tipo: 'texto', valor: (c) => tagsVisiveis(c.relacao?.tags).map(rotuloDaTag).join(', ') },
]

export const planilhaDeClientes = (clientes, { total = clientes.length, cortado = false } = {}, agora = new Date()) => ({
  ...carimboDaPlanilha('clientes', agora, { mostrados: clientes.length, total, cortado, singular: 'cliente', plural: 'clientes' }),
  aba: 'Clientes',
  titulo: 'Clientes',
  colunas: COLUNAS,
  linhas: clientes,
})
