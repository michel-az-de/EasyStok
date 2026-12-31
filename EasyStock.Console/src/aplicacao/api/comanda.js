import * as acao from '../acoes'
import {
  FORMA_NA_ENTREGA, FORMA_ONLINE, corpoDoPedido, formaDoMeio, gerarPedido, janelaDoId, listarJanelas, obterPedido, pedidoDaApi,
  reemitirCobranca, conferirPagamentoOnline, trocarFormaPagamento, desfazerPagamentoManual, cancelarPedido, trocarJanelaPedido, STATUS_DO_PASSO,
} from '../../infra/api/comandaApi'
import { apagarRascunhoDoPedido, escolhasDe } from '../../infra/api/rascunhosDoPedido'
import { lerSessao } from '../../infra/api/sessao'
import { mudarStatusKds } from '../../infra/api/kdsApi'
import { aprovarPedido as aprovarPedidoApi } from '../../infra/api/entregasApi'
import { MOTIVO_BAIXA_SEM_APROVACAO, aguardaAprovacao, baixaEsperaAprovacao, situacaoDaCobranca } from '../../dominio/cobranca'
import { moeda } from '../../dominio/formato'
import { pedeConfirmacaoDoSaldo, saldoApi, ultimoPagamentoApi } from '../../dominio/pagamento'
import { apresentacaoDoNome, nomeDaConversa } from '../../dominio/nomeDoContato'
import { motivoDoPedidoNaoCriado, pedidoEncerrado } from '../../dominio/pedido'
import { ERRO_MOTIVO_CANCELAMENTO, motivoDoCancelamentoValido, rotuloDoMetodo } from '../../dominio/pedidosCadastro'
import { fraseDoSaldoQueMudou } from '../../dominio/saldoMudou'
import { esquecerOsQueEntraram, guardarRecado, pagamentoNoAr, proximoRecado, registrarPagamentoDaConversa, segurarConversa } from '../pagamentoDaConversa'
import { saldoMudou } from '../pagamentoDoPedido'
import { SO_NO_EASYSTOK, textoNaoLigado } from './naoLigadas'
import { ROTULOS } from '../../dominio/rotulos'

// Comanda e cobrança no modo API (F03, S10/S11). Montar a comanda (itens, observação,
// janela, meio) continua local até o envio; "Gerar cobrança e enviar" cria o pedido no
// EasyStok, que cobra pelo Mercado Pago e manda o resumo com o link pela conversa. Depois
// disso o pedido é do EasyStok: a polling traz pago, expirado e o resto da esteira.
//
// A esteira (#1474) anda pelo mesmo PATCH da Cozinha; o EasyStok só manda sozinho o canhoto do pedido.
// O que ainda não está ligado (estorno, voltar etapa, comprovante) não mexe na
// memória do navegador com pedido já criado: avisa e deixa como está, e a Ficha nem mostra
// o botão (`acaoDisponivel`).
//
// Sem pedido criado (#1271) vale o mesmo: só a comanda é rascunho local. Gerar ou reenviar a
// cobrança cria o pedido (o EasyStok cobra e manda o resumo); pagamento e esteira avisam,
// porque um rascunho "Pago" ou "Em preparo" nunca chega à cozinha.
const NAO_LIGADO = 'esta ação ainda não está disponível nesta tela.'
const SEM_PEDIDO = 'o pedido ainda não foi criado. Gere a cobrança ou envie ao cliente primeiro.'
// #1924: textos do link novo pela Ficha.
export const LINK_NOVO_SEM_ENVIO = 'Link novo gerado, mas não saiu na conversa (fora do prazo de 24 h ou canal fora do ar). '
  + 'Copie o link em Pagamento e envie ao cliente.'
export const LINK_AINDA_VALE = 'O link desta cobrança ainda vale. Para enviar de novo, copie o link em Pagamento.'
const LINK_CANCELADO_ESPERA_APROVACAO = 'O link foi cancelado e o pedido agora espera aprovação. '
  + 'Use "Aprovar pedido" na Ficha e registre o pagamento de novo.'

const MESMA_FORMA = 'A cobrança já está nessa forma de pagamento. Nada mudou.'

// #1942 (#1923): 409 que o EasyStok recusou antes de criar o pedido. Mostra o motivo, sem reler. O resto dos
// 409 (PEDIDO_EM_ANDAMENTO, a corrida do clique duplo, e código desconhecido) pode ter criado: relê.
const RECUSA_DEFINITIVA = new Set(['LOJA_FECHADA', 'JANELA_ESGOTADA', 'JANELA_INDISPONIVEL', 'CEP_SEM_COBERTURA', 'CLIENTE_BLOQUEADO', 'VINCULO_CLIENTE_ALTERADO'])

const EDITA_COMANDA = ['adicionarItem', 'removerItem', 'ajustarQuantidade', 'definirQuantidade', 'ajustarObservacao', 'forcarEncaixe']

export function criarAcoesComandaApi(acoes, { despachar, estadoRef, antesDeEnviar = (_id, fazer) => fazer() }) {
  const avisar = (mensagem) => despachar({ tipo: acao.AVISO_API, mensagem })
  // #1474: o aviso de uma tentativa que falhou some quando a ação seguinte dá certo.
  const limparAviso = () => despachar({ tipo: acao.FECHAR_AVISO_API })
  const conversaDe = (id) => estadoRef.current.conversas.find((c) => c.id === id)
  // #4136: a faixa segue na tela ao trocar de conversa; o aviso do pagamento diz de quem é.
  const nomeDe = (id) => {
    const conversa = conversaDe(id)
    return apresentacaoDoNome(nomeDaConversa(conversa), { comanda: conversa?.numeroComanda }).titulo
  }
  const pedidoDe = (id) => conversaDe(id)?.pedido ?? null
  const pedidoCriado = (id) => pedidoDe(id)?.pedidoId ?? null

  // O meio escolhido na tela vai junto: a API devolve a forma, não o meio (F07, item 5).
  // #1683: o POST diz se o resumo saiu ao cliente; a leitura do pedido não diz. A marca fica
  // aqui e volta ao pedido a cada recarga desta tela. A troca de forma
  // tira a marca: a recarga leva `false` para o reducer não herdar a antiga.
  const semResumo = new Set()
  // #2379: timeout ou 5xx numa escrita não diz se o EasyStok gravou. Relê o pedido para a tela mostrar o que ficou.
  const semConfirmacao = (erro) => !erro.status || erro.status >= 500
  const conferir = (id) => recarregar(id).catch(() => {})
  async function recarregar(id) {
    const tinhaMarca = Boolean(pedidoDe(id)?.resumoNaoEnviado)
    const lido = pedidoDaApi(await obterPedido(id), pedidoDe(id))
    const marcado = Boolean(lido) && semResumo.has(lido.pedidoId)
    const pedido = lido && (marcado || tinhaMarca) ? { ...lido, resumoNaoEnviado: marcado } : lido
    if (pedido) despachar({ tipo: acao.SINCRONIZAR_PEDIDO, id, pedido })
    return pedido
  }

  // Uma ida ao EasyStok por conversa (#1287): o segundo clique com a primeira em voo
  // recebe a mesma promessa, sem outro POST. O botão espera essa promessa para destravar.
  // #1510: só a MESMA ação herda a promessa; outra ação com a primeira em voo avisa e não
  // roda (antes recebia a promessa da primeira e sumia sem aviso).
  const AGUARDE = 'Aguarde a ação anterior terminar e tente de novo.'
  const esperarAVez = () => { avisar(AGUARDE); return Promise.resolve({ erro: AGUARDE }) }
  const emVoo = new Map()
  const umaPorConversa = (id, nome, fazer) => {
    const atual = emVoo.get(id)
    if (atual?.nome === nome) return atual.promessa
    if (atual) return esperarAVez()
    const promessa = fazer()
    // Recusa decidida na hora (`{ erro }`) não tem o que esperar: não segura a conversa.
    if (!promessa?.finally) return promessa
    const final = promessa.finally(() => emVoo.delete(id))
    emVoo.set(id, { nome, promessa: final })
    return final
  }

  const soSemPedidoCriado = (nome) => (id, ...resto) => {
    if (!pedidoCriado(id)) {
      return acoes[nome](id, ...resto)
    }
    avisar('Comanda: o pedido já está no EasyStok e não muda por aqui.')
    return undefined
  }

  // #2005 (console-22): pedido em status que o console não conhece não recebe cobrança nem baixa daqui.
  const recusaPorStatusDesconhecido = (id) => {
    const pedido = pedidoDe(id)
    if (!pedido?.statusDesconhecido) return null
    const motivo = `O pedido está em "${pedido.statusApi}", um status que este console não conhece. Cobrança e baixa ficam bloqueadas: confira o pedido no EasyStok.`
    avisar(motivo)
    return motivo
  }

  const soNoEasyStok = (rotulo) => (id) => {
    avisar(`${rotulo}: ${pedidoCriado(id) ? NAO_LIGADO : SEM_PEDIDO}`)
    return undefined
  }

  const trocarForma = (id, meio) => umaPorConversa(id, 'trocarForma', () => {
    const pedidoId = pedidoCriado(id)
    // Link novo ou forma na entrega: o que valia para o resumo do pedido não vale mais.
    semResumo.delete(pedidoId)
    despachar({ tipo: acao.ESCOLHER_MEIO_PAGAMENTO, id, meio })
    // Falhou: o meio local já mudou, então volta ao que o EasyStok tem (F07, item 5).
    return trocarFormaPagamento(pedidoId, formaDoMeio(meio))
      .then(() => { limparAviso(); return recarregar(id) })
      .catch((erro) => {
        avisar(`Forma de pagamento: ${erro.message}`)
        return recarregar(id).catch(() => {})
      })
  })

  // #2185 (F12): trocar para o link online faz o EasyStok mandar o link na conversa (`TextoLinkTrocado`). É fala
  // humana como a cobrança: assume antes. Pagar na entrega não fala com o cliente.
  // #2233: o Pix direto também fala (manda o copia e cola), então também assume antes.
  const trocarFormaFalando = (id, meio) => (formaDoMeio(meio) !== FORMA_NA_ENTREGA
    ? antesDeEnviar(id, () => trocarForma(id, meio), {
      erro: formaDoMeio(meio) === FORMA_ONLINE
        ? 'Não consegui assumir a conversa, então o link não saiu.'
        : 'Não consegui assumir a conversa, então o Pix não saiu.',
    })
    : trocarForma(id, meio))

  // "Enviar ao cliente", ou gerar a cobrança antes dele: o EasyStok cria o pedido, cobra e
  // manda o resumo pela conversa. Só o POST decide "não criado" (#1287): a recarga que
  // falha depois dele é só a tela atrasada, a polling traz o pedido.
  // #2941: POST ok e recarga que falhou deixa a tela sem `pedidoId`; sem esta marca um novo clique postaria de novo e
  // duplicaria o pedido. A marca faz a nova tentativa só reler o pedido. Devolve `{ pedidoId, atualizando: true }`
  // enquanto a leitura não volta: o pedido existe, só a tela está atrasada.
  const criadoSemRecarga = new Map()
  const aindaAtualizando = (id, pedidoId) => {
    avisar('Pedido criado no EasyStok, atualizando a tela…')
    return { pedidoId, atualizando: true }
  }
  const criarPedido = (id, meio = null, enviarAoCliente = true, pedido = pedidoDe(id)) => umaPorConversa(id, 'criarPedido', () => {
    if (pedidoCriado(id)) criadoSemRecarga.delete(id)
    // A marca vale só para a comanda que foi postada: comanda nova (outro número) depois do pedido entregue posta de novo.
    if (criadoSemRecarga.get(id)?.numero !== pedidoDe(id)?.numero) criadoSemRecarga.delete(id)
    if (!pedidoCriado(id) && criadoSemRecarga.has(id)) {
      const { pedidoId } = criadoSemRecarga.get(id)
      return recarregar(id).then((atual) => {
        // #3537: o EasyStok ainda pode devolver o pedido anterior; só o id que o POST criou vale.
        if (atual?.pedidoId !== pedidoId) return aindaAtualizando(id, pedidoId)
        criadoSemRecarga.delete(id)
        limparAviso()
        return atual
      }, () => aindaAtualizando(id, pedidoId))
    }
    if (!pedido || pedidoCriado(id)) return undefined
    const conversa = estadoRef.current.conversas.find(c => c.id === id)
    const identidade = pedido.identidadeProposta
    if (!identidade?.clienteId || !Number.isInteger(identidade.vinculoRevisao) || identidade.vinculoRevisao < 0
      || identidade.clienteId !== conversa?.clienteId || identidade.vinculoRevisao !== conversa?.vinculoRevisao) {
      const erro = 'Confira a pessoa do pedido na ficha antes de gerar a cobrança. Os itens foram preservados.'
      avisar(erro)
      return { erro }
    }
    // #1683: o erro volta como `{ erro }` para a barra mostrar ao lado do botão; o aviso fica.
    if (!janelaDoId(pedido.janela)) {
      const erro = 'Escolha a janela de entrega antes de enviar ao cliente.'
      avisar(erro)
      return { erro }
    }
    const corpo = { ...corpoDoPedido({ ...pedido, meio: meio ?? pedido.meio }), enviarAoCliente }
    // #3537 F16: pedido confirmado, aqui ou no Novo pedido: as escolhas guardadas sem itens não voltam no próximo.
    const esquecerEscolhas = () => apagarRascunhoDoPedido(lerSessao(), escolhasDe(identidade.clienteId))
    return gerarPedido(id, corpo).then(
      (gerado) => {
        esquecerEscolhas()
        // Mercado Pago fora: o pedido nasce sem link e nada o emite sozinho (#1287).
        const faltas = []
        if (!gerado?.cobranca && corpo.forma === FORMA_ONLINE) {
          faltas.push('a cobrança não saiu (Mercado Pago fora do ar). Use "' + ROTULOS.GERAR_COBRANCA + '" para emitir o link')
        }
        if (!gerado?.enviadoAoCliente) {
          if (gerado?.pedidoId) semResumo.add(gerado.pedidoId)
          if (enviarAoCliente) faltas.push('o cliente não foi avisado: o resumo não saiu (conversa fora do prazo de 24 h sem mensagem padrão do WhatsApp, ou canal fora do ar)')
        }
        const aviso = faltas.length > 0 ? `Pedido criado no EasyStok, mas ${faltas.join('; e ')}.` : null
        limparAviso()
        if (aviso) avisar(aviso)
        else if (!enviarAoCliente) avisar(gerado?.cobranca?.linkPagamento
          ? 'Pedido e cobrança criados sem envio. Abra Pagamento para copiar o link ou usar uma mensagem padrão do WhatsApp.'
          : 'Pedido e cobrança criados sem envio. Confira a forma de recebimento em Pagamento.')
        // #3537: a releitura pode ainda trazer o pedido anterior; só vale o id que o POST criou.
        return recarregar(id).then((atual) => {
          if (gerado?.pedidoId && atual?.pedidoId !== gerado.pedidoId) throw new Error('releitura de outro pedido')
          return atual
        }).catch(() => {
          if (gerado?.pedidoId) criadoSemRecarga.set(id, { pedidoId: gerado.pedidoId, numero: pedido.numero })
          avisar(aviso ? `${aviso} Atualizando a tela…` : 'Pedido criado no EasyStok, atualizando a tela…')
          return gerado?.pedidoId ? { pedidoId: gerado.pedidoId, atualizando: true } : undefined
        })
      },
      (erro) => {
        if (!erro.status || erro.status >= 500 || (erro.status === 409 && !RECUSA_DEFINITIVA.has(erro.codigo))) {
          const mensagem = 'Não foi possível confirmar se o pedido foi criado. Aguarde a atualização da conversa antes de reenviar.'
          const incerto = () => { avisar(mensagem); return { erro: mensagem, incerto: true } }
          return recarregar(id).then((atual) => {
            // #3537: a conversa guarda o último pedido mesmo entregue ou cancelado; ele não é o que acabou de ser pedido.
            if (!atual?.pedidoId || pedidoEncerrado(atual)) return incerto()
            // #3537: aberto também pode ser um pedido antigo que a tela não leu. Quem recebe, manda recibo ou apaga
            // rascunho logo depois (o Novo pedido) não pode tratá-lo como o que acabou de pedir.
            limparAviso()
            avisar('Pedido encontrado. Confira a cobrança e o envio do resumo.')
            return { ...atual, semConfirmacao: true }
          }).catch(incerto)
        }
        const mensagem = motivoDoPedidoNaoCriado(erro)
        avisar(mensagem)
        return { erro: mensagem }
      },
    )
  })

  // Pedido criado sem link (Mercado Pago fora na hora): a operadora pede a emissão (S11).
  const reemitir = (id) => umaPorConversa(id, 'reemitir', () => reemitirCobranca(pedidoCriado(id)).then(
    () => { limparAviso(); return recarregar(id).catch(() => {}) },
    (erro) => avisar(`Cobrança: ${erro.message}`),
  ))

  // #1924: link vencido que o job não reemite mais (segundo vencimento, pedido esperando a atendente).
  // A troca para o link do Mercado Pago gera o link novo e o EasyStok manda na conversa
  // (`TextoLinkTrocado`); o `POST /cobranca` só gerava, sem mandar.
  const mandarLinkNovo = (id) => umaPorConversa(id, 'mandarLinkNovo', () => {
    const pedidoId = pedidoCriado(id)
    semResumo.delete(pedidoId)
    return trocarFormaPagamento(pedidoId, FORMA_ONLINE).then(
      (r) => {
        limparAviso()
        if (!r?.enviadaNaConversa) avisar(LINK_NOVO_SEM_ENVIO)
        return recarregar(id).catch(() => {})
      },
      (erro) => {
        avisar(`Link novo: ${erro.message}`)
        return recarregar(id).catch(() => {})
      },
    )
  })

  // Com pedido criado, gerar ou reenviar a cobrança troca a forma (S11), sem cobrança online emite
  // o link e com o link vencido manda um novo (#1924). Link ainda valendo não sai de novo sozinho.
  // #2185 (F12): a cobrança que manda o resumo ou o link ao cliente é fala humana: assume antes. Gerar sem enviar
  // não fala com ninguém.
  const cobrar = (id, meio, enviarAoCliente = true) => {
    if (!pedidoCriado(id)) {
      const proposta = pedidoDe(id)
      return enviarAoCliente
        ? antesDeEnviar(id, () => criarPedido(id, meio, enviarAoCliente, proposta), { erro: 'Não consegui assumir a conversa, então a cobrança não saiu.' })
        : criarPedido(id, meio, enviarAoCliente, proposta)
    }
    if (recusaPorStatusDesconhecido(id)) return undefined
    const atual = pedidoDe(id)
    if (meio && formaDoMeio(meio) !== formaDoMeio(atual?.meio)) return trocarFormaFalando(id, meio)
    if (!atual?.cobranca && formaDoMeio(atual?.meio) === FORMA_ONLINE) return reemitir(id)
    if (formaDoMeio(atual?.meio) === FORMA_ONLINE && situacaoDaCobranca(atual.cobranca, Date.now()).chave === 'expirada') {
      return antesDeEnviar(id, () => mandarLinkNovo(id), { erro: 'Não consegui assumir a conversa, então o link novo não saiu.' })
    }
    avisar(LINK_AINDA_VALE)
    return undefined
  }

  // #4136: o pagamento está registrado. O formulário fecha, porque outro Enter cobraria de novo, e o que o pedido na tela não
  // mostra vira aviso, na faixa e na janela Pagamento, que a cobre. A chave só é esquecida (`visto`) aqui, com quem enviou
  // ainda na frente: antes de a pessoa ver que ele entrou, ou ouvir que já estava lá, repetir não pode cobrar em dobro. Ou com
  // o pedido quitado: não há o que repetir e, desfeito depois, a chave velha responderia "já registrado" sem nada no caixa.
  const contarQueEntrou = async ({ id, pedidoId, valor, metodo, naFrente, jaRegistrado, visto, lembrar }) => {
    limparAviso()
    const atual = await recarregar(id).catch(() => null)
    const viu = naFrente()
    const aoVer = atual || jaRegistrado ? visto : undefined
    const quitado = atual && saldoApi(atual) === 0 // não sobra outro para registrar
    if (viu || quitado) aoVer?.()
    const frase = (complemento) => `${nomeDe(id)}: o pagamento de ${moeda(valor)} (${rotuloDoMetodo(metodo)}) `
      + (jaRegistrado ? 'enviado antes já tinha sido registrado' : 'foi registrado') + complemento
    const outro = frase('. Se este é outro, registre de novo.')
    const noAnterior = atual && atual.pedidoId !== pedidoId
    const aviso = noAnterior ? frase(' no pedido anterior.')
      : jaRegistrado ? !quitado && outro
        : !atual && frase('. Se o saldo não mudou na tela, espere atualizar antes de registrar outro.')
    if (!aviso) {
      // O saldo já mostra. Quem fechou o formulário para corrigir o valor ou a forma ouve antes de registrar o mesmo dinheiro.
      if (!viu) lembrar(outro)
      return { ok: true }
    }
    avisar(aviso)
    return { ok: true, aviso, aoVer }
  }

  // #4169: nada foi gravado, porque o que falta receber mudou desde que o formulário abriu. A tela relê e diz o que houve, e
  // `comoEstava` volta com o pedido de agora: o próximo toque é de quem já sabe. Pedido quitado leva o formulário embora, às vezes
  // antes desta resposta: a frase vai para a janela, e não vira recado, porque não sobra outro pagamento para esperar por ele. Sem
  // leitura deste pedido, fica a frase da API.
  const contarQueMudou = async ({ id, pedidoId, dequem, erro, comoEstava, formaTrocada, aReceber, visto }) => {
    const lido = await recarregar(id).catch(() => null)
    const atual = lido?.pedidoId === pedidoId ? lido : null
    const dito = (atual && fraseDoSaldoQueMudou(comoEstava, atual, { linkCancelado: formaTrocada })) ?? erro
    avisar(dequem + dito)
    if (atual && saldoApi(atual) === 0) {
      visto?.()
      return { aviso: dequem + dito, falta: 0, semRecado: true }
    }
    const agora = atual ?? (aReceber > 0 && { ...comoEstava, aReceberApi: aReceber })
    return { erro: dito, ...(agora && { comoEstava: agora }) }
  }

  // #1474: com o link do Mercado Pago pendente o EasyStok recusa a baixa à mão (pedido ainda
  // pré-operacional). Primeiro a forma vira "na entrega" (cancela o link, o pedido entra na
  // fila), depois o recebido é registrado. A tela já avisou a dona antes de confirmar.
  // #1586: a recusa volta como `{ erro }`; o formulário só fecha no sucesso, com valor e método.
  // #4136: `naFrente` diz, quando o resultado chega, se o formulário que enviou continua na frente da pessoa.
  // #4169: `comoEstava` é o pedido que a pessoa via quando ele abriu; se a conversa passou a outro, vale o da tela.
  const receber = (id, valor, metodo, naFrente = () => true, comoEstava = null) => {
    const pedidoId = pedidoCriado(id)
    if (!pedidoId) return soNoEasyStok('Receber pagamento')(id)
    const recusado = recusaPorStatusDesconhecido(id)
    if (recusado) return Promise.resolve({ erro: recusado })
    if (!metodo) { avisar('Selecione como recebeu o pagamento.'); return undefined }
    // #1474 (R8): pedido que exige aprovação (fora da área liberado) é pré-operacional até a
    // dona aprovar; o EasyStok recusaria a baixa. Nada sai antes disso.
    // #3076 (E4): a baixa em si é a mesma do detalhe de Pedidos (`aplicacao/pagamentoDoPedido.js`).
    const pedido = pedidoDe(id)
    if (baixaEsperaAprovacao(pedido)) {
      avisar(MOTIVO_BAIXA_SEM_APROVACAO)
      return Promise.resolve({ erro: MOTIVO_BAIXA_SEM_APROVACAO })
    }
    // #4136: um pagamento por vez, nem que a tela tenha sido refeita com ele no ar. Com o formulário fechado e reaberto pode ser
    // outro dinheiro, então nem o igual herda a promessa: espera a vez.
    if (pagamentoNoAr(id)) return esperarAVez()
    // O resultado que chegou com o formulário fechado no máximo ficou na faixa, que a próxima ação apaga: é dito antes de sair outro.
    const recado = proximoRecado(id, { pedidoId, valor, metodo })
    if (recado) return Promise.resolve({ erro: `Este ainda não foi registrado. ${recado}` })
    const dequem = `${nomeDe(id)}, ${moeda(valor)} (${rotuloDoMetodo(metodo)}). `
    const recusar = (erro) => { avisar(dequem + erro); return { erro } }
    return umaPorConversa(id, 'receber', () => segurarConversa(id, registrarPagamentoDaConversa({
      pedidoId, pedido, valor, metodo, comoEstava: comoEstava?.pedidoId === pedidoId ? comoEstava : pedido,
    })
      .then((resultado) => {
        if (resultado.ok) return contarQueEntrou({ id, pedidoId, valor, metodo, naFrente, ...resultado })
        if (saldoMudou(resultado.codigo)) return contarQueMudou({ id, pedidoId, dequem, ...resultado })
        const { erro: naoRegistrado, semConfirmacao: semRede, linkCancelado } = resultado
        if (!linkCancelado) {
          const recusa = recusar(naoRegistrado)
          return semRede ? conferir(id).then(() => recusa) : recusa
        }
        // O link pode já ter sido cancelado: a tela mostra o pedido como o EasyStok ficou. Sem
        // o `requerAprovacao` no pedido da conversa, só depois da troca se sabe que ele passou
        // a esperar aprovação; o aviso diz o próximo passo em vez do erro cru.
        return recarregar(id)
          .then((atual) => recusar(aguardaAprovacao(atual) ? LINK_CANCELADO_ESPERA_APROVACAO : naoRegistrado))
          .catch(() => recusar(naoRegistrado))
      })
      .then((resultado) => {
        const texto = resultado.erro ? dequem + resultado.erro : resultado.aviso
        if (texto && !resultado.semRecado && !naFrente()) guardarRecado(id, { texto, visto: resultado.aoVer })
        return resultado
      })))
  }

  // #1474 (R1): a esteira da Ficha anda pelo mesmo PATCH da Cozinha (máquina de estados da
  // API). O canhoto do pedido em preparo sai do EasyStok. O erro volta para a
  // barra mostrar ao lado do botão; nada muda na tela até a API responder.
  // #1776 (item 19): "Marcar entregue" com saldo a receber volta `saldoAReceber` para a barra perguntar;
  // a confirmação reenvia com `confirmarSaldoAReceber`.
  const avancar = (id, passo, _entregador, { confirmarSaldoAReceber = false } = {}) => {
    const pedidoId = pedidoCriado(id)
    if (!pedidoId) return soNoEasyStok('Avançar a esteira')(id)
    const status = STATUS_DO_PASSO[passo]
    if (!status) return Promise.resolve({ erro: 'Esta etapa não se marca pela Ficha.' })
    return umaPorConversa(id, 'avancar', () => mudarStatusKds(pedidoId, status, { confirmarSaldoAReceber }).then(
      () => { limparAviso(); return recarregar(id).then(() => undefined, () => undefined) },
      (erro) => ({ erro: erro.message, saldoAReceber: pedeConfirmacaoDoSaldo(erro) }),
    ))
  }

  // #1474 (R8): pedido fora da área liberado espera a aprovação da dona antes da fila e da
  // baixa à mão. Mesmo endpoint da gaveta Entregas.
  const aprovar = (id) => {
    const pedidoId = pedidoCriado(id)
    if (!pedidoId) return soNoEasyStok('Aprovar pedido')(id)
    return umaPorConversa(id, 'aprovar', () => aprovarPedidoApi(pedidoId).then(
      () => { limparAviso(); return recarregar(id).then(() => undefined, () => undefined) },
      (erro) => {
        avisar(`Pedido não aprovado: ${erro.message}`)
        return { erro: erro.message }
      },
    ))
  }
  const desfazer = (id, motivo) => {
    const pedidoId = pedidoCriado(id)
    if (!pedidoId) return soNoEasyStok('Desfazer pagamento')(id)
    const pagamentoId = ultimoPagamentoApi(pedidoDe(id))?.pagamentoId ?? null
    // #1586: como na baixa, a recusa volta como `{ erro }` e o motivo digitado fica na tela.
    return umaPorConversa(id, 'desfazer', () => desfazerPagamentoManual(pedidoId, motivo, pagamentoId).then(
      () => { esquecerOsQueEntraram(pedidoId); limparAviso(); return recarregar(id).catch(() => avisar('Pagamento desfeito. Atualizando a tela…')) },
      (erro) => {
        if (semConfirmacao(erro)) {
          const mensagem = 'Não foi possível confirmar se o pagamento foi desfeito. Conferindo o pedido.'
          avisar(mensagem)
          return conferir(id).then(() => ({ erro: mensagem }))
        }
        const mensagem = `Pagamento não desfeito: ${erro.message}`
        avisar(mensagem)
        return { erro: mensagem }
      },
    ))
  }

  return {
    escolherJanela: (id, janela) => {
      if (!pedidoCriado(id)) { limparAviso(); return acoes.escolherJanela(id, janela) }
      return umaPorConversa(id, 'reagendar', async () => {
        const resultado = await trocarJanelaPedido(pedidoCriado(id), janela)
        limparAviso()
        await recarregar(id).catch(() => avisar('Agendamento alterado. Não foi possível atualizar a Ficha; consulte novamente.'))
        return resultado
      })
    },
    cancelarPedido: (id, motivo) => {
      if (!pedidoCriado(id)) return soNoEasyStok('Cancelar pedido')(id)
      if (!motivoDoCancelamentoValido(motivo)) return Promise.resolve({ erro: ERRO_MOTIVO_CANCELAMENTO })
      return umaPorConversa(id, 'cancelar', async () => {
        let resposta
        try {
          resposta = await cancelarPedido(pedidoCriado(id), motivo.trim())
        } catch (erro) {
          if (semConfirmacao(erro)) {
            avisar('Não foi possível confirmar o cancelamento. Conferindo o pedido.')
            await conferir(id)
          } else avisar(`Não foi possível confirmar o cancelamento: ${erro.message}`)
          return { erro: erro.message }
        }
        limparAviso()
        await recarregar(id).catch(() => avisar('Pedido cancelado. Não foi possível atualizar a tela; consulte novamente.'))
        // #3800: o cancelamento vale, mas sobrou valor recebido na conta; o aviso do servidor fica à vista.
        const aviso = resposta?.avisos?.[0]
        if (aviso) avisar(aviso)
        return aviso ? { ok: true, aviso } : { ok: true }
      })
    },
    confirmarPagamento: receber,
    conferirPagamento: (id) => {
      const pedidoId = pedidoCriado(id)
      if (!pedidoId) return Promise.resolve({ erro: SEM_PEDIDO })
      return umaPorConversa(id, 'conferirPagamento', async () => {
        try {
          const resultado = await conferirPagamentoOnline(pedidoId)
          limparAviso()
          if (resultado.confirmado) {
            await recarregar(id).catch(() => avisar('Pagamento conferido. Não foi possível atualizar a tela; consulte novamente.'))
          }
          return resultado
        } catch (erro) {
          const mensagem = erro.status && erro.status < 500 ? erro.message
            : 'Não foi possível conferir o pagamento agora. Tente de novo.'
          avisar(mensagem)
          return { erro: mensagem }
        }
      })
    },
    desfazerPagamento: desfazer,
    // #2079 (C4): devolução feita em Pós-venda muda o alocado; a Ficha relê o pedido em vez de esperar o ciclo.
    recarregarPedido: (id) => recarregar(id).catch(() => null),
    avancarEsteira: avancar,
    aprovarPedido: aprovar,
    ...Object.fromEntries(EDITA_COMANDA.map((nome) => [nome, soSemPedidoCriado(nome)])),
    ...Object.fromEntries(Object.entries(SO_NO_EASYSTOK).map(([nome, rotulo]) => [nome, soNoEasyStok(rotulo)])),

    // Janelas com vaga no prazo dos itens da comanda (S16). Promessa direta para a tela.
    carregarJanelasComanda: (itens, data = '') => listarJanelas({ itens, dataInicio: data || null, dataFim: data || null }),

    // #3537: o Novo pedido manda o endereço salvo escolhido; ele entra no corpo só deste registro.
    gerarPedido: (id, meio = null, enviarAoCliente = true, { enderecoId, clienteId } = {}) => {
      const pedido = pedidoDe(id)
      // A conversa pode passar a outra pessoa com o Novo pedido aberto: o pedido só sai para quem está na tela.
      // `criarPedido` confere a comanda com a conversa; aqui, a conversa com a tela. As duas juntas fecham as três.
      const dono = estadoRef.current.conversas.find((c) => c.id === id)?.clienteId
      if (clienteId && dono !== clienteId) {
        return Promise.resolve({ erro: 'Esta conversa agora é de outra pessoa. O pedido não foi registrado. Feche e abra o Novo pedido de novo.' })
      }
      return criarPedido(id, meio, enviarAoCliente, enderecoId && pedido ? { ...pedido, enderecoId } : pedido)
    },

    // Com pedido criado, trocar o meio é a troca de forma da S11: online ↔ na entrega.
    // #1683: entre Pix e cartão por link o EasyStok não faz nada (é o mesmo link); a tela não
    // muda o meio nem diz que reenviou.
    alterarMeioPagamento: (id, meio) => {
      if (!pedidoCriado(id)) return acoes.alterarMeioPagamento(id, meio)
      if (formaDoMeio(meio) !== formaDoMeio(pedidoDe(id)?.meio)) return trocarFormaFalando(id, meio)
      avisar(MESMA_FORMA)
      return Promise.resolve({ erro: MESMA_FORMA })
    },

    gerarCobranca: (id, pedido, meio = null, enviarAoCliente = true) => cobrar(id, meio, enviarAoCliente),
    // #2005 (console-01): o EasyStok não cobra só a diferença. Valor forçado avisa em vez de cair na cobrança
    // comum (que trocava a forma, reemitia o link ou dizia que o link ainda vale).
    reenviarCobranca: (id, pedido, valorForcado = null, meio = null) => {
      if (valorForcado != null) {
        avisar(textoNaoLigado(SO_NO_EASYSTOK.cobrarDiferenca))
        return undefined
      }
      return cobrar(id, meio)
    },
  }
}
