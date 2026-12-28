// #4124, Financeiro, regra de domínio: tradução das frases da API (F04), Ajuda por tela (F05) e o que falta (F15).
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'
registerHooks({ resolve(spec, contexto, proximo) {
  if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
    try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
  }
  return proximo(spec, contexto)
} })
const fin = await import('../src/dominio/financeiro.js')
const { contextoDaAjuda } = await import('../src/features/ajuda/diagnosticoDoConsole.js')
let ruim = 0
const caso = (nome, fn) => { try { fn(); console.log(`ok    ${nome}`) } catch (e) { ruim = 1; console.log(`FALHA ${nome}\n      ${e.message.split('\n').slice(0, 6).join(' | ').slice(0, 400)}`) } }

caso('F04: a frase da API chega em português de gente', () => {
  const HA_ABERTAS = (onde) => `Há contas abertas ${onde}. Pague ou cancele essas contas antes de inativar.`
  const tabela = {
    'Ja existe centro de custo com este codigo.': 'Já existe um centro de custo com este código.',
    'Categoria financeira nao encontrada.': 'A categoria não foi encontrada. Atualize a lista.',
    'Categoria financeira esta inativa.': 'Esta categoria está inativa. Escolha outra.',
    'Centro de custo invalido ou inativo.': 'Este centro de custo está inativo. Escolha outro.',
    'Categoria de receita nao pode ser usada em conta a pagar.': 'Esta categoria é de receita. Escolha uma de despesa.',
    'Categoria de despesa nao pode ser usada em conta a receber.': 'Esta categoria é de despesa. Escolha uma de receita.',
    'Tipo da sub-categoria deve coincidir com o pai.': 'A subcategoria precisa ser do mesmo tipo da principal.',
    'Tipo do destino incompativel com o desta categoria.': 'O destino é de outro tipo. Escolha uma categoria do mesmo tipo.',
    'Mover criaria ciclo na hierarquia.': 'Uma categoria não pode ficar dentro dela mesma.',
    'Categoria nao pode ser pai de si mesma.': 'Uma categoria não pode ficar dentro dela mesma.',
    'Categoria possui contas abertas — finalize-as antes de inativar.': HA_ABERTAS('nesta categoria'),
    'Centro de custo possui contas abertas — finalize-as antes de inativar.': HA_ABERTAS('neste centro de custo'),
    'Soma dos pagamentos confirmados nao pode exceder o valor da parcela.': 'O valor passa do que falta nesta parcela.',
    'Valor do pagamento deve ser positivo.': 'Informe um valor maior que zero.',
    'Valor da parcela deve ser maior que o ja recebido.': 'O valor da parcela precisa ser maior que o já recebido.',
    'Parcela ja paga — use estorno.': 'Esta parcela já foi paga. Para desfazer, estorne o pagamento.',
    'Parcela nao encontrada.': 'Esta parcela não foi encontrada. Atualize a lista.',
    'Nao e possivel registrar pagamento em parcela cancelada.': 'Esta parcela foi cancelada e não recebe pagamento.',
    'Nao e possivel cancelar parcela com pagamento confirmado — use estorno antes.': 'Esta parcela já tem pagamento. Estorne o pagamento antes de cancelar.',
    'Conta paga e imutavel — use estorno.': 'Conta paga não pode ser alterada. Estorne o pagamento antes.',
    'Conta paga nao pode ser cancelada — use estorno de pagamentos.': 'Esta conta já foi paga. Estorne os pagamentos antes de cancelar.',
    'Estorno concorrente; recarregue a pagina e tente de novo.': 'Outra pessoa mexeu neste pagamento agora. Atualize e confira.',
    'Nome e obrigatorio.': 'Informe o nome.', 'Codigo e obrigatorio.': 'Informe o código.',
    'Loja nao encontrada nesta empresa.': 'Esta loja não foi encontrada. Recarregue a página.',
    'So e possivel adicionar parcelas em conta Rascunho.': 'Só conta em rascunho aceita parcela nova.',
    'So e possivel remover parcelas em conta Rascunho.': 'Só dá para remover parcela de conta em rascunho.',
    'Ja existe parcela com numero 3.': 'Já existe a parcela 3.',
    'So Rascunho pode ser emitida (status atual: Aberta).': 'Só conta em rascunho pode ser emitida.',
    'Conta sem parcelas nao pode ser emitida.': 'Adicione uma parcela antes de emitir.',
    'Conta cancelada e imutavel.': 'Conta cancelada não pode ser alterada.',
    'So confirmado pode ser estornado (atual: Estornado).': 'Este pagamento não pode ser estornado: ele já foi estornado ou ainda não foi confirmado.',
    'Motivo do cancelamento e obrigatorio.': 'Escreva o motivo.',
    'Nome da categoria nao pode ser vazio.': 'Informe o nome.', 'Nome do centro de custo nao pode ser vazio.': 'Informe o nome.',
    'Codigo do centro de custo nao pode ser vazio.': 'Informe o código.',
    'Descricao da conta a pagar nao pode ser vazia.': 'Escreva a descrição da conta.',
    'Descricao da conta a receber nao pode ser vazia.': 'Escreva a descrição da conta.',
    'Categoria financeira e obrigatoria.': 'Escolha a categoria.',
    'Categoria pai nao encontrada.': 'A categoria principal não foi encontrada. Atualize a lista.',
    'Metodo do pagamento e obrigatorio.': 'Escolha a forma de pagamento.',
    'So a parcela aberta pode ter o valor ajustado.': 'Só dá para ajustar o valor de parcela aberta.',
    'Conta a pagar nao encontrada.': 'A conta não foi encontrada.', 'Conta a receber nao encontrada.': 'A conta não foi encontrada.',
  }
  const erradas = Object.entries(tabela).filter(([api, tela]) => fin.mensagemFinanceira(api) !== tela).map(([api]) => api)
  assert.deepEqual(erradas, [])
  assert.equal(fin.mensagemFinanceira('Conta a pagar nao encontrada. (404)'), 'A conta não foi encontrada.', 'status no fim')
})

const TELAS = {
  caixa: ['Abra o caixa e lance o que entrar ou sair em dinheiro. Um lançamento errado pode ser estornado enquanto o caixa está aberto.', 'Para fechar, conte o dinheiro da gaveta e digite o valor. Depois de fechar, o caixa do dia não reabre.'],
  'visao-geral': ['Mostra o que vence, o que está atrasado e o saldo previsto.', 'O saldo previsto não conta o dinheiro que já está no caixa nem os pedidos a receber.'],
  pagar: ['Use Nova conta para lançar o que a loja deve. Abra a conta para registrar um pagamento, editar ou cancelar.', 'Conta em rascunho só entra nos vencimentos depois de emitida.'],
  receber: ['Aqui fica o que a loja tem a receber. Abra a conta para registrar o recebimento, editar ou cancelar.', 'Para devolver um valor já recebido, abra a conta e estorne o registro na parcela.'],
  extrato: ['Escolha o período para ver tudo que entrou e saiu: contas, pedidos e Caixa.', 'Pagamento de pedido cancelado continua nos totais até a devolução ser registrada.'],
  relatorios: ['Escolha as datas De e Até para consultar o período.', 'Use Ampliar relatório para ler a tabela ou Exportar planilha para trabalhar com os dados.'],
  categorias: ['As categorias agrupam as contas nos relatórios: despesa em contas a pagar, receita em contas a receber.', 'Categoria com conta aberta não pode ser inativada. Pague ou cancele as contas antes.'],
  'centros-custo': ['O centro de custo diz em que área o dinheiro é gasto, como Cozinha ou Entregas.', 'Centro com conta aberta não pode ser inativado. Pague ou cancele as contas antes.'],
  'fechamentos-legados': ['Fechamentos feitos no aplicativo antigo, só para consulta.'],
}
caso('F05: cada tela do Financeiro tem a sua ajuda', () => {
  const acoes = Object.fromEntries(['visualizarContasPagar', 'visualizarContasReceber', 'gerenciarCategoriasFinanceiras', 'gerenciarCentrosCusto', 'verCadastrosFinanceiros', 'verFechamentosLegados', 'gerenciarCaixa'].map((n) => [n, true]))
  for (const [tela, passos] of Object.entries(TELAS)) assert.deepEqual(contextoDaAjuda({ moduloId: 'financeiro', modulo: 'financeiro', tela }, true, { acoes }).passos, passos, tela)
})

caso('F15: diz de uma vez só o que falta', () => {
  const cheio = { descricao: 'Gás', categoria: 'c', centavos: 100, quantidade: 1, emissao: '2026-12-01', vencimento: '2026-12-02' }
  assert.equal(fin.motivoContaInvalida({ ...cheio, descricao: ' ', categoria: '', centavos: 0 }), 'Falta: descrição, categoria e valor.')
  assert.equal(fin.motivoContaInvalida({ ...cheio, categoria: '' }), 'Falta: categoria.')
  assert.equal(fin.motivoContaInvalida({ ...cheio, centavos: 0, outrasFaltas: [false, 'forma de pagamento'] }), 'Falta: valor e forma de pagamento.')
  assert.equal(fin.motivoContaInvalida(cheio), null)
})
process.exit(ruim)
