/* eslint-disable no-console */
// Prova da issue #1769 (homologação da onda 3, de 13/10/2026): Cardápio, Produção, Cozinha,
// Financeiro, Entregas, Configurações e o hall. Só regra pura e tradução, sem navegador.
//
//   A  Estoque do dia: contagem que foge do saldo pede confirmação com os dois números;
//   B  editor do prato: a porção que já existe vira a primeira linha; preço negativo é recusado;
//   C  Calculadora: só as unidades do rendimento; recusa da API na língua da casa;
//   D  imagem do cardápio: o que não é imagem e o que passa de 6 MB dizem o que houve;
//   E  textos: "por porção", decimal com vírgula, rendimento alto demais, etiqueta sem repetir;
//   F  Cozinha: marcar entregue de outro dia ou com saldo pede confirmação; o dia fica na aba;
//   G  perfis: menu, cartões e busca do hall só oferecem a tela que a matriz de ações abre;
//   H  Extrato pelo critério do Caixa do dia (suprimento e sangria não contam);
//   I  caixa fechado: o contado sai da observação do fechamento; o hall diz que fechou;
//   J  formulários: parcelas fora de 1 a 60 e período invertido dizem o que falta;
//   K  miúdos: rota que não existe, status da Agenda, relatório zerado, dias com movimento;
//   L  endereço com a palavra "CEP" e ponto final: o que é validado é o que vai ao EasyStok.
//
//   node ferramentas/prova-1769-modulos.mjs

import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
  load(url, contexto, proximo) {
    if (url.endsWith('/infra/fonteDados.js')) {
      return { format: 'module', shortCircuit: true, source: "export const FONTE_API = true\nexport const API_BASE = ''\n" }
    }
    return proximo(url, contexto)
  },
})

const producao = await import('../src/dominio/producao.js')
const porcoes = await import('../src/dominio/porcoes.js')
const anexos = await import('../src/dominio/anexos.js')
const formato = await import('../src/dominio/formato.js')
const kds = await import('../src/dominio/kds.js')
const modulos = await import('../src/dominio/modulos.js')
const { rotaDaHash, ROTA_HALL, ROTA_MODULO } = await import('../src/dominio/rota.js')
const { roteiroDoDia } = await import('../src/dominio/roteiroDoDia.js')
const financeiro = await import('../src/dominio/financeiro.js')
const caixa = await import('../src/dominio/caixa.js')
const { indicadoresDoHall } = await import('../src/dominio/pulsoDoHall.js')
const { rotuloDoStatusNaAgenda } = await import('../src/dominio/entregasApi.js')
const { FORMATO_DO_ENDERECO, recusaDoEndereco } = await import('../src/dominio/cliente.js')
const { enderecoParaApi } = await import('../src/infra/api/traducaoCliente.js')
const { erroDaReceita } = await import('../src/aplicacao/receitas.js')
const { guardarAmanhaDesde, lerAmanhaDesde } = await import('../src/aplicacao/diaDaCozinha.js')

let passou = 0
const falhas = []
const confere = async (descricao, fn) => {
  try {
    await fn()
    passou += 1
    console.log('ok    ' + descricao)
  } catch (erro) {
    falhas.push(descricao)
    console.log(`FALHA ${descricao}\n      ${String(erro.message).split('\n').filter(Boolean).slice(0, 3).join(' ')}`)
  }
}
const semEspacoDuro = (texto) => String(texto).replace(/\s/g, ' ')

// A. Estoque do dia -----------------------------------------------------------------------------
await confere('A: contagem de 999999999 com saldo 8 pede confirmação com os dois números', () => {
  assert.equal(producao.contagemForaDoComum(8, '999999999'), 'O saldo é 8 e você digitou 999.999.999. Confirmar?')
  assert.equal(producao.contagemForaDoComum(8, '81'), 'O saldo é 8 e você digitou 81. Confirmar?')
  assert.equal(producao.contagemForaDoComum(500, '1501'), 'O saldo é 500 e você digitou 1.501. Confirmar?')
  assert.equal(producao.contagemForaDoComum(0, '11'), 'O saldo é 0 e você digitou 11. Confirmar?')
})
await confere('A: contagem comum (para menos, igual, até 10 vezes e até 1.000 a mais) grava direto', () => {
  for (const [saldo, contagem] of [[8, '7'], [8, '8'], [8, '80'], [8, '0'], [0, '10'], [500, '1500'], [5.5, '6'], [8, 'abc'], [8, '']]) {
    assert.equal(producao.contagemForaDoComum(saldo, contagem), null, `${saldo} -> ${contagem}`)
  }
})

// B. Editor do prato ----------------------------------------------------------------------------
await confere('B: "Adicionar porção" em prato de porção única leva a porção e o preço para a primeira linha', () => {
  const linhas = porcoes.comMaisUmaPorcao([], { rotulo: '800 g', centavos: 5235 })
  assert.equal(linhas.length, 2)
  assert.deepEqual([linhas[0].rotulo, linhas[0].preco, linhas[0].padrao], ['800 g', '52,35', true])
  assert.deepEqual([linhas[1].rotulo, linhas[1].preco, linhas[1].padrao], ['', '', false])
  assert.equal(porcoes.resumoDoItem(linhas).preco, 52.35)
})
await confere('B: prato novo, sem porção nem preço, e prato que já tem porções só ganham a linha nova', () => {
  assert.equal(porcoes.comMaisUmaPorcao([], { rotulo: '', centavos: 0 }).length, 1)
  assert.equal(porcoes.comMaisUmaPorcao([]).length, 1)
  const duas = porcoes.comMaisUmaPorcao([{ ...porcoes.porcaoNova(), rotulo: '300 g', preco: '24,90' }], { rotulo: '800 g', centavos: 5235 })
  assert.deepEqual(duas.map((l) => l.rotulo), ['300 g', ''])
})
await confere('B: preço negativo na porção é recusado com frase clara, em vez de gravar o valor sem o sinal', () => {
  const linha = (preco) => [{ ...porcoes.porcaoNova(), rotulo: '300 g', preco }]
  assert.equal(porcoes.erroDasPorcoes(linha('-10')), 'O preço não pode ser negativo. Digite só o valor, como 10,00.')
  assert.equal(porcoes.erroDasPorcoes(linha('- 10,00')), 'O preço não pode ser negativo. Digite só o valor, como 10,00.')
  assert.equal(porcoes.erroDasPorcoes(linha('10')), null)
  assert.equal(porcoes.erroDasPorcoes(linha('')), 'Cada porção precisa de preço.')
})

// C. Calculadora --------------------------------------------------------------------------------
await confere('C: receita em porções só oferece porções; em peso, g e kg; em volume, ml e litros', () => {
  assert.deepEqual(producao.unidadesDaCalculadora('Un'), [{ valor: 'Un', rotulo: 'porções' }])
  assert.deepEqual(producao.unidadesDaCalculadora('Kg').map((o) => o.valor), ['G', 'Kg'])
  assert.deepEqual(producao.unidadesDaCalculadora('G').map((o) => o.valor), ['G', 'Kg'])
  assert.deepEqual(producao.unidadesDaCalculadora('L').map((o) => o.valor), ['Ml', 'L'])
  // Sem receita escolhida, todas: ainda não há com o que comparar.
  assert.deepEqual(producao.unidadesDaCalculadora(undefined).map((o) => o.valor), ['Un', 'G', 'Kg', 'Ml', 'L'])
})
await confere('C: trocar de receita leva a unidade junto quando ela deixa de servir', () => {
  assert.equal(producao.unidadeAoTrocarReceita('Kg', 'Un'), 'Un')
  assert.equal(producao.unidadeAoTrocarReceita('Kg', 'G'), 'Kg')
  assert.equal(producao.unidadeAoTrocarReceita('Un', 'Kg'), 'G')
})
await confere('C: a recusa de unidade da API vira frase da casa; outro erro passa como veio', () => {
  const daApi = 'Unidade desejada (Kg) incompativel com rendimento do produto (Un): Grupos incompativeis: Massa vs Contagem.'
  const frase = producao.fraseDaCalculadora(daApi, 'Un')
  assert.equal(frase, 'Esta receita rende em porções: escolha a quantidade em porções.')
  assert.doesNotMatch(frase, /Massa|Contagem|incompat|\(Un\)/)
  assert.equal(producao.fraseDaCalculadora(daApi, 'Kg'), 'Esta receita rende em kg: escolha a quantidade em g ou kg.')
  assert.equal(producao.fraseDaCalculadora(daApi, undefined), 'A unidade escolhida não combina com o rendimento desta receita. Escolha outra unidade.')
  assert.equal(producao.fraseDaCalculadora('Sem conexão com o EasyStok.', 'Un'), 'Sem conexão com o EasyStok.')
})

// D. Imagem do cardápio -------------------------------------------------------------------------
await confere('D: arquivo que não é imagem e imagem acima de 6 MB dizem o que houve, antes de enviar', () => {
  const MB = 1024 * 1024
  assert.equal(anexos.LIMITE_IMAGEM_DO_CARDAPIO_BYTES, 6 * MB)
  assert.equal(anexos.recusaDaImagemDoCardapio({ type: 'text/plain', size: 20 }), 'Este arquivo não é uma imagem. Use PNG ou JPG.')
  assert.equal(anexos.recusaDaImagemDoCardapio({ type: 'application/pdf', size: 20 }), 'Este arquivo não é uma imagem. Use PNG ou JPG.')
  assert.equal(anexos.recusaDaImagemDoCardapio({ type: 'image/png', size: 7 * MB }), 'A imagem passa de 6 MB. Reduza e envie de novo.')
  assert.equal(anexos.recusaDaImagemDoCardapio({ type: 'image/png', size: 6 * MB }), null)
  assert.equal(anexos.recusaDaImagemDoCardapio({ type: 'image/jpeg', size: 300000 }), null)
  assert.equal(anexos.recusaDaImagemDoCardapio({ type: 'image/webp', size: 300000 }), null)
  assert.equal(anexos.recusaDaImagemDoCardapio(null), 'Escolha o arquivo da imagem.')
})

// E. Textos -------------------------------------------------------------------------------------
await confere('E: custo "por porção", no singular; decimal com vírgula', () => {
  assert.equal(producao.custoPorUnidadeDoRendimento('Un'), 'porção')
  assert.equal(producao.custoPorUnidadeDoRendimento('Kg'), 'kg')
  assert.equal(formato.numeroBr(5.5), '5,5')
  assert.equal(formato.numeroBr(0.5), '0,5')
  assert.equal(formato.numeroBr(3), '3')
})
await confere('E: rendimento 999999999 tem frase própria; vazio e zero seguem com a de antes', () => {
  const receita = (rendimento) => erroDaReceita({ rendimento, unidadeRendimento: 'Un', linhas: [] })
  assert.equal(receita('999999999'), 'O rendimento passa de 1.000.000. Confira o número.')
  assert.equal(receita(''), 'Diga quanto a receita rende (maior que zero).')
  assert.equal(receita('0'), 'Diga quanto a receita rende (maior que zero).')
  assert.equal(receita('abc'), 'Diga quanto a receita rende (maior que zero).')
  assert.equal(receita('4'), null)
  assert.equal(receita('1000000'), null)
})
await confere('E: a etiqueta não repete a porção que o nome do prato já diz', () => {
  assert.equal(producao.tituloDaEtiqueta('Lasanha bolonhesa clássica 800 g', 800), 'Lasanha bolonhesa clássica 800 g')
  assert.equal(producao.tituloDaEtiqueta('Talharim 500g', 500), 'Talharim 500g')
  assert.equal(producao.tituloDaEtiqueta('Nhoque ao sugo', 300), 'Nhoque ao sugo · 300 g')
  assert.equal(producao.tituloDaEtiqueta('Nhoque ao sugo', null), 'Nhoque ao sugo')
})

// F. Cozinha ------------------------------------------------------------------------------------
const AGORA = Date.parse('2026-10-13T22:59:00-03:00')
const pedidoDeAmanha = { status: 'saiu_para_entrega', janela: { label: 'Manhã', data: '2026-10-14', inicio: '09:00:00', fim: '12:00:00' } }
const pedidoDeHoje = { status: 'saiu_para_entrega', janela: { label: 'Noite', data: '2026-10-13', inicio: '19:00:00', fim: '21:00:00' } }
await confere('F: marcar entregue pedido de outro dia pede confirmação e diz para quando ele é', () => {
  assert.equal(kds.confirmacaoAoEntregar(pedidoDeAmanha, AGORA), 'Este pedido é para amanhã, 9h. Marcar entregue mesmo assim?')
  assert.equal(kds.confirmacaoAoEntregar({ ...pedidoDeAmanha, janela: { ...pedidoDeAmanha.janela, data: '2026-10-16', inicio: '14:30:00' } }, AGORA),
    'Este pedido é para 16/10, 14h30. Marcar entregue mesmo assim?')
  assert.equal(kds.confirmacaoAoEntregar({ agendadoParaEm: '2026-10-14T17:00:00Z' }, AGORA), 'Este pedido é para amanhã. Marcar entregue mesmo assim?')
  assert.equal(kds.confirmacaoAoEntregar(pedidoDeHoje, AGORA), null)
})
await confere('F: com saldo a receber, o cartão diz quanto cobrar e a entrega pergunta com o valor', () => {
  const comSaldo = { ...pedidoDeHoje, pagoEm: '2026-10-13T20:00:00Z', saldoAReceber: 25 }
  assert.equal(semEspacoDuro(kds.cobrancaNaEntrega(comSaldo)), 'Cobrar R$ 25,00 na entrega')
  assert.equal(semEspacoDuro(kds.confirmacaoAoEntregar(comSaldo, AGORA)), 'Faltam R$ 25,00. Marcar entregue mesmo assim?')
  assert.equal(semEspacoDuro(kds.confirmacaoAoEntregar({ ...pedidoDeAmanha, saldoAReceber: 51 }, AGORA)),
    'Faltam R$ 51,00. Este pedido é para amanhã, 9h. Marcar entregue mesmo assim?')
  // Sem o saldo na resposta do KDS (o que a API devolve hoje), a tela não afirma nada sobre dinheiro.
  for (const semSaldo of [pedidoDeHoje, { ...pedidoDeHoje, saldoAReceber: 0 }, { ...pedidoDeHoje, saldoAReceber: null }]) {
    assert.equal(kds.cobrancaNaEntrega(semSaldo), null)
    assert.equal(kds.confirmacaoAoEntregar(semSaldo, AGORA), null)
  }
})
await confere('F: só a última etapa pergunta; as outras seguem num toque', () => {
  assert.equal(kds.pedeConfirmacaoAoAvancar(pedidoDeAmanha, 'preparando', AGORA), null)
  assert.equal(kds.pedeConfirmacaoAoAvancar(pedidoDeAmanha, 'saiu_para_entrega', AGORA), null)
  assert.match(kds.pedeConfirmacaoAoAvancar(pedidoDeAmanha, 'entregue', AGORA), /^Este pedido é para amanhã/)
})
await confere('F: o roteiro de entregas leva o saldo a cobrar do pedido', () => {
  const base = { id: 'p1', numeroCurto: 'D1BA92D4', clienteNome: 'Cliente Entrega', status: 'saiu_para_entrega', pagoEm: '2026-10-13T20:00:00Z', janela: pedidoDeHoje.janela }
  const linha = (pedido) => roteiroDoDia({ data: '2026-10-13', pedidos: [pedido], viagens: [], entregadores: [], janelas: [], bloqueios: [] }).grupos[0].pedidos[0]
  assert.equal(linha({ ...base, saldoAReceber: 25 }).aCobrar, 25)
  assert.equal(linha(base).aCobrar, null)
  assert.equal(linha(base).pago, true)
})
await confere('F: o dia escolhido na fila da Cozinha fica guardado na aba', () => {
  const mapa = new Map()
  const aba = { getItem: (k) => mapa.get(k) ?? null, setItem: (k, v) => mapa.set(k, v), removeItem: (k) => mapa.delete(k) }
  assert.equal(lerAmanhaDesde(aba), null)
  guardarAmanhaDesde('2026-10-13', aba)
  assert.equal(lerAmanhaDesde(aba), '2026-10-13')
  assert.deepEqual(kds.diaDaFilaDaCozinha(lerAmanhaDesde(aba), AGORA), { amanha: true, data: '2026-10-14' })
  // Virou o dia: o "amanhã" guardado deixa de valer e a fila volta para hoje (#1584).
  assert.deepEqual(kds.diaDaFilaDaCozinha(lerAmanhaDesde(aba), AGORA + 86400000), { amanha: false, data: null })
  guardarAmanhaDesde(null, aba)
  assert.equal(lerAmanhaDesde(aba), null)
  mapa.set('easystok.cozinha.amanhaDesde', 'lixo')
  assert.equal(lerAmanhaDesde(aba), null)
  assert.equal(lerAmanhaDesde({ getItem: () => { throw new Error('bloqueado') } }), null)
})

// G. Perfis -------------------------------------------------------------------------------------
// A matriz que `GET /api/auth/me/modulos` devolveu no laboratório para cada perfil (13/10).
const NADA = {
  editarCardapio: false, editarProducao: false, gerenciarCaixa: false, visualizarContasPagar: false, visualizarContasReceber: false,
  gerenciarContasPagar: false, gerenciarContasReceber: false, gerenciarCategoriasFinanceiras: false, gerenciarCentrosCusto: false,
  editarAtendimento: false, controlarLoja: false,
}
const ATENDIMENTO = { ...NADA, reabrirConversa: true }
const DONA = Object.fromEntries(Object.keys(ATENDIMENTO).map((acao) => [acao, true]))
const telasDe = (id, acoes) => modulos.telasDoMenu(modulos.moduloPorId(id), { fonteApi: true, acoes }).map((t) => t.id)
await confere('G: o Atendimento não vê Banco de imagens nem as sete telas de contas; o Caixa do dia continua', () => {
  assert.deepEqual(telasDe('cardapio', ATENDIMENTO), ['itens', 'categorias'])
  assert.deepEqual(telasDe('financeiro', ATENDIMENTO), ['caixa'])
  assert.deepEqual(telasDe('entregas', ATENDIMENTO), ['painel', 'agenda', 'janelas'])
})
await confere('G: a dona continua vendo tudo, e quem lê só um lado das contas vê o que esse lado abre', () => {
  assert.deepEqual(telasDe('cardapio', DONA), ['itens', 'categorias', 'imagens'])
  assert.equal(telasDe('financeiro', DONA).length, 8)
  assert.deepEqual(telasDe('financeiro', { ...NADA, visualizarContasPagar: true }),
    ['caixa', 'visao-geral', 'pagar', 'extrato', 'relatorios', 'categorias', 'centros-custo'])
})
await confere('G: sem a matriz (rota digitada, modo demonstração) nada é filtrado', () => {
  assert.equal(modulos.telasDoMenu(modulos.moduloPorId('financeiro'), { fonteApi: true }).length, 8)
  assert.deepEqual(modulos.telasDoMenu(modulos.moduloPorId('financeiro'), { fonteApi: false, acoes: NADA }).map((t) => t.id), ['caixa'])
  assert.equal(modulos.telasDoMenu(modulos.moduloPorId('cardapio'), { fonteApi: true }).length, 3)
})
await confere('G: cartões e busca do hall seguem a mesma matriz', () => {
  const doAtendimento = modulos.modulosDoHall({ fonteApi: true, acoes: ATENDIMENTO })
  const financeiroDoHall = doAtendimento.find((m) => m.id === 'financeiro')
  assert.deepEqual(financeiroDoHall.telas.map((t) => t.id), ['caixa'])
  assert.equal(financeiroDoHall.disponivel, true)
  assert.deepEqual(modulos.buscarDestinosDoConsole(doAtendimento, 'banco de imagens'), [])
  // "extrato" está no resumo do Financeiro: a busca oferece a área, mas só a tela que o perfil abre.
  assert.deepEqual(modulos.buscarDestinosDoConsole(doAtendimento, 'extrato').map((d) => d.href), ['#/m/financeiro/caixa'])
  assert.deepEqual(modulos.buscarDestinosDoConsole(doAtendimento, 'centros de custo'), [])
  assert.deepEqual(modulos.buscarDestinosDoConsole(doAtendimento, 'caixa').map((d) => d.href), ['#/m/financeiro/caixa'])
  const daDona = modulos.modulosDoHall({ fonteApi: true, acoes: DONA })
  assert.deepEqual(modulos.buscarDestinosDoConsole(daDona, 'banco de imagens').map((d) => d.href), ['#/m/cardapio/imagens'])
})
await confere('G: tela aberta pelo endereço não monta para quem não tem a ação', () => {
  assert.equal(modulos.telaLiberada(modulos.telaDaAba('acervo'), ATENDIMENTO), false)
  assert.equal(modulos.telaLiberada(modulos.telaDaAba('financeiro-extrato'), ATENDIMENTO), false)
  assert.equal(modulos.telaLiberada(modulos.telaDaAba('caixa'), ATENDIMENTO), true)
  assert.equal(modulos.telaLiberada(modulos.telaDaAba('acervo'), DONA), true)
  assert.equal(modulos.telaLiberada(modulos.telaDaAba('aba-que-nao-existe'), ATENDIMENTO), true)
})
await confere('G: sem ler o cadastro de janelas, o painel de entregas não afirma que não há janela', () => {
  const comum = { data: '2026-10-13', pedidos: [], viagens: [], entregadores: [] }
  assert.equal(roteiroDoDia({ ...comum, janelas: null, bloqueios: null }).semCadastro, true)
  assert.equal(roteiroDoDia({ ...comum, janelas: [], bloqueios: [] }).semCadastro, false)
})

// H. Extrato ------------------------------------------------------------------------------------
// Os movimentos do caixa de 13/10 no laboratório, como `GET /api/caixa/movimentos` devolve.
const EM = '2026-10-13T22:16:00-03:00'
const MOVIMENTOS = [
  { id: 'a', tipo: 'abertura', valor: 150, categoria: null, metodo: null, descricao: 'Primeira abertura', dataMovimento: EM },
  { id: 'b', tipo: 'saida', valor: 23.45, categoria: 'Despesa', metodo: 'dinheiro', descricao: 'Gás QA-B', dataMovimento: EM },
  { id: 'c', tipo: 'entrada', valor: 10.10, categoria: 'Venda balcão QA-B', metodo: 'dinheiro', descricao: '', dataMovimento: EM },
  { id: 'd', tipo: 'entrada', valor: 55.55, categoria: 'Venda balcão QA-B', metodo: 'pix', descricao: 'Pix QA-B', dataMovimento: EM },
  { id: 'e', tipo: 'saida', valor: 50, categoria: 'Sangria', metodo: 'dinheiro', descricao: 'Sangria QA-B', dataMovimento: EM },
  { id: 'f', tipo: 'entrada', valor: 20, categoria: 'Suprimento', metodo: 'dinheiro', descricao: 'Troco QA-B', dataMovimento: EM },
  { id: 'g', tipo: 'saida', valor: 7.77, categoria: 'Despesa', metodo: 'credito', descricao: 'Despesa no crédito QA-B', dataMovimento: EM, estornadoEm: EM },
  { id: 'h', tipo: 'entrada', valor: 5, categoria: 'Venda no balcão', metodo: 'dinheiro', descricao: '', dataMovimento: EM },
  { id: 'i', tipo: 'fechamento', valor: 0, categoria: null, metodo: null, descricao: 'Fechamento 2026-10-13: saldo final 217,20', dataMovimento: EM },
]
await confere('H: o Extrato soma pelo critério do Caixa: suprimento e sangria aparecem e não contam', () => {
  const linhas = financeiro.extratoFinanceiro([], MOVIMENTOS, '2026-10-13', '2026-10-13')
  assert.equal(linhas.length, 7)
  assert.deepEqual(linhas.filter((l) => l.trocaDeGaveta).map((l) => l.descricao).sort(), ['Sangria QA-B', 'Troco QA-B'])
  // Antes: entradas R$ 90,65 e saídas R$ 73,45 (com o suprimento de 20,00 e a sangria de 50,00).
  assert.deepEqual(financeiro.totaisDoExtrato(linhas), { entradas: 70.65, saidas: 23.45, resultado: 47.2 })
})
await confere('H: os totais do Extrato batem com "entrou" e "saiu" do Caixa, fora os pagamentos de pedidos', () => {
  const dia = {
    data: '2026-10-13', saldoInicial: 150, totalVendas: 0, totalPagamentosPedidos: 50, totalEntradasExtras: 90.65, totalSaidasExtras: 73.45,
    aberto: true, fechado: false,
    movimentos: MOVIMENTOS.filter((m) => !m.estornadoEm).map((m) => ({ tipo: m.tipo, valor: m.valor, categoria: m.categoria, meio: m.metodo })),
  }
  const doCaixa = caixa.linhaDoFluxo(dia)
  const doExtrato = financeiro.totaisDoExtrato(financeiro.extratoFinanceiro([], MOVIMENTOS, '2026-10-13', '2026-10-13'))
  assert.equal(doCaixa.entrou, 120.65)
  assert.equal(doCaixa.saiu, doExtrato.saidas)
  // O que falta no Extrato é só o pagamento de pedido, que a rota de movimentos não devolve.
  assert.equal(Math.round((doCaixa.entrou - doExtrato.entradas) * 100), 5000)
})

// I. Caixa fechado ------------------------------------------------------------------------------
const OBSERVACAO = `Contado na gaveta: ${formato.moeda(130)}. Diferença: ${formato.moeda(-6.65)}.`
await confere('I: o contado e a diferença saem da observação que o próprio fechamento escreve', () => {
  assert.deepEqual(caixa.contadoNoFechamento(OBSERVACAO), { contado: 130, diferenca: -6.65, esperado: 136.65 })
  assert.deepEqual(caixa.contadoNoFechamento(`Contado na gaveta: ${formato.moeda(1234.5)}. Diferença: bateu certo. Conferido com a Thati.`),
    { contado: 1234.5, diferenca: 0, esperado: 1234.5 })
  assert.deepEqual(caixa.contadoNoFechamento(`Contado na gaveta: ${formato.moeda(140)}. Diferença: +${formato.moeda(3.35)}.`),
    { contado: 140, diferenca: 3.35, esperado: 136.65 })
  assert.equal(caixa.contadoNoFechamento('Fechado pelo aplicativo.'), null)
  assert.equal(caixa.contadoNoFechamento(null), null)
})
await confere('I: no hall, caixa fechado diz que fechou e mostra o contado, não o "saldo esperado"', () => {
  const fonte = (dados) => ({ financeiro: { estado: 'ok', em: 1, dados } })
  const fechado = indicadoresDoHall(fonte({ saldoEsperado: 293.2, aberto: true, fechado: true, fechamento: { observacoes: OBSERVACAO } }), ['financeiro'])[0]
  assert.equal(fechado.titulo, 'Caixa fechado hoje')
  assert.equal(fechado.valor, 130)
  assert.equal(fechado.detalhe, 'Contado na gaveta no fechamento.')
  const aberto = indicadoresDoHall(fonte({ saldoEsperado: 217.2, aberto: true, fechado: false }), ['financeiro'])[0]
  assert.equal(aberto.titulo, null)
  assert.equal(aberto.valor, 217.2)
  const fechadoSemContado = indicadoresDoHall(fonte({ saldoEsperado: 80, aberto: false, fechado: true, fechamento: { observacoes: null } }), ['financeiro'])[0]
  assert.equal(fechadoSemContado.titulo, 'Caixa fechado hoje')
  assert.equal(fechadoSemContado.valor, 80)
})

// J. Formulários --------------------------------------------------------------------------------
await confere('J: 0, 61 e número negativo de parcelas dizem o que falta', () => {
  for (const quantidade of [0, 61, -2, 1.5, Number.NaN]) assert.equal(financeiro.erroDasParcelas(quantidade), 'Informe de 1 a 60 parcelas.')
  for (const quantidade of [1, 3, 60]) assert.equal(financeiro.erroDasParcelas(quantidade), null)
})
await confere('J: período invertido e período sem data dizem o que falta', () => {
  assert.equal(financeiro.erroDoPeriodo({ inicio: '2026-10-13', fim: '2026-10-01' }), 'A data final vem antes da inicial. Troque as datas.')
  assert.equal(financeiro.erroDoPeriodo({ inicio: '', fim: '2026-10-01' }), 'Informe as duas datas do período.')
  assert.equal(financeiro.erroDoPeriodo({ inicio: '2026-10-01', fim: '2026-10-01' }), null)
  assert.equal(financeiro.erroDoPeriodo({ inicio: '2026-10-01', fim: '2026-12-31' }), null)
})
await confere('J: a dica dos centavos é a mesma no Caixa e nas contas', () => {
  assert.equal(semEspacoDuro(formato.DICA_DOS_CENTAVOS), 'Digite os centavos: 15000 = R$ 150,00')
  assert.equal(semEspacoDuro(formato.mascaraMoeda(15000)), 'R$ 150,00')
})

// K. Miúdos -------------------------------------------------------------------------------------
await confere('K: módulo e tela que não existem avisam, em vez de abrir outra tela calados', () => {
  assert.deepEqual(rotaDaHash('#/m/inexistente/tela', { fonteApi: true }), { tipo: ROTA_HALL, inexistente: true })
  // A tela que não existe segue abrindo a primeira do módulo (#1447), agora com o aviso.
  assert.deepEqual(rotaDaHash('#/m/financeiro/nao-existe', { fonteApi: true }),
    { tipo: ROTA_MODULO, modulo: 'financeiro', tela: 'caixa', aba: 'caixa', telaInexistente: true })
  assert.equal(rotaDaHash('#/m/entregas/xyz', { fonteApi: true }).telaInexistente, true)
  assert.equal(rotaDaHash('#/m/entregas/xyz', { fonteApi: true }).tela, 'painel')
  // O que existe segue igual: o módulo sem tela abre a primeira, e a tela pedida abre ela mesma.
  assert.deepEqual(rotaDaHash('#/m/financeiro', { fonteApi: true }), { tipo: ROTA_MODULO, modulo: 'financeiro', tela: 'caixa', aba: 'caixa' })
  assert.equal(rotaDaHash('#/m/financeiro/extrato', { fonteApi: true }).tela, 'extrato')
  assert.equal(rotaDaHash('#/m/financeiro/extrato', { fonteApi: true }).telaInexistente, undefined)
  assert.equal(rotaDaHash('#/', { fonteApi: true }).inexistente, undefined)
  // Tela do catálogo que só existe no modo API cai na primeira do modo demonstração, sem aviso.
  assert.deepEqual(rotaDaHash('#/m/financeiro/extrato', { fonteApi: false }), { tipo: ROTA_MODULO, modulo: 'financeiro', tela: 'caixa', aba: 'caixa' })
})
await confere('K: a Agenda escreve o status com maiúscula', () => {
  assert.equal(rotuloDoStatusNaAgenda('entregue'), 'Entregue')
  assert.equal(rotuloDoStatusNaAgenda('saiu_para_entrega'), 'Saiu para entrega')
  assert.equal(rotuloDoStatusNaAgenda(null), '')
})
await confere('K: relatório zerado não tem o que ampliar nem exportar', () => {
  const zerada = { previstoPagar: 0, previstoReceber: 0, realizadoPagar: 0, realizadoReceber: 0 }
  assert.equal(financeiro.relatorioZerado([zerada, zerada]), true)
  assert.equal(financeiro.relatorioZerado([]), true)
  assert.equal(financeiro.relatorioZerado(null), true)
  assert.equal(financeiro.relatorioZerado([zerada, { ...zerada, previstoReceber: 40 }]), false)
})
await confere('K: "dias com movimento" não conta o dia aberto com R$ 0,00', () => {
  const linhas = [
    { entrou: 0, saiu: 0, situacao: 'aberto' },
    { entrou: 120.65, saiu: 23.45, situacao: 'fechado' },
    { entrou: 152, saiu: 0, situacao: 'sem-abertura' },
    { entrou: 0, saiu: 0, situacao: 'sem-movimento' },
    { entrou: 0, saiu: 12, situacao: 'fechado' },
  ]
  assert.equal(caixa.diasComMovimento(linhas), 3)
  assert.equal(caixa.diasComMovimento([]), 0)
})

// L. Endereço -----------------------------------------------------------------------------------
await confere('L: endereço com "CEP" antes do número e ponto final é aceito, e vai ao EasyStok sem a palavra', () => {
  const digitado = 'Rua dos Pinheiros, 100, apto 12, Pinheiros, CEP 05400-000.'
  assert.equal(recusaDoEndereco(digitado), null)
  assert.deepEqual(formato.partesDoEndereco(digitado), { rua: 'Rua dos Pinheiros', numero: '100', complemento: 'apto 12', bairro: 'Pinheiros', cep: '05400-000' })
  assert.deepEqual(enderecoParaApi(digitado), { cep: '05400000', logradouro: 'Rua dos Pinheiros', numero: '100', complemento: 'apto 12', bairro: 'Pinheiros' })
  for (const variante of ['Rua A, 1, Centro, cep: 05400000', 'Rua A, 1, Centro, CEP. 05400-000', 'Rua A, 1, Centro, 05400-000.']) {
    assert.equal(recusaDoEndereco(variante), null, variante)
    assert.equal(enderecoParaApi(variante).cep, '05400000', variante)
    assert.equal(enderecoParaApi(variante).bairro, 'Centro', variante)
  }
})
await confere('L: o formato de antes segue valendo, e endereço sem CEP continua recusado com o formato', () => {
  assert.deepEqual(formato.partesDoEndereco('Rua das Flores, 120, apto 12, Pinheiros, 05400-000'),
    { rua: 'Rua das Flores', numero: '120', complemento: 'apto 12', bairro: 'Pinheiros', cep: '05400-000' })
  assert.equal(recusaDoEndereco('Rua das Flores, 120, Pinheiros'), FORMATO_DO_ENDERECO)
  assert.equal(recusaDoEndereco('Rua das Flores, 120, Pinheiros, CEP'), FORMATO_DO_ENDERECO)
  assert.equal(recusaDoEndereco(''), null)
  assert.deepEqual(formato.partesDoEndereco(''), { rua: '', numero: '', complemento: '', bairro: '', cep: '' })
})

console.log(`\n${passou} ok, ${falhas.length} falha(s)`)
if (falhas.length) {
  console.log(falhas.map((f) => ' - ' + f).join('\n'))
  process.exit(1)
}
