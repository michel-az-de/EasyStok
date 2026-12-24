// Prova da #1920 (caça de bugs do console na tela real da 1.11.0, refs #1889). Medido antes no modo
// API, contra o laboratório do master, em 1280, 1440, 1920 e 390:
//
//   1  Entregas rolava de lado (44 px em 1440, 100 px em 1280): `.paginaApi > *` esticava o h1 `.sr`;
//   2  o Caixa e o Abrir a loja diziam "deixou R$ 288,00 na gaveta" com a sugestão em R$ 100,00, e
//      Últimos fechamentos punha R$ 373,00 ao lado de "Contado na gaveta: R$ 173,00" (`saldoFinal`);
//   3  pedido na entrega, sem nada pago, aparecia "Sinal pago" no Resumo da Ficha;
//   4  o cartão do cliente repetia "Ainda não comprou com a casa" (a IA devolve com ponto final);
//   5  o cardápio cobria 16 px do trilho (`left: 84px`; o trilho tem 100 px);
//   6  telefone cru "+5511987650101" na Ficha, e editar corrompia para "(55) 11987-6501";
//   7  o hall dizia "Saldo no caixa" para o total com Pix e cartão.
//
// Regras puras e leitura do fonte onde só existe composição; as medidas de antes e depois estão na
// issue e no comentário da #1889.
//
//   node ferramentas/prova-1920-tela-real.mjs

import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'
import assert from 'node:assert/strict'

registerHooks({
  resolve(especificador, contexto, proximo) {
    if (especificador.startsWith('.') && !/\.[a-z]+$/i.test(especificador)) {
      try { return proximo(especificador + '.js', contexto) } catch { /* cai no original */ }
    }
    return proximo(especificador, contexto)
  },
})

const fonte = (caminho) => readFileSync(new URL(`../src/${caminho}`, import.meta.url), 'utf8')
const { rotuloDoResumo } = await import('../src/dominio/pedido.js')
const {
  gavetaDoFechamento, situacaoDoCaixaParaAbrirLoja, retificacaoDoSaldo, aberturaPedeConfirmacao,
  textoDaConfirmacaoDaAbertura, observacaoDaAbertura,
} = await import('../src/dominio/aberturaDaLoja.js')
const { mascaraTelefone, telefoneDoE164 } = await import('../src/dominio/formato.js')

let passou = 0
const falhas = []
const confere = (descricao, fn) => {
  try { fn(); passou += 1; console.log('ok  ' + descricao) }
  catch (erro) { falhas.push(descricao); console.error('FALHOU  ' + descricao + '\n        ' + String(erro.message).split('\n')[0]) }
}

// --- 1. Título oculto não estica a página ------------------------------------------------------

confere('1  .sr resiste a regra de módulo com a mesma especificidade (largura, altura e posição)', () => {
  const regra = fonte('estilos/base.css').match(/\.sr \{([^}]+)\}/)?.[1] ?? ''
  for (const prop of ['position: absolute', 'width: 1px', 'height: 1px', 'overflow: hidden', 'margin: -1px']) {
    assert.match(regra, new RegExp(`${prop} !important`), `${prop} com !important`)
  }
})

// --- 2. Gaveta do fechamento ---------------------------------------------------------------------

confere('2  a gaveta do fechamento é o dinheiro, não o total com Pix e cartão', () => {
  assert.equal(gavetaDoFechamento({ saldoFinal: 288, dinheiroNaGaveta: 188 }), 188)
  assert.equal(gavetaDoFechamento({ saldoFinal: 120, dinheiroNaGaveta: null }), null, '#2709: sem o campo, o saldo final (Pix e cartão) não vira gaveta')
})
confere('2  #2709: fechamento sem a gaveta não sugere o saldo final nem cobra diferença contra ele', () => {
  const situacao = situacaoDoCaixaParaAbrirLoja({}, { data: '2026-10-19', saldoFinal: 180 })
  assert.equal(situacao.saldoSugerido, null)
  assert.deepEqual(retificacaoDoSaldo(50, situacao), { diferenca: 0, exigeMotivo: false })
  assert.equal(aberturaPedeConfirmacao(50, situacao), false)
  assert.equal(aberturaPedeConfirmacao(1, situacao), true, 'sem referência, vale o limite da primeira abertura')
  assert.doesNotMatch(textoDaConfirmacaoDaAbertura(1, situacao), /180|na gaveta|Sem valor/)
  assert.match(observacaoDaAbertura({ saldoInformado: 50, situacao }), /^O fechamento de 19\/10 não informa o dinheiro na gaveta\. Abertura conferida: R\$\s50,00\.$/)
  assert.match(fonte('features/gestao/caixa/AbaCaixaApi.jsx'), /\{gavetaDoFechamento\(ultimo\) != null \? ` O fechamento de/)
})
confere('2  #2709: sem a gaveta, a loja não afirma que o saldo já vem do fechamento', () => {
  assert.match(fonte('features/loja/GestoLoja.jsx'), /\$\{situacao\.saldoSugerido != null \? ` Já vem com o que o fechamento de/)
})
confere('2  Caixa, Abrir a loja e Últimos fechamentos mostram a gaveta, o mesmo número da sugestão', () => {
  const caixa = fonte('features/gestao/caixa/AbaCaixaApi.jsx')
  assert.match(caixa, /deixou \$\{moeda\(gavetaDoFechamento\(ultimo\)\)\} na gaveta/)
  assert.match(caixa, /<span className=\{css\.linhaValor\}[^>]*>\{moeda\(gavetaDoFechamento\(f\)\)\}<\/span>/)
  assert.doesNotMatch(caixa, /\{moeda\((ultimo|f)\.saldoFinal\)\}<\/span>|deixou \$\{moeda\(ultimo\.saldoFinal\)\}/)
  const loja = fonte('features/loja/GestoLoja.jsx')
  assert.match(loja, /<dt>Na gaveta em \{diaMes\(ultimo\.data\)\}<\/dt><dd>\{moeda\(gavetaDoFechamento\(ultimo\)\)\}<\/dd>/)
  assert.doesNotMatch(loja, /moeda\(ultimo\.saldoFinal\)/)
})

// --- 3. Na entrega não é sinal ---------------------------------------------------------------------

confere('3  aprovado com saldo e nada pago (modo API) é "A receber na entrega"', () => {
  assert.equal(rotuloDoResumo('aprovado baba', 50, 0), 'A receber na entrega')
})
confere('3  com dinheiro já recebido, ou sem a informação (demonstração), segue "Sinal pago"', () => {
  assert.equal(rotuloDoResumo('aprovado baba', 44, 44), 'Sinal pago')
  assert.equal(rotuloDoResumo('aprovado baba', 44), 'Sinal pago')
  assert.equal(rotuloDoResumo('aprovado baba', 0, 0), 'Pago')
  assert.equal(rotuloDoResumo('aguardando pagamento', 88, 0), 'Aguardando pagamento')
})
// #2167 passou a ler o pedido com `?.` (Ficha sem pedido) e pôs "Cobrança pendente" antes; o terceiro
// argumento segue só com a API trazendo os pagamentos (#2699).
// Spec (painel): o resumo do pedido virou uma frase; o dinheiro dela vem do saldo, nunca do nome do estado.
const { fraseDoPedido } = await import('../src/dominio/fraseDoPedido.js')
confere('3  a Ficha diz o que falta pelo saldo: pedido aprovado sem dinheiro nunca sai como pago', () => {
  const painel = fonte('features/ficha-cliente/PainelFicha.jsx')
  assert.match(painel, /const saldo = faltaPagar\(pedido, cardapio\)/)
  assert.match(painel, /total, saldo, entrega: pedido\.frete > 0/)
  const frase = (saldo) => fraseDoPedido({ pedido: { estado: 'pago', itens: [] }, total: 100, saldo })
  assert.match(frase(100), /nada pago/)
  assert.match(frase(40), /Falta .*40.* de .*100/)
  assert.doesNotMatch(frase(100) + frase(40), /Tudo pago/)
  assert.match(frase(0), /Tudo pago/)
})

// --- 4. Frase repetida -----------------------------------------------------------------------------

// #2143 tirou do cartão o resumo da IA e a linha de compras: o resumo mora só em Apontamentos, na Ficha,
// sem frase fixa de compra ao lado. A frase não tem com o que se repetir; a prova guarda essa separação
// (#2699). Se o resumo voltar ao cartão, este caso cai e a comparação sem pontuação precisa voltar junto.
confere('4  o resumo da IA não divide espaço com a frase de compras', () => {
  const cartao = fonte('features/ficha-cliente/CartaoDoCliente.jsx')
  assert.doesNotMatch(cartao, /useResumoDoCliente|resumo\.texto|resumoIa/, 'o cartão não mostra o resumo da IA')
  const bloco = fonte('features/ficha-cliente/BlocoCliente.jsx')
  assert.match(bloco, /\{resumoIa && <section data-resumo-cliente aria-label="Resumo da ficha">/)
  assert.match(bloco, /<div><h3>Apontamentos<\/h3><p>\{resumoIa\}<\/p><\/div>/)
  assert.doesNotMatch(bloco, /comprou com a casa/)
})

// --- 5. Trilho -------------------------------------------------------------------------------------


// --- 6. Telefone -----------------------------------------------------------------------------------

confere('6  E.164 da API vira a máscara da tela e editar não troca o DDD', () => {
  assert.equal(telefoneDoE164('+5511987650101'), '(11) 98765-0101')
  assert.equal(telefoneDoE164('(11) 98765-0101'), '(11) 98765-0101', 'valor já mascarado (demonstração) fica igual')
  // Antes: a máscara era aplicada sobre o E.164 cru ao apagar o último dígito.
  assert.equal(mascaraTelefone('+551198765010'), '(55) 11987-6501', 'o defeito que a edição produzia')
  // Agora a edição parte da máscara: apagar o último dígito mantém o DDD 11.
  assert.equal(mascaraTelefone(telefoneDoE164('+5511987650101').slice(0, -1)), '(11) 9876-5010')
})
confere('6  o campo em linha mostra, abre e compara o telefone já na máscara', () => {
  const jsx = fonte('features/ficha-cliente/CampoEmLinha.jsx')
  assert.match(jsx, /const exibido = tipo === 'telefone' && valor \? telefoneDoE164\(valor\) : \(valor \?\? ''\)/)
  // #2400 guarda o rascunho fora do campo: abrir grava `{ valor: exibido }` em vez de `setRascunho(exibido)` (#2699).
  assert.match(jsx, /function abrir\(\) \{\s*setEdicao\(\{ valor: exibido, /)
  assert.match(jsx, /if \(rascunho === exibido\)/)
  assert.match(jsx, /\{exibido \|\| vazio\}/)
})

// --- 7. Hall ---------------------------------------------------------------------------------------

// #2078 (banca #2073, B7/E3/D7): o hall passou a mostrar a gaveta, o número que o Caixa do dia
// destaca, com o mesmo rótulo; o total com Pix e cartão ficou só no Caixa. A regra de não dizer
// "Saldo no caixa" continua.
confere('7  o número do financeiro no hall tem o rótulo do número que o Caixa do dia destaca', () => {
  const jsx = fonte('features/hall/PulsoDoHall.jsx')
  assert.match(jsx, /financeiro: \{ nome: 'Na gaveta \(dinheiro\)',/)
  assert.doesNotMatch(jsx, /Saldo no caixa/)
})

if (falhas.length) {
  console.error(`\n${falhas.length} falha(s), ${passou} ok.`)
  process.exit(1)
}
console.log(`\n${passou} cenários da #1920 aprovados.`)
