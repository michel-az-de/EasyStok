import { hashDoModulo } from '../dominio/modulos'
import { useIntegracoesApi } from '../aplicacao/useIntegracoesApi'
import { textoDaFaixa } from '../dominio/chavesIntegracao'
import { useEffect, useRef, useState } from 'react'
import { useAcoes, useAtendimento, useCatalogoOpcional } from '../aplicacao/contextos'
import { gravarDispensaDaLoja, lerDispensaDaLoja } from '../aplicacao/dispensaDaLoja'
import { useAcessoModulos } from '../aplicacao/acessoModulos'
import { FICHA_NAO_CARREGOU } from '../aplicacao/api/cliente'
import { podeVerIntegracoes } from '../dominio/acessoModulos'
import { avisoDeVencimento } from '../dominio/sessao'
import { useHash } from '../hooks/useHash'
import css from './faixaApi.module.css'

// #1474: trocar de tela apaga o aviso da faixa, que era da tela de antes. Fica montado junto do
// provedor (as telas e a faixa remontam a cada rota; o aviso mora no provedor e sobrevive).
// Aviso persistente de configuração (`avisoFixo`, ex.: loja online desligada) não sai aqui:
// `fecharAvisoApi()` sem `fixo` só apaga o aviso de ação.
export function LimparAvisoAoNavegar() {
  const { fecharAvisoApi } = useAcoes()
  const hash = useHash()
  const hashAnterior = useRef(hash)
  useEffect(() => {
    if (hashAnterior.current === hash) return
    hashAnterior.current = hash
    fecharAvisoApi?.()
  }, [hash, fecharAvisoApi])
  return null
}

// O dialog torna o restante da página inerte; a resposta à ação precisa estar dentro dele.
export function AvisoDaAcaoApi() {
  const { fonteApi, sincronizacao } = useAtendimento()
  const { fecharAvisoApi } = useAcoes()
  if (!fonteApi || !sincronizacao?.aviso) return null
  return (
    <output className={css.avisoModal}>
      <span>{sincronizacao.aviso}</span>
      <button type="button" className={css.sair} onClick={() => fecharAvisoApi()}>Fechar aviso</button>
    </output>
  )
}

// Faixa fina do modo API (F01): quem está logado, em qual empresa, se a lista
// está atualizando e o último aviso de ação recusada ou ainda não ligada. Some no
// modo demonstração. O aviso fica até a dona fechar (F06): a sincronização não o apaga.
// #1870: no desktop (e nos módulos) a faixa só aparece com aviso, falha,
// integração parada ou sessão vencendo. Quem está logado e o Sair moram no avatar do trilho.
// #1242 (D1): a mesma regra no celular e no tablet, onde a faixa ficava sempre à vista comendo
// uma linha da tela ("Conversas ao vivo", quem está logado e Sair). Lá o Sair mora no menu Mais
// (celular) e no avatar do topo (tablet largo).
export function FaixaApi() {
  const { fonteApi, sincronizacao, sessao, agora, janelaDoPedido } = useAtendimento()
  const { fecharAvisoApi } = useAcoes()
  // #1921: a lista de integrações é da policy Admin; sem a ação, nem a primeira leitura (era 403 a cada carga).
  const { acoes: acoesDoPerfil } = useAcessoModulos()
  const { lista: integracoes } = useIntegracoesApi({ ativo: fonteApi && podeVerIntegracoes(acoesDoPerfil), intervaloMs: 60_000 })
  const integracaoParada = textoDaFaixa(integracoes)
  // #3156: o aviso persistente fechado fica fechado neste aparelho até o texto mudar; o cardápio lido apaga a dispensa.
  const catalogo = useCatalogoOpcional()
  const empresa = sessao?.empresa?.id
  const [dispensado, definirDispensado] = useState(() => lerDispensaDaLoja(empresa))
  const cardapioNormal = Boolean(catalogo?.cardapioLido && !catalogo.cardapioFalha)
  useEffect(() => {
    if (cardapioNormal && dispensado) { gravarDispensaDaLoja(empresa, ''); definirDispensado('') }
  }, [cardapioNormal, dispensado, empresa])
  if (!fonteApi) return null
  // F07, item 6: 10 min antes do JWT vencer. Sessão antiga, sem `venceEm`, usa o `expiraEm`.
  const vencimento = !sessao?.persistente && avisoDeVencimento(sessao?.venceEm ?? (sessao?.expiraEm ? sessao.expiraEm + 60000 : null), agora)
  const falhou = sincronizacao?.estado === 'erro'
  const carregando = sincronizacao?.estado === 'carregando'
  // O aviso de ação vem na frente; fechado ele, aparece o persistente, que só sai pelo botão.
  // #4133: com o Novo pedido aberto, o aviso da ficha fica só dentro dele.
  const soNaJanela = Boolean(janelaDoPedido && sincronizacao?.aviso?.startsWith(FICHA_NAO_CARREGOU))
  const avisoDeAcao = (soNaJanela ? null : sincronizacao?.aviso) ?? null
  const avisoFixo = sincronizacao?.avisoFixo && sincronizacao.avisoFixo !== dispensado ? sincronizacao.avisoFixo : null
  // #4136: com a leitura falhando, o aviso de ação sai junto: é o único lugar em que o "Marcar pago" da Ficha conta o que houve.
  const aviso = carregando ? null : avisoDeAcao ?? (falhou ? null : avisoFixo)
  if (!falhou && !aviso && !integracaoParada && !vencimento) return null
  return (
    <output data-faixa-api data-aviso-fechavel={aviso ? '' : undefined} className={`${css.faixa} ${falhou ? css.falha : aviso ? css.aviso : ''}`}>
      {falhou && <span className={css.texto}>
        {`Conversas sem atualização: ${sincronizacao.mensagem || 'a consulta não foi concluída.'} Tento de novo em instantes.`}
      </span>}
      {aviso && <span className={css.texto}>
        {aviso}
        <button type="button" className={css.sair} onClick={(evento) => {
          // O aviso some e o foco iria ao body: devolve ao conteúdo, como o Dispensar das notificações.
          evento.currentTarget.closest('[tabindex="-1"]')?.focus()
          if (!avisoDeAcao) { gravarDispensaDaLoja(empresa, aviso); definirDispensado(aviso) }
          fecharAvisoApi({ fixo: !avisoDeAcao })
        }}>Fechar aviso</button>
      </span>}
      {integracaoParada && <span className={css.texto}>{integracaoParada} <a className={css.link} href={hashDoModulo('configuracoes', 'integracoes')}>Ver integrações</a></span>}
      <span className={css.quem}>
        {vencimento && <strong className={css.vence}>{vencimento}</strong>}
      </span>
    </output>
  )
}
