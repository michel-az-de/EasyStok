/* eslint-disable no-console */
// #3972: o cliente novo, que nunca comprou, sobe na fila do Atendimento e diz de onde veio.
//   1. Urgência: abaixo só da restrição alimentar, acima do SLA estourado, sem esperar o SLA; quem já comprou ou já foi respondido não sobe.
//   2. Selo: "Novo · sem pedido" para quem espera; "Sem pedido" no lugar de "Lead"; "Contato" segue para quem não tem cadastro.
//   3. Chip de origem: fonte por nome, "(anúncio campanha)", e o texto sem origem por canal.
//   4. Faixa "Veio de": caminho entre chat do site e WhatsApp da mesma pessoa, em ordem de hora, sem unir as conversas.
//   5. A tradução da API leva origem e hora do 1º contato.
//
//   node ferramentas/prova-3972-cliente-novo-no-topo.mjs

process.env.TZ = 'America/Sao_Paulo'

import assert from 'node:assert/strict'
import { readdirSync, readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'
import { join } from 'node:path'

registerHooks({
  resolve(spec, contexto, proximo) {
    if (spec.startsWith('.') && !/\.[a-z]+$/i.test(spec)) {
      try { return proximo(spec + '.js', contexto) } catch { /* resolução normal */ }
    }
    return proximo(spec, contexto)
  },
})

const { agruparFila } = await import('../src/dominio/grupoDaFila.js')
const { conversasDoBalcao, contarPorCanal, ordenarBalcao, proximaDaFila, filaEmGrupos } = await import('../src/dominio/conversa.js')
const { contarPrecisaDeVoce } = await import('../src/dominio/grupoDaFila.js')
const { filasDoAgora } = await import('../src/dominio/agora.js')
const { clienteNovoEsperando, estadoDoClienteNovo, ESTADO_DO_NOVO, seloDoNovo, seloDoClienteNovo, semPedido, origemDoContato, caminhoDaPessoa, caminhoParaMostrar, horaDoPrimeiroContato, veioDeAnuncio } = await import('../src/dominio/clienteNovo.js')
const { marcaDoPedido } = await import('../src/features/caixa-de-entrada/apresentacaoDoCartao.js')
const { contextoDaLinha } = await import('../src/dominio/linhaDoBalcao.js')
const { conversaDaApi } = await import('../src/infra/api/traducaoConversas.js')
const { casosAtendimento } = await import('../src/aplicacao/casos/atendimento.js')
const { SELECIONAR_CONVERSA } = await import('../src/aplicacao/acoes.js')

let passou = 0
const confere = (descricao, fn) => { fn(); passou += 1; console.log('ok  ' + descricao) }

const AGORA = Date.parse('2026-12-22T12:30:00-03:00')
const minutosAtras = (m) => new Date(AGORA - m * 60000).toISOString()
const conversa = (id, minutos, texto, extra = {}) => ({
  id, nome: id, estado: 'Aberto', bloqueio: null, pedido: null, ultimaEm: minutosAtras(minutos), canal: 'WhatsApp',
  mensagens: [{ id: `${id}-0`, dir: 'in', texto, em: minutosAtras(minutos) }], ...extra,
})
const ids = (lista) => lista.map((c) => c.id)
const ordem = (lista) => ids(ordenarBalcao(lista, AGORA, { ordenacao: 'urgencia', aba: 'todas' }))

const alergica = conversa('alergica', 8, 'sou alérgica a camarão, o risoto leva?', { relacionamento: 'cliente' })
const novaSemCadastro = conversa('nova-sem-cadastro', 9, 'oi, quero fazer um pedido', { relacionamento: 'sem-cadastro' })
const novaComCadastro = conversa('nova-com-cadastro', 7, 'vocês entregam amanhã?', { relacionamento: 'lead', clienteId: 'c1' })
const atrasada = conversa('atrasada', 30, 'cadê meu pedido?', { relacionamento: 'cliente' })
const cliente = conversa('cliente', 6, 'oi', { relacionamento: 'cliente' })
const novaRespondida = conversa('nova-respondida', 20, 'ok', { relacionamento: 'sem-cadastro',
  mensagens: [{ id: 'r-0', dir: 'in', texto: 'oi', em: minutosAtras(21) }, { id: 'r-1', dir: 'out', texto: 'oi!', em: minutosAtras(20), enviadaPorUsuarioId: 'u1' }] })
const novaRecente = conversa('nova-recente', 1, 'oi', { relacionamento: 'sem-cadastro' })

confere('quem nunca comprou e espera passa a conta de cliente novo; quem comprou, não', () => {
  assert.equal(semPedido(novaSemCadastro), true)
  assert.equal(semPedido(novaComCadastro), true)
  assert.equal(semPedido(cliente), false)
  assert.equal(semPedido({ id: 'x' }), false, 'sem o campo (API antiga, demonstração) ninguém é cliente novo')
  assert.equal(clienteNovoEsperando(novaSemCadastro, AGORA), true)
  assert.equal(clienteNovoEsperando(novaComCadastro, AGORA), true)
  assert.equal(clienteNovoEsperando(cliente, AGORA), false)
  assert.equal(clienteNovoEsperando(novaRespondida, AGORA), false, 'já respondida, volta à fila comum')
  assert.equal(clienteNovoEsperando(novaRecente, AGORA), true, 'o novo sobe na hora, com 1 min de espera, sem esperar o SLA')
  assert.equal(clienteNovoEsperando({ ...novaSemCadastro, estado: 'Encerrado' }, AGORA), false, 'encerrada está fora de alcance')
  assert.equal(clienteNovoEsperando({ ...novaSemCadastro, bloqueio: { motivo: 'x' } }, AGORA), false, 'bloqueada está fora de alcance')
})

confere('Urgência: restrição alimentar, cliente novo, SLA estourado, resto', () => {
  assert.deepEqual(ordem([cliente, atrasada, novaSemCadastro, alergica, novaRecente]),
    ['alergica', 'nova-sem-cadastro', 'nova-recente', 'atrasada', 'cliente'])
  // Novo com 1 min de espera fica acima do SLA estourado de cliente antigo.
  assert.deepEqual(ordem([atrasada, novaRecente]), ['nova-recente', 'atrasada'])
  // Entre dois clientes novos, quem espera há mais tempo fica primeiro.
  assert.deepEqual(ordem([novaComCadastro, novaSemCadastro, atrasada]), ['nova-sem-cadastro', 'nova-com-cadastro', 'atrasada'])
  // A que já foi respondida não sobe: fica onde a regra comum a põe.
  assert.deepEqual(ordem([novaRespondida, atrasada]).at(0), 'atrasada')
})

confere('grupo "Aguardando atendimento": o novo entra desde o primeiro minuto, no topo; contador e próxima da fila concordam; cliente com pedido de 1 min fica fora', () => {
  const clienteRecente = conversa('cliente-recente', 1, 'oi', { relacionamento: 'cliente' })
  const filtros = { canais: [], busca: '', responsavel: 'todas', ordenacao: 'urgencia' }
  const aguardando = (conversas) => filaEmGrupos(conversasDoBalcao(conversas, filtros), AGORA, filtros).aguardando
  const lista = [clienteRecente, atrasada, novaRecente, alergica]
  const daAba = aguardando(lista)
  assert.deepEqual(ids(daAba).sort(), ['alergica', 'atrasada', 'cliente-recente', 'nova-recente'], '#4068: quem falou por último há até 24 h entra na hora')
  assert.deepEqual(ids(ordenarBalcao(daAba, AGORA, { ordenacao: 'urgencia', aba: 'precisa' })), ['alergica', 'nova-recente', 'atrasada', 'cliente-recente'])
  assert.deepEqual(ids(ordenarBalcao(daAba, AGORA, { ordenacao: 'recentes', aba: 'precisa' })), ['alergica', 'nova-recente', 'atrasada', 'cliente-recente'], 'em qualquer ordem, o novo vem logo abaixo da restrição')
  assert.equal(contarPrecisaDeVoce(lista, AGORA), daAba.length, 'o contador bate com a lista')
  assert.equal(proximaDaFila(lista, 'alergica', filtros, AGORA), 'atrasada', '#4068: Ctrl+Enter abre quem espera há mais tempo')
  assert.equal(contarPorCanal(lista, [{ nome: 'WhatsApp' }], AGORA)[0].precisam, daAba.length, 'o contador por canal bate com a lista')
  assert.equal(aguardando([clienteRecente]).length, 1, '#4068')
  assert.equal(conversasDoBalcao([{ ...novaRecente, estado: 'Encerrado' }], filtros).length, 0)
  assert.equal(aguardando([novaRespondida]).length, 0, 'já respondida não entra')
  assert.equal(conversasDoBalcao([novaRespondida], filtros).length, 1, '#4068: respondida segue na fila, em outro grupo')
  assert.equal(conversasDoBalcao([{ ...novaRecente, bloqueio: { motivo: 'x' } }], filtros).length, 0, 'bloqueada esperando não entra')
})

confere('Urgência: entre os novos, quem ninguém abriu vem antes de quem já foi visto, mesmo sendo mais recente', () => {
  const vista = conversa('nova-vista', 9, 'oi, quero um pedido', { relacionamento: 'sem-cadastro', naoLidas: 0 })
  const naoVista = conversa('nova-nao-vista', 2, 'oi, tem mesa?', { relacionamento: 'sem-cadastro', naoLidas: 1 })
  const outraNaoVista = conversa('nova-nao-vista-antiga', 5, 'bom dia', { relacionamento: 'sem-cadastro', naoLidas: 2 })
  assert.deepEqual(ordem([vista, atrasada, naoVista, alergica, outraNaoVista]),
    ['alergica', 'nova-nao-vista-antiga', 'nova-nao-vista', 'nova-vista', 'atrasada'], 'restrição, não vistos (mais antigo primeiro), vistos, SLA')
})

confere('aba "Precisa de você" em "Recentes" e "Entrega": não vistos, depois vistos, cada bloco na ordem escolhida', () => {
  const vista = conversa('nova-vista', 9, 'oi, quero um pedido', { relacionamento: 'sem-cadastro', naoLidas: 0 })
  // O não visto é mais antigo que um dos vistos: em "Recentes" ele só sobe pelo bloco próprio, não pela hora.
  const naoVista = conversa('nova-nao-vista', 6, 'oi, tem mesa?', { relacionamento: 'sem-cadastro', naoLidas: 1 })
  const outraVista = conversa('nova-vista-recente', 4, 'oi', { relacionamento: 'sem-cadastro', naoLidas: 0 })
  const lista = [atrasada, vista, outraVista, naoVista, alergica]
  assert.deepEqual(ids(ordenarBalcao(lista, AGORA, { ordenacao: 'recentes', aba: 'precisa' })),
    ['alergica', 'nova-nao-vista', 'nova-vista-recente', 'nova-vista', 'atrasada'])
  assert.deepEqual(ids(ordenarBalcao(lista, AGORA, { ordenacao: 'entrega', aba: 'precisa' })),
    ['alergica', 'nova-nao-vista', 'nova-vista', 'nova-vista-recente', 'atrasada'])
})

confere('painel Agora: o novo de 1 min entra em "Responder" com o rótulo do selo; cliente com pedido de 1 min entra também (#4068); a contagem bate com o selo do menu', () => {
  const clienteRecente = conversa('cliente-recente', 1, 'oi', { relacionamento: 'cliente' })
  const lista = [clienteRecente, novaRecente, atrasada]
  const { responder } = filasDoAgora(lista, AGORA)
  assert.deepEqual(responder.map((i) => i.id), ['nova-recente', 'atrasada', 'cliente-recente'])
  assert.equal(responder[2].rotulo, 'Esperando você')
  assert.equal(responder[0].rotulo, 'Novo · sem pedido')
  assert.equal(responder.length, contarPrecisaDeVoce(lista, AGORA), 'o Agora conta o mesmo que o selo do menu')
  assert.equal(filasDoAgora([clienteRecente], AGORA).responder.length, 1, 'cliente com pedido de 1 min entra')
})

confere('as outras ordens seguem como eram (aqui só "Todas"; a aba tem o caso acima)', () => {
  const lista = [cliente, atrasada, novaSemCadastro]
  assert.deepEqual(ids(ordenarBalcao(lista, AGORA, { ordenacao: 'recentes', aba: 'todas' })), ['cliente', 'nova-sem-cadastro', 'atrasada'])
})

confere('o selo "Lead" virou "Sem pedido"; sem cadastro segue "Contato"', () => {
  assert.equal(marcaDoPedido({ relacionamento: 'lead', clienteId: 'c1' }, [], { fonteApi: true })?.texto, 'Sem pedido')
  assert.equal(marcaDoPedido({ conta: 'lead', relacionamento: 'sem-cadastro' }, [], { fonteApi: true })?.texto, 'Contato')
  assert.equal(marcaDoPedido({ relacionamento: 'cliente', clienteId: 'c1' }, [], { fonteApi: true }), null)
})

confere('chip de origem: a fonte pelo nome, e "(anúncio campanha)" só quando é anúncio', () => {
  const origem = (o, canal = 'Chat do site') => origemDoContato({ canal, origem: { plataforma: 'outra', via: 'site_chat', ...o } })
  assert.equal(origem({ fonte: 'instagram', meio: 'organico' }).texto, 'Instagram')
  assert.equal(origem({ fonte: 'facebook', meio: 'organico' }).texto, 'Facebook')
  assert.equal(origem({ fonte: 'google', meio: 'organico' }).texto, 'Google')
  assert.equal(origem({ fonte: 'direto', meio: 'organico' }).texto, 'Site direto')
  assert.equal(origem({ fonte: 'l.instagram.com', meio: 'organico' }).texto, 'l.instagram.com', 'host desconhecido aparece como veio')
  assert.equal(origem({ fonte: 'google', meio: 'cpc', campanha: 'verao' }).texto, 'Google (anúncio verao)')
  assert.equal(origem({ fonte: 'google', meio: 'organico', temIdClique: true }).texto, 'Google (anúncio)')
  assert.equal(origem({ fonte: 'google', meio: 'organico', campanha: 'verao' }).texto, 'Google', 'campanha com meio orgânico não é anúncio')
  assert.equal(origemDoContato({ canal: 'WhatsApp', origem: { plataforma: 'meta', via: 'anuncio_whatsapp', tituloAnuncio: 'Fondue de Verão', temIdClique: true } }).texto,
    'Instagram ou Facebook (anúncio Fondue de Verão)')
  assert.equal(veioDeAnuncio({ via: 'site_chat', meio: 'organico', campanha: 'x' }), false)
  assert.equal(veioDeAnuncio(null), false)
})

confere('sem origem: "Direto no site" no chat do site e "Direto no WhatsApp" no WhatsApp', () => {
  assert.equal(origemDoContato({ canal: 'Chat do site', origem: null }).texto, 'Direto no site')
  assert.equal(origemDoContato({ canal: 'WhatsApp' }).texto, 'Direto no WhatsApp')
  assert.equal(origemDoContato({ canal: 'WhatsApp', origem: { plataforma: 'outra', via: 'site' } }).texto, 'Direto no WhatsApp', 'origem sem fonte nem anúncio não diz nada')
  assert.equal(origemDoContato({ canal: 'E-mail' }), null)
  assert.equal(origemDoContato({ canal: 'Chat do site' }).informada, false)
})

confere('o chip entra no contexto do cartão, sem confundir com a origem da passagem', () => {
  const itens = contextoDaLinha({ origem: 'Pediu a dona', origemContato: { texto: 'Instagram', icone: 'instagram' } })
  assert.deepEqual(itens.map((i) => i.chave), ['origem', 'origemContato'])
  assert.equal(itens[1].texto, 'Instagram')
  assert.deepEqual(contextoDaLinha({}), [])
  const novo = contextoDaLinha({ clienteNovo: true, origemContato: { texto: 'Instagram', icone: 'instagram' } })
  assert.deepEqual(novo.map((i) => i.texto), ['Novo · Instagram'], 'estado e origem são uma pílula só')
  assert.equal(novo[0].icone, 'user-plus')
  const comum = contextoDaLinha({ origemContato: { texto: 'Instagram', icone: 'instagram' } })
  assert.equal(comum[0].texto, 'Instagram')
})

// #4019: o tom do aviso do nome vem do domínio; só o âmbar (que a Pilula não tem) vira "aviso".
confere('o aviso do nome mantém o tom do domínio: "Completar nome" é aviso, "Sem nome" é neutro', () => {
  const tom = (avisoDoNome) => contextoDaLinha({ avisoDoNome }).find((i) => i.chave === 'avisoDoNome').tom
  assert.equal(tom({ texto: 'Completar nome', tom: 'ambar' }), 'aviso')
  assert.equal(tom({ texto: 'Sem nome', tom: 'neutro' }), 'neutro')
  assert.equal(tom({ texto: 'Sem tom' }), 'aviso', 'sem tom, o padrão é aviso')
})

confere('cartão: a origem vem depois do aviso de dinheiro e só no cliente novo (#4068)', () => {
  const cartao = readFileSync(new URL('../src/features/caixa-de-entrada/CartaoConversa.jsx', import.meta.url), 'utf8')
  assert.ok(cartao.indexOf('avisos.push(marca.texto)') >= 0)
  assert.ok(cartao.indexOf('avisos.push(origem)') > cartao.indexOf('avisos.push(marca.texto)'))
  assert.match(cartao, /const origem = estadoNovo \? origemDoContato\(conversa\) : null/)
})

confere('faixa "Veio de": o caminho entre chat do site e WhatsApp da mesma pessoa, em ordem de hora', () => {
  const site = { id: 's', clienteId: 'c1', canal: 'Chat do site', iniciadaEm: '2026-12-22T15:20:00Z', mensagens: [], origem: { plataforma: 'meta', via: 'site_chat', fonte: 'instagram', meio: 'organico' } }
  const zap = { id: 'w', clienteId: 'c1', canal: 'WhatsApp', iniciadaEm: '2026-12-22T15:21:00Z', mensagens: [] }
  const outra = { id: 'o', clienteId: 'c2', canal: 'WhatsApp', iniciadaEm: '2026-12-22T15:00:00Z', mensagens: [] }
  const caminho = caminhoDaPessoa(zap, [zap, outra, site])
  assert.equal(caminho.origem.texto, 'Instagram')
  assert.deepEqual(caminho.passos.map((p) => p.texto), ['chat do site 12:20', 'WhatsApp 12:21'])
  assert.deepEqual(caminhoDaPessoa(site, [zap, site]).passos.map((p) => p.texto), ['chat do site 12:20', 'WhatsApp 12:21'], 'o mesmo caminho de qualquer das duas conversas')
  // Sem cadastro não há como saber que são a mesma pessoa: um passo só.
  const solta = caminhoDaPessoa({ ...zap, clienteId: null }, [site, zap])
  assert.deepEqual(solta.passos.map((p) => p.texto), ['Direto no WhatsApp 12:21'])
  assert.equal(solta.origem, null, '"Direto no WhatsApp" já diz tudo')
  assert.equal(caminhoDaPessoa({ ...site, clienteId: null, origem: null }, [site]).origem.texto, 'Direto no site')
  assert.deepEqual(caminhoDaPessoa(zap, [zap, site]).passos.map((p) => p.chave), ['s', 'w'], 'a chave de cada passo é a conversa')
})

confere('caminho: só a mesma data da conversa aberta ou conversas ainda abertas; outro dia mostra a data; a origem só vem da janela', () => {
  const zap = { id: 'w', clienteId: 'c1', canal: 'WhatsApp', iniciadaEm: '2026-12-22T15:21:00Z', mensagens: [], estado: 'Aberto' }
  const antigaEncerrada = { id: 'a', clienteId: 'c1', canal: 'Chat do site', iniciadaEm: '2026-11-03T15:00:00Z', mensagens: [], estado: 'Encerrado',
    origem: { plataforma: 'google', via: 'site', fonte: 'google', meio: 'cpc', campanha: 'x', temIdClique: true } }
  const semana = caminhoDaPessoa(zap, [zap, antigaEncerrada])
  assert.deepEqual(semana.passos.map((p) => p.chave), ['w'], 'quem volta semanas depois não herda a visita antiga')
  assert.equal(semana.origem, null, 'a origem antiga não vaza para a conversa de hoje ("Direto no WhatsApp" já diz tudo)')
  const abertaOntem = { ...antigaEncerrada, id: 'b', iniciadaEm: '2026-12-21T15:00:00Z', estado: 'Aberto' }
  const ontem = caminhoDaPessoa(zap, [zap, abertaOntem])
  assert.deepEqual(ontem.passos.map((p) => p.texto), ['chat do site 21/12 12:00', 'WhatsApp 12:21'], 'aberta de outro dia entra, com a data')
  assert.equal(ontem.origem.texto, 'Google (anúncio x)')
  // Virada de dia pelo fuso: 01:00 UTC de 22/12 é 22:00 de 21/12 em São Paulo, outro dia que o da conversa aberta.
  const viradaDoFuso = { ...antigaEncerrada, id: 'v', iniciadaEm: '2026-12-22T01:00:00Z' }
  assert.deepEqual(caminhoDaPessoa(zap, [zap, viradaDoFuso]).passos.map((p) => p.chave), ['w'], 'encerrada na noite anterior (fuso da loja) fica fora')
  const mesmoDia = { ...antigaEncerrada, id: 'c', iniciadaEm: '2026-12-22T14:00:00Z' }
  assert.deepEqual(caminhoDaPessoa(zap, [zap, mesmoDia]).passos.map((p) => p.texto), ['chat do site 11:00', 'WhatsApp 12:21'], 'mesmo dia, encerrada ou não: só a hora')
})

confere('faixa e bloco só aparecem com o que contar (origem, ou mais de um canal)', () => {
  const zap = { id: 'w', clienteId: 'c1', canal: 'WhatsApp', iniciadaEm: '2026-12-22T15:21:00Z', mensagens: [] }
  assert.equal(caminhoParaMostrar({ ...zap, canal: 'E-mail' }, []), null, 'um canal sem regra de origem: nada a contar')
  assert.equal(caminhoParaMostrar(zap, [zap]), null, '"Direto no WhatsApp" sozinho não vira faixa')
  assert.ok(caminhoParaMostrar({ ...zap, canal: 'Chat do site' }, []), '"Direto no site" é uma origem')
})

// Textos com "Lead" que a atendente lê: strings e texto de JSX, fora de comentário. Divide por /\r?\n/: em checkout com CRLF o "\r" do fim da linha
// impedia o regex de comentário de casar e um "Lead" num comentário `//` virava achado (no CI, com LF, passava).
const leadsVisiveis = (conteudo, nome) => conteudo.replace(/\/\*[\s\S]*?\*\//g, '').split(/\r?\n/)
  .map((linha) => linha.replace(/(^|\s)\/\/.*$/, '')).join('\n')
  .matchAll(/(['"`])((?:(?!\1).)*\bLeads?\b(?:(?!\1).)*)\1|>[^<>{}]*\bLeads?\b[^<>{}]*</g)
  .map((m) => `${nome}: ${m[0].slice(0, 60)}`).toArray()

confere('a busca pela palavra "Lead" ignora comentário também em texto com CRLF', () => {
  const fonte = ["// o texto 'Lead' só no comentário", "const a = 1 // outro 'Lead' aqui", "const t = 'Lead na tela'", ''].join('\r\n')
  assert.deepEqual(leadsVisiveis(fonte, 'x.jsx'), ["x.jsx: 'Lead na tela'"], 'CRLF: só o texto visível é achado')
  assert.deepEqual(leadsVisiveis(fonte.replaceAll('\r\n', '\n'), 'x.jsx'), ["x.jsx: 'Lead na tela'"], 'LF: o mesmo resultado')
})

confere('nenhuma palavra "Lead" nos textos de Atendimento, Caixa de entrada, Ficha e componentes (em subpastas também)', () => {
  const src = join(import.meta.dirname, '../src')
  const arquivos = ['features/atendimento', 'features/caixa-de-entrada', 'features/ficha-cliente', 'componentes'].flatMap((pasta) =>
    readdirSync(join(src, pasta), { recursive: true }).filter((f) => /\.jsx?$/.test(f)).map((f) => join(src, pasta, f)))
  const achados = arquivos.flatMap((arquivo) => leadsVisiveis(readFileSync(arquivo, 'utf8'), arquivo.split(/[\\/]/).at(-1)))
  assert.deepEqual(achados, [], 'a palavra "Lead" não aparece para a atendente (ADR-0063, D1)')
})

confere('1º contato: hora do início da conversa, ou da primeira fala carregada', () => {
  assert.equal(horaDoPrimeiroContato({ iniciadaEm: '2026-12-22T15:20:00Z' }), '12:20')
  assert.equal(horaDoPrimeiroContato({ mensagens: [{ em: '2026-12-22T15:25:00Z' }] }), '12:25')
  assert.equal(horaDoPrimeiroContato({}), null)
})

confere('a tradução da API leva a origem, sem id de clique, e a hora do 1º contato', () => {
  const resumo = {
    id: 'a1', canal: 'ChatSite', contatoIdExterno: 'visitante', contatoNome: null, clienteId: null, situacao: 'Assumida',
    naoLidas: 1, ultimaMensagemEm: '2026-12-22T15:20:00', iniciadaEm: '2026-12-22T15:20:00', temPedido: null,
    origem: { plataforma: 'meta', via: 'site_chat', fonte: 'instagram', meio: 'organico', campanha: null, tituloAnuncio: null, temIdClique: false },
  }
  const c = conversaDaApi(resumo, [], { id: 'u1' }, AGORA)
  assert.equal(c.relacionamento, 'sem-cadastro')
  assert.equal(c.origem.fonte, 'instagram')
  assert.equal(c.iniciadaEm, '2026-12-22T15:20:00Z', 'sem o Z o navegador leria como hora local')
  assert.equal(conversaDaApi({ ...resumo, origem: undefined, iniciadaEm: undefined }, [], null, AGORA).origem, null)
})


const NAO_VISTA = { ...novaRecente, naoLidas: 1 }
const VISTA = { ...novaRecente, naoLidas: 0 }

confere('cliente novo esperando: não visto pisca, visto fica verde, respondido sai, fala nova volta a piscar', () => {
  assert.equal(estadoDoClienteNovo(NAO_VISTA, AGORA), ESTADO_DO_NOVO.NAO_VISTO)
  assert.equal(estadoDoClienteNovo(VISTA, AGORA), ESTADO_DO_NOVO.VISTO, 'alguém abriu (naoLidas zerou) e ele ainda espera')
  assert.equal(estadoDoClienteNovo(novaRecente, AGORA), ESTADO_DO_NOVO.NAO_VISTO, 'sem o número ninguém marcou como visto')
  assert.equal(estadoDoClienteNovo({ ...VISTA, mensagens: [...VISTA.mensagens, { id: 'x', dir: 'out', texto: 'oi!', em: minutosAtras(0), enviadaPorUsuarioId: 'u1' }] }, AGORA), null, 'respondido sai do destaque')
  assert.equal(estadoDoClienteNovo({ ...VISTA, naoLidas: 1 }, AGORA), ESTADO_DO_NOVO.NAO_VISTO, 'fala nova do cliente volta a piscar')
  assert.equal(estadoDoClienteNovo({ ...cliente, naoLidas: 1 }, AGORA), null, 'quem já comprou nunca entra')
  assert.equal(estadoDoClienteNovo({ ...NAO_VISTA, estado: 'Encerrado' }, AGORA), null)
})

confere('selo do novo: "Novo" ou "Visto" junto da origem, em âmbar ou verde, com ícone diferente', () => {
  const instagram = { texto: 'Instagram', icone: 'instagram' }
  assert.deepEqual(seloDoNovo(ESTADO_DO_NOVO.NAO_VISTO, instagram), { texto: 'Novo · Instagram', icone: 'user-plus', tom: 'marca' })
  assert.deepEqual(seloDoNovo(ESTADO_DO_NOVO.VISTO, { texto: 'Direto no WhatsApp', icone: 'whatsapp' }), { texto: 'Visto · Direto no WhatsApp', icone: 'circle-check', tom: 'ok' })
  assert.equal(seloDoNovo(ESTADO_DO_NOVO.NAO_VISTO, null, { semPedido: true }).texto, 'Novo · sem pedido')
  assert.equal(seloDoNovo(ESTADO_DO_NOVO.VISTO).texto, 'Visto')
})

confere('#4070: quem já fez pedido pelo site sem cadastro é "Novo", nunca "sem pedido"', () => {
  assert.equal(seloDoClienteNovo(novaSemCadastro).texto, 'Novo · sem pedido')
  assert.equal(seloDoClienteNovo({ ...novaSemCadastro, pedidoStatus: 'aguardando_pagamento' }).texto, 'Novo', 'pelo resumo da lista')
  assert.equal(seloDoClienteNovo({ ...novaSemCadastro, pedido: { statusApi: 'aguardando_pagamento' } }).texto, 'Novo', 'pelo pedido carregado')
  assert.equal(seloDoClienteNovo({ ...novaSemCadastro, pedido: { estado: 'montagem' } }).texto, 'Novo · sem pedido', 'comanda que a loja ainda monta não é pedido')
  assert.equal(filasDoAgora([{ ...novaRecente, pedidoStatus: 'aguardando_pagamento' }], AGORA).responder[0].rotulo, 'Novo')
})

confere('na fila a origem só vira pílula quando informa algo; "Direto no site", "Site direto" e "Direto no WhatsApp" ficam de fora', () => {
  const rel = (c) => origemDoContato(c)?.relevante
  assert.equal(rel({ canal: 'Chat do site' }), false)
  assert.equal(rel({ canal: 'WhatsApp' }), false)
  assert.equal(rel({ canal: 'Chat do site', origem: { plataforma: 'outra', via: 'site_chat', fonte: 'direto', meio: 'organico' } }), false, 'Site direto')
  assert.equal(rel({ canal: 'Chat do site', origem: { plataforma: 'outra', via: 'site_chat', fonte: 'instagram', meio: 'organico' } }), true)
  assert.equal(rel({ canal: 'Chat do site', origem: { plataforma: 'google', via: 'site_chat', fonte: 'google', meio: 'cpc', campanha: 'verao' } }), true)
  assert.equal(rel({ canal: 'WhatsApp', origem: { plataforma: 'meta', via: 'anuncio_whatsapp', tituloAnuncio: 'Fondue', temIdClique: true } }), true)
})

confere('#4068: os novos esperando ficam no grupo "Aguardando": restrição sem resposta primeiro, depois por tempo de espera', () => {
  assert.deepEqual(ids(agruparFila([alergica, novaRecente, novaSemCadastro, atrasada], AGORA).aguardando), ['alergica', 'atrasada', 'nova-sem-cadastro', 'nova-recente'])
  assert.deepEqual(agruparFila([], AGORA).aguardando, [])
  // A tela usa filaEmGrupos: na ordem padrão o novo não fura a fila, só pisca até ser visto.
  assert.deepEqual(ids(filaEmGrupos([novaRecente, atrasada], AGORA).aguardando), ['atrasada', 'nova-recente'])
})

confere('abrir a conversa é vê-la: o cartão de quem abriu fica "Visto" na hora; as outras conversas não mudam', () => {
  const estado = { conversas: [{ ...NAO_VISTA }, { ...novaSemCadastro, naoLidas: 2 }], filtros: {} }
  const depois = casosAtendimento[SELECIONAR_CONVERSA](estado, { id: 'nova-recente' })
  assert.equal(estadoDoClienteNovo(depois.conversas[0], AGORA), ESTADO_DO_NOVO.VISTO)
  assert.equal(depois.conversas[1].naoLidas, 2)
  assert.equal(depois.conversas[1], estado.conversas[1], 'a outra conversa é o mesmo objeto')
})

console.log(`\n${passou} provas ok`)
