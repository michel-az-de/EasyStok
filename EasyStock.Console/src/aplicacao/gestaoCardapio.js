import { podeMover } from '../dominio/cardapio'
import { podeEstarNaFilaDeAlergenos } from '../dominio/filtroDoCardapio'
import {
  definirArquivado, definirDisponibilidade, definirVisivel, itemGestaoDaApi, listarGestao, moverItem, obterItem, validarItem,
} from '../infra/api/cardapioApi'
import { dicaDoPrato } from '../infra/api/acervoApi'

// Gestão do cardápio no modo API (M1.1, #1481). A lista vem do EasyStok e é relida depois de cada
// gravação, certa ou errada: a tela mostra o que ficou salvo. Cada ação devolve `true` quando
// gravou e entrega o erro a `aoErro` quando não. Separado do hook para a prova rodar sem React.
// #1808: dica do prato pela IA; sem IA o servidor devolve a dica estática ({ texto, porIa: false }).
export const pedirDicaDoPrato = (sku) => dicaDoPrato(sku)

export const lerGestao = async () => ((await listarGestao()) ?? []).map(itemGestaoDaApi)

// #3510: a lista da gestão não traz os alérgenos nem carimbo de alteração; vêm do detalhe, só de quem pode
// estar na fila, poucos por vez. `guardados` (id → leitura) evita reler: só se lê quem falta, quem falhou e
// quem o editor tirou dali. Uma leitura que falha derruba o conjunto: número pela metade enganaria.
export async function lerAlergenos(itens, { guardados = new Map(), ler = obterItem, vivo = () => true, juntas = 6 } = {}) {
  // Quem saiu da lista é esquecido: ao trocar de loja, tudo é lido de novo.
  const naLista = new Set(itens.map((i) => i.sku))
  for (const sku of guardados.keys()) if (!naLista.has(sku)) guardados.delete(sku)
  // Guarda a promessa: a lista que chega no meio de uma leitura espera por ela, sem pedir outra.
  const pedir = (sku) => {
    if (!guardados.has(sku)) {
      const leitura = ler(sku).then((detalhe) => detalhe?.alergenos ?? '')
      guardados.set(sku, leitura)
      leitura.catch(() => { if (guardados.get(sku) === leitura) guardados.delete(sku) })
    }
    return guardados.get(sku)
  }
  const restantes = itens.filter(podeEstarNaFilaDeAlergenos)
  const lidos = {}
  const trabalhar = async () => {
    while (restantes.length && vivo()) {
      const { sku } = restantes.shift()
      lidos[sku] = await pedir(sku)
    }
  }
  await Promise.all(Array.from({ length: juntas }, () => trabalhar().catch((erro) => {
    restantes.length = 0
    throw erro
  })))
  return lidos
}

export function criarGestaoCardapio({ obterItens, recarregar, aoErro }) {
  const gravar = async (chamada) => {
    try {
      await chamada()
      return true
    } catch (erro) {
      aoErro(erro.message)
      return false
    } finally {
      await recarregar()
    }
  }
  const itemDe = (sku) => obterItens().find((i) => i.sku === sku) ?? null

  return {
    alternarHoje: (sku) => {
      const item = itemDe(sku)
      return item ? gravar(() => definirDisponibilidade(sku, !item.hoje)) : Promise.resolve(false)
    },
    alternarNoSite: (sku) => {
      const item = itemDe(sku)
      return item ? gravar(() => definirVisivel(sku, !item.noSite)) : Promise.resolve(false)
    },
    // M1.2 (#1482): tirar arquiva e repor volta; validar libera o item novo para o agente.
    alternarArquivado: (sku) => {
      const item = itemDe(sku)
      return item ? gravar(() => definirArquivado(sku, !item.arquivado)) : Promise.resolve(false)
    },
    validar: (sku) => gravar(() => validarItem(sku)),
    mover: (sku, direcao) => {
      const lista = obterItens()
      return podeMover(lista, lista.findIndex((i) => i.sku === sku), direcao)
        ? gravar(() => moverItem(sku, direcao))
        : Promise.resolve(false)
    },
  }
}
