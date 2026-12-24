/* eslint-disable no-console */
// #3436: a restrição alimentar fica acima de tudo no Balcão.
//   1. O aviso diz os itens ditos (até 2 e depois "e mais N"), não só o último.
//   2. Vermelho só para risco: a restrição em `perigo`; a espera e o prazo estourado em `aviso` (âmbar).
//   3. A conversa com a restrição nas falas ainda sem resposta sobe acima do prazo estourado, e o Ctrl+Enter vai até ela.
//
//   node ferramentas/prova-3436-alergia-balcao.mjs

process.env.TZ = 'America/Sao_Paulo'

import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'

registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
})

const { itemDaRestricao, restricaoForte } = await import('../src/dominio/sinaisDoCliente.js')
const { avisoDeRestricao, motivoDePrecisar, restricaoSemResposta, sinalUrgente } = await import('../src/dominio/atencao.js')
const { ordenarBalcao, proximaDaFila } = await import('../src/dominio/conversa.js')
const { MOTIVO_PERGUNTA_FORA_DO_ROTEIRO } = await import('../src/dominio/mensagem.js')
const { mensagemDaApi } = await import('../src/infra/api/traducaoConversas.js')

let passou = 0
const confere = (descricao, fn) => { fn(); passou += 1; console.log('ok  ' + descricao) }

const AGORA = Date.parse('2026-10-07T12:00:00-03:00')
const minutosAtras = (m) => new Date(AGORA - m * 60000).toISOString()
const fala = (...textos) => ({ mensagens: textos.map((texto) => ({ dir: 'in', texto })) })
const conversa = (id, minutos, mensagens, extra = {}) => ({
  id, nome: id, estado: 'Em atendimento', bloqueio: null, pedido: null, ultimaEm: minutosAtras(minutos),
  mensagens: mensagens.map((m, i) => ({ id: `${id}-${i}`, em: minutosAtras(minutos), ...(typeof m === 'string' ? { dir: 'in', texto: m } : m) })),
  ...extra,
})
const ids = (lista) => lista.map((c) => c.id)

confere('o aviso guarda os itens ditos, na ordem e sem repetir', () => {
  assert.equal(itemDaRestricao(fala('Sou alérgica a camarão e amendoim')), 'camarão e amendoim')
  assert.equal(itemDaRestricao(fala('sou alergica a amendoim e camarao')), 'amendoim e camarão')
  assert.equal(itemDaRestricao(fala('ela não pode lactose nem glúten')), 'lactose e glúten')
  assert.equal(itemDaRestricao(fala('tenho alergia a camarão', 'meu filho não pode comer amendoim')), 'camarão e amendoim')
  assert.equal(itemDaRestricao(fala('alergia a camarão e camarões')), 'camarão')
  assert.equal(itemDaRestricao(fala('alergia a camarão, amendoim, nozes e soja')), 'camarão, amendoim e mais 2')
})

confere('"parei com" e "cortei" dizem o item; a lista para no primeiro termo de fora', () => {
  assert.equal(itemDaRestricao(fala('Parei com laticínio e ovo')), 'laticínio e ovo')
  assert.equal(itemDaRestricao(fala('cortei glúten')), 'glúten')
  assert.equal(itemDaRestricao(fala('parei com o pedido de ontem')), null)
  assert.equal(itemDaRestricao(fala('alergia a camarão e quero 2 lasanhas')), 'camarão')
  // A alergia ainda vale mais que um "sem X" de pergunta (#3381).
  assert.equal(itemDaRestricao(fala('alergia a camarão', 'ok', 'tem suco sem leite?')), 'camarão')
})

// Revisão da PR #3448: ", nem" e "e nem" ligam a lista; a lista não atravessa a fronteira entre duas falas.
confere('", nem" e "e nem" seguem a lista; outra fala não entra nela', () => {
  assert.equal(itemDaRestricao(fala('ela não pode glúten, nem lactose')), 'glúten e lactose')
  assert.equal(itemDaRestricao(fala('não como carne e nem peixe')), 'carne e peixe')
  assert.equal(itemDaRestricao(fala('não pode glúten nem lactose nem ovo, nem soja')), 'glúten, lactose e mais 2')
  assert.equal(itemDaRestricao(fala('Sou alérgica a camarão', 'e peixe, tem hoje?')), 'camarão')
})

confere('texto enorme não trava o gatilho', () => {
  const inicio = performance.now()
  avisoDeRestricao(null, restricaoSemResposta(conversa('longo', 3, ['leite, '.repeat(8000) + 'leva?'], { slaMinutos: 30 })))
  assert.ok(performance.now() - inicio < 300, `levou ${Math.round(performance.now() - inicio)} ms`)
  // Revisão 12: a frase longa com declaração passa pelo laço das orações, não só pelo gatilho.
  for (const texto of ['não tenho alergia, '.repeat(20000), 'tenho alergia?'.repeat(20000),
    'sou alérgica não '.repeat(20000), 'é' + ' '.repeat(50000) + 'x',
    // Revisão 18: fila de risada sem fim de palavra, sujeito longo e possessivo repetido.
    'sou alérgica a camarão ' + 'k'.repeat(40000) + 'a', 'sou celíaca, ' + 'haha'.repeat(20000) + 'x',
    'minha filha '.repeat(30000) + 'é celíaca', 'ela é alérgica, ' + 'ashu'.repeat(40000) + 'x']) {
    const antes = performance.now()
    restricaoForte(fala(texto))
    assert.ok(performance.now() - antes < 300, `levou ${Math.round(performance.now() - antes)} ms em ${texto.slice(0, 20)}`)
  }
})

confere('o pior caso cabe na parte essencial da barra (antes dos dois-pontos)', () => {
  const texto = avisoDeRestricao(itemDaRestricao(fala('alérgico a frutos do mar, laticínio, amendoim e castanhas'))).texto
  assert.equal(texto, 'Sem frutos do mar, laticínio e mais 2: confira os ingredientes')
  assert.ok(texto.split(':')[0].length <= 40, 'a parte essencial não corta')
})

confere('a restrição é risco: vermelho, com os itens, na conversa', () => {
  assert.equal(avisoDeRestricao(null).tom, 'perigo')
  assert.equal(avisoDeRestricao('ovo').tom, 'perigo')
  const sinal = sinalUrgente(conversa('renan', 5, ['Oi! Vocês têm alguma opção vegana?', 'Sou alérgico a camarão e amendoim']), AGORA)
  assert.equal(sinal?.chave, 'restricao')
  assert.equal(sinal.tom, 'perigo')
  assert.equal(sinal.texto, 'Sem camarão e amendoim: confira os ingredientes')
})

confere('a espera estourada é atenção (âmbar), não risco', () => {
  const motivo = motivoDePrecisar(conversa('bianca', 40, ['Posso postar no story? Ficou lindo!'], { slaMinutos: 5 }), AGORA, true)
  assert.equal(motivo?.chave, 'esperando')
  assert.equal(motivo.tom, 'aviso')
})

confere('no cartão o vermelho é da hora estourada; na conversa, só do risco', () => {
  const caixa = readFileSync(new URL('../src/features/caixa-de-entrada/caixa.module.css', import.meta.url), 'utf8')
  // #4068 (spec, linhas 22 e 37): sem relógio nem borda; o prazo só pinta a hora de vermelho, e só em quem aguarda atendimento.
  assert.doesNotMatch(caixa, /\.sinalPrazo|\.sinalAtencao/, 'o relógio do cartão saiu')
  assert.match(caixa, /\.topo time\.horaAtrasada\s*\{[^}]*color:\s*var\(--erro\)/, 'hora do prazo em vermelho')
  assert.doesNotMatch(caixa.match(/\.contextoLinha\s*\{[^}]*\}/)?.[0] ?? '--erro', /--erro/, 'a linha miúda é neutra')
  const cartao = readFileSync(new URL('../src/features/caixa-de-entrada/CartaoConversa.jsx', import.meta.url), 'utf8')
  assert.match(cartao, /const atrasada = secao === GRUPOS\.AGUARDANDO && respostaAtrasada\(/, 'só o primeiro grupo pinta')
  assert.match(cartao, /atrasada \? css\.horaAtrasada : ''/)
  const atendimento = readFileSync(new URL('../src/features/atendimento/atendimento.module.css', import.meta.url), 'utf8')
  // #4070 (spec, linha 57): a faixa virou linha miúda; vermelha só quando o motivo é restrição alimentar.
  assert.doesNotMatch(atendimento.match(/\.avisoDaConversa\s*\{[^}]*\}/)?.[0] ?? '--erro', /--erro/, 'a linha comum é neutra')
  assert.match(atendimento, /\.avisoDeRisco\s*\{[^}]*color:\s*var\(--erro\)/, 'frase do risco em vermelho')
  const barra = readFileSync(new URL('../src/features/atendimento/BarraModo.jsx', import.meta.url), 'utf8')
  assert.match(barra, /restricao \? `\$\{css\.avisoDaConversa\} \$\{css\.avisoDeRisco\}` : css\.avisoDaConversa/, 'só a restrição fica vermelha')
})

const elogio = () => conversa('elogio', 40, ['Ficou lindo! Posso postar no story?'], { slaMinutos: 5 })
const alergia = () => conversa('alergia', 3, ['O ravióli leva ovo? Sou alérgica a ovo'], { slaMinutos: 30 })
const outra = () => conversa('outra', 20, ['Tem ravióli hoje?'], { slaMinutos: 30, passagem: { motivo: 'y', assumida: false } })

confere('pergunta de ingrediente sem alergia não sobe nem fica vermelha', () => {
  for (const texto of ['Tem opção vegana?', 'A lasanha leva queijo?', 'quero a lasanha sem cebola']) {
    const c = conversa('pergunta', 3, [texto], { slaMinutos: 30 })
    assert.equal(restricaoSemResposta(c), false, texto)
    assert.notEqual(sinalUrgente(c, AGORA)?.tom, 'perigo', texto)
    assert.equal(ids(ordenarBalcao([c, elogio()], AGORA, { aba: 'precisa', ordenacao: 'urgencia' }))[0], 'elogio', texto)
  }
  assert.equal(restricaoSemResposta(conversa('a', 3, ['Sou alérgica a pimenta, tem algo sem?'], { slaMinutos: 30 })), true)
  // Revisão 3 da PR #3448: "não pode/consigo" sem o verbo de comer, prato com alérgeno e "gravidade" não são risco.
  for (const texto of ['não pode demorar, leva queijo?', 'não posso pagar no pix, sem cebola ok?',
    'quero o risoto de frutos do mar', 'qual a gravidade disso? leva queijo?',
    // Revisão 4: verbo sem item da lista não é declaração.
    'não faz mal, manda sem cebola mesmo', 'é pra festa, não pode ter atraso. o bolo leva leite?',
    'não posso com a entrega hoje, leva cebola?', 'não consigo com esse valor, sem cebola sai mais barato?',
    'eu não como muito, a porção pequena serve? leva queijo?', 'meu filho não come nada, manda meia porção sem cebola?',
    'não tolero atraso, a lasanha leva queijo?',
    // Revisão 5: "ovo" dentro de "novo" e carne (escolha, não alérgeno) não são risco.
    'esquentar de novo faz mal? leva cebola?', 'não consigo comer carne sem farofa, leva farofa?',
    'sexta-feira santa, não posso comer carne, tem peixe?', 'sou vegetariana, não como carne. a lasanha leva cebola?']) {
    const c = conversa('falso', 3, [texto], { slaMinutos: 30 })
    assert.equal(restricaoSemResposta(c), false, texto)
    assert.notEqual(sinalUrgente(c, AGORA)?.tom, 'perigo', texto)
  }
  const link = conversa('link', 2, ['não consigo abrir o link', { dir: 'out', texto: 'Mando de novo' }, 'leva cebola?'],
    { slaMinutos: 30 })
  assert.equal(restricaoSemResposta(link), false, 'não consigo abrir o link')
  assert.equal(itemDaRestricao(fala('não consigo', 'carne de sol tem?')), null)
  // Revisão 6: sem verbo de comer o gatilho não atravessa a fronteira entre falas, e o classificador não decide só pelo verbo.
  for (const falas of [['hoje não consigo', 'os ovos de páscoa estão prontos?'], ['amanhã não consigo', 'peixe frito sai que horas?'],
    ['sábado eu não posso', 'o peixe de sexta ainda tem?'],
    ['hoje não consigo', 'os ovos de páscoa ficam pra amanhã', { dir: 'out', texto: 'Combinado!' }, 'o bolo leva leite?'],
    ['você não consegue ter peixe na sexta?'], ['a massa não pode ter ovo?'], ['não posso com o peixe hoje, troca por frango?'],
    // Revisão 7: pergunta não é declaração, nem contamina a pergunta de ingrediente que vem depois; "com o peixe" é o prato.
    ['você não consegue ter peixe na sexta?', { dir: 'out', texto: 'Consigo sim!' }, 'a lasanha vem sem cebola?'],
    ['vocês não podem ter peixe na sexta?', 'e o bolo leva leite?'], ['não posso com o peixe hoje, troca por frango?', 'sai sem cebola?'],
    ['a massa não pode ter ovo?', 'o molho leva creme de leite?'], ['a massa não pode ter leite?'], ['o molho não pode ter lactose?'],
    ['almoço fora, não posso comer', 'o peixe fica pra janta?'], ['café com leite faz mal?'],
    ['cortei o ovo do pedido', { dir: 'out', texto: 'Ok!' }, 'a lasanha vem sem cebola?'],
    // Revisão 8: a pergunta muda de forma (", pode ser?", ", né?", sem "?", longa) e o verbo continua sem declarar nada.
    ['almoço fora, não posso comer', 'o peixe fica pra janta, pode ser?'], ['hoje não consigo comer', 'o peixe pode ficar pra amanhã'],
    ['a massa não pode ter ovo, né?', 'o molho leva creme de leite?'], ['comer muito ovo faz mal, né?'],
    ['vocês não podem ter peixe na sexta pra eu buscar depois do trabalho?', 'e o bolo leva leite?'],
    // Revisão 9: a palavra de saúde negada não é risco ("alguma alergia?" + "não, nenhuma alergia").
    [{ dir: 'out', texto: 'Alguma alergia?' }, 'não, nenhuma alergia'], ['tira a cebola? não é alergia, só não gosto'],
    ['não sou celíaca, é só dieta. tem pão?'], ['não tenho alergia nenhuma, pode mandar com leite?'],
    [{ dir: 'out', texto: 'Tem alguma restrição?' }, 'alergia não, só não curto cebola'], ['sem alergia, manda o de sempre'],
    ['nunca tive alergia'], ['não, ninguém aqui tem alergia'], ['zero alergia'], ['ninguém é alérgico'], ['não possuo alergia'],
    ['nenhum de nós tem alergia'], ['não tem ninguém com alergia'],
    // Revisão 10: "nada de", "nenhum tipo de" e a negação em série com "nem"/"ou".
    ['nada de alergia, pode mandar'], ['não tenho nenhum tipo de alergia, pode mandar com leite'],
    [{ dir: 'out', texto: 'Alguma alergia ou intolerância?' }, 'nenhuma alergia ou intolerância'],
    ['não tenho alergia nem intolerância'], ['sem alergia nem intolerância'],
    ['não sou alérgica nem intolerante, só não gosto de cebola'], ['não tenho nenhuma restrição ou alergia'],
    // Revisão 11: a negação vale para a oração inteira, sem lista de palavras aceitas.
    ['não, nenhuma restrição alimentar ou alergia'], ['não temos restrição alimentar nem alergia'], ['não tenho problemas com alergia'],
    ['ninguém na família tem alergia'], ['ninguém daqui tem alergia'], ['nunca fui alérgica a nada'], ['Alergia? Nenhuma'],
    ['alergia, não. só sem cebola'], ['alergia não tenho'], ['alergia eu não tenho'], ['ninguém alérgico'], ['ninguém com alergia aqui'],
    ['não tenho alergia e intolerância'], ['não tenho alergia/intolerância'], ['não tenho alergia a nada, nem intolerância'],
    ['alergia não, intolerância também não'], ['não tenho restrição a glúten'],
    // Revisão 12: vale a declaração, não a palavra solta; "por", dois-pontos, quebra de linha, lista e "n" do WhatsApp.
    ['Tira a cebola, não é por alergia, só não gosto'], ['Não, não é por alergia'], ['Ninguém por aqui tem alergia'],
    ['alergia nenhuma graças a Deus'], ['alergia nenhuma pode mandar'], ['Alergia nenhuma aqui em casa'],
    ['alergia não tenho nenhuma'], ['alergia nunca tive'], ['intolerância a lactose não tenho, pode ser com leite'],
    ['Alergia: não'], ['Alergias: nenhuma'], ['alergia - nenhuma'], ['Alergias/intolerâncias: não'],
    ['Nome: Ana\nBolo de chocolate\nAlergia: não'], ['não tenho alergia, ou intolerância'],
    ['Sem alergias, intolerâncias ou restrições'], ['Não tenho alergia, intolerância, nada disso'],
    ['n tenho alergia, pode mandar'], ['ñ sou alérgica'], ['tenho alergia não'], ['sou alérgica não'],
    ['tenho alergia a nada'], ['chá de revelação, comemorando a gravidez'], ['sem traço de amendoim, por favor'],
    // Revisão 13: "e" de ligação, negação longe ou depois de emoji e dois-pontos, público genérico, "nn" e "naum".
    ['Sem alergia e intolerância, pode mandar'], ['Sem alergias e intolerâncias'], ['Zero alergia e intolerância'],
    ['Sem alergia ou intolerância à lactose'], ['Sem alergia ou restrição a glúten'], ['Nada de intolerância a lactose aqui'],
    ['Vocês fazem doces pra diabéticos e celíacos'], ['Gostaria de saber se tem opções para veganos e intolerantes à lactose'],
    ['Tenho alergia não 😊'], ['Intolerância à lactose não tenho 🙏'], ['Intolerância à lactose: não'],
    ['Alergia a amendoim: não'], ['Alergias e intolerâncias: não'], ['Tenho alergia nenhuma graças a Deus'],
    ['Pra quem é celíaco, vocês têm alguma opção?'], ['Vocês têm opção pra quem tem alergia, tipo bolo sem ovo?'],
    ['Nn tenho alergia, pode mandar com leite'], ['Naum tenho alergia'], ['tenho alergia, não 😊'],
    ['fiquei diabética só de olhar esse bolo kkk'], ['Cardápio para alergia a glúten'], ['quero um bolo pra APLV'],
    // Revisão 14: brincadeira, pergunta com vírgula, público sem verbo, passado ou cura, "nãoo" e "num".
    ['Tô diabética só de olhar esse bolo kkk'], ['Já tô diabética só de ver o cardápio kkkk'], ['Tô grávida desse bolo kkk'],
    ['sou intolerante a gente chata kkk'], ['Vocês fazem bolo com restrição de glúten, lactose?'],
    ['Vocês atendem restrição de glúten, lactose, essas coisas?'], ['Se a criança for alérgica a ovo, tem bolo sem ovo?'],
    ['Alérgico a amendoim pode comer esse brownie, ou leva amendoim?'],
    ['Intolerante a lactose pode comer o pão de queijo de vocês'], ['Meu filho tinha APLV, mas já passou'],
    ['Minha filha era alérgica a ovo mas agora come de tudo'], ['Já tive alergia a camarão, hoje não tenho mais'],
    ['Ela já superou a alergia a leite'], ['Nãoo tenho alergia, pode mandar'], ['Nãooo tenho alergia'], ['Num tenho alergia'],
    ['Minha sogra é intolerante, faz o bolo de sempre'],
    // Revisão 15: condição ou pergunta indireta, outro sujeito e a cura dita depois.
    ['Vou confirmar se alguma criança tem alergia e te aviso'], ['Não sei, vou perguntar se ela tem alergia'],
    ['Vou ver se tem alergia e te falo'], ['Vocês têm restrição de glúten, lactose?'],
    ['Minha alergia a camarão já passou, pode mandar o risoto'], ['A intolerância à lactose dele já passou'],
    ['Hoje em dia todo mundo tem alergia a glúten né'], ['Vcs fazem bolo para pessoas com intolerância à lactose'],
    ['Vcs atendem pessoas com restrição a glúten'],
    // Revisão 16: "ngm", "tem muita" genérico, cura e exame, produto, "alguma criança", risada curta e "zero".
    ['Aqui ngm tem alergia, pode mandar'], ['Graças a Deus aqui em casa ngm é alérgico'],
    ['Que bom, hoje em dia tem muita intolerância né'], ['Hoje em dia tem muita alergia a glúten né'],
    ['O exame de intolerância à lactose dele deu negativo'], ['O pediatra descartou a alergia a leite'],
    ['Ele melhorou da alergia a leite, pode mandar normal'], ['Graças a Deus ele já saiu da alergia a leite'],
    ['Tem algo com restrição de glúten'], ['Vi que tem linha de intolerância à lactose'],
    ['Alguma criança que tem APLV, pode comer o bolo?'], ['Ela é alérgica a camarão kk'], ['Ela tem alergia a camarão hehe'],
    ['Sou intolerante a lactose, kkkk'], ['Ela é alérgica a camarão, mentira'], ['Tenho alergia zero'],
    // Revisão 17: terceira pessoa sem "ela" ou "meu/minha", traço com a negação depois, cura e risada em outra oração.
    ['Muita gente tem alergia a glúten hoje em dia né'], ['Hoje em dia muita gente é intolerante a lactose né'],
    ['O povo hoje em dia tem alergia a tudo né'], ['Tanta gente tem alergia hj em dia'],
    ['Tem restrição de glúten, lactose?'], ['Quando é celíaco, vocês têm alguma opção?'],
    ['Pode mandar com traço de amendoim, aqui ngm tem alergia'], ['Pode ter traço de amendoim, ninguém aqui é alérgico'],
    ['Ela é alérgica a leite, mas já passou'], ['Meu filho tem APLV, mas a pediatra já liberou'],
    ['Ela é alérgica a camarão rs'], ['Ela é alérgica a camarão 😂'], ['Ela é alérgica a camarão kkkj'],
    ['Ela é alérgica a camarão ashuashuas'], ['Uma amiga que é celíaca me indicou vocês'],
    ['Minha amiga que é celíaca me indicou vocês'], ['Tem muita alergia kkk tem traço de amendoim'],
    ['Alergia a glúten virou moda né'], ['nunk tive alergia'], ['tenho alergia nd'], ['tenho alergia nda, pode mandar'],
    // Revisão 18: interjeição como sujeito, passado e desmentido em outra oração, risadas e o "q" do WhatsApp.
    ['Nossa alergia a camarão é muito comum né'], ['Nossa intolerância à lactose tá em todo lugar hoje'],
    ['Nossa, tem alergia pra tudo hoje em dia'], ['Meu Deus, tem alergia a tudo hoje em dia'],
    ['Nossa hoje em dia é alérgico a tudo né'], ['Minha nossa, é alérgico a tudo hoje em dia'],
    ['Ela é alérgica a leite, quer dizer, era'], ['Meu filho tem APLV, mas agora não tem mais'],
    ['Ela é alérgica a leite, mas não é mais'], ['Ela é celíaca, é mentira'],
    ['Sou alérgica a camarão. É brincadeira, pode mandar'], ['Sou celíaca, tô brincando, pode mandar normal'],
    ['Ela é alérgica a camarão ahaha'], ['Ela é alérgica a camarão ksksks'], ['Ela é alérgica a camarão kakaka'],
    ['Minha amiga q é celíaca me indicou vcs'],
    // Revisão 19: interjeição alongada e vocativo, desmentido sem vírgula, gíria, nome que começa por "ele/ela" e a
    // fala seguinte que desmente.
    ['Meu Deuuus, tem alergia a tudo hoje em dia'], ['Minha nossaaa, tem alergia a tudo hoje em dia'],
    ['Meu amor, tem alergia a tudo hoje em dia'], ['Minha mãe do céu, tem alergia a tudo hoje em dia'],
    ['Sou celíaca tô brincando pode mandar normal'], ['Sou alérgica a camarão tô zoando'],
    ['Sou alérgica a camarão, brinks'], ['Sou celíaca, só que não'], ['Sou celíaca... Mentiraaa'],
    ['Sou alérgica a camarão, brincadeirinha'], ['Sou celíaca, tô zuando'], ['Ela é alérgica a camarão huehue'],
    ['Ela é alérgica a camarão sksksk'], ['Elaine não pode, é celíaca'], ['Eletricista tá aqui, é alérgico a camarão'],
    ['Sou alérgica a camarão', 'brincadeira kkk'], ['Sou celíaca', 'mentira']]) {
    const c = conversa('falso', 3, falas, { slaMinutos: 30 })
    const rotulo = falas.map((f) => f.texto ?? f).join(' / ')
    assert.equal(restricaoSemResposta(c), false, rotulo)
    assert.notEqual(sinalUrgente(c, AGORA)?.tom, 'perigo', rotulo)
  }
})

// Revisão do delta da PR #3448: risco dito por palavra de saúde ou substantivo de risco sobe e fica vermelho.
confere('risco dito de outro jeito sobe e fica vermelho', () => {
  for (const falas of [['tenho APLV, tem algo?'], ['sou celíaca, o bolo leva farinha de trigo?'],
    ['Já aviso que sou alérgica a camarão'], ['minha alergia a camarão é forte'], ['meu filho tem APLV, o bolo leva leite?'],
    // Revisão 17: o sujeito no começo da frase vale para a oração seguinte; "saiu" do pedido não desfaz.
    ['minha filha não come glúten, é celíaca'], ['meu filho de 3 anos tem APLV'], ['Sou alérgica a camarão, o pedido já saiu?'],
    // Revisão 18: "tão", "estão" e "meu pai" (não é interjeição) também declaram.
    ['ela é tão alérgica a camarão'], ['eles estão alérgicos a camarão, tem outro prato?'], ['meu pai tem alergia a camarão'],
    ['tenho restrição a glúten'], ['sou intolerante à lactose'], ['ela é celíaca, tem pão?'],
    // Revisão 5: o classificador também marca o risco que nenhuma pista pega.
    ['meu filho tem choque anafilático, o que tem hoje?'], ['tenho restrição a soja, tem algo?'],
    // Revisão 8: a pergunta na fala seguinte não apaga a declaração.
    ['tenho restrição a soja', 'tem algo hoje?'], ['sou alérgica a camarão', 'o que tem hoje?'],
    // Revisão 9: a negação de uma palavra não apaga a outra, nem o "não" de outro verbo.
    ['ela não é alérgica, é celíaca'], ['não posso comer glúten, sou celíaca'],
    ['ela não pode, é alérgica'], ['não gosto disso porque sou alérgica'], ['manda sem cebola, sou intolerante a lactose'],
    ['Alergia: camarão'], ['n sei o nome, mas tenho alergia a amendoim'], ['meu bebê tem APLV'],
    ['tenho alergia a camarão manda sem cebola'],
    // Revisões 10 e 11: o "não" depois do termo, com verbo, não nega; a oração seguinte também conta.
    ['sou alérgica, não pode ter camarão'], ['tem algo sem glúten?', 'sou celíaca'],
    ['nenhuma reclamação, mas sou alérgica a amendoim']]) {
    const c = conversa('risco', 3, falas, { slaMinutos: 30 })
    assert.equal(restricaoSemResposta(c), true, falas.join(' / '))
    assert.equal(sinalUrgente(c, AGORA)?.tom, 'perigo', falas.join(' / '))
  }
})

// Revisão 8 da PR #3448: verbo sem palavra de saúde fica como no master (âmbar, sem subir). Pergunta e declaração
// usam as mesmas palavras, e cada rodada achou outra forma de pergunta que subia vermelha.
confere('restrição sem declaração afirmativa de alergia: aviso âmbar, sem subir', () => {
  for (const falas of [['ela não pode consumir glúten'], ['meu filho não pode ter leite'], ['não posso com lactose'],
    ['minha filha passa mal com leite'], ['leite me faz mal, o bolo leva?'], ['ela não consome lactose'],
    ['meu filho não pode comer', 'glúten'],
    // Revisão 11: "não" antes do termo, na mesma oração e sem pontuação, nega (falso negativo aceito).
    ['não quero leite sou alérgica'], ['ela não pode é alérgica'], ['não é frescura é alergia'], ['não quero sou celíaca'],
    // Revisão 12: a palavra de saúde sem declaração ("por alergia", "alergia não é frescura") também.
    ['ela não come ovo por alergia'], ['alergia não é frescura, me manda sem amendoim'],
    // Revisão 13: qualquer negação na mesma oração vale, e o "e" sem acento não é verbo.
    ['sou alérgica não posso comer camarão'], ['manda sem leite que sou intolerante'], ['ela e celiaca'],
    // Revisão 14: diabetes e gravidez ficam na pista do classificador, sem o vermelho; a sigla sozinha também.
    ['sou diabética, o bolo leva açúcar?'], ['estou grávida, o queijo é pasteurizado?'], ['APLV, tem algo?'],
    // Revisão 16: sem verbo, o nome com item no meio da oração fala do produto ou do público.
    ['Teremos convidados com alergia a amendoim'],
    // Revisão 17: traço e contaminação ficam no classificador, e a terceira pessoa sem "ela" ou "meu/minha" não declara.
    ['tem traço de amendoim?'], ['contaminação cruzada com amendoim?'], ['A Ana é celíaca, tem pão?'],
    // Revisão 18: o desmentido em outra oração desfaz, e "nosso/nossa" ficam fora do sujeito por causa da interjeição.
    ['sou celíaca, não é brincadeira'], ['nosso filho é celíaco, tem pão?']]) {
    const c = conversa('verbo', 3, falas, { slaMinutos: 30 })
    assert.equal(restricaoSemResposta(c), false, falas.join(' / '))
    // Revisão 15: o aviso é o da restrição, não outro sinal âmbar qualquer.
    assert.deepEqual([sinalUrgente(c, AGORA)?.chave, sinalUrgente(c, AGORA)?.tom], ['restricao', 'aviso'], falas.join(' / '))
  }
})

confere('item na fala seguinte ao gatilho; alérgica já respondida que pergunta de novo', () => {
  assert.equal(restricaoSemResposta(conversa('a', 3, ['meu filho é alérgico a', 'glúten'], { slaMinutos: 30 })), true)
  assert.equal(itemDaRestricao(fala('sou alérgica a', 'camarão')), 'camarão')
  const deNovo = conversa('denovo', 2, ['Sou alérgica a camarão', { dir: 'out', texto: 'Anotado!' }, 'o risoto leva?'],
    { slaMinutos: 30 })
  assert.equal(restricaoSemResposta(deNovo), true)
  assert.equal(sinalUrgente(deNovo, AGORA)?.tom, 'perigo')
  // Revisão 12: o "não" dito a outra pergunta, em outra fala, não apaga a alergia.
  const bebida = conversa('bebida', 2, ['Sou alérgica a camarão', { dir: 'out', texto: 'Quer bebida?' }, 'não', 'o risoto leva?'],
    { slaMinutos: 30 })
  assert.equal(restricaoSemResposta(bebida), true)
  assert.equal(sinalUrgente(bebida, AGORA)?.tom, 'perigo')
})

confere('restrição sem resposta sobe acima do prazo estourado, em qualquer ordem', () => {
  for (const ordenacao of ['urgencia', 'recentes', 'entrega']) {
    assert.deepEqual(ids(ordenarBalcao([elogio(), outra(), alergia()], AGORA, { aba: 'precisa', ordenacao })).slice(0, 2),
      ['alergia', 'elogio'], ordenacao)
  }
  assert.equal(ids(ordenarBalcao([elogio(), outra(), alergia()], AGORA, { aba: 'todas' }))[0], 'alergia')
})

confere('Ctrl+Enter vai à restrição antes do prazo estourado', () => {
  assert.equal(proximaDaFila([elogio(), outra(), alergia()], 'outra', { ordenacao: 'urgencia' }, AGORA), 'alergia')
})

confere('"ok, obrigada" depois da resposta não devolve a conversa ao topo', () => {
  const respondida = conversa('respondida', 2, [
    'Sou alérgica a ovo', { dir: 'out', texto: 'Anotado, vai sem ovo.' }, 'ok, obrigada',
  ], { slaMinutos: 30, passagem: { motivo: 'z', assumida: false } })
  assert.deepEqual(ids(ordenarBalcao([respondida, elogio()], AGORA, { aba: 'precisa' })), ['elogio', 'respondida'])
})

// #3486: a passagem do servidor (telefone do chat do site já cadastrado) escondia a restrição até alguém assumir.
// Mesma sequência da conversa 32 de produção (29/11), traduzida como a API traduz.
const PASSAGEM_DO_SITE = 'Telefone do formulário do site já tem cadastro: confira a pessoa antes de atender.'
const daApi = (direcao, autor, texto, extra = {}) => mensagemDaApi({ id: texto, direcao, autor, texto, enviadaEm: minutosAtras(3), tipoConteudo: 'Texto', ...extra })
const doSite = (fala, extra = {}) => conversa('site', 3, [
  daApi('Saida', 'Sistema', 'escalado para a dona: ' + PASSAGEM_DO_SITE, { status: 'Pendente', externoId: null }),
  daApi('Entrada', 'Cliente', fala),
  daApi('Saida', 'Sistema', 'Recebemos sua mensagem. A equipe da loja responde por aqui.', { status: 'Enviada', externoId: 'chatsite:recepcao:6e' }),
], { passagem: { motivo: PASSAGEM_DO_SITE, origem: 'chat-site', assumida: false }, ...extra })

confere('a restrição dita vence a passagem do servidor; pergunta comum e resposta dada seguem como passagem', () => {
  const alergica = doSite('Sou alérgica a camarão, tem prato sem?')
  assert.deepEqual(alergica.mensagens.map((m) => m.dir), ['sistema', 'in', 'sistema'])
  const motivo = motivoDePrecisar(alergica, AGORA, false)
  assert.equal(motivo?.chave, 'restricao')
  assert.equal(motivo.tom, 'perigo')
  assert.equal(motivo.texto, 'Sem camarão: confira os ingredientes')
  assert.equal(motivoDePrecisar(doSite('Qual o horário de vocês?'), AGORA, false)?.chave, 'passagem')
  // Restrição só de aviso (terceira pessoa, sem declarar) não vence a passagem.
  assert.equal(motivoDePrecisar(doSite('A Ana é celíaca, tem pão?'), AGORA, false)?.chave, 'passagem')
  const respondida = doSite('Sou alérgica a camarão, tem prato sem?')
  respondida.mensagens.push({ id: 'r', dir: 'out', texto: 'Tem sim, o ravióli de queijo.', em: minutosAtras(1) })
  assert.equal(motivoDePrecisar(respondida, AGORA, false)?.chave, 'passagem')
  // A passagem genérica já cedia à restrição (#3339); segue igual.
  const generica = doSite('Sou alérgica a camarão, tem prato sem?', { passagem: { motivo: MOTIVO_PERGUNTA_FORA_DO_ROTEIRO, assumida: false } })
  assert.equal(motivoDePrecisar(generica, AGORA, false)?.chave, 'restricao')
})

console.log(`prova-3436-alergia-balcao: ${passou} ok`)
