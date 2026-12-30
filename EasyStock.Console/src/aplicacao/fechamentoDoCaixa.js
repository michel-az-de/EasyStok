import { useEffect, useRef, useState } from 'react'
import { dataDoCaixaAberto, desfechoDoFechamento, fraseDoDesfecho } from '../dominio/aberturaDaLoja'
import { gavetaDoDia } from '../dominio/caixa'
import { CONTINUA_AQUI } from '../dominio/falha'
import { dataIsoNoFuso, moeda } from '../dominio/formato'
import { obterCaixaDoDia } from '../infra/api/caixaApi'

// #2005 (console-02): a aba Caixa fica aberta o dia todo e o "Na gaveta" do modal vinha da carga da
// manhã. Antes de abrir o fechamento, e de novo ao confirmar, o dia é relido: a conta é a do EasyStok
// de agora (a mesma que o esperado gravado nas observações do fechamento).
export const SEM_CONFERIR_O_CAIXA = 'Não deu para conferir o caixa agora. Tente de novo antes de fechar.'
// O que dizer quando o fechamento falha. Repetir não duplica: a API devolve o fechamento que já existe.
export const FALHA_AO_FECHAR = ['O caixa não foi fechado.', { fica: CONTINUA_AQUI, comChave: true }]

const avisoDoEsperadoQueMudou = (esperado) =>
  `Entrou ou saiu dinheiro enquanto você contava. O esperado na gaveta agora é ${moeda(esperado)}. Confira a contagem e feche de novo.`

// `recarregar` relê o caixa e devolve o dia lido (nulo se falhou). Sem `esperadoVisto` (abertura do modal)
// só garante que a leitura veio. Com ele (confirmação), recusa quando o esperado que ela viu mudou; o modal,
// já com o dia novo, mostra o valor certo para ela conferir.
export async function relerParaFechar(recarregar, { esperadoVisto = null } = {}) {
  const dia = await recarregar()
  if (!dia) return { erro: SEM_CONFERIR_O_CAIXA }
  const gaveta = gavetaDoDia(dia)
  if (esperadoVisto != null && gaveta.naGaveta !== esperadoVisto) return { erro: avisoDoEsperadoQueMudou(gaveta.naGaveta), dia, gaveta }
  return { dia, gaveta }
}

async function fechamentoDaData(data, dia) {
  if (dia.data === data) return dia.fechamento
  try { return (await obterCaixaDoDia(data)).fechamento } catch { return null }
}

// #4134: quem fecha (a janela do caixa e o "Abrir a loja") fecha só o caixa que mostrou. `janela.data` é o
// caixa dela; `desfecho` ('meu', 'outro' ou 'duvida') e `frase`, o que aconteceu com ele.
export function useFechamentoDoCaixa({ caixa, aoFechado, aoResolver }) {
  const [janela, setJanela] = useState(null)
  const [ocupado, setOcupado] = useState(false)
  const enviado = useRef(null)
  const emCurso = useRef(false)
  const aberta = janela && !janela.frase ? janela.data : null

  // Cancelar e abrir de novo o mesmo caixa não esquece o envio sem resposta: ele pode ter gravado.
  const abrir = (data) => {
    if (enviado.current?.data !== data) enviado.current = null
    setJanela(data ? { data } : null)
  }

  const concluir = async (data, dia, gravado) => {
    const contado = enviado.current?.contado ?? null
    const fechamento = gravado === undefined ? await fechamentoDaData(data, dia) : gravado
    const desfecho = desfechoDoFechamento({ fechamento, contado, enviou: contado != null })
    const frase = fraseDoDesfecho(desfecho, { data, hoje: dataIsoNoFuso(Date.now()), fechamento })
    setJanela((atual) => (atual?.data === data ? { data, desfecho, frase } : atual))
    aoResolver?.()
    if (desfecho === 'meu') aoFechado?.(frase)
  }

  // Vale para qualquer leitura, a automática inclusive; com envio em curso, quem decide é a resposta dele.
  useEffect(() => {
    if (!aberta || ocupado || !caixa.dia || emCurso.current || dataDoCaixaAberto(caixa.dia) === aberta) return
    emCurso.current = true
    concluir(aberta, caixa.dia).finally(() => { emCurso.current = false })
  }, [aberta, ocupado, caixa.dia]) // oxlint-disable-line react-hooks/exhaustive-deps -- reage à leitura, não às funções da renderização.

  // `enviar` é o canal de quem chama (mostra a falha ao lado do botão). O POST sai uma vez só.
  const confirmar = async ({ contado, esperadoVisto, enviar, gravar, aoNaoConferir }) => {
    if (!aberta || emCurso.current) return
    // Depois de um envio, o que vale para comparar é o que está no campo agora.
    if (enviado.current) enviado.current = { data: aberta, contado }
    const antes = enviado.current
    emCurso.current = true
    setOcupado(true)
    try {
      const lido = await relerParaFechar(caixa.recarregar, { esperadoVisto })
      if (lido.dia && dataDoCaixaAberto(lido.dia) !== aberta) { await concluir(aberta, lido.dia); return }
      if (lido.erro) { aoNaoConferir(lido.erro); return }
      let resposta, falha
      await enviar(async () => {
        enviado.current = { data: aberta, contado }
        try { resposta = { fechamento: (await gravar(lido.gaveta.naGaveta, aberta)) ?? null } } catch (erro) { falha = erro; throw erro }
      })
      if (resposta) { await concluir(aberta, lido.dia, resposta.fechamento); return }
      if (!falha) return
      const recusado = falha.status >= 400 && falha.status < 500
      if (recusado) enviado.current = antes // a contagem deste envio não foi gravada.
      if (recusado && falha.status !== 400) return
      const dia = await caixa.recarregar()
      if (dia && dataDoCaixaAberto(dia) !== aberta) await concluir(aberta, dia)
    } finally {
      emCurso.current = false
      setOcupado(false)
    }
  }

  return { janela, ocupado, abrir, fechar: () => setJanela(null), confirmar }
}
