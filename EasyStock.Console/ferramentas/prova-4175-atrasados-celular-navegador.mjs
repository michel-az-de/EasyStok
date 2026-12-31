// #4175: o atalho dos atrasados no celular, da prova-4175-atrasados-navegador.mjs, num processo próprio (teto de tempo por arquivo no CI).
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.LARGURAS ??= '390'
await import('./prova-4175-atrasados-navegador.mjs')
