// #3322: o aviso de não entregues cabe numa linha na coluna de Conversas. O visível é curto ("6 mensagens não chegaram");
// o leitor de tela ouve o mesmo começo e o complemento (WCAG 2.5.3: o nome contém o texto visível, na ordem).
export function textoDaFaixaNaoEntregues({ total = 0, erro = false, carregando = false } = {}) {
  if (erro) return { visivel: 'Mensagens sem atualizar', complemento: null }
  if (carregando && total === 0) return { visivel: 'Conferindo mensagens…', complemento: null }
  return {
    visivel: total === 1 ? '1 mensagem não chegou' : `${total} mensagens não chegaram`,
    complemento: null,
  }
}
