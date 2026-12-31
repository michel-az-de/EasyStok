import * as acao from '../acoes'
import { alterarVinculoCliente, obterVinculoCliente } from '../../infra/api/vinculoClienteApi'
import {
  adicionarNotaCliente, adicionarNotaConversa, bloquearClienteApi, cadastrarClienteDaConversa, desbloquearClienteApi, obterDossie,
} from '../../infra/api/conversasApi'
import { identidadeDaSessao, lerSessao } from '../../infra/api/sessao'
import { clienteDoDossie, contatoInformadoDoDossie, enderecoParaApi, notaDaApi } from '../../infra/api/traducaoCliente'
import { exigirChaveNoPrazo } from '../envioDaNota'
import { deveCarregarDossie } from '../planoDeSincronizacao'
import { textoNaoLigado } from './naoLigadas'
import { nomeConhecidoDoLead, nomeGenerico, recusaDoEndereco } from '../../dominio/cliente'
import { semConfirmacao } from '../../dominio/falha'
import { ERRO_IDENTIDADE_DA_EDICAO, mesmaIdentidadeDaEdicao } from '../../dominio/identidadeDaEdicao'
import { vinculoDoCadastro } from '../../dominio/vinculoCliente'

// Cadastro do cliente da conversa no modo API (#1276). Sem cliente vinculado o EasyStok não
// gera pedido; aqui a dona cadastra nome, telefone e endereço pela Ficha. Nada muda na tela
// antes da resposta: o que aparece depois é o dossiê relido, a mesma fonte de quem abre a
// conversa em outra aba.
// Ao abrir a conversa: cliente ainda não lido do EasyStok (#1276, regra única em
// `deveCarregarDossie`) ou lead do chat do site, cujo contato informado pelo visitante só vem
// no dossiê (#1430).
export const precisaLerFicha = (c) => deveCarregarDossie(c)
  || Boolean(c && !c.clienteId && c.canal === 'Chat do site' && !c.contatoInformado)

// #2005 (console-03): o dossiê que falha avisa e tenta de novo enquanto a conversa seguir aberta e sem ficha
// (o efeito do Provider depende de um booleano e não rodaria outra vez). A primeira tentativa mais quatro.
const ESPERA_DO_DOSSIE_MS = 8000
const RETENTATIVAS_DO_DOSSIE = 4
export const FICHA_NAO_CARREGOU = 'A ficha do cliente não carregou.'

// Código do 409 de `POST .../cliente` quando o telefone informado pelo visitante já é de um cadastro (#1430).
const TELEFONE_JA_CADASTRADO = 'TELEFONE_JA_CADASTRADO'

// #4174: a última gravação de nota de cada conversa. Fora da fábrica, que é refeita quando a sessão se renova.
const ultimaNota = new Map()

export function criarAcoesClienteApi({ despachar, estadoRef }) {
  const avisar = (mensagem) => despachar({ tipo: acao.AVISO_API, mensagem })
  const conversaDe = (id) => estadoRef.current.conversas.find((c) => c.id === id) ?? null
  const conferirIdentidade = (id, identidade) => mesmaIdentidadeDaEdicao(identidade, conversaDe(id)) ? null : { erro: ERRO_IDENTIDADE_DA_EDICAO, codigo: 'VINCULO_CLIENTE_ALTERADO' }
  const lendoDossie = new Map()

  async function carregar(id, revisao = conversaDe(id)?.vinculoRevisao ?? 0, aindaVale = () => true) {
    const dossie = await obterDossie(id)
    if (!aindaVale() || (conversaDe(id)?.vinculoRevisao ?? 0) !== revisao) return false
    const cliente = clienteDoDossie(dossie)
    if (cliente) despachar({ tipo: acao.CLIENTE_DA_API, id, ...cliente })
    else despachar({ tipo: acao.NOTAS_DA_CONVERSA, id, notas: (dossie?.notas ?? []).map(notaDaApi) })
    const contato = contatoInformadoDoDossie(dossie)
    if (contato) despachar({ tipo: acao.CONTATO_INFORMADO_API, id, contato })
  }

  // #1474 (R2): bloquear e desbloquear vão ao cadastro no EasyStok (todos os canais); a Ficha
  // relê o dossiê, que traz o bloqueio e o motivo. A tela ainda chama pelo nome (`BlocoCliente`).
  function mudarBloqueio(conversaId, fazer, rotulo) {
    const c = conversaDe(conversaId)
    if (!c?.clienteId) {
      avisar(`Salve o cadastro do cliente antes de ${rotulo}.`)
      return undefined
    }
    return fazer(c.clienteId)
      .then(() => carregar(c.id))
      .catch((erro) => avisar(`Bloqueio do cliente: ${erro.message}`))
  }

  // #1586: a recusa volta como `{ erro }` para a Ficha mostrar no campo ou ao lado do botão; a
  // tela só diz "Salvo" depois desta resposta.
  // E-mail só vai quando há (#1430): o corpo das outras edições continua o mesmo.
  // `confirmarVinculoExistente` (#1430): o telefone que o visitante informou já é de um cadastro e
  // a dona, depois de conferir com o cliente, manda ligar a conversa a ele. Sem isso a API não
  // liga: responde de quem é o telefone, e isso volta em `jaCadastrado` para o cartão perguntar.
  function cadastrar(id, { nome = null, telefone = null, endereco = null, email = null, confirmarVinculoExistente = false }, identidade) {
    const conflito = conferirIdentidade(id, identidade)
    if (conflito) return Promise.resolve(conflito)
    // #1761: texto que não vira endereço não vai como nulo no lugar do que ela digitou.
    const recusa = recusaDoEndereco(endereco)
    if (recusa) return Promise.resolve({ erro: recusa })
    const corpo = { clienteId: identidade.clienteId, vinculoRevisao: identidade.vinculoRevisao, nome: nome?.trim() || null, telefone: telefone || null, endereco: endereco ? enderecoParaApi(endereco) : null }
    if (email?.trim()) corpo.email = email.trim()
    if (confirmarVinculoExistente) corpo.confirmarVinculoExistente = true
    return cadastrarClienteDaConversa(id, corpo)
      .then(async (salvo) => {
        const atual = conversaDe(id)
        const mesmoResultado = Boolean(salvo?.clienteId && salvo.clienteId === atual?.clienteId
          && Number.isInteger(salvo.vinculoRevisao) && salvo.vinculoRevisao === atual.vinculoRevisao)
        if (!mesmaIdentidadeDaEdicao(identidade, atual) && !mesmoResultado) return { erro: 'O cadastro foi salvo, mas o vínculo mudou depois. Confira a ficha atual antes de continuar.' }
        if (Number.isInteger(salvo?.vinculoRevisao)) despachar({ tipo: acao.VINCULO_CLIENTE_DA_API, id, vinculo: vinculoDoCadastro(salvo) })
        // #2691: salvo, o aviso de uma tentativa anterior ("Escreva o nome…") sai; o fixo fica (casos/api.js).
        despachar({ tipo: acao.FECHAR_AVISO_API })
        // O telefone já era de outro cadastro: a conversa foi ligada a ele, com o nome dele.
        // Quando foi a dona que mandou ligar, ela já sabe.
        if (!confirmarVinculoExistente && salvo && salvo.novo === false && corpo.nome && salvo.nome !== corpo.nome) {
          avisar(`Este telefone já é de ${salvo.nome}: a conversa foi ligada a esse cadastro.`)
        }
        if (salvo?.dentroDaArea === false) {
          avisar(`Cadastro salvo, mas o endereço está fora da área de entrega. ${salvo.mensagemForaArea ?? ''}`.trim())
        }
        // O cadastro já foi gravado: falha na leitura não é recusa (mesma regra da nota, abaixo).
        try { await carregar(id, salvo?.vinculoRevisao ?? identidade.vinculoRevisao) }
        catch (erro) { avisar(`Cadastro salvo, mas a ficha não atualizou: ${erro.message}`) }
        return undefined
      }, async (erro) => {
        if (erro.codigo === 'VINCULO_CLIENTE_ALTERADO') {
          try {
            const vinculo = await obterVinculoCliente(id)
            despachar({ tipo: acao.VINCULO_CLIENTE_DA_API, id, vinculo })
            if (vinculo.clienteId) await carregar(id, vinculo.vinculoRevisao)
          } catch { /* A recusa mantém o texto; nova tentativa pode atualizar a ficha. */ }
        }
        // Não é falha, é pergunta: nada foi ligado e a faixa fica quieta.
        if (erro.codigo === TELEFONE_JA_CADASTRADO) return { erro: erro.message, jaCadastrado: { nome: erro.dados?.nome ?? null } }
        avisar(`Cadastro do cliente: ${erro.message}`)
        return { erro: erro.codigo === 'VINCULO_CLIENTE_ALTERADO' ? ERRO_IDENTIDADE_DA_EDICAO : erro.message, codigo: erro.codigo }
      })
  }

  // A ficha está à vista na conversa selecionada e na janela Novo pedido, que abre sem selecionar (#3076).
  const noNovoPedido = (id) => estadoRef.current.janelaDoPedido?.conversaId === id
  const fichaAVista = (id) => estadoRef.current.selecionadaId === id || noNovoPedido(id)
  // #4124: o aviso sai quando a ficha chega ou deixa de estar à vista; o de outra falha fica.
  let fichaAvisada = null
  const avisarFicha = (id, saida) => { fichaAvisada = id; avisar(`${FICHA_NAO_CARREGOU} ${saida}`) }
  const recolherAvisoDaFicha = (id) => {
    if (fichaAvisada !== id) return
    fichaAvisada = null
    if (estadoRef.current.sincronizacao?.aviso?.startsWith(FICHA_NAO_CARREGOU)) despachar({ tipo: acao.FECHAR_AVISO_API })
  }

  // #1474: o clique em `selecionar` e o efeito da conversa restaurada podem pedir o mesmo
  // dossiê juntos; com um em voo, o segundo recebe a mesma promessa.
  function carregarClienteDaConversa(id, retentativas = RETENTATIVAS_DO_DOSSIE, revisao = undefined) {
    if (!lendoDossie.has(id)) {
      lendoDossie.set(id, carregar(id, revisao).then((lida) => { if (lida !== false) recolherAvisoDaFicha(id); return lida !== false }, () => {
        // Releitura de uma Ficha que já está na tela (SSE) que falha fica quieta, como antes: nada a avisar.
        // #4124: a de uma conversa que ninguém tem à vista também: quem grava em Clientes pede essa releitura.
        if (!fichaAVista(id) || !precisaLerFicha(conversaDe(id))) return false
        const vaiTentar = retentativas > 0
        avisarFicha(id, vaiTentar ? 'O EasyStok tenta de novo em instantes.'
          : noNovoPedido(id) ? 'Feche o Novo pedido e abra de novo para tentar.' : 'Abra a conversa de novo para tentar.')
        if (vaiTentar) {
          setTimeout(() => {
            if (fichaAVista(id) && precisaLerFicha(conversaDe(id))) carregarClienteDaConversa(id, retentativas - 1)
            else recolherAvisoDaFicha(id)
          }, ESPERA_DO_DOSSIE_MS)
        }
        return false
      }).finally(() => lendoDossie.delete(id)))
    }
    return lendoDossie.get(id)
  }

  // #2734: quem acabou de gravar o cadastro precisa de uma leitura que comece depois da gravação. A que está em voo
  // pode ter saído do servidor antes: espera ela terminar e lê de novo, em vez de receber a mesma promessa.
  // Duas releituras pedidas juntas esperam a mesma leitura e viram uma chamada só.
  // #3537: `revisao` é a do vínculo recém-despachado, que `estadoRef` só mostra depois do render.
  async function relerClienteDaConversa(id, revisao = undefined) {
    await lendoDossie.get(id)
    return carregarClienteDaConversa(id, RETENTATIVAS_DO_DOSSIE, revisao)
  }

  return {
    recolherAvisoDaFicha,
    corrigirVinculoClienteConversa: async (id, corpo) => {
      const vinculo = await alterarVinculoCliente(id, corpo)
      despachar({ tipo: acao.VINCULO_CLIENTE_DA_API, id, vinculo })
      if (vinculo.clienteId) {
        try { await carregar(id, vinculo.vinculoRevisao) }
        catch { avisar('Vínculo salvo. Abra a ficha novamente para atualizar os dados do cliente.') }
      }
      return vinculo
    },
    bloquearCliente: (_nome, motivo, conversaId) => mudarBloqueio(conversaId, (clienteId) => bloquearClienteApi(clienteId, motivo?.trim() || null), 'bloquear'),
    desbloquearCliente: (_nome, conversaId) => mudarBloqueio(conversaId, desbloquearClienteApi, 'desbloquear'),

    // O nome vem escolhido por quem chama: a janela manda o campo Nome (#4071); a Ficha e o cartão, o do lápis antes
    // do que o visitante escreveu (#1430). No chat do site, sem nome de gente ("Visitante do site" ou o código do
    // canal), não cadastra.
    salvarCadastroRapido: (id, dados, _agora, identidade) => {
      const conflito = conferirIdentidade(id, identidade)
      if (conflito) return conflito
      const c = conversaDe(id)
      const semNome = nomeGenerico(dados?.nome) || dados.nome === c?.contato
      if (c?.canal === 'Chat do site' && semNome && !c.nomeDaDona && !c.contatoInformado) {
        const mensagem = 'Escreva o nome do cliente (lápis ao lado do nome) antes de salvar o cadastro.'
        avisar(mensagem)
        return { erro: mensagem }
      }
      // #1966: nome genérico (o "Visitante do site" que a Ficha manda quando o visitante não disse o nome) não vira
      // nome do cadastro: vai o do cartão "Informado pelo visitante" ou nulo, e a API usa o do contato (PR #1962).
      const nome = semNome ? nomeConhecidoDoLead(c) : dados.nome
      return cadastrar(id, { ...dados, nome }, identidade)
    },

    // No WhatsApp o telefone vem do canal.
    cadastrarEndereco: (id, identidade, endereco) => {
      const conflito = conferirIdentidade(id, identidade)
      if (conflito) return conflito
      const c = conversaDe(id)
      const capturado = endereco ?? c?.cliente?.enderecoCapturado
      if (!capturado) return undefined
      const telefone = c.cliente.telefone || (c.canal === 'WhatsApp' ? c.cliente.telefoneCanal : null)
      return cadastrar(id, { nome: c.clienteId ? null : nomeConhecidoDoLead(c), telefone, endereco: capturado }, identidade)
    },

    // Nome, telefone e endereço vão ao EasyStok; os avisos do cliente ainda não têm endpoint.
    // Lead sem cadastro: o nome fica como rascunho até o "Salvar cadastro" (que traz o telefone).
    editarDadoCliente: (id, campo, valor, _agora, identidade) => {
      if (!['nome', 'telefone', 'endereco'].includes(campo)) {
        avisar(textoNaoLigado('Avisos do cliente'))
        return undefined
      }
      const conflito = conferirIdentidade(id, identidade)
      if (conflito) return conflito
      const c = conversaDe(id)
      if (campo === 'nome' && !c?.clienteId) {
        despachar({ tipo: acao.RENOMEAR_LEAD_API, id, nome: valor })
        return undefined
      }
      // #1936: lead sem cadastro cadastra junto o contato que já se tem (o do formulário do chat do
      // site ou o telefone do WhatsApp). Sem isso a API recusava ("Informe o telefone") e o endereço sumia.
      if (!c?.clienteId && campo === 'endereco') {
        const telefone = c?.contatoInformado?.telefone || (c?.canal === 'WhatsApp' ? c?.cliente?.telefoneCanal : null) || null
        if (telefone) {
          return cadastrar(id, {
            nome: nomeConhecidoDoLead(c),
            telefone, email: c?.contatoInformado?.email ?? null, endereco: valor,
          }, identidade)
        }
      }
      // #1643 (item 3): lead sem cadastro leva o nome conhecido; sem ele a API gravava "Cliente WhatsApp".
      return cadastrar(id, { ...(c?.clienteId ? null : { nome: nomeConhecidoDoLead(c) }), [campo]: valor }, identidade)
    },

    // #1436: nota interna vai ao cadastro do cliente; a Ficha relê o dossiê. Lead não tem cadastro.
    // #4174: a falha sobe para a tela dizer a frase ao lado do campo. `envio` traz a chave e a rota da primeira tentativa.
    salvarNota: async (id, texto, envio) => {
      if (!conversaDe(id)) return false
      exigirChaveNoPrazo(envio)
      const clienteId = envio ? envio.clienteId : conversaDe(id).clienteId
      const vez = {}
      ultimaNota.set(id, vez)
      // Quem saiu da conta não relê: sem sessão, a leitura faria a entrada dizer que ela venceu.
      const dono = identidadeDaSessao(lerSessao())
      const naConta = () => identidadeDaSessao(lerSessao()) === dono
      // #4070: sem cadastro a nota fica na conversa; o servidor a leva para a ficha quando virar cliente.
      return (clienteId ? adicionarNotaCliente(clienteId, texto.trim(), envio?.chave) : adicionarNotaConversa(id, texto.trim(), envio?.chave))
        .then(async () => {
          // A nota já foi gravada: falha na leitura não deve incentivar outro POST.
          try { if (naConta()) await carregar(id) }
          catch (erro) { avisar(`Nota salva, mas a ficha não atualizou: ${erro.message}`) }
          return true
        }, (erro) => {
          // Pode ter entrado: relida, a lista a mostra antes que a pessoa escreva outra igual. Outro envio faz a leitura dele.
          if (semConfirmacao(erro) && naConta()) carregar(id, undefined, () => ultimaNota.get(id) === vez).catch(() => {})
          throw erro
        })
    },

    carregarClienteDaConversa,
    relerClienteDaConversa,
  }
}
