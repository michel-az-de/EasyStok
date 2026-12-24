import { useEffect, useId, useState } from 'react'
import { useSugestoesDeEndereco } from '../../../aplicacao/useSugestoesDeEndereco'
import { Botao } from '../../../componentes/Botao'
import { BotaoIcone } from '../../../componentes/BotaoIcone'
import { Esqueleto } from '../../../componentes/Esqueleto'
import { Icone } from '../../../componentes/Icone'
import { ehCep, linhaDeApoio, mascaraDaBusca, rotuloDaSugestao, textoDaRua, trechoEmDestaque } from '../../../dominio/buscaDeEndereco.js'
import css from './novoEndereco.module.css'

// #4043, etapa 1: um campo para CEP ou rua, sugestões embaixo em listbox ARIA (setas, Enter, Esc fecha a lista e
// não o modal). Espera, sem resultado e serviço fora têm cada um a sua mensagem e o mesmo caminho: Preencher à mão.
export function BuscaDeEndereco({ busca, aoMudarBusca, aoEscolher, aoPreencherAMao, contexto, campoRef }) {
  const id = useId()
  const idCampo = `${id}-campo`, idLista = `${id}-lista`, idDica = `${id}-dica`
  const [foco, focar] = useState(false)
  const [dispensado, dispensar] = useState(false)
  const [indice, ativar] = useState(0)
  const { termo, itens, erro, carregando, tentarDeNovo } = useSugestoesDeEndereco(busca, contexto)
  const aberta = foco && !dispensado && termo !== ''
  const ativo = Math.min(indice, Math.max(0, itens.length - 1))
  const trecho = ehCep(termo) ? '' : textoDaRua(termo)
  const idOpcao = (i) => `${id}-${i}`
  useEffect(() => { if (aberta && itens.length) document.getElementById(idOpcao(ativo))?.scrollIntoView?.({ block: 'nearest' }) }, [aberta, ativo, itens.length, id])

  function escolher(sugestao) { dispensar(true); aoEscolher(sugestao) }
  function limpar() { aoMudarBusca(''); dispensar(false); campoRef.current?.focus() }
  function teclado(e) {
    if (e.key === 'Escape' && aberta) { e.preventDefault(); e.stopPropagation(); dispensar(true); return }
    if ((e.key === 'ArrowDown' || e.key === 'ArrowUp') && dispensado) { e.preventDefault(); dispensar(false); return }
    if (!aberta || carregando || !itens.length) return
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); ativar(Math.max(0, Math.min(itens.length - 1, ativo + (e.key === 'ArrowDown' ? 1 : -1)))) }
    if (e.key === 'Enter') { e.preventDefault(); escolher(itens[ativo]) }
  }

  const vazio = !carregando && !erro && itens.length === 0
  // O painel fecha só quando o foco sai do conjunto campo + painel: Tab até "Tentar de novo" não o derruba.
  return <div className={css.busca} onBlur={e => { if (!e.currentTarget.contains(e.relatedTarget)) focar(false) }}>
    <label htmlFor={idCampo} className={css.rotulo}>CEP ou rua</label>
    <div className={css.controle}>
      <span className={css.lupa} aria-hidden="true"><Icone nome="lupa" tamanho={20} /></span>
      <input id={idCampo} ref={campoRef} data-foco-inicial type="text" value={busca} placeholder="Ex.: Avenida Paulista ou 01310-100" autoComplete="off"
        role="combobox" aria-autocomplete="list" aria-expanded={aberta} aria-controls={idLista} aria-describedby={idDica}
        aria-activedescendant={aberta && !carregando && itens.length ? idOpcao(ativo) : undefined}
        onFocus={() => { focar(true); dispensar(false) }} onClick={() => dispensar(false)} onKeyDown={teclado}
        onChange={e => { dispensar(false); ativar(0); aoMudarBusca(mascaraDaBusca(e.target.value)) }} />
      <span className={css.direita}>
        {carregando && termo && <span className={css.espera} aria-hidden="true" />}
        {busca && <BotaoIcone rotulo="Limpar busca" icone="fechar" tamanhoIcone={16} className={css.limpar} onMouseDown={e => e.preventDefault()} onClick={limpar} />}
      </span>
    </div>
    {aberta && (carregando ? <div id={idLista} className={css.lista} aria-busy="true">
      <span className="sr">Buscando endereços</span>
      <div className={css.esqueleto}><Esqueleto forma="linha" largura="70%" /><Esqueleto forma="linha" largura="50%" /><Esqueleto forma="linha" largura="60%" /></div>
    </div>
      : erro ? <div id={idLista} className={css.lista} role="status" onMouseDown={e => e.preventDefault()}>
        <p className={css.vazio}><strong>Não consegui consultar os endereços agora.</strong> Tente de novo em instantes ou preencha à mão.</p>
        <span className={css.acoesDoCartao}>
          <Botao variante="texto" onClick={() => { tentarDeNovo(); campoRef.current?.focus() }}>Tentar de novo</Botao>
        </span>
      </div>
        : vazio ? <div id={idLista} className={css.lista} role="status" onMouseDown={e => e.preventDefault()}>
          <p className={css.vazio}><strong>Nada achado para {busca}.</strong> Confira a grafia ou tire o número. Também dá para preencher à mão.</p>
        </div>
          : <ul id={idLista} role="listbox" aria-label="Endereços encontrados" className={css.lista}>
            {itens.map((s, i) => <li key={`${s.logradouro}-${s.numero}-${s.cep}-${i}`} id={idOpcao(i)} role="option" aria-selected={ativo === i}
              className={css.opcao} style={{ '--i': i }} onMouseDown={e => e.preventDefault()} onMouseEnter={() => ativar(i)} onClick={() => escolher(s)}>
              <Icone nome="map-pin" tamanho={20} />
              <span>
                <strong>{trechoEmDestaque(rotuloDaSugestao(s), trecho).map((p, k) => (p.destaque ? <mark key={k} className={css.trecho}>{p.texto}</mark> : <span key={k}>{p.texto}</span>))}</strong>
                <small>{linhaDeApoio(s)}</small>
              </span>
            </li>)}
          </ul>)}
    <div className={css.linhaAcao}>
      <p id={idDica} className={css.dica}>Digite o CEP ou o nome da rua, e escolha na lista.</p>
      {/* Sem tirar o foco do campo: a lista some no blur, o botão sobe e o clique cairia no vazio. */}
      <Botao variante="texto" onMouseDown={e => e.preventDefault()} onClick={aoPreencherAMao}>Preencher à mão</Botao>
    </div>
  </div>
}
