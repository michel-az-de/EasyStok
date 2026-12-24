// Ação do passo "aguardando pagamento" da barra do pedido, pura e sem JSX para a prova importar (#1875).
// O passo "aguardando pagamento" não tem um botão único: o próximo passo
// muda com a situação da cobrança (secao 2, "Alerta do Pix"). Substitui a
// antiga trava, que só mostrava texto e travava a barra inteira.

// #2185 (E05): cadastro bloqueado não recebe nada; os botões que mandam algo ao cliente nascem desabilitados.
export const MOTIVO_BLOQUEADO_AO_ENVIAR = 'Cliente bloqueado: a gerência desbloqueia na ficha.'

export function acaoDoPix(situacaoCob, {
  prerequisito, rotuloGerar, linkVencidoApi, linkPendenteApi = false, aoAbrirBaixa, aoGerarPix, aoReenviarPix, aoMandarLinkNovo = null,
  bloqueado = false,
}) {
  switch (situacaoCob.chave) {
    case 'nenhuma':
      return {
        rotuloEstado: 'Cobrança pendente',
        // #1474 (R3): o que falta vem pronto de quem monta a barra (comanda vazia, cadastro,
        // endereço, janela), para o botão nascer desabilitado com o motivo à vista.
        motivo: prerequisito,
        // Atalho da barra: gera no meio marcado nos chips do bloco Cobrança;
        // sem meio marcado, pergunta antes (ponta a da integração).
        botoes: [{ rotulo: rotuloGerar, icone: 'dollar-sign', onClick: aoGerarPix, desabilitado: Boolean(prerequisito) }],
      }
    case 'expirada':
      // #1586: no modo API quem reemite (ou cancela) é o job do EasyStok; o botão só avisava.
      // No lugar dele, o texto diz o que vai acontecer.
      // #1683: quem pagou por fora com o link vencido ainda precisa da baixa à mão.
      // #1924: no segundo vencimento o job não manda outro link; a Ficha manda pelo botão (antes só
      // dizia "gere uma cobrança nova" e não havia onde gerar).
      if (linkVencidoApi && aoMandarLinkNovo) {
        return {
          rotuloEstado: situacaoCob.rotuloVencido ?? 'Pix vencido', motivo: bloqueado ? MOTIVO_BLOQUEADO_AO_ENVIAR : linkVencidoApi,
          botoes: [
            { rotulo: 'Enviar link novo', icone: 'refresh-cw', onClick: aoMandarLinkNovo, desabilitado: bloqueado },
            { rotulo: 'Marcar pago', icone: 'dollar-sign', onClick: aoAbrirBaixa, secundario: true },
          ],
        }
      }
      if (linkVencidoApi) {
        return {
          rotuloEstado: situacaoCob.rotuloVencido ?? 'Pix vencido', motivo: linkVencidoApi,
          botoes: [{ rotulo: 'Marcar pago', icone: 'dollar-sign', onClick: aoAbrirBaixa, secundario: true }],
        }
      }
      return {
        rotuloEstado: situacaoCob.rotuloVencido ?? 'Pix vencido',
        ...(bloqueado ? { motivo: MOTIVO_BLOQUEADO_AO_ENVIAR } : null),
        botoes: [{ rotulo: 'Reenviar cobrança', icone: 'refresh-cw', onClick: aoReenviarPix, desabilitado: bloqueado, secundario: true }],
      }
    case 'em-conferencia':
      return {
        rotuloEstado: 'Conferindo comprovante',
        botoes: [{ rotulo: 'Marcar pago', icone: 'dollar-sign', onClick: aoAbrirBaixa }],
      }
    case 'divergente':
      return { rotuloEstado: 'Valor diferente', divergente: true }
    default:
      // #1875: com o link do provedor aberto o Mercado Pago confirma sozinho; dar baixa à mão é a exceção
      // (dinheiro que entrou por fora), então deixa de ser o botão mais forte da barra. Na demonstração, na
      // maquininha e no sinal manual não há link e o botão segue primário.
      if (linkPendenteApi && situacaoCob.chave === 'aguardando') {
        return {
          rotuloEstado: situacaoCob.chave === 'aguardando' && situacaoCob.rotulo ? situacaoCob.rotulo : 'Aguardando Pix',
          // #2232 (F6): a ajuda cabe em uma linha; o valor vem na pergunta da baixa.
          nota: 'O Mercado Pago confirma sozinho. Só marque se pagou por fora.',
          botoes: [{ rotulo: 'Marcar pago', icone: 'dollar-sign', onClick: aoAbrirBaixa, secundario: true }],
        }
      }
      return {
        rotuloEstado: situacaoCob.chave === 'aguardando' && situacaoCob.rotulo ? situacaoCob.rotulo : 'Aguardando Pix',
        botoes: [{ rotulo: 'Marcar pago', icone: 'dollar-sign', onClick: aoAbrirBaixa }],
      }
  }
}

