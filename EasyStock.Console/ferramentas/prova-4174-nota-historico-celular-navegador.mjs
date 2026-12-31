// #4174: a nota no histórico da conversa, no celular, da prova-4174-nota-navegador.mjs, num processo próprio (teto de tempo por arquivo no CI).
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4174 = 'historico'
process.env.LARGURAS ??= '390'
await import('./prova-4174-nota-navegador.mjs')
