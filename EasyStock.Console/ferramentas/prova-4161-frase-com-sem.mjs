// #4161: na dúvida, "sem X" acende a restrição alimentar, porque ingrediente não fecha em lista. "Ainda sem resposta?" não fala de comida, e acesa pedia
// para conferir os ingredientes de quem só queria uma resposta. Só deixa de acender quando a conversa inteira é cumprimento e cobrança. Para quem disse
// "não posso com camarão", ou mandou a foto de um laudo, o "Ainda sem resposta?" é a cobrança disso, e o aviso fica.
import assert from 'node:assert/strict'
import { registerHooks } from 'node:module'
registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
})
const { INTENCOES, classificarIntencao } = await import('../src/dominio/sinaisDoCliente.js')
const { restricaoSemResposta, sinalUrgente } = await import('../src/dominio/atencao.js')
const { conversaDaApi } = await import('../src/infra/api/traducaoConversas.js')

const agora = Date.parse('2026-12-30T12:00:00-03:00')
// A conversa passa pela tradução da API, que é onde a foto com legenda vira texto. "> " é a loja, "# " é aviso do sistema, objeto muda a mensagem.
const ler = (falas, resto) => {
  const c = {
    ...conversaDaApi({ id: 'c1', canal: 'WhatsApp', situacao: 'Aberta' }, falas.map((fala, i) => {
      const texto = fala.texto ?? (typeof fala === 'string' ? fala.replace(/^[>#] /, '') : null)
      const daLoja = typeof fala === 'string' && /^[>#] /.test(fala)
      return {
        id: `m${i}`, enviadaEm: new Date(agora - (falas.length - i) * 60_000).toISOString(), tipoConteudo: 'Texto', texto,
        direcao: daLoja ? 'Saida' : 'Entrada', autor: !daLoja ? 'Cliente' : fala[0] === '#' ? 'Sistema' : 'Atendente',
        ...(daLoja ? { status: fala[0] === '#' ? 'Pendente' : 'Entregue' } : {}), ...(typeof fala === 'string' ? {} : fala),
      }
    }), null, agora), ...resto,
  }
  return {
    triagem: classificarIntencao(c).intencao === INTENCOES.RESTRICAO, faixa: sinalUrgente(c, agora)?.chave === 'restricao', fila: restricaoSemResposta(c),
  }
}
const cala = (falas, resto) => assert.deepEqual(ler(falas, resto), { triagem: false, faixa: false, fila: false }, `acendeu: ${JSON.stringify(falas)}`)
const acende = (falas, resto) => {
  const { triagem, faixa, fila } = ler(falas, resto)
  assert.ok(triagem && faixa, `calou: ${JSON.stringify(falas)}`)
  return fila
}

const SAUDACAO = '> Oi! Seja bem-vindo(a) à Casa da Baba 🍝 Dá uma olhada no nosso cardápio: https://casadababa.com/cardapio\n\nSó um instante que já te ajudo!'
const COBRANCA = 'Ainda sem resposta?'
for (const fala of [
  COBRANCA, 'Estou sem retorno', 'Sem novidade do meu pedido?', 'Fiquei sem entender', 'Estou sem dinheiro agora', 'Tô sem internet',
  'Estou sem carro, vocês entregam?', 'Sem previsão?', 'Estou sem tempo',
]) {
  cala([fala])
  cala(['Oi, bom dia!', SAUDACAO, 'Gostaria de fazer um pedido', fala])
}
for (const fala of [
  'Oiii', 'Olá!', 'Opa', 'Boa tarde', 'Boa noite', 'Tudo bem?', 'tudo bom', 'Por favor...', 'Obrigada', 'Muito obrigado', 'Quero fazer um pedido',
  'queria fazer um pedido', 'Cadê meu pedido?', 'E o meu pedido?', 'Tem alguém aí?', 'Alguém aí', 'Vocês fazem entrega?', 'vcs entregam?',
  '# Recebemos sua mensagem. A equipe da loja responde por aqui.', '> Vou encaminhar sua mensagem para a equipe conferir e responder por aqui.',
  'Ainda estou sem resposta', 'Continuo sem notícias', 'Sem novidades até agora?', 'sem retorno ainda', 'Sem notícia da entrega?', 'Sem resposta hoje?',
]) cala([fala, COBRANCA])

// O que a issue manda continuar aceso, e a recusa na mesma mensagem da cobrança.
for (const fala of [
  'Pode ser sem cebola?', 'Sem lactose', 'Sem xuxu', 'Ainda sem resposta? Sem camarão, por favor', 'Estou sem tempo de comer camarão', 'Sem resposta do camarão',
  'Sem cebola', 'Sem sal', 'Sem gás', 'Sem grana',
]) {
  acende([fala])
  acende(['Oi, bom dia!', SAUDACAO, fala])
}

// O que se disse antes continua valendo quando a cliente cobra, mesmo já respondido, e mesmo que só tenha palavra comum.
for (const fala of [
  'Sou alérgica a camarão', 'Não posso com camarão', 'Passo mal com queijo', 'Amêndoa me dá falta de ar', 'O médico proibiu queijo', 'Camarão me faz mal',
  'Minha filha não pode essa', 'Nhoque? Nem pensar', 'Não. Quero esperar', 'Quero o kit, 0 nhoque', 'Tem lasanha sem grana?', 'Não', 'Sim', 'Isso', 'ok', '👍', 'Oi 🥜🚫', 'Oi, 2', '🍝',
  '> Quer sem cebola?', '> Anotado: alergia a soja', '# Pedido do site #AB12: 1 × Lasanha. Total R$ 60,00. Sou alérgica a camarão', '# Conversa reaberta por Ana.',
]) {
  acende([fala, COBRANCA])
  acende([fala, '> Recebemos sua mensagem. A equipe da loja responde por aqui.', 'Oi', 'Bom dia', 'Tudo bem?', COBRANCA])
}
// Alergia dita e já respondida, ou dita antes de reabrir: a cobrança segue subindo a conversa na fila, como sempre subiu.
const REABERTA = { direcao: 'Saida', autor: 'Sistema', status: 'Pendente', enviadaPorUsuarioId: 'u1', texto: 'Conversa reaberta por Ana.' }
assert.ok(acende(['Sou alérgica a camarão', '> Recebemos sua mensagem. A equipe da loja responde por aqui.', COBRANCA]))
acende(['Sou alérgica a camarão', REABERTA, COBRANCA])
acende(['Sou alérgica a camarão', REABERTA, COBRANCA, '> Recebemos sua mensagem. A equipe da loja responde por aqui.'])
// "Sem problema" esconde o segundo "sem" na leitura da conversa; a cobrança pendente é lida sozinha, e a pimenta de antes ainda conta.
assert.ok(ler(['Vai pimenta?', 'Sem problema', '> Vou ver', 'Tô sem internet']).faixa)

// O que ninguém leu: foto com legenda antes de o arquivo baixar, ou que não será baixado; áudio, botão, documento, assunto de e-mail e mensagem vazia.
for (const mensagem of [
  { tipoConteudo: 'Imagem', texto: 'Bom dia' }, { tipoConteudo: 'Imagem' }, { tipoConteudo: 'Documento', texto: 'Boa tarde' }, { tipoConteudo: 'Audio' },
  { tipoConteudo: 'Outro', texto: 'Oi' }, { tipoConteudo: 'Botao', texto: 'Oi' }, { tipoConteudo: 'Modelo', texto: 'Oi' }, { texto: 'Oi', assunto: 'Alergia a camarão' },
  { texto: 'Oi', midiaChave: 'x', midiaMime: 'image/jpeg' }, { texto: '' },
]) acende([mensagem, COBRANCA])
acende([COBRANCA], { temAnteriores: true })
cala([COBRANCA], { temAnteriores: true, anterioresEsgotadas: true })
cala([...Array(19).fill('Oi'), COBRANCA])
acende([...Array(20).fill('Oi'), COBRANCA])

// Conversa feita para pesar: a conta é por mensagem e para na vigésima. Sem isso a tela de todos esperaria por ela.
const comprida = [...Array(19).fill('oi '.repeat(1365)), COBRANCA]
ler(comprida)
const inicio = performance.now()
ler(comprida)
const gasto = performance.now() - inicio
assert.ok(gasto < 250, `conversa de 20 mensagens cheias levou ${gasto.toFixed(0)} ms`)

console.log('prova-4161-frase-com-sem: ok')
