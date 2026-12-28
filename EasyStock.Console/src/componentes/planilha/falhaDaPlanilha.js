// TypeError é falha técnica (o gerador não baixou): a mensagem dele não diz nada a quem usa. O resto já chega pronto,
// como o aviso do app, que não salva arquivos (#3470).
export const falhaDaPlanilha = (e) => (e instanceof TypeError || !e?.message ? 'A planilha não foi gerada. Recarregue a página e tente de novo.' : e.message)
