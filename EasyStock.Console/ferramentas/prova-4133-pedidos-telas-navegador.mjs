// #4133: cancelar, atalho dos atrasados e textos da prova-4133-pedidos-navegador.mjs, num processo próprio (teto de 60 s por arquivo).
// PLAYWRIGHT_MODULE: é por este nome que o rodar-provas.mjs sabe que a prova é de navegador.
process.env.PARTE_4133 = 'telas'
await import('./prova-4133-pedidos-navegador.mjs')
