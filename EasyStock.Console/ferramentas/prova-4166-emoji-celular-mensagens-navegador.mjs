// #4165 e #4166: as cenas da prova-4166-emoji-navegador.mjs a 390 px com a lista aberta por "Mensagens", num processo próprio para cada arquivo caber no teto do CI.
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4166 = 'celular-mensagens'
await import('./prova-4166-emoji-navegador.mjs')
